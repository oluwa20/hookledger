// Logs for Container Apps, Application Insights for the app's OpenTelemetry traces and metrics,
// three saved queries, and an optional alert on failed events.
// The daily cap keeps ingestion far inside the 5 GB a month that Log Analytics gives free.
param logAnalyticsName string
param appInsightsName string
param location string
param tags object

@description('Daily ingestion cap in GB. Logging stops for the day when it is reached.')
param dailyQuotaGb string = '0.1'

@description('Email for the failed-events alert. Empty means no alert: log alert rules carry a small monthly charge.')
param alertEmail string = ''

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  tags: tags
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    workspaceCapping: {
      dailyQuotaGb: json(dailyQuotaGb)
    }
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: appInsightsName
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
    // Sampling is decided in the app (Telemetry:SampleRatio), so traces stay whole.
  }
}

// Saved queries, under Logs > Queries > HookLedger in the portal. App Insights data lands in the
// workspace's App* tables; cloud role names are the OpenTelemetry service names.
var savedQueries = [
  {
    id: 'intake-by-result'
    name: 'Webhook intake by provider and result'
    query: '''
AppMetrics
| where Name == "hookledger.webhooks.received"
| extend Provider = tostring(Properties.provider), Result = tostring(Properties.result)
| summarize Webhooks = sum(Sum) by bin(TimeGenerated, 1h), Provider, Result
| order by TimeGenerated desc
'''
  }
  {
    id: 'intake-to-ledger'
    name: 'Each event from intake to ledger'
    query: '''
let intake = AppRequests
| where AppRoleName == "hookledger-api" and Name startswith "POST /webhooks"
| project OperationId, ReceivedAt = TimeGenerated, ResultCode,
    Provider = tostring(Properties["hookledger.provider"]),
    EventType = tostring(Properties["hookledger.event_type"]),
    WebhookId = tostring(Properties["hookledger.webhook_id"]);
let applied = AppDependencies
| where Name == "apply to ledger"
| summarize arg_max(TimeGenerated, *) by OperationId
| project OperationId, ProcessedAt = TimeGenerated, Outcome = tostring(Properties["hookledger.outcome"]);
intake
| join kind=leftouter applied on OperationId
| extend SecondsToLedger = datetime_diff("millisecond", ProcessedAt, ReceivedAt) / 1000.0
| project ReceivedAt, Provider, EventType, WebhookId, ResultCode, Outcome, SecondsToLedger, OperationId
| order by ReceivedAt desc
'''
  }
  {
    id: 'processing-outcomes'
    name: 'Worker outcomes (applied, parked, failed)'
    query: '''
AppMetrics
| where Name == "hookledger.events.processed"
| extend Outcome = tostring(Properties.outcome)
| summarize Events = sum(Sum) by bin(TimeGenerated, 1h), Outcome
| order by TimeGenerated desc
'''
  }
]

resource queries 'Microsoft.OperationalInsights/workspaces/savedSearches@2020-08-01' = [
  for q in savedQueries: {
    parent: logs
    name: 'hookledger-${q.id}'
    properties: {
      category: 'HookLedger'
      displayName: q.name
      query: q.query
      version: 2
    }
  }
]

var failedEventsQuery = '''
AppMetrics
| where Name == "hookledger.events.processed"
| where tostring(Properties.outcome) in ("failed", "poison")
| summarize Failed = sum(Sum)
'''

resource alertGroup 'Microsoft.Insights/actionGroups@2023-01-01' = if (!empty(alertEmail)) {
  name: 'ag-${appInsightsName}'
  location: 'global'
  tags: tags
  properties: {
    groupShortName: 'hookledger'
    enabled: true
    emailReceivers: [
      {
        name: 'owner'
        emailAddress: alertEmail
        useCommonAlertSchema: true
      }
    ]
  }
}

resource failedEventsAlert 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = if (!empty(alertEmail)) {
  dependsOn: [alertGroup]
  name: 'alert-${appInsightsName}-failed-events'
  location: location
  tags: tags
  properties: {
    displayName: 'HookLedger: events marked failed'
    description: 'An event failed processing or its queue message kept failing. Replay it from /admin/events/{id}/replay once fixed.'
    severity: 2
    enabled: true
    scopes: [appInsights.id]
    evaluationFrequency: 'PT15M'
    windowSize: 'PT15M'
    criteria: {
      allOf: [
        {
          query: failedEventsQuery
          timeAggregation: 'Total'
          metricMeasureColumn: 'Failed'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    autoMitigate: false
    actions: {
      actionGroups: [resourceId('Microsoft.Insights/actionGroups', 'ag-${appInsightsName}')]
    }
  }
}

output logAnalyticsName string = logs.name
output appInsightsConnectionString string = appInsights.properties.ConnectionString
