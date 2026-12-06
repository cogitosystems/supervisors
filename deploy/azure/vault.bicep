// The supervisor's roles on the vault its organization's supervisors share (feature 0031 R12, ADR-0046; feature 0010
// R23, ADR-0056): its store and its harnesses' keys are that vault's secrets. A module, because the vault may be in
// another group of the subscription than the template is deployed to.
//
//   Key Vault Secrets Officer: its own entries, <StoreName>-<entry>, and its harnesses' keys, harness-<id>, each read at
//   an install and sealed to the harness's VM, which is granted nothing
//   Reader: the vault found by its name, so that a removal can take the grants #31 made on a harness's key

@description('The vault\'s name.')
param vaultName string

@description('The principal (object) id of the supervisor\'s user-assigned identity.')
param principalId string

// built-in roles
var secretsOfficer = 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
var reader = 'acdd72a7-3b44-43aa-8ecb-22e9a5a1ddf3'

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
