// The settings the supervisor's app runs with, for a redeploy that gives none (ADR-0085). main.bicep deploys it, in its
// own group, only when settings is empty; the app must exist, or this fails with ARM's not-found error naming it.

@description('The supervisor\'s name: its container app\'s.')
param name string

resource app 'Microsoft.App/containerApps@2024-03-01' existing = {
  name: name
}

@description('The app\'s secret settings, its appsettings.json: secure, so that no copy lands in the deployment\'s history.')
@secure()
output settings string = filter(app.listSecrets().value, secret => secret.name == 'settings')[0].value
