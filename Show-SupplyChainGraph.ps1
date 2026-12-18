[CmdletBinding()]
param(
    [ValidateRange(1024, 65535)]
    [int] $Port = 5088
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Show-Graph.ps1') -Port $Port `
    -Config (Join-Path $PSScriptRoot 'supply-chain.local.json')
