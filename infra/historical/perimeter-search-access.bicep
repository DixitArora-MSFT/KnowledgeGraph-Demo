// HISTORICAL INTERMEDIATE STAGE ONLY. Not fresh deployment defaults.
param resourceSuffix string
param clientIpv4 string

@allowed([
  'Enforced'
  'Learning'
])
param searchAccessMode string = 'Enforced'

resource perimeter 'Microsoft.Network/networkSecurityPerimeters@2026-03-01' existing = {
  name: 'graphdemo-nsp-${resourceSuffix}'
}

resource profile 'Microsoft.Network/networkSecurityPerimeters/profiles@2026-03-01' = {
  parent: perimeter
  name: 'search'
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

resource modelEndpoint 'Microsoft.Network/networkSecurityPerimeters/profiles/accessRules@2026-03-01' = {
  parent: profile
  name: 'demo-model-endpoint'
  properties: {
    direction: 'Outbound'
    fullyQualifiedDomainNames: [
      'graphdemo-model-${resourceSuffix}.openai.azure.com'
    ]
  }
}

resource searchAssociation 'Microsoft.Network/networkSecurityPerimeters/resourceAssociations@2026-03-01' = {
  parent: perimeter
  name: 'search'
  properties: {
    accessMode: searchAccessMode
    privateLinkResource: {
      id: resourceId('Microsoft.Search/searchServices', 'graphdemo-search-${resourceSuffix}')
    }
    profile: {
      id: profile.id
    }
  }
  dependsOn: [
    client
    modelEndpoint
  ]
}

output createdResourceIds array = [
  profile.id
  client.id
  modelEndpoint.id
]
