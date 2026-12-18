$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$testRoot = Join-Path $PSScriptRoot ('launcher-test-' + [guid]::NewGuid().ToString('N') + '.local')
$binaryDirectory = Join-Path $testRoot 'bin\Release\net10.0'
$launcher = Join-Path $testRoot 'Show-Demo.ps1'
$application = Join-Path $binaryDirectory 'EntityGraphDemo.dll'
$resultPath = Join-Path $testRoot 'retrieval.local.json'
$customPath = Join-Path $testRoot 'supply-chain-retrieval.local.json'
$state = @{ ExitCode = 0; Calls = 0; Fixture = @'
{
  "response": [{"content": [{"type": "text", "text": "Offline test fixture."}]}],
  "references": [
    {"type": "graphSearch", "sourceData": {"rows": [{"person_name": "Avery Chen", "organization_name": "Contoso Robotics", "city": "Seattle"}]}},
    {"type": "graphSearch", "sourceData": {"blob_url": "https://example.blob.core.windows.net/employee-documents/avery.txt"}},
    {"type": "graphSearch", "sourceData": {"blob_url": "https://example.blob.core.windows.net/employee-documents/roster.txt"}}
  ],
  "activity": [{"type": "graphSearch", "graphSearchArguments": {"gql": "MATCH (p:Person) RETURN p.name"}}]
}
'@
}

function dotnet {
    $state.Calls++
    $state.Arguments = @($args)
    $global:LASTEXITCODE = $state.ExitCode
    if ($state.ExitCode -ne 0) {
        Write-Output 'Simulated query failure.'
    } else {
        Write-Output 'Offline test: no Azure or model request was made.'
        Write-Output $state.Fixture
    }
}

try {
    $validFixture = $state.Fixture
    New-Item -ItemType Directory -Path $binaryDirectory -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Show-Demo.ps1') -Destination $launcher
    [System.IO.File]::WriteAllText($application, '')
    $output = @(& $launcher 6>&1) | Out-String
    $saved = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
    if ($saved.references[0].sourceData.rows[0].city -ne 'Seattle' -or
        $output -notmatch 'employee-documents/avery.txt' -or
        $output -notmatch 'employee-documents/roster.txt' -or
        $output -notmatch 'MATCH \(p:Person\) RETURN p.name') {
        throw 'Launcher did not preserve the offline graph evidence, sources and query.'
    }

    $before = [System.IO.File]::ReadAllText($resultPath)
    $state.ExitCode = 1
    $failed = $false
    try { & $launcher 6>&1 | Out-Null } catch {
        if ($_.Exception.Message -notmatch 'Simulated query failure') { throw }
        $failed = $true
    }
    if (-not $failed -or [System.IO.File]::ReadAllText($resultPath) -ne $before) {
        throw 'Failed query was not surfaced or overwrote the prior evidence.'
    }

    $state.ExitCode = 0
    $state.Fixture = '{invalid JSON'
    $failed = $false
    try { & $launcher 6>&1 | Out-Null } catch {
        if ($_.Exception.Message -notmatch 'JSON|primitive|object|property|character') { throw }
        $failed = $true
    }
    if (-not $failed -or [System.IO.File]::ReadAllText($resultPath) -ne $before -or $state.Calls -ne 3) {
        throw 'Malformed JSON was not rejected cleanly or unexpected calls were made.'
    }
    $state.Fixture = $validFixture
    $customConfig = Join-Path $testRoot 'supply-chain.local.json'
    & $launcher -Question 'Which customers depend on the disrupted factory?' -Config $customConfig -OutputPath $customPath 6>&1 | Out-Null
    if ($state.Arguments -notcontains $customConfig -or $state.Arguments -notcontains 'Which customers depend on the disrupted factory?' -or
        -not (Test-Path -LiteralPath $customPath) -or [System.IO.File]::ReadAllText($resultPath) -ne $before) {
        throw 'A custom profile was not forwarded or overwrote the employee retrieval evidence.'
    }
    $state.Fixture = '{"response":[{"content":[{"type":"text","text":"Generic answer"}]}],"references":[],"activity":[]}'
    $failed = $false
    try { & $launcher 6>&1 | Out-Null } catch {
        if ($_.Exception.Message -notmatch 'No generic or saved answer') { throw }
        $failed = $true
    }
    if (-not $failed -or [System.IO.File]::ReadAllText($resultPath) -ne $before) {
        throw 'A generic answer was accepted or overwrote the prior evidence.'
    }
    Write-Output "PASS: offline launcher parsing, grounded-only output, profile isolation and failure preservation on PowerShell $($PSVersionTable.PSVersion). No live calls."
} finally {
    foreach ($file in @($resultPath, $customPath, $application, $launcher)) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
    }
    foreach ($directory in @($binaryDirectory, (Join-Path $testRoot 'bin\Release'), (Join-Path $testRoot 'bin'), $testRoot)) {
        if (Test-Path -LiteralPath $directory) { Remove-Item -LiteralPath $directory -Force }
    }
}
