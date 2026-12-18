// HISTORICAL INTERMEDIATE STAGE ONLY. Not fresh deployment defaults.
param location string = 'westus3'
param resourceSuffix string
param clientIpv4 string
param attachModel bool = false

resource perimeter 'Microsoft.Network/networkSecurityPerimeters@2026-03-01' = {
  name: 'graphdemo-model-nsp-${resourceSuffix}'
  location: location
  tags: {
    scenario: 'entity-graph-demo'
  }
  properties: {}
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

resource association 'Microsoft.Network/networkSecurityPerimeters/resourceAssociations@2026-03-01' = if (attachModel) {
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

output createdResourceIds array = concat([
  perimeter.id
  profile.id
  client.id
  subscriptionIdentities.id
], attachModel ? [association.id] : [])
