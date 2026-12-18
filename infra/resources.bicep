param location string
param resourceSuffix string
param operatorObjectId string
param ingestionDeployment string
param ingestionModel string
param ingestionVersion string
param ingestionSku string
param ingestionCapacity int
param retrievalDeployment string
param retrievalModel string
param retrievalVersion string
param retrievalSku string
param retrievalCapacity int
param embeddingDeployment string
param embeddingModel string
param embeddingVersion string
param embeddingSku string
param embeddingCapacity int

var tags = {
  scenario: 'entity-graph-demo'
}
var blobContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'ba92f5b4-2d11-453d-a403-e96b0029c9fe')
var tableContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3')
var searchDataContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '8ebe5a00-799e-43f5-93ac-243d3dce84a7')
var searchServiceContributor = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7ca78c08-252a-4471-8644-bb5ff32d4ba0')
var modelUser = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd')

resource storage 'Microsoft.Storage/storageAccounts@2025-06-01' = {
  name: 'gdsrc${resourceSuffix}'
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    accessTier: 'Hot'
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    defaultToOAuthAuthentication: true
    isHnsEnabled: false
    minimumTlsVersion: 'TLS1_2'
    publicNetworkAccess: 'Enabled'
    supportsHttpsTrafficOnly: true
  }
}

resource blobs 'Microsoft.Storage/storageAccounts/blobServices@2025-06-01' = {
  parent: storage
  name: 'default'
  properties: {
    isVersioningEnabled: false
    deleteRetentionPolicy: {
      enabled: true
      days: 7
    }
  }
}

resource documents 'Microsoft.Storage/storageAccounts/blobServices/containers@2025-06-01' = {
  parent: blobs
  name: 'employee-documents'
  properties: {
    publicAccess: 'None'
  }
}

resource search 'Microsoft.Search/searchServices@2026-11-01' = {
  name: 'graphdemo-search-${resourceSuffix}'
  location: location
  tags: tags
  identity: {
    type: 'SystemAssigned'
  }

  sku: {
    name: 'serverless'
  }
  properties: {
    hostingMode: 'Default'
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
  }
}

resource supplyChainDocuments 'Microsoft.Storage/storageAccounts/blobServices/containers@2025-06-01' = {
  parent: blobs
  name: 'supply-chain-documents'
  properties: {
    publicAccess: 'None'
  }
}

resource models 'Microsoft.CognitiveServices/accounts@2025-06-01' = {
  name: 'graphdemo-model-${resourceSuffix}'
  location: location
  tags: tags
  kind: 'AIServices'
  sku: {
    name: 'S0'
  }
  properties: {
    customSubDomainName: 'graphdemo-model-${resourceSuffix}'
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
  }
}

resource chat 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = {
  parent: models
  name: ingestionDeployment
  sku: {
    name: ingestionSku
    capacity: ingestionCapacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: ingestionModel
      version: ingestionVersion
    }
    versionUpgradeOption: 'NoAutoUpgrade'
  }
}

resource retrieval 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = {
  parent: models
  name: retrievalDeployment
  sku: {
    name: retrievalSku
    capacity: retrievalCapacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: retrievalModel
      version: retrievalVersion
    }
    versionUpgradeOption: 'NoAutoUpgrade'
  }
  dependsOn: [
    chat
  ]
}

resource embedding 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = {
  parent: models
  name: embeddingDeployment
  sku: {
    name: embeddingSku
    capacity: embeddingCapacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: embeddingModel
      version: embeddingVersion
    }
    versionUpgradeOption: 'NoAutoUpgrade'
  }
  dependsOn: [
    retrieval
  ]
}

resource searchStorageRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storage.id, search.id, blobContributor)
  scope: storage
  properties: {
    principalId: search.identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: blobContributor
  }
}

resource searchCacheTablesRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storage.id, search.id, tableContributor)
  scope: storage
  properties: {
    principalId: search.identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: tableContributor
  }
}

resource searchModelRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(models.id, search.id, modelUser)
  scope: models
  properties: {
    principalId: search.identity.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: modelUser
  }
}

resource operatorUploadRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(documents.id, operatorObjectId, blobContributor)
  scope: documents
  properties: {
    principalId: operatorObjectId
    principalType: 'User'
    roleDefinitionId: blobContributor
  }
}

resource operatorQueryRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(search.id, operatorObjectId, searchDataContributor)
  scope: search
  properties: {
    principalId: operatorObjectId
    principalType: 'User'
    roleDefinitionId: searchDataContributor
  }
}

resource operatorSupplyChainUploadRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(supplyChainDocuments.id, operatorObjectId, blobContributor)
  scope: supplyChainDocuments
  properties: {
    principalId: operatorObjectId
    principalType: 'User'
    roleDefinitionId: blobContributor
  }
}

var employeeConfiguration = {
  subscriptionId: subscription().subscriptionId
  resourceGroup: resourceGroup().name
  searchEndpoint: 'https://${search.name}.search.windows.net'
  storageAccount: storage.name
  cacheStorageAccount: storage.name
  container: documents.name
  sourceName: 'employees-ks'
  knowledgeBaseName: 'employees-kb'
  graphName: 'employees'
  modelEndpoint: 'https://${models.name}.openai.azure.com'
  chatDeployment: chat.name
  chatModel: ingestionModel
  retrievalDeployment: retrieval.name
  retrievalModel: retrievalModel
  embeddingDeployment: embedding.name
  embeddingModel: embeddingModel
}

output configuration object = employeeConfiguration
output supplyChainConfiguration object = union(employeeConfiguration, {
  container: supplyChainDocuments.name
  sourceName: 'supply-chain-ks'
  knowledgeBaseName: 'supply-chain-kb'
  graphName: 'supply-chain'
  sourceDescription: 'Fictional supply-chain dependencies, sourcing approvals, and a factory disruption.'
})

output createdResourceIds array = [
  storage.id
  blobs.id
  documents.id
  supplyChainDocuments.id
  search.id
  models.id
  chat.id
  retrieval.id
  embedding.id
  searchStorageRole.id
  searchCacheTablesRole.id
  searchModelRole.id
  operatorUploadRole.id
  operatorSupplyChainUploadRole.id
  operatorQueryRole.id
  operatorDefinitionRole.id
]

resource operatorDefinitionRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(search.id, operatorObjectId, searchServiceContributor)
  scope: search
  properties: {
    principalId: operatorObjectId
    principalType: 'User'
    roleDefinitionId: searchServiceContributor
  }
}
