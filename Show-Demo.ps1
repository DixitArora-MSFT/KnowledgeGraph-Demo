[CmdletBinding()]
param(
    [string] $Question = 'Which people work for organizations located in Seattle? Return their names, organization names, and city names.',
    [string] $Config = (Join-Path $PSScriptRoot 'demo.local.json'),
    [string] $OutputPath = (Join-Path $PSScriptRoot 'retrieval.local.json')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ([string]::IsNullOrWhiteSpace($Question)) { throw 'Enter a nonempty question.' }
$application = Join-Path $PSScriptRoot 'bin\Release\net10.0\EntityGraphDemo.dll'
if (-not (Test-Path -LiteralPath $application)) { throw 'Run dotnet build -c Release first.' }

Write-Host "Question: $Question"
Write-Host 'MODEL-BILLED: one native knowledge-base request; Search may invoke upstream models multiple times.'
Write-Host 'Querying the live Azure knowledge base and entity graph...'
$output = & dotnet $application ask --config $Config --question $Question 2>&1
if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
$text = $output -join "`n"
$start = $text.IndexOf('{')
if ($start -lt 0) { throw 'The knowledge base returned no JSON response.' }
$result = $text.Substring($start) | ConvertFrom-Json
$answers = @($result.response | ForEach-Object { $_.content } | Where-Object type -eq 'text')
if ($answers.Count -eq 0) { throw 'The knowledge base returned no text evidence.' }
$graphData = @($result.references | Where-Object type -eq 'graphSearch' | ForEach-Object sourceData)
$rows = @($graphData | Where-Object { $_.PSObject.Properties['rows'] } | ForEach-Object rows)
$sourceUrls = @($graphData | Where-Object { $_.PSObject.Properties['blob_url'] } | ForEach-Object blob_url | Select-Object -Unique)
$traversals = @($result.activity | Where-Object type -eq 'graphSearch' |
    Where-Object { $_.PSObject.Properties['graphSearchArguments'] -and $_.graphSearchArguments.PSObject.Properties['gql'] -and $_.graphSearchArguments.gql })
if ($rows.Count -eq 0 -or $sourceUrls.Count -eq 0 -or $traversals.Count -eq 0) {
    throw 'Native graph retrieval returned no grounded graph rows, source references or generated GQL. No generic or saved answer is accepted.'
}
$result | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $OutputPath -Encoding utf8

Write-Host "`nGraph evidence:"
$rows | Format-Table -AutoSize | Out-Host
if ($sourceUrls.Count -gt 0) {
    Write-Host 'Source documents:'
    foreach ($url in $sourceUrls) { Write-Output $url }
}
foreach ($activity in @($result.activity | Where-Object type -eq 'graphSearch')) {
    if ($activity.graphSearchArguments.PSObject.Properties['gql']) {
        Write-Host "`nNative graph query:"
        Write-Output $activity.graphSearchArguments.gql
    }
}
Write-Host "`nFull activity and references: $OutputPath"
