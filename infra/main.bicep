// HookLedger on Azure: one resource group per environment, sized for free allowances
// (the database is the one exception where a subscription's regions have no free offer).
// Deploy:  az deployment group create -g <rg> -f infra/main.bicep -p env=dev imageTag=<sha> ...
// Preview: az deployment group what-if -g <rg> -f infra/main.bicep -p env=dev imageTag=<sha>
targetScope = 'resourceGroup'

@description('Environment name, used in resource names.')
@allowed(['dev', 'prod'])
param env string = 'dev'

@description('Region for every resource. Defaults to the resource group region.')
param location string = resourceGroup().location

@description('Region for the Azure SQL server and database. Some subscriptions (Azure for Students among them) cannot create SQL servers in every region, so this can differ from the rest.')
param sqlLocation string = location

@description('free: the serverless free offer. basic: Basic 5 DTU, about US$5 a month, for subscriptions whose allowed regions have no free offer (Azure for Students today).')
@allowed(['free', 'basic'])
param sqlTier string = 'free'

@description('Image tag to run: the commit SHA that CI pushed to GHCR.')
param imageTag string

@description('Image name prefix. The API image is <prefix>-api and the worker is <prefix>-worker.')
param imagePrefix string = 'ghcr.io/oluwa20/hookledger'

@description('Stripe webhook signing secret (whsec_...). Leave empty to keep the value already in Key Vault.')
@secure()
param stripeSigningSecret string = ''

@description('Lemon Squeezy webhook signing secret. Leave empty to keep the value already in Key Vault.')
@secure()
param lemonSqueezySigningSecret string = ''

@description('Key for the /admin endpoints. Leave empty to keep the value already in Key Vault.')
@secure()
param adminApiKey string = ''

@description('Email for the failed-events alert. Leave empty for no alert (log alerts carry a small monthly charge).')
param alertEmail string = ''

var suffix = uniqueString(resourceGroup().id)
var names = {
  identity: 'id-hookledger-${env}'
  logs: 'log-hookledger-${env}'
  appInsights: 'appi-hookledger-${env}'
  storage: take('sthookledger${env}${suffix}', 24)
  keyVault: take('kv-hookl-${env}-${suffix}', 24)
  // A SQL server in another region gets its own name, so a failed attempt elsewhere never clashes.
  sqlServer: sqlLocation == location
    ? 'sql-hookledger-${env}-${suffix}'
    : 'sql-hookledger-${env}-${uniqueString(resourceGroup().id, sqlLocation)}'
  // '-wp' because Azure created the first 'cae-hookledger-dev' as an express environment,
  // which can't run jobs, Key Vault secret references or KEDA queue scaling.
  containerEnv: 'cae-hookledger-${env}-wp'
  api: 'ca-hookledger-api-${env}'
  worker: 'ca-hookledger-worker-${env}'
  migrateJob: 'caj-hookledger-migrate-${env}'
}
var queueName = 'webhooks'
var databaseName = 'hookledger'
var tags = {
  app: 'hookledger'
  env: env
}

module identity 'modules/identity.bicep' = {
  name: 'identity'
  params: {
    name: names.identity
    location: location
    tags: tags
  }
}

module monitoring 'modules/monitoring.bicep' = {
  name: 'monitoring'
  params: {
    logAnalyticsName: names.logs
    appInsightsName: names.appInsights
    location: location
    tags: tags
    alertEmail: alertEmail
  }
}

module storage 'modules/storage.bicep' = {
  name: 'storage'
  params: {
    name: names.storage
    location: location
    tags: tags
    queueName: queueName
    principalId: identity.outputs.principalId
  }
}

module keyVault 'modules/keyvault.bicep' = {
  name: 'keyvault'
  params: {
    name: names.keyVault
    location: location
    tags: tags
    principalId: identity.outputs.principalId
    stripeSigningSecret: stripeSigningSecret
    lemonSqueezySigningSecret: lemonSqueezySigningSecret
    adminApiKey: adminApiKey
  }
}

module sql 'modules/sql.bicep' = {
  name: 'sql'
  params: {
    serverName: names.sqlServer
    databaseName: databaseName
    location: sqlLocation
    tier: sqlTier
    tags: tags
    adminIdentityName: identity.outputs.name
    adminIdentityClientId: identity.outputs.clientId
  }
}

module apps 'modules/containerapps.bicep' = {
  name: 'containerapps'
  params: {
    location: location
    tags: tags
    environmentName: names.containerEnv
    apiName: names.api
    workerName: names.worker
    migrateJobName: names.migrateJob
    apiImage: '${imagePrefix}-api:${imageTag}'
    workerImage: '${imagePrefix}-worker:${imageTag}'
    identityId: identity.outputs.id
    identityClientId: identity.outputs.clientId
    logAnalyticsName: monitoring.outputs.logAnalyticsName
    appInsightsConnectionString: monitoring.outputs.appInsightsConnectionString
    sqlConnectionString: sql.outputs.connectionString
    storageAccountName: storage.outputs.name
    queueServiceUri: storage.outputs.queueServiceUri
    queueName: queueName
    secretUris: keyVault.outputs.secretUris
  }
}

output apiUrl string = 'https://${apps.outputs.apiFqdn}'
output migrateJobName string = names.migrateJob
output keyVaultName string = names.keyVault
output sqlServerName string = names.sqlServer
