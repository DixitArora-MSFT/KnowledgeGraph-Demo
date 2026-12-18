#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Employee', 'SupplyChain')]
    [string] $Profile,
    [switch] $Approve
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$supplyChain = $Profile -eq 'SupplyChain'
$configPath = Join-Path $PSScriptRoot $(if ($supplyChain) { 'supply-chain.local.json' } else { 'demo.local.json' })
$config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
$expected = if ($supplyChain) {
    @{ container = 'supply-chain-documents'; sourceName = 'supply-chain-ks'; knowledgeBaseName = 'supply-chain-kb'; graphName = 'supply-chain' }
} else {
    @{ container = 'employee-documents'; sourceName = 'employees-ks'; knowledgeBaseName = 'employees-kb'; graphName = 'employees' }
}
foreach ($key in $expected.Keys) {
    if ($config.$key -ne $expected[$key]) { throw "Wrong $Profile profile setting: $key. No live calls made." }
}
if (-not $config.retrievalDeployment -or -not $config.retrievalModel -or $config.retrievalDeployment -eq $config.chatDeployment) {
    throw 'Fresh setup requires a separate, explicit retrieval deployment/model. No live calls made.'
}
$application = Join-Path $PSScriptRoot 'bin\Release\net10.0\EntityGraphDemo.dll'
if (-not (Test-Path -LiteralPath $application)) { throw 'Run dotnet build -c Release first.' }
$ontology = Join-Path $PSScriptRoot $(if ($supplyChain) { 'data\supply-chain\ontology.json' } else { 'data\ontology.json' })
$documents = Join-Path $PSScriptRoot $(if ($supplyChain) { 'data\supply-chain\documents' } else { 'data' })

function Invoke-Demo {
    param([string[]] $Arguments)
    $output = & dotnet $application @Arguments --config $configPath 2>&1
    if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
    return ($output -join "`n")
}

Write-Output (Invoke-Demo -Arguments @('plan', '--ontology', $ontology))
Write-Output 'Approved execution uploads only the selected committed corpus, creates a source/cache (MODEL-BILLED EXTRACTION), waits up to 20 minutes, verifies the live graph, then creates the separate retrieval KB. It never asks a model-backed question.'
if (-not $Approve) {
    Write-Output 'OFFLINE PLAN ONLY. Review resources, identities, ontology, corpus and charges; pass -Approve for the live sequence.'
    return
}

$upload = if ($supplyChain) { @('upload-documents', '--documents', $documents) } else { @('upload-sample') }
Write-Output (Invoke-Demo -Arguments (@($upload) + '--confirm-writes'))
Write-Output (Invoke-Demo -Arguments @('create-source', '--ontology', $ontology, '--confirm-writes'))
Write-Output (Invoke-Demo -Arguments @('wait'))
if (-not $supplyChain) {
    Write-Output (Invoke-Demo -Arguments @('query-graph'))
}
$snapshotText = Invoke-Demo -Arguments @('export-graph')
$snapshot = $snapshotText | ConvertFrom-Json -Depth 100
$minimum = if ($supplyChain) { @(35, 52, 18) } else { @(6, 4, 2) }
if ($snapshot.nodeCount -lt $minimum[0] -or $snapshot.edgeCount -lt $minimum[1] -or $snapshot.sourceDocumentCount -lt $minimum[2]) {
    throw "Incomplete $Profile graph: expected at least $($minimum -join '/') entities/relationships/evidence documents. Inspect live extraction; no saved result is used."
}
foreach ($edge in @($snapshot.elements | ForEach-Object data | Where-Object { $_.PSObject.Properties['source'] })) {
    if (@($edge.evidence | Where-Object { $_.snippet -and $_.url }).Count -eq 0) {
        throw 'A relationship has no hydrated source evidence. Inspect live extraction before creating the KB.'
    }
}
$snapshotPath = Join-Path $PSScriptRoot $(if ($supplyChain) { 'supply-chain-graph.local.json' } else { 'employee-graph.local.json' })
$snapshotText | Set-Content -LiteralPath $snapshotPath -Encoding utf8
Write-Output (Invoke-Demo -Arguments @('create-kb', '--confirm-writes'))
Write-Output "PASS: $Profile ingestion and grounded graph readback verified; separate retrieval KB created. Snapshot: $snapshotPath"
Write-Output 'Native questions are a separate MODEL-BILLED step: use Show-Demo.ps1 or Show-SupplyChain.ps1 only after approval.'
