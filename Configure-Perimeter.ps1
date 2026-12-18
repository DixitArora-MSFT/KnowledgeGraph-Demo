[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [guid] $SubscriptionId,

    [Parameter(Mandatory)]
    [string] $ClientIpv4,

    [switch] $Approve
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

throw 'Historical intermediate topology only. Do not reapply the rejected Search/model perimeter. See infra\historical and README.md for customer networking review.'

$address = $null
if (-not [System.Net.IPAddress]::TryParse($ClientIpv4, [ref] $address) -or
    $address.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork -or
    $address.ToString() -ne $ClientIpv4) {
    throw 'ClientIpv4 must be one canonical IPv4 address, not a CIDR range.'
}

function Invoke-AzJson {
    param([string[]] $Arguments)
    $raw = & az @Arguments --output json --only-show-errors
    if ($LASTEXITCODE -ne 0) { throw "Azure command failed: $($Arguments[0..1] -join ' '). Inspect the outcome before retrying." }
    return ($raw -join "`n") | ConvertFrom-Json -Depth 100
}

$configuration = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'demo.local.json') -Raw | ConvertFrom-Json
$subscription = $SubscriptionId.ToString()
if ($configuration.subscriptionId -ne $subscription -or $configuration.resourceGroup -ne 'GraphDemo' -or
    $configuration.storageAccount -ne $configuration.cacheStorageAccount) {
    throw 'Configuration must target this subscription and GraphDemo, with one shared source/cache Storage account.'
}

$seed = [System.Text.Encoding]::UTF8.GetBytes("${subscription}:GraphDemo:entity-graph")
$suffix = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($seed)).ToLowerInvariant().Substring(0, 8)
$root = "/subscriptions/$subscription/resourceGroups/GraphDemo/providers"
$storageId = "$root/Microsoft.Storage/storageAccounts/gdsrc$suffix"
$searchId = "$root/Microsoft.Search/searchServices/graphdemo-search-$suffix"
$modelsId = "$root/Microsoft.CognitiveServices/accounts/graphdemo-model-$suffix"
$perimeterId = "$root/Microsoft.Network/networkSecurityPerimeters/graphdemo-nsp-$suffix"
$inventoryPath = Join-Path $PSScriptRoot 'deployment.local.json'
$inventory = @(Get-Content -LiteralPath $inventoryPath -Raw | ConvertFrom-Json)
foreach ($id in @($storageId, $searchId, $modelsId)) {
    if ($id -notin $inventory) { throw "Resource is not in this demo's deployment inventory: $id" }
}

$existing = @(Invoke-AzJson -Arguments @('resource', 'list', '--subscription', $subscription, '-g', 'GraphDemo',
    '--resource-type', 'Microsoft.Network/networkSecurityPerimeters'))
if ($existing.Count -ne 0) {
    throw 'GraphDemo already contains a perimeter. Reconcile its associations and rules before making further changes; this script does not overwrite perimeters.'
}

$storage = Invoke-AzJson -Arguments @('rest', '--method', 'get', '--url', "https://management.azure.com/${storageId}?api-version=2025-06-01")
$search = Invoke-AzJson -Arguments @('rest', '--method', 'get', '--url', "https://management.azure.com/${searchId}?api-version=2026-11-01")
$models = Invoke-AzJson -Arguments @('rest', '--method', 'get', '--url', "https://management.azure.com/${modelsId}?api-version=2025-06-01")
if ($storage.properties.allowSharedKeyAccess -ne $false -or $storage.properties.allowBlobPublicAccess -ne $false -or
    $search.properties.disableLocalAuth -ne $true -or $models.properties.disableLocalAuth -ne $true) {
    throw 'The demo must remain keyless with anonymous Blob access disabled.'
}

$template = Join-Path $PSScriptRoot 'infra\perimeter.bicep'
$parameters = @('--subscription', $subscription, '-g', 'GraphDemo', '--template-file', $template,
    '--parameters', "resourceSuffix=$suffix", "clientIpv4=$ClientIpv4")
$null = Invoke-AzJson -Arguments (@('deployment', 'group', 'validate') + $parameters)
Write-Output "Validated $perimeterId with one inbound rule: $ClientIpv4/32, three Enforced associations, and no outbound exceptions."
if (-not $Approve) {
    Write-Output 'No resources changed. Pass -Approve only after reviewing and approving the exact network changes and costs.'
    return
}

$snapshotPath = Join-Path $PSScriptRoot 'perimeter-before.local.json'
if (Test-Path -LiteralPath $snapshotPath) { throw 'A prior networking snapshot exists. Inspect the previous run before proceeding.' }
@{
    capturedAt = [DateTimeOffset]::UtcNow.ToString('O')
    resources = @($storage, $search, $models) | ForEach-Object {
        @{ id = $_.id; publicNetworkAccess = $_.properties.publicNetworkAccess }
    }
} | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $snapshotPath -Encoding utf8

