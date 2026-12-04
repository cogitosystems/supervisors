// The supervisor's role on the resource group its harnesses' VMs go in (feature 0009 R18, ADR-0031): Contributor on that
// group alone. A module, because the group is not the one the template is deployed to.

@description('The principal (object) id of the supervisor\'s user-assigned identity.')
param principalId string

// Contributor, a built-in role
var contributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'b24988ac-6180-42a0-ab88-20f7382dd24c')

resource contributes 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, principalId, contributor)
  properties: {
    principalId: principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: contributor
  }
}
