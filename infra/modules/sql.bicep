// Azure SQL logical server with Microsoft Entra-only sign-in, and one database. With tier
// 'free' it uses the free offer: 100,000 vCore-seconds, 32 GB data and 32 GB backup a month,
// pausing instead of billing when the allowance runs out. Some subscriptions (Azure for
// Students today) have no free offer in their allowed regions, so tier 'basic' gives a
// Basic 5 DTU, 2 GB database at a small fixed price instead.
param serverName string
param databaseName string
param location string
param tags object

@description('Name of the managed identity that becomes the server\'s Microsoft Entra admin.')
param adminIdentityName string

@description('Client (application) ID of that identity. Azure SQL identifies service principals by it.')
param adminIdentityClientId string

@description('free: the General Purpose serverless free offer (where the region has it). basic: the 5 DTU Basic tier, a small fixed monthly charge, for regions without the free offer.')
@allowed(['free', 'basic'])
param tier string = 'free'

resource server 'Microsoft.Sql/servers@2023-08-01' = {
  name: serverName
  location: location
  tags: tags
  properties: {
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true
      login: adminIdentityName
      sid: adminIdentityClientId
      principalType: 'Application'
      tenantId: subscription().tenantId
    }
  }
}

// Container Apps on the consumption plan has no fixed outbound address, so allow Azure
// services. Microsoft Entra-only sign-in still means nothing gets in without an identity.
resource allowAzure 'Microsoft.Sql/servers/firewallRules@2023-08-01' = {
  parent: server
  name: 'AllowAllWindowsAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource database 'Microsoft.Sql/servers/databases@2023-08-01' = {
  parent: server
  name: databaseName
  location: location
  tags: tags
  sku: tier == 'free'
    ? {
        name: 'GP_S_Gen5'
        tier: 'GeneralPurpose'
        family: 'Gen5'
        capacity: 2
      }
    : {
        name: 'Basic'
        tier: 'Basic'
        capacity: 5
      }
  properties: tier == 'free'
    ? {
        maxSizeBytes: 34359738368
        requestedBackupStorageRedundancy: 'Local'
        useFreeLimit: true
        freeLimitExhaustionBehavior: 'AutoPause'
      }
    : {
        maxSizeBytes: 2147483648
        requestedBackupStorageRedundancy: 'Local'
      }
}

// A paused free database takes up to a minute to wake, so allow a longer connect timeout.
// Basic never pauses; the longer timeout does no harm there.
output connectionString string = 'Server=tcp:${server.properties.fullyQualifiedDomainName},1433;Database=${database.name};Authentication=Active Directory Managed Identity;User Id=${adminIdentityClientId};Encrypt=True;Connect Timeout=60'
