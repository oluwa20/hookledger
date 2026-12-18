// Logs for Container Apps and an Application Insights resource for traces (block 8).
// The daily cap keeps ingestion far inside the 5 GB a month that Log Analytics gives free.
param logAnalyticsName string
param appInsightsName string
param location string
param tags object

@description('Daily ingestion cap in GB. Logging stops for the day when it is reached.')
param dailyQuotaGb string = '0.1'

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
    SamplingPercentage: 50
  }
}

output logAnalyticsName string = logs.name
output appInsightsConnectionString string = appInsights.properties.ConnectionString
