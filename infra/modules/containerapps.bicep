// Container Apps environment, the API, the worker and the migration job.
// Everything scales to zero when idle, which keeps it inside the monthly free grant:
// 180,000 vCPU-seconds, 360,000 GiB-seconds and 2 million requests per subscription.
param location string
param tags object
param environmentName string
param apiName string
param workerName string
param migrateJobName string
param apiImage string
param workerImage string
param identityId string
param identityClientId string
param logAnalyticsName string
@secure()
param appInsightsConnectionString string
@description('PostgreSQL connection string with no password; the app signs in with its identity.')
param ledgerConnectionString string
param storageAccountName string
param queueServiceUri string
param queueName string
param secretUris object

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: logAnalyticsName
}

resource environment 'Microsoft.App/managedEnvironments@2026-07-01' = {
  name: environmentName
  location: location
  tags: tags
  properties: {
    // Say so explicitly: new environments can otherwise come up in express mode, which has
    // no jobs, no Key Vault secret references and no custom (KEDA) scale rules.
    environmentMode: 'WorkloadProfiles'
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
    workloadProfiles: [
      {
        name: 'Consumption'
        workloadProfileType: 'Consumption'
      }
    ]
  }
}

// Secrets live in Key Vault; Container Apps fetches them with the app identity.
var keyVaultSecrets = [
  { name: 'stripe-signing-secret', keyVaultUrl: secretUris.stripe, identity: identityId }
  { name: 'lemonsqueezy-signing-secret', keyVaultUrl: secretUris.lemonSqueezy, identity: identityId }
  { name: 'admin-api-key', keyVaultUrl: secretUris.adminKey, identity: identityId }
]

var sharedEnv = [
  { name: 'AZURE_CLIENT_ID', value: identityClientId }
  { name: 'ConnectionStrings__Ledger', value: ledgerConnectionString }
  { name: 'Ledger__EntraAuth', value: 'true' }
  { name: 'ConnectionStrings__Queue', value: queueServiceUri }
  { name: 'Ledger__QueueName', value: queueName }
  { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', secretRef: 'appinsights-connection-string' }
]

var appInsightsSecret = { name: 'appinsights-connection-string', value: appInsightsConnectionString }

// The smallest size Container Apps offers.
var smallest = {
  cpu: json('0.25')
  memory: '0.5Gi'
}

resource api 'Microsoft.App/containerApps@2025-07-01' = {
  name: apiName
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identityId}': {}
    }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      secrets: concat(keyVaultSecrets, [appInsightsSecret])
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: smallest
          env: concat(sharedEnv, [
            { name: 'Webhooks__Stripe__SigningSecret', secretRef: 'stripe-signing-secret' }
            { name: 'Webhooks__LemonSqueezy__SigningSecret', secretRef: 'lemonsqueezy-signing-secret' }
            { name: 'Admin__ApiKey', secretRef: 'admin-api-key' }
          ])
          probes: [
            {
              // /healthz never touches the database, so probes don't add load to it.
              type: 'Liveness'
              httpGet: {
                path: '/healthz'
                port: 8080
              }
              periodSeconds: 30
            }
            {
              // Ready once the signing secrets from Key Vault are loaded. Also database-free.
              type: 'Readiness'
              httpGet: {
                path: '/readyz'
                port: 8080
              }
              periodSeconds: 15
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 1
        rules: [
          {
            name: 'http'
            http: {
              metadata: {
                concurrentRequests: '20'
              }
            }
          }
        ]
      }
    }
  }
}

resource worker 'Microsoft.App/containerApps@2025-07-01' = {
  name: workerName
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identityId}': {}
    }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      secrets: [appInsightsSecret]
    }
    template: {
      containers: [
        {
          name: 'worker'
          image: workerImage
          resources: smallest
          env: sharedEnv
        }
      ]
      scale: {
        // No messages, no replicas. A parked event leaves a hidden message that shows up when
        // it's due, and counting only visible messages lets the worker sleep until then.
        minReplicas: 0
        maxReplicas: 1
        cooldownPeriod: 300
        pollingInterval: 30
        rules: [
          {
            name: 'webhook-queue'
            custom: {
              type: 'azure-queue'
              metadata: {
                accountName: storageAccountName
                queueName: queueName
                queueLength: '16'
                queueLengthStrategy: 'visibleonly'
              }
              identity: identityId
            }
          }
        ]
      }
    }
  }
}

// Runs the API image with --migrate-only. The deploy workflow starts it and waits for it.
resource migrateJob 'Microsoft.App/jobs@2025-07-01' = {
  name: migrateJobName
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identityId}': {}
    }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 600
      replicaRetryLimit: 1
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
    }
    template: {
      containers: [
        {
          name: 'migrate'
          image: apiImage
          args: ['--migrate-only']
          resources: smallest
          env: [
            { name: 'AZURE_CLIENT_ID', value: identityClientId }
            { name: 'ConnectionStrings__Ledger', value: ledgerConnectionString }
            { name: 'Ledger__EntraAuth', value: 'true' }
          ]
        }
      ]
    }
  }
}

output apiFqdn string = api.properties.configuration.ingress.fqdn
