# Run from PowerShell on Windows. The native PostgreSQL 19 directory is read-only.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PostgresNativeDirectory,
    [ValidateRange(5, 600)]
    [int] $SecondsPerLevel = 30,
    [switch] $UseConnectionPooling,
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',
    [ValidateSet('All', 'Stress', 'Regression', 'Drafts', 'Inventory', 'Purge', 'Monitoring')]
    [string] $Suite = 'All'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$source = (Resolve-Path -LiteralPath $PostgresNativeDirectory).Path
$temp = (Resolve-Path ([System.IO.Path]::GetTempPath())).Path
$root = [System.IO.Path]::GetFullPath((Join-Path $temp ('pencil2-office-' + [guid]::NewGuid().ToString('N'))))
$data = Join-Path $root 'data'
$passwordFile = Join-Path $root 'init-password'
$variables = @('TEMP', 'TMP', 'PENCIL2_REQUIRE_POSTGRES_TESTS', 'PENCIL2_TEST_POSTGRES_CS',
    'PENCIL2_TEST_POSTGRES19_CS', 'PENCIL2_LOCAL_OFFICE_SECONDS', 'Serilog__MinimumLevel')
$original = @{}
foreach ($key in $variables) {
    $original[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
}

function Invoke-Checked {
    param([string] $File, [string[]] $Arguments)
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$(Split-Path -Leaf $File) exited with code $LASTEXITCODE."
    }
}

$ownsRoot = $false
$startAttempted = $false
try {
    New-Item -ItemType Directory -Path $root | Out-Null
    $ownsRoot = $true
    $native = Join-Path $root 'native'
    Copy-Item -LiteralPath $source -Destination $native -Recurse
    $bin = Join-Path $native 'bin'
    $control = Join-Path $bin 'pg_ctl.exe'
    $version = & (Join-Path $bin 'postgres.exe') --version
    if ($LASTEXITCODE -ne 0 -or $version -notmatch '^postgres \(PostgreSQL\) 19\.') {
        throw 'The native bundle must contain PostgreSQL 19.'
    }
    Write-Host $version
    $password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    Set-Content -LiteralPath $passwordFile -Value $password -Encoding ascii
    Invoke-Checked (Join-Path $bin 'initdb.exe') @('-D', $data, '--locale=C', '--encoding=UTF8',
        '-U', 'postgres', '--auth=scram-sha-256', "--pwfile=$passwordFile")
    Remove-Item -LiteralPath $passwordFile

    $socket = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $socket.Start()
    try {
        $port = $socket.LocalEndpoint.Port
    }
    finally {
        $socket.Stop()
    }
    Add-Content -LiteralPath (Join-Path $data 'postgresql.conf') -Value @(
        "listen_addresses = '127.0.0.1'", "port = $port")
    $startAttempted = $true
    # When callers capture output, postgres can inherit a PowerShell pipe and keep
    # it open until shutdown. Wait for pg_ctl itself, never for its server process.
    $log = Join-Path $root 'postgres.log'
    $starter = Start-Process -FilePath $control -ArgumentList @(
        'start', '-D', "`"$data`"", '-l', "`"$log`"", '-w', '-t', '30'
    ) -WindowStyle Hidden -PassThru
    try {
        $starter.WaitForExit()
        if ($starter.ExitCode -ne 0) { throw "pg_ctl start failed. Check the PostgreSQL 19 bundle." }
    }
    finally {
        $starter.Dispose()
    }

    $postmaster = Get-Content -LiteralPath (Join-Path $data 'postmaster.pid') -TotalCount 6
    if ([IO.Path]::GetFullPath($postmaster[1]) -ne $data -or $postmaster[3] -ne [string]$port -or
        $postmaster[5] -ne '127.0.0.1') {
        throw 'The server PID file did not confirm the new data directory and loopback listener.'
    }
    $connection = "Host=127.0.0.1;Port=$port;Database=postgres;Username=postgres;Password=$password;Pooling=$($UseConnectionPooling.IsPresent)"
    $env:PENCIL2_REQUIRE_POSTGRES_TESTS = '1'
    $env:PENCIL2_TEST_POSTGRES_CS = $connection
    $env:PENCIL2_TEST_POSTGRES19_CS = $connection
    $env:PENCIL2_LOCAL_OFFICE_SECONDS = [string]$SecondsPerLevel
    $env:Serilog__MinimumLevel = 'Fatal'
    $testTemp = Join-Path $root 'test-temp'
    New-Item -ItemType Directory -Path $testTemp | Out-Null
    $env:TEMP = $testTemp
    $env:TMP = $testTemp
    $artifacts = Join-Path $root 'build'

    $filters = @{
        Monitoring = 'FullyQualifiedName~Monitoring|FullyQualifiedName~OfficeRealtimePostgreSqlTests|FullyQualifiedName~StagedUploadPurge'
        Purge = 'FullyQualifiedName~StagedUploadPurgePostgreSqlTests'
        Inventory = 'FullyQualifiedName~OperationInventoryPostgreSqlTests'
        Drafts = 'FullyQualifiedName~DraftPostgreSqlTests'
        Regression = 'FullyQualifiedName~OfficeWriteRacePostgreSqlTests'
        Stress = 'FullyQualifiedName~LocalOfficeSustainedLoadTests'
    }
    # The full run already exercises this case in Drafts.
    if ($Suite -eq 'Inventory') {
        $filters.Inventory += '|FullyQualifiedName~MovementReceiptSurvivesLoginAndManualReplayCreatesOneRow'
    }
    $failed = @()
    foreach ($selected in @('Regression', 'Stress', 'Drafts', 'Inventory', 'Purge', 'Monitoring')) {
        if ($Suite -in @('All', $selected)) {
            # The monitoring probes have a two-second deadline. Do not compete with
            # multiple simultaneous cold database migrations on the same test host.
            $runnerOptions = @()
            if ($selected -eq 'Monitoring') { $runnerOptions = @('--', 'xUnit.ParallelizeTestCollections=false') }
            & dotnet test (Join-Path $repo 'dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj') `
                -c $Configuration --artifacts-path $artifacts --filter $filters[$selected] --logger 'console;verbosity=detailed' @runnerOptions
            if ($LASTEXITCODE -ne 0) {
                $failed += $selected
            }
        }
    }
    if ($failed.Count) {
        throw "Failed test suites: $($failed -join ', ')."
    }
}
finally {
    foreach ($key in $variables) {
        [Environment]::SetEnvironmentVariable($key, $original[$key], 'Process')
    }
    if ($ownsRoot) {
        $resolvedRoot = (Resolve-Path -LiteralPath $root).Path
        if ((Split-Path -Parent $resolvedRoot).TrimEnd('\') -ne $temp.TrimEnd('\') -or $resolvedRoot -ne $root) {
            throw 'Refusing to remove a directory outside the temporary run directory.'
        }
        if ($startAttempted -and (Test-Path -LiteralPath (Join-Path $data 'postmaster.pid'))) {
            Invoke-Checked $control @('stop', '-D', $data, '-m', 'fast', '-w', '-t', '30')
        }
        Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
    }
}
