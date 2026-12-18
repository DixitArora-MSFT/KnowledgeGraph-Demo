#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [guid] $SubscriptionId,

    [ValidatePattern('(?-i)^[a-z0-9]+$')]
    [string] $Location = 'westus3',
    [ValidatePattern('(?-i)^[a-z0-9]{8}$')]
    [string] $ResourceSuffix,
    [string] $ModelParametersFile,
    [switch] $Approve
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not $Approve) {
    throw 'Review the infrastructure, role assignments, data, and costs first; pass -Approve only after explicit deployment approval.'
}

foreach ($file in @('demo.local.json', 'supply-chain.local.json', 'deployment.local.json')) {
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot $file)) {
        throw "Existing $file must be preserved. Use a fresh clone for a fresh deployment."
    }
}

if ($SubscriptionId -eq [guid]::Empty) { throw 'Set the customer subscription GUID before deployment.' }
$modelParameters = @()
if ($ModelParametersFile) {
    $parameterPath = (Resolve-Path -LiteralPath $ModelParametersFile).Path
    $parameters = (Get-Content -LiteralPath $parameterPath -Raw | ConvertFrom-Json).parameters
    $deployments = @{ ingestionDeployment = 'chat'; retrievalDeployment = 'chat-responses'; embeddingDeployment = 'embedding' }
    foreach ($parameter in $parameters.PSObject.Properties) {
        if ($parameter.Name -notmatch '^(ingestion|retrieval|embedding)(Deployment|Model|Version|Sku|Capacity)$') {
            throw "Only model parameters are allowed in ModelParametersFile: $($parameter.Name)"
        }
        $value = $parameter.Value.value
        if ($parameter.Name.EndsWith('Capacity')) {
            if ($value -isnot [long] -and $value -isnot [int] -or $value -lt 1) {
                throw "Model capacity must be a positive integer: $($parameter.Name)"
            }
        } elseif ($value -isnot [string] -or [string]::IsNullOrWhiteSpace($value)) {
            throw "Model parameter must be a nonempty string: $($parameter.Name)"
        }
        if ($deployments.ContainsKey($parameter.Name)) { $deployments[$parameter.Name] = $value }
    }
    if (@($deployments.Values | Select-Object -Unique).Count -ne 3) {
        throw 'Ingestion, retrieval and embedding deployments must have distinct names.'
    }
    $modelParameters = @('@' + $parameterPath)
}

$subscription = $SubscriptionId.ToString()
$groupExists = az group exists --name GraphDemo --subscription $subscription --output tsv --only-show-errors
if ($LASTEXITCODE -ne 0) { throw 'Could not check the GraphDemo resource group. No deployment started.' }
if ($groupExists.Trim() -ne 'false') {
    throw 'GraphDemo already exists. Inspect ownership and any partial deployment before continuing; this script never overwrites an existing group.'
}

$operator = az ad signed-in-user show --query id --output tsv --only-show-errors
if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the signed-in user. No deployment started.' }

$seed = [System.Text.Encoding]::UTF8.GetBytes("${subscription}:GraphDemo:entity-graph")
$suffix = if ($ResourceSuffix) { $ResourceSuffix } else {
    [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($seed)).ToLowerInvariant().Substring(0, 8)
}
$template = Join-Path $PSScriptRoot 'infra\main.bicep'
$outputs = az deployment sub create --name graphdemo-entity-graph --location $Location --subscription $subscription `
    --template-file $template --parameters @modelParameters "location=$Location" "resourceSuffix=$suffix" "operatorObjectId=$operator" `
    --query properties.outputs --output json --only-show-errors
if ($LASTEXITCODE -ne 0) {
    throw 'Deployment failed or its outcome is uncertain. Inspect subscription deployment graphdemo-entity-graph; do not rerun or delete resources blindly.'
}

$result = ($outputs -join "`n") | ConvertFrom-Json
if (-not $result.configuration.value -or -not $result.supplyChainConfiguration.value -or -not $result.createdResourceIds.value) {
    throw 'The deployment returned no configuration or inventory. Inspect its outputs before running the demo.'
}

$result.configuration.value | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'demo.local.json') -Encoding utf8
$result.supplyChainConfiguration.value | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'supply-chain.local.json') -Encoding utf8
$result.createdResourceIds.value | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'deployment.local.json') -Encoding utf8

$storageRaw = az storage account show --name $result.configuration.value.storageAccount --resource-group GraphDemo `
    --subscription $subscription --query '{state:provisioningState,network:publicNetworkAccess,sharedKeys:allowSharedKeyAccess,publicBlobs:allowBlobPublicAccess}' `
    --output json --only-show-errors
if ($LASTEXITCODE -ne 0) { throw 'Resources were deployed and inventory was saved, but Storage configuration readback failed.' }
$storage = ($storageRaw -join "`n") | ConvertFrom-Json
if ($storage.state -ne 'Succeeded' -or $storage.network -ne 'Enabled' -or $storage.sharedKeys -ne $false -or $storage.publicBlobs -ne $false) {
    throw 'Resources were deployed and inventory was saved, but actual Storage settings differ from the approved public/keyless configuration. Inspect Azure Policy and resource settings; do not retry writes, weaken controls, or start ingestion automatically.'
}

Write-Output 'Infrastructure deployed and Storage configuration read back successfully. Saved demo.local.json, supply-chain.local.json and deployment.local.json.'
Write-Output 'No sample documents were uploaded and no model was invoked by this script. Verify access, then follow the README live sequence.'
