// Key Vault for the webhook signing secrets and the admin key. Access is by Azure RBAC;
// the app identity can only read secrets. Values come from GitHub environment secrets at
// deploy time and are written only when given, so a what-if preview never touches them.
param name string
param location string
param tags object

@description('Principal that reads the secrets (the app identity).')
param principalId string

@secure()
param stripeSigningSecret string
@secure()
param lemonSqueezySigningSecret string
@secure()
param adminApiKey string

// Built-in role: Key Vault Secrets User.
var secretsUser = '4633458b-17de-408a-b874-0445c86b69e6'

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: name
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    // The shortest retention, so a torn-down vault frees its name soon. See scripts/teardown.sh.
    softDeleteRetentionInDays: 7
    publicNetworkAccess: 'Enabled'
  }
}

resource stripeSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = if (!empty(stripeSigningSecret)) {
  parent: vault
  name: 'stripe-signing-secret'
  properties: {
    value: stripeSigningSecret
  }
}

resource lemonSqueezySecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = if (!empty(lemonSqueezySigningSecret)) {
  parent: vault
  name: 'lemonsqueezy-signing-secret'
  properties: {
    value: lemonSqueezySigningSecret
  }
}

resource adminKeySecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = if (!empty(adminApiKey)) {
  parent: vault
  name: 'admin-api-key'
  properties: {
    value: adminApiKey
  }
}

resource readSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, principalId, secretsUser)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', secretsUser)
    principalId: principalId
    principalType: 'ServicePrincipal'
  }
}

// Container Apps reads each secret through its versionless address, so a new value
// reaches the apps on their next restart or revision without changing the template.
output secretUris object = {
  stripe: '${vault.properties.vaultUri}secrets/stripe-signing-secret'
  lemonSqueezy: '${vault.properties.vaultUri}secrets/lemonsqueezy-signing-secret'
  adminKey: '${vault.properties.vaultUri}secrets/admin-api-key'
}
