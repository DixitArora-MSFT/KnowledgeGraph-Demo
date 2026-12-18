targetScope = 'subscription'

param location string = 'westus3'
param resourceSuffix string
param operatorObjectId string
param ingestionDeployment string = 'chat'
param ingestionModel string = 'gpt-5.6-luna'
param ingestionVersion string = '2026-07-09'
param ingestionSku string = 'GlobalStandard'
@minValue(1)
param ingestionCapacity int = 10
param retrievalDeployment string = 'chat-responses'
param retrievalModel string = 'gpt-6-luna'
param retrievalVersion string = '2026-09-22'
param retrievalSku string = 'GlobalStandard'
@minValue(1)
param retrievalCapacity int = 100
param embeddingDeployment string = 'embedding'
param embeddingModel string = 'text-embedding-3-small'
param embeddingVersion string = '1'
param embeddingSku string = 'GlobalStandard'
@minValue(1)
param embeddingCapacity int = 120

resource group 'Microsoft.Resources/resourceGroups@2025-04-01' = {
  name: 'GraphDemo'
  location: location
  tags: {
    scenario: 'entity-graph-demo'
  }
}

module resources 'resources.bicep' = {
  name: 'graphdemo-resources'
  scope: group
  params: {
    location: location
    resourceSuffix: resourceSuffix
    operatorObjectId: operatorObjectId
    ingestionDeployment: ingestionDeployment
    ingestionModel: ingestionModel
    ingestionVersion: ingestionVersion
    ingestionSku: ingestionSku
    ingestionCapacity: ingestionCapacity
    retrievalDeployment: retrievalDeployment
    retrievalModel: retrievalModel
    retrievalVersion: retrievalVersion
    retrievalSku: retrievalSku
    retrievalCapacity: retrievalCapacity
    embeddingDeployment: embeddingDeployment
    embeddingModel: embeddingModel
    embeddingVersion: embeddingVersion
    embeddingSku: embeddingSku
    embeddingCapacity: embeddingCapacity
  }
}

output configuration object = resources.outputs.configuration
output supplyChainConfiguration object = resources.outputs.supplyChainConfiguration
output createdResourceIds array = concat([group.id], resources.outputs.createdResourceIds)
