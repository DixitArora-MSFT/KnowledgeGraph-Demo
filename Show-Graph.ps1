[CmdletBinding()]
param(
    [ValidateRange(1024, 65535)]
    [int] $Port = 5087,
    [string] $Config = (Join-Path $PSScriptRoot 'demo.local.json')
)

$ErrorActionPreference = 'Stop'
$application = Join-Path $PSScriptRoot 'bin\Release\net10.0\EntityGraphDemo.dll'
if (-not (Test-Path -LiteralPath $application)) { throw 'Run dotnet build -c Release first.' }
Write-Host "Starting the read-only local graph viewer. Open http://127.0.0.1:$Port/ after the ready message."
& dotnet $application view-graph --config $Config --port $Port
if ($LASTEXITCODE -ne 0) { throw 'The graph viewer stopped with an error. Read the error above; no Azure changes were requested.' }
