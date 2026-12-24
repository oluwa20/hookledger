// Azure Database for PostgreSQL flexible server, sized to the 12-month free offer that Azure free
// accounts and Azure for Students include: one Burstable B1MS server for 750 hours a month, 32 GB of
// storage and 32 GB of backup. Anything bigger, high availability or geo-redundant backup leaves the
// free offer, so all of those stay off.
//
// Sign-in is Microsoft Entra only: the app's managed identity is the server's admin, and no password
// exists anywhere.
param serverName string
param databaseName string
param location string
param tags object

@description('Name of the managed identity that becomes the Microsoft Entra admin. The app signs in with it as the user name.')
param adminIdentityName string

@description('Object (principal) ID of that identity.')
param adminIdentityPrincipalId string

resource server 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: serverName
  location: location
  tags: tags
  sku: {
    name: 'Standard_B1ms'
    tier: 'Burstable'
  }
  properties: {
    version: '16'
    storage: {
      storageSizeGB: 32
      autoGrow: 'Disabled'
    }
    backup: {
      backupRetentionDays: 7
      geoRedundantBackup: 'Disabled'
    }
    highAvailability: {
      mode: 'Disabled'
    }
    network: {
      publicNetworkAccess: 'Enabled'
    }
    authConfig: {
      activeDirectoryAuth: 'Enabled'
      passwordAuth: 'Disabled'
      tenantId: subscription().tenantId
    }
  }
}

// Container Apps on the consumption plan has no fixed outbound address, so allow Azure services.
// Entra-only sign-in still means nothing gets in without an identity this server trusts.
// The server takes one change at a time, so the children run one after another.
resource allowAzure 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = {
  parent: server
  name: 'AllowAllAzureServicesAndResourcesWithinAzureIps'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: server
  name: databaseName
  properties: {
    charset: 'UTF8'
    collation: 'en_US.utf8'
  }
  dependsOn: [allowAzure]
}

resource admin 'Microsoft.DBforPostgreSQL/flexibleServers/administrators@2024-08-01' = {
  parent: server
  name: adminIdentityPrincipalId
  properties: {
    principalType: 'ServicePrincipal'
    principalName: adminIdentityName
    tenantId: subscription().tenantId
  }
  dependsOn: [database]
}

output serverName string = server.name

// No password: the app adds a Microsoft Entra token for the user name below (Ledger__EntraAuth).
output connectionString string = 'Host=${server.properties.fullyQualifiedDomainName};Database=${databaseName};Username=${adminIdentityName};Ssl Mode=Require'
