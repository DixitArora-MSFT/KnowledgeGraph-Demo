[CmdletBinding()]
param(
    [string] $Question = 'Which products and customers potentially depend on the factory affected by Penang Flood Disruption SC-2026-017? Follow the factory, component, product and customer relationships and include supporting source evidence.'
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Show-Demo.ps1') -Question $Question `
    -Config (Join-Path $PSScriptRoot 'supply-chain.local.json') `
    -OutputPath (Join-Path $PSScriptRoot 'supply-chain-retrieval.local.json')
