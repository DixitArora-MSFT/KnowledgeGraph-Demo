#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$testRoot = Join-Path $PSScriptRoot ('setup-test-' + [guid]::NewGuid().ToString('N') + '.local')
$state = @{ Calls = [System.Collections.Generic.List[object]]::new(); Fail = ''; Incomplete = $false; AzureCalls = 0 }
function dotnet {
    $arguments = @($args)
    $command = $arguments[1]
    $state.Calls.Add($arguments)
    $global:LASTEXITCODE = 0
    if ($command -eq $state.Fail) {
        $global:LASTEXITCODE = 1
        return "Simulated $command failure"
    }
    if ($command -eq 'export-graph') {
        return (@{
            nodeCount = $(if ($state.Incomplete) { 0 } else { 35 })
            edgeCount = 52; sourceDocumentCount = 18
            elements = @(@{ data = @{ source = 'factory'; target = 'component'; evidence = @(@{ snippet = 'Fictional evidence'; url = 'https://example.invalid/report.txt' }) } })
        } | ConvertTo-Json -Depth 20 -Compress)
    }
    return "Offline $command fixture"
}
function az {
    $state.AzureCalls++
    $global:LASTEXITCODE = 0
    switch ($args[0]) {
        'group' { return 'false' }
        'ad' { return '22222222-2222-2222-2222-222222222222' }
        'deployment' {
            $state.DeploymentArguments = @($args)
            return (@{
                configuration = @{ value = $employee }
                supplyChainConfiguration = @{ value = $supplyChain }
                createdResourceIds = @{ value = @('/subscriptions/offline/resourceGroups/GraphDemo') }
            } | ConvertTo-Json -Depth 20 -Compress)
        }
        'storage' { return '{"state":"Succeeded","network":"Enabled","sharedKeys":false,"publicBlobs":false}' }
        default { throw 'Unexpected Azure mock operation.' }
    }
}
function Assert-Failure {
    param([scriptblock] $Action, [string] $Pattern)
    try { & $Action | Out-Null } catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
        return
    }
    throw "Expected failure: $Pattern"
}
try {
    $null = New-Item -ItemType Directory -Path (Join-Path $testRoot 'bin\Release\net10.0') -Force
    foreach ($script in @('Setup-Demo.ps1', 'Deploy.ps1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination $testRoot
    }
    Set-Content -LiteralPath (Join-Path $testRoot 'bin\Release\net10.0\EntityGraphDemo.dll') -Value ''
    $employee = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'demo.example.json') -Raw | ConvertFrom-Json
    $supplyChain = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'supply-chain.example.json') -Raw | ConvertFrom-Json
    $setup = Join-Path $testRoot 'Setup-Demo.ps1'
    $deploy = Join-Path $testRoot 'Deploy.ps1'
    $subscription = '11111111-1111-1111-1111-111111111111'
    Assert-Failure { & $deploy -SubscriptionId $subscription } 'pass -Approve'
    if ($state.AzureCalls -ne 0) { throw 'Unapproved provisioning made a live-bound call.' }
    $parametersPath = Join-Path $testRoot 'models.local.json'
    '{"parameters":{"operatorObjectId":{"value":"unapproved"}}}' | Set-Content -LiteralPath $parametersPath
    Assert-Failure { & $deploy -SubscriptionId $subscription -ModelParametersFile $parametersPath -Approve } 'Only model parameters'
    '{"parameters":{"retrievalDeployment":{"value":"chat"}}}' | Set-Content -LiteralPath $parametersPath
    Assert-Failure { & $deploy -SubscriptionId $subscription -ModelParametersFile $parametersPath -Approve } 'distinct names'
    '{"parameters":{"retrievalCapacity":{"value":0}}}' | Set-Content -LiteralPath $parametersPath
    Assert-Failure { & $deploy -SubscriptionId $subscription -ModelParametersFile $parametersPath -Approve } 'positive integer'
    if ($state.AzureCalls -ne 0) { throw 'Invalid model parameters reached Azure.' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'infra\models.example.parameters.json') -Destination $parametersPath -Force
    & $deploy -SubscriptionId $subscription -Location eastus -ResourceSuffix 'abcdef01' -ModelParametersFile $parametersPath -Approve | Out-Null
    if ($state.DeploymentArguments -notcontains ('@' + $parametersPath)) { throw 'Model parameter file was not passed to Bicep.' }
    foreach ($parameter in @('location=eastus', 'resourceSuffix=abcdef01')) {
        if ($state.DeploymentArguments -notcontains $parameter) { throw 'Region or resource naming was not passed to Bicep.' }
    }
    if (-not (Test-Path -LiteralPath (Join-Path $testRoot 'supply-chain.local.json'))) { throw 'Supply-chain profile was not generated.' }
    $azureCalls = $state.AzureCalls
    Assert-Failure { & $deploy -SubscriptionId $subscription -Approve } 'must be preserved'
    if ($state.AzureCalls -ne $azureCalls) { throw 'Existing local configuration did not stop provisioning before Azure.' }
    $employeePath = Join-Path $testRoot 'demo.local.json'
    $employeeBefore = Get-Content -LiteralPath $employeePath -Raw
    & $setup -Profile SupplyChain | Out-Null
    if ($state.Calls.Count -ne 1 -or $state.Calls[0][1] -ne 'plan') { throw 'Unapproved setup must only run an offline plan.' }
    $state.Calls.Clear()
    & $setup -Profile SupplyChain -Approve | Out-Null
    $sequence = @($state.Calls | ForEach-Object { $_[1] }) -join ','
    if ($sequence -ne 'plan,upload-documents,create-source,wait,export-graph,create-kb') { throw "Wrong supply-chain sequence: $sequence" }
    $upload = $state.Calls[1]
    $source = $state.Calls[2]
    if ($upload -notcontains (Join-Path $testRoot 'data\supply-chain\documents') -or
        $source -notcontains (Join-Path $testRoot 'data\supply-chain\ontology.json') -or
        $source -notcontains '--confirm-writes') { throw 'Wrong supply-chain corpus, ontology or write guard.' }
    if ((Get-Content -LiteralPath $employeePath -Raw) -ne $employeeBefore) { throw 'Supply-chain setup changed the employee profile.' }
    $state.Calls.Clear()
    & $setup -Profile Employee -Approve | Out-Null
    $sequence = @($state.Calls | ForEach-Object { $_[1] }) -join ','
    if ($sequence -ne 'plan,upload-sample,create-source,wait,query-graph,export-graph,create-kb' -or
        $state.Calls[2] -notcontains (Join-Path $testRoot 'data\ontology.json')) { throw 'Wrong employee corpus, ontology or verification sequence.' }
    foreach ($failure in @('upload-documents', 'create-source', 'wait', 'export-graph')) {
        $state.Calls.Clear()
        $state.Fail = $failure
        Assert-Failure { & $setup -Profile SupplyChain -Approve } "Simulated $failure failure"
        if ($state.Calls[-1][1] -ne $failure) { throw 'Setup continued after a failed live-bound command.' }
    }
    $state.Fail = ''
    $state.Incomplete = $true
    $state.Calls.Clear()
    Assert-Failure { & $setup -Profile SupplyChain -Approve } 'Incomplete SupplyChain graph'
    if ($state.Calls[-1][1] -ne 'export-graph') { throw 'Incomplete graph did not block KB creation.' }
    $state.Incomplete = $false
    $supplyChain.container = 'employee-documents'
    $supplyChain | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'supply-chain.local.json')
    $state.Calls.Clear()
    Assert-Failure { & $setup -Profile SupplyChain -Approve } 'Wrong SupplyChain profile'
    if ($state.Calls.Count -ne 0) { throw 'Mixed profiles were not rejected before execution.' }
    Write-Output 'PASS: offline deployment/config generation, approval guards, dataset/ontology isolation, bounded sequence, failure propagation and incomplete-graph rejection. No Azure/model calls.'
} finally {
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
