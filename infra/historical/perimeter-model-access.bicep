// HISTORICAL INTERMEDIATE STAGE ONLY. Not fresh deployment defaults.
param resourceSuffix string
param clientIpv4 string

resource perimeter 'Microsoft.Network/networkSecurityPerimeters@2026-03-01' existing = {
  name: 'graphdemo-nsp-${resourceSuffix}'
}

resource profile 'Microsoft.Network/networkSecurityPerimeters/profiles@2026-03-01' = {
  parent: perimeter
  name: 'models'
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

resource subscriptionIdentities 'Microsoft.Network/networkSecurityPerimeters/profiles/accessRules@2026-03-01' = {
  parent: profile
  name: 'subscription-managed-identities'
  properties: {
    direction: 'Inbound'
    subscriptions: [
      {
        id: subscription().id
      }
    ]
  }
}

resource modelAssociation 'Microsoft.Network/networkSecurityPerimeters/resourceAssociations@2026-03-01' = {
  parent: perimeter
  name: 'models'
  properties: {
    accessMode: 'Enforced'
    privateLinkResource: {
      id: resourceId('Microsoft.CognitiveServices/accounts', 'graphdemo-model-${resourceSuffix}')
    }
    profile: {
      id: profile.id
    }
  }
  dependsOn: [
    client
    subscriptionIdentities
  ]
}

output createdResourceIds array = [
  profile.id
  client.id
  subscriptionIdentities.id
]
