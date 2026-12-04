// One azure supervisor (feature 0009 R18, ADR-0033), deployed to a resource group of its own:
//
//   az deployment group create -g <supervisor's group> -f deploy/azure/main.bicep \
//     -p harnessGroup=<group the harnesses go in> version=<version> connectionKey=<connection key>
//
// It makes a user-assigned identity, Contributor for it on harnessGroup alone (ADR-0031), a Key Vault of its own that is
// its store (ADR-0035), and a Container Apps environment with an app of exactly one replica running the azure image as
// that identity. Its settings are appsettings.json beside this file, mounted at /settings (ADR-0033); its log is the
// app's console (ADR-0037). README.md says what to do before and after.

@description('The existing resource group, in this subscription, the supervisor makes its harnesses\' VMs in (Azure:ResourceGroup in the settings).')
param harnessGroup string

@description('The supervisor\'s version: the tag of ghcr.io/cogitosystems/supervisor-azure to run.')
param version string

@description('The connection key the web app showed when the supervisor was added. Read only while the vault holds no connection (ADR-0023).')
@secure()
param connectionKey string

@description('The supervisor\'s settings: Azure:Subscription, Azure:ResourceGroup and the environments it declares.')
param settings string = loadTextContent('appsettings.json')

@description('A name for the supervisor\'s resources.')
@minLength(2)
@maxLength(20)
param name string = 'supervisor'

@description('Where the supervisor\'s own resources go. Its harnesses go where the settings\' environments say.')
param location string = resourceGroup().location

@description('The image to run; a fork publishes its own (ADR-0025).')
param image string = 'ghcr.io/cogitosystems/supervisor-azure'

// Key Vault Secrets Officer, a built-in role
var secretsOfficer = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7')

// a vault's name is global: 3 to 24 letters, digits and hyphens
var vaultName = 'sv-${uniqueString(resourceGroup().id, name)}'

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: name
  location: location
}

module harnesses 'harness-group.bicep' = {
  name: '${name}-harness-group'
  scope: resourceGroup(harnessGroup)
  params: {
    principalId: identity.properties.principalId
  }
}

// the supervisor's store: its identity key and connection, a secret each (ADR-0035)
resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: vaultName
  location: location
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
  }
}

resource keeps 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, identity.id, secretsOfficer)
  scope: vault
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: secretsOfficer
  }
}

// Consumption only; its console is the log stream (az containerapp logs show)
resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: name
  location: location
  properties: {
    workloadProfiles: [
      {
        name: 'Consumption'
        workloadProfileType: 'Consumption'
      }
    ]
  }
}

resource app 'Microsoft.App/containerApps@2024-03-01' = {
  name: name
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  dependsOn: [
    harnesses
    keeps
  ]
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      // it only calls out: to Azure, and to the platform
      activeRevisionsMode: 'Single'
      secrets: [
        {
          // not a secret: a secret is how Container Apps mounts a file
          name: 'settings'
          #disable-next-line use-secure-value-for-secure-inputs
          value: settings
        }
        {
          name: 'initial-key'
          value: connectionKey
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'supervisor'
          image: '${image}:${version}'
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          env: [
            {
              name: 'Connection__InitialKey'
              secretRef: 'initial-key'
            }
            {
              name: 'Store'
              value: 'keyvault'
            }
            {
              name: 'StoreUri'
              value: vault.properties.vaultUri
            }
            {
              // DefaultAzureCredential's managed identity: this one, not a system-assigned one
              name: 'AZURE_CLIENT_ID'
              value: identity.properties.clientId
            }
          ]
          volumeMounts: [
            {
              volumeName: 'settings'
              mountPath: '/settings'
            }
          ]
        }
      ]
      // exactly one: a second would be the same supervisor twice
      scale: {
        minReplicas: 1
        maxReplicas: 1
      }
      volumes: [
        {
          name: 'settings'
          storageType: 'Secret'
          secrets: [
            {
              secretRef: 'settings'
              path: 'appsettings.json'
            }
          ]
        }
      ]
    }
  }
}

@description('The supervisor\'s vault: its store.')
output vault string = vault.properties.vaultUri

@description('The supervisor\'s identity, which acts in the harnesses\' group.')
output principalId string = identity.properties.principalId
