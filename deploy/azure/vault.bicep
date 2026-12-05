// The supervisor's roles on the vault its organization's supervisors share (feature 0031 R12, ADR-0046, ADR-0047): its
// store and its harnesses' keys are that vault's secrets. A module, because the vault may be in another group of the
// subscription than the template is deployed to.
//
//   Key Vault Secrets Officer: its own entries, <StoreName>-<entry>, and its harnesses' keys, harness-<id>
//   Reader: the vault found by its name, so that a harness's key can be granted by its resource id
//   Role Based Access Control Administrator, conditioned: it may add and remove Key Vault Secrets User alone, which it
//   grants a harness VM's identity on that harness's key

@description('The vault\'s name.')
param vaultName string

@description('The principal (object) id of the supervisor\'s user-assigned identity.')
param principalId string

// built-in roles
var secretsOfficer = 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
var secretsUser = '4633458b-17de-408a-b874-0445c86b69e6'
var reader = 'acdd72a7-3b44-43aa-8ecb-22e9a5a1ddf3'
var rbacAdministrator = 'f58310d9-a9f6-439a-9e8d-f62e7b41a168'

// it may add and remove assignments of Key Vault Secrets User, and of no other role
var onlySecretsUser = '((!(ActionMatches{\'Microsoft.Authorization/roleAssignments/write\'})) OR (@Request[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {${secretsUser}})) AND ((!(ActionMatches{\'Microsoft.Authorization/roleAssignments/delete\'})) OR (@Resource[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals {${secretsUser}}))'

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: vaultName
}

resource keeps 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, principalId, secretsOfficer)
  scope: vault
  properties: {
    principalId: principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', secretsOfficer)
  }
}

resource reads 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, principalId, reader)
  scope: vault
  properties: {
    principalId: principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', reader)
  }
}

resource grants 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, principalId, rbacAdministrator)
  scope: vault
  properties: {
    principalId: principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', rbacAdministrator)
    condition: onlySecretsUser
    conditionVersion: '2.0'
  }
}