# Retain planned IDs before submission so an uncertain deployment can be reconciled.
$plannedIds = @($perimeterId, "$perimeterId/profiles/demo", "$perimeterId/profiles/demo/accessRules/demo-client",
    "$perimeterId/resourceAssociations/storage", "$perimeterId/resourceAssociations/search", "$perimeterId/resourceAssociations/models")
@{ plannedResourceIds = $plannedIds; clientCidr = "$ClientIpv4/32" } | ConvertTo-Json -Depth 10 |
    Set-Content -LiteralPath (Join-Path $PSScriptRoot 'perimeter-plan.local.json') -Encoding utf8
$result = Invoke-AzJson -Arguments (@('deployment', 'group', 'create', '--name', 'graphdemo-perimeter') + $parameters)
$created = @($result.properties.outputs.createdResourceIds.value)
if ($created.Count -ne 6) { throw 'Unexpected deployment inventory. Inspect graphdemo-perimeter before proceeding.' }
@($inventory + $created | Select-Object -Unique) | ConvertTo-Json -Depth 10 |
    Set-Content -LiteralPath $inventoryPath -Encoding utf8

foreach ($member in @('storage', 'search', 'models')) {
    $association = Invoke-AzJson -Arguments @('rest', '--method', 'get', '--url',
        "https://management.azure.com/$perimeterId/resourceAssociations/${member}?api-version=2026-03-01")
    if ($association.properties.provisioningState -ne 'Succeeded' -or $association.properties.accessMode -ne 'Enforced') {
        throw "Association $member is not successfully enforced. No public-access fallback will be enabled."
    }
}

$deadline = [DateTimeOffset]::UtcNow.AddMinutes(5)
$targets = @(
    @{ id = $storageId; version = '2025-06-01' },
    @{ id = $searchId; version = '2026-11-01' },
    @{ id = $modelsId; version = '2025-06-01' }
)
do {
    $pending = @()
    foreach ($target in $targets) {
        $configs = Invoke-AzJson -Arguments @('rest', '--method', 'get', '--url',
            "https://management.azure.com/$($target.id)/networkSecurityPerimeterConfigurations?api-version=$($target.version)")
        $owned = @($configs.value | Where-Object { $_.properties.networkSecurityPerimeter.id -eq $perimeterId })
        if ($owned.Count -ne 1 -or $owned[0].properties.provisioningState -ne 'Succeeded' -or
            $owned[0].properties.resourceAssociation.accessMode -ne 'Enforced') {
            $pending += $target.id
        }
    }
    if ($pending.Count -eq 0) { break }
    if ([DateTimeOffset]::UtcNow -ge $deadline) { throw 'Timed out waiting for resource-side NSP propagation. Keep enforcement; inspect the retained deployment.' }
    Write-Output 'Waiting for the services to apply the enforced perimeter configuration...'
    Start-Sleep -Seconds 10
} while ($true)

$null = Invoke-AzJson -Arguments @('storage', 'account', 'update', '--subscription', $subscription,
    '-g', 'GraphDemo', '-n', "gdsrc$suffix", '--public-network-access', 'SecuredByPerimeter')
$actual = Invoke-AzJson -Arguments @('storage', 'account', 'show', '--subscription', $subscription, '-g', 'GraphDemo', '-n', "gdsrc$suffix")
if ($actual.publicNetworkAccess -ne 'SecuredByPerimeter' -or $actual.allowSharedKeyAccess -ne $false -or $actual.allowBlobPublicAccess -ne $false) {
    throw 'Storage readback differs from the approved perimeter/keyless settings. Inspect policy and associations; do not broaden access.'
}

$deadline = [DateTimeOffset]::UtcNow.AddMinutes(15)
do {
    $probe = & az storage blob list --subscription $subscription --account-name "gdsrc$suffix" `
        --container-name $configuration.container --auth-mode login --query 'length(@)' --output tsv --only-show-errors 2>&1
    if ($LASTEXITCODE -eq 0) { break }
    $detail = $probe -join "`n"
    if ($detail -notmatch 'network rules|NetworkSecurityPerimeter|AuthorizationFailure') {
        throw "Blob readiness check failed: $detail"
    }
    if ([DateTimeOffset]::UtcNow -ge $deadline) {
        throw 'Blob access is still denied after bounded propagation checks. Inspect NSP logs; never broaden access automatically.'
    }
    Write-Output 'Waiting for Blob data-plane propagation; no rules are being changed...'
    Start-Sleep -Seconds 15
} while ($true)
Write-Output 'NSP enforced and Entra Blob access verified. Cache, extraction models and query-time models require separate live checks.'
