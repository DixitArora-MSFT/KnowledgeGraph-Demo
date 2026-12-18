// HISTORICAL INTERMEDIATE STAGE ONLY. Not fresh deployment defaults.
param location string = 'westus3'
param resourceSuffix string
param clientIpv4 string

resource perimeter 'Microsoft.Network/networkSecurityPerimeters@2026-03-01' = {
  name: 'graphdemo-nsp-${resourceSuffix}'
  location: location
  tags: {
    scenario: 'entity-graph-demo'
  }
  properties: {}
}

resource profile 'Microsoft.Network/networkSecurityPerimeters/profiles@2026-03-01' = {
  parent: perimeter
  name: 'demo'
  properties: {}
}

resource client 'Microsoft.Network/networkSecurityPerimeters/profiles/accessRules@2026-03-01' = {
  parent: profile
  name: 'demo-client'
  properties: {
    direction: 'Inbound'
    addressPrefixes: [
      '${clientIpv4}/32'
    ]
  }
}

var members = [
  {
    name: 'storage'
    id: resourceId('Microsoft.Storage/storageAccounts', 'gdsrc${resourceSuffix}')
  }
  {
    name: 'search'
    id: resourceId('Microsoft.Search/searchServices', 'graphdemo-search-${resourceSuffix}')
  }
  {
    name: 'models'
    id: resourceId('Microsoft.CognitiveServices/accounts', 'graphdemo-model-${resourceSuffix}')
  }
]

resource associations 'Microsoft.Network/networkSecurityPerimeters/resourceAssociations@2026-03-01' = [for member in members: {
  parent: perimeter
  name: member.name
  properties: {
    accessMode: 'Enforced'
    privateLinkResource: {
      id: member.id
    }
    profile: {
      id: profile.id
    }
  }
  dependsOn: [
    client
  ]
}]

var associationIds = [for i in range(0, length(members)): associations[i].id]

output createdResourceIds array = concat([
  perimeter.id
  profile.id
  client.id
], associationIds)
