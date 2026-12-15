// One azure supervisor (feature 0009 R18, ADR-0033), deployed to a resource group of its own:
//
//   az deployment group create -g <supervisor's group> -f deploy/azure/main.bicep \
//     -p name=<name> harnessGroup=<group the harnesses go in> version=<version> connectionKey=<connection key> \
//        settings=@deploy/azure/appsettings.json
//
// A new version is the same command with name, harnessGroup and version alone: the app keeps the settings it runs
// with, which kept-settings.bicep reads back from it, and its vault keeps its connection (ADR-0085).
//
// It makes a user-assigned identity, Contributor for it on harnessGroup alone (ADR-0031), a Key Vault of its own that is
// its store (ADR-0035), and a Container Apps environment with an app of exactly one replica running the azure image as
// that identity. Its settings are those given (appsettings.json), mounted at /settings (ADR-0033); its log is the
// app's console (ADR-0037). README.md says what to do before and after.

@description('The existing resource group, in this subscription, the supervisor makes its harnesses\' VMs in (Azure:ResourceGroup in the settings).')
param harnessGroup string

@description('The supervisor\'s version: the tag of ghcr.io/cogitosystems/supervisor-azure to run.')
param version string

@description('The connection key the web app showed when the supervisor was added: needed only for its first deploy, or a new key. Read only while the vault holds no connection (ADR-0023).')
@secure()
param connectionKey string = ''

@description('The supervisor\'s settings, as -p settings=@deploy/azure/appsettings.json: Azure:Subscription, Azure:ResourceGroup and the environments it declares. Empty: the app keeps those it runs with (ADR-0085), so a first deploy gives them.')
param settings object = {}

@description('The supervisor\'s name: its resources\' and, as StoreName, what its entries in the vault begin with. Unique among the supervisors sharing the vault: 2 to 20 lower-case letters, digits and single hyphens, not harness.')
@minLength(2)
@maxLength(20)
param name string

@description('The resource id of the Key Vault, in this subscription, the organization\'s supervisors share (ADR-0046): an earlier deployment\'s vaultId output. Empty: one is made here.')
param vault string = ''

@description('What the supervisor is called in the web app, sent once when it enrols (ADR-0067). By default, its name.')
@maxLength(64)
param supervisorName string = name

@description('Where the supervisor\'s own resources go. Its harnesses go where the settings\' environments say.')
param location string = resourceGroup().location

@description('The image to run; a fork publishes its own (ADR-0025).')
param image string = 'ghcr.io/cogitosystems/supervisor-azure'

// a vault named, or one made here: a vault's name is global, 3 to 24 letters, digits and hyphens
var makesVault = empty(vault)
var vaultName = makesVault ? 'sv-${uniqueString(resourceGroup().id, name)}' : last(split(vault, '/'))
var vaultGroup = makesVault ? resourceGroup().name : split(vault, '/')[4]
var vaultUri = 'https://${vaultName}${az.environment().suffixes.keyvaultDns}/'

// the settings given or, given none, those the app runs with (ADR-0085)
module kept 'kept-settings.bicep' = if (empty(settings)) {
  name: '${name}-kept-settings'
  params: {
    name: name
  }
}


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

// the store of the organization's supervisors, and their harnesses' keys (ADR-0035, ADR-0046), when none is named
resource madeVault 'Microsoft.KeyVault/vaults@2023-07-01' = if (makesVault) {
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

// its roles on the vault, where the vault is (ADR-0047)
module keeps 'vault.bicep' = {
  name: '${name}-vault'
  scope: resourceGroup(vaultGroup)
  dependsOn: [
    madeVault
  ]
  params: {
    vaultName: vaultName
    principalId: identity.properties.principalId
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
          value: kept.?outputs.settings ?? string(settings)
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
              // not a secret: a connection key enrols once, and is spent once the supervisor has connected (ADR-0023)
              name: 'Connection__InitialKey'
              value: connectionKey
            }
            {
              // what it is called, sent once at enrolment (ADR-0067)
              name: 'Connection__Name'
              value: supervisorName
            }
            {
              // where it is deployed, which it reports so that its owners' wizard needn't ask (ADR-0090)
              name: 'Deployment__resource_group'
              value: resourceGroup().name
            }
            {
              name: 'Deployment__name'
              value: name
            }
            {
              name: 'Deployment__harness_group'
              value: harnessGroup
            }
            {
              name: 'Store'
              value: 'keyvault'
            }
            {
              name: 'StoreUri'
              value: vaultUri
            }
            {
              // its entries in the shared vault begin <name>- (ADR-0046)
              name: 'StoreName'
              value: name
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

@description('The vault: its store and its harnesses\' keys.')
output vault string = vaultUri

@description('The vault\'s resource id: give it as vault to the organization\'s next supervisor.')
output vaultId string = resourceId(subscription().subscriptionId, vaultGroup, 'Microsoft.KeyVault/vaults', vaultName)

@description('The supervisor\'s identity, which acts in the harnesses\' group.')
output principalId string = identity.properties.principalId
