// HISTORICAL INTERMEDIATE STAGE ONLY. Not fresh deployment defaults.
param location string = 'westus3'
param resourceSuffix string

@allowed([
  'Learning'
  'Enforced'
])
param workspaceAccessMode string = 'Enforced'

resource perimeter 'Microsoft.Network/networkSecurityPerimeters@2026-03-01' existing = {
  name: 'graphdemo-nsp-${resourceSuffix}'
}

resource profile 'Microsoft.Network/networkSecurityPerimeters/profiles@2026-03-01' existing = {
  parent: perimeter
  name: 'demo'
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2026-03-01' = {
  name: 'graphdemo-logs-${resourceSuffix}'
  location: location
  tags: {
    scenario: 'entity-graph-demo'
  }
  properties: {
    features: {
      disableLocalAuth: true
      enableLogAccessUsingOnlyResourcePermissions: true
    }
    retentionInDays: 30
    sku: {
      name: 'PerGB2018'
    }
    publicNetworkAccessForIngestion: 'Enabled'
    publicNetworkAccessForQuery: 'Enabled'
  }
}

resource association 'Microsoft.Network/networkSecurityPerimeters/resourceAssociations@2026-03-01' = {
  parent: perimeter
  name: 'logs'
  properties: {
    accessMode: workspaceAccessMode
    privateLinkResource: {
      id: workspace.id
    }
    profile: {
      id: profile.id
    }
  }
}

resource diagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'demo-network-access'
  scope: perimeter
  properties: {
    workspaceId: workspace.id
    logAnalyticsDestinationType: 'Dedicated'
    logs: [
      {
        categoryGroup: 'allLogs'
        enabled: true
      }
    ]
  }
  dependsOn: [
    association
  ]
}

output createdResourceIds array = [
  workspace.id
  association.id
  diagnostics.id
]
output customerId string = workspace.properties.customerId
