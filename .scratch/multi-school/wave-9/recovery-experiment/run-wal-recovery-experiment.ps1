#Requires -Version 7.0
<#
.SYNOPSIS
  Wave 9 task 7: physical WAL recovery experiment driver (synthetic lab only).

.DESCRIPTION
  Creates a NEW disposable PostgreSQL 19 cluster under %TEMP% (loopback
  127.0.0.1 only, SCRAM-SHA-256 for TCP, wal_level=replica, archive_mode=on
  with an archive_command into the lab), then runs the single xUnit test
  Wave9WalRecoveryExperimentTests, which:

    * provisions a full migrated registry + two school databases on the
      source cluster (MultiSchoolFixture),
    * serves REAL HTTP (Kestrel, SyntheticSchoolHost) on a temporary loopback
      port and performs login/read/write in schools A and B,
    * takes pg_basebackup (plain, SHA256 manifest), captures a recovery
      target time, switches/archives WAL, performs post-target writes,
    * physically restores a separate cluster (restore_command +
      recovery_target_time + promote), bumps school B's AccessGeneration in
      the restored registry, and verifies over HTTP: pre-target marker
      present, post-target marker absent, pre-restore B session rejected
      (401), fresh B login read/write, restored-A target snapshot, and
      school A continuity on the untouched source host.

  The test stops the restored cluster. This driver then runs pg_verifybackup
  on the base backup, hashes every archived WAL segment, stops ONLY its own
  source cluster (postmaster.pid path + lab marker verified first), and
  deletes ONLY its own lab directory (marker + %TEMP% prefix verified).
  The prescribed PostgreSQL binaries directory is never modified or deleted.

  The synthetic lab superuser password is generated in memory, passed to
  child processes via environment variables / a short-lived initdb pwfile
  (deleted immediately), and is REDACTED from every evidence log written
  here. No production host, database, or credential is contacted.

  Evidence (redacted) lands next to this script: run-summary.json,
  dotnet-test.log, dotnet-test.trx. simulationOnly=true and
  acceptedForOperations=false always; no D01-D08 decision is made or implied
  and this is not a D03 judgment. Exit code mirrors the test result
  (then pg_verifybackup failure).
#>
[CmdletBinding()]
param(
    [string]$PgBin = (Join-Path $env:TEMP 'pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin'),
    [string]$EvidenceDir = $PSScriptRoot,
    [switch]$KeepLabRoot,
    # Wave-10 path 7 reuses this driver with its own lab prefix/evidence dir;
    # the default preserves the wave-9 lab identity exactly.
    [string]$LabPrefix = 'pencil2-wave9-wal-lab-',
    # Explicit opt-in only: reuse an already-built test output (for example
    # when a parallel agent's shared-file edit currently blocks a full
    # build). Default false keeps the wave-9 build-then-test behavior.
    [switch]$NoBuild,
    [string]$ExistingArtifactsPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$script:LabAdminUser = 'pencil2_w9_admin'
$script:MarkerName = $LabPrefix.TrimEnd('-', '_') + '.marker'
$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$script:EvidenceDir = $EvidenceDir
$script:LabRoot = $null
$script:SourcePort = $null
$script:LabPassword = $null
$script:TestExit = $null
$script:VerifyExit = $null
$script:Segments = @()

function Get-FreeLoopbackPort {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
    $listener.Stop()
    return $port
}

function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    $output = & $Exe @Arguments
    return @{ Output = (@($output) -join "`n"); ExitCode = $LASTEXITCODE }
}

function Save-Json([string]$Path, $Value) {
    Set-Content -LiteralPath $Path -Value (ConvertTo-Json -InputObject $Value -Depth 8) -Encoding utf8
}

function Write-Summary([string]$State) {
    $trxPath = Join-Path $script:EvidenceDir 'dotnet-test.trx'
    $trxInfo = $null
    if (Test-Path -LiteralPath $trxPath -PathType Leaf) {
        [xml]$trx = Get-Content -Raw -LiteralPath $trxPath
        $counter = $trx.TestRun.ResultSummary.Counters
        $trxInfo = [ordered]@{
            total       = [int]$counter.GetAttribute('total')
            executed    = [int]$counter.GetAttribute('executed')
            passed      = [int]$counter.GetAttribute('passed')
            failed      = [int]$counter.GetAttribute('failed')
            error       = [int]$counter.GetAttribute('error')
            notExecuted = [int]$counter.GetAttribute('notExecuted')
            sha256      = (Get-FileHash -LiteralPath $trxPath -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
    Save-Json (Join-Path $script:EvidenceDir 'run-summary.json') ([ordered]@{
        schema                  = 'pencil2.wave9-wal-recovery-experiment.v1'
        generatedAtUtc          = [DateTimeOffset]::UtcNow.ToString('o')
        state                   = $State
        simulationOnly          = $true
        acceptedForOperations   = $false
        decisionsD01D08Granted  = $false
        batch13Opened           = $false
        d03Judged               = $false
        labRootDeleted          = (-not $KeepLabRoot.IsPresent) -and ($null -ne $script:LabRoot) -and -not (Test-Path -LiteralPath $script:LabRoot)
        labPrefix               = $LabPrefix
        noBuildExistingArtifacts = $NoBuild.IsPresent
        loopbackOnly            = $true
        authMode                = 'scram-sha-256 (TCP loopback)'
        postgresVersion         = (& (Join-Path $PgBin 'initdb.exe') --version)
        sourcePort              = $script:SourcePort
        testExitCode            = $script:TestExit
        pgVerifyBackupExitCode  = $script:VerifyExit
        trx                     = $trxInfo
        walSegments             = @($script:Segments)
    })
}

function Stop-OwnSourceCluster([string]$DataDir) {
    $pidPath = Join-Path $DataDir 'postmaster.pid'
    if (-not (Test-Path -LiteralPath $pidPath -PathType Leaf)) { return 'already-stopped' }
    $lines = @(Get-Content -LiteralPath $pidPath)
    $pidValue = [int]$lines[0]
    $recordedDir = $lines[1].Trim()
    if ([System.IO.Path]::GetFullPath($recordedDir) -ne [System.IO.Path]::GetFullPath($DataDir)) {
        throw "Refusing to stop cluster: postmaster.pid data directory does not match the lab source directory."
    }
    $proc = Get-Process -Id $pidValue -ErrorAction SilentlyContinue
    if ($null -eq $proc) { return 'already-stopped' }
    $null = & (Join-Path $PgBin 'pg_ctl.exe') -D $DataDir -m fast -w -t 60 stop
    if ($LASTEXITCODE -ne 0) { throw "pg_ctl stop failed for the lab source cluster (exit $LASTEXITCODE)." }
    return 'stopped'
}

try {
    if (-not (Test-Path -LiteralPath $PgBin -PathType Container)) {
        throw "PostgreSQL bin directory not found: $PgBin"
    }
    foreach ($exe in @('initdb.exe', 'pg_ctl.exe', 'psql.exe', 'pg_isready.exe', 'pg_verifybackup.exe')) {
        if (-not (Test-Path -LiteralPath (Join-Path $PgBin $exe) -PathType Leaf)) {
            throw "Required PostgreSQL tool not found: $exe"
        }
    }
    $version = (& (Join-Path $PgBin 'initdb.exe') --version)
    if ($version -notmatch '\b19\.') { throw "This experiment requires PostgreSQL 19 tools; initdb reported: $version" }

    New-Item -ItemType Directory -Path $script:EvidenceDir -Force | Out-Null
    $script:LabRoot = Join-Path ([System.IO.Path]::GetFullPath($env:TEMP)) ($LabPrefix + [guid]::NewGuid().ToString('N').Substring(0, 12))
    $script:SourcePort = Get-FreeLoopbackPort
    $script:LabPassword = 'Synthetic-W9-' + [guid]::NewGuid().ToString('N') + '!9a'
    $sourceData = Join-Path $script:LabRoot 'source-data'
    $archiveDir = Join-Path $script:LabRoot 'wal-archive'
    $helpersDir = Join-Path $script:LabRoot 'helpers'
    $workDir = Join-Path $script:LabRoot 'work'
    foreach ($dir in @($script:LabRoot, $sourceData, $archiveDir, $helpersDir, $workDir, (Join-Path $script:LabRoot 'logs'))) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    Set-Content -LiteralPath (Join-Path $script:LabRoot $script:MarkerName) -Encoding utf8 `
        -Value "Pencil2 WAL recovery lab (synthetic only), created $([DateTimeOffset]::UtcNow.ToString('o'))"

    # WAL archive helper (same contract as deploy/postgresql/scripts/pitr-restore.ps1).
    Set-Content -LiteralPath (Join-Path $helpersDir 'wal-archive.cmd') -Encoding ascii -Value @(
        '@echo off',
        'rem %1=%p (WAL path relative to the data directory) %2=%f (segment) %3=archive dir',
        'if "%~3"=="" exit /b 2',
        'if not exist "%~3" mkdir "%~3" || exit /b 1',
        'if exist "%~3\%~2" exit /b 0',
        'copy /Y "%~1" "%~3\%~2" >nul || exit /b 1',
        'exit /b 0'
    )

    $pwfile = Join-Path $script:LabRoot '.pwfile.tmp'
    try {
        Set-Content -LiteralPath $pwfile -Encoding ascii -Value $script:LabPassword -NoNewline
        $init = Invoke-Tool (Join-Path $PgBin 'initdb.exe') @(
            '-D', $sourceData, '-U', $script:LabAdminUser, '--encoding=UTF8', '--locale=C',
            '--data-checksums', '--auth-host=scram-sha-256', '--auth-local=scram-sha-256', '--pwfile', $pwfile)
        if ($init.ExitCode -ne 0) { throw "initdb failed (exit $($init.ExitCode))." }
    }
    finally {
        if (Test-Path -LiteralPath $pwfile -PathType Leaf) { Remove-Item -LiteralPath $pwfile -Force }
    }

    $archiveHelper = (Join-Path $helpersDir 'wal-archive.cmd').Replace('\', '/')
    $archiveDirSlash = $archiveDir.Replace('\', '/')
    Add-Content -LiteralPath (Join-Path $sourceData 'postgresql.conf') -Encoding utf8 -Value @(
        '',
        '# BEGIN pencil2-wave9-wal-lab (generated; synthetic lab only)',
        'wal_level = replica',
        'archive_mode = on',
        "archive_command = 'call `"$archiveHelper`" `"%p`" `"%f`" `"$archiveDirSlash`"'",
        "listen_addresses = '127.0.0.1'",
        "port = $script:SourcePort",
        'hot_standby = on',
        '# END pencil2-wave9-wal-lab'
    )

    $env:PGPASSWORD = $script:LabPassword
    $launcher = Start-Process -FilePath (Join-Path $PgBin 'pg_ctl.exe') `
        -ArgumentList @('-D', ('"{0}"' -f $sourceData), '-l', ('"{0}"' -f (Join-Path $script:LabRoot 'logs\source-start.log')), '-w', '-t', '120', 'start') `
        -WindowStyle Hidden -PassThru
    if (-not $launcher.WaitForExit(130000) -or $launcher.ExitCode -ne 0) {
        throw 'Source cluster startup failed; see the lab source-start log.'
    }
    $ready = $false
    for ($attempt = 1; $attempt -le 60; $attempt++) {
        $null = & (Join-Path $PgBin 'pg_isready.exe') -h 127.0.0.1 -p $script:SourcePort -t 2
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw 'Source cluster did not become ready on loopback.' }

    $psqlBase = @('-h', '127.0.0.1', '-p', [string]$script:SourcePort, '-U', $script:LabAdminUser, '-d', 'postgres', '-v', 'ON_ERROR_STOP=1', '-t', '-A')
    $serverVersionNum = (& (Join-Path $PgBin 'psql.exe') @psqlBase -c "SELECT current_setting('server_version_num')")
    if ($LASTEXITCODE -ne 0 -or [string]$serverVersionNum -notmatch '^19\d{4}$') {
        throw 'Source cluster login (SCRAM) or PostgreSQL 19 version check failed.'
    }
    $encryption = (& (Join-Path $PgBin 'psql.exe') @psqlBase -c "SELECT current_setting('password_encryption')")
    $savedPassword = $env:PGPASSWORD
    $env:PGPASSWORD = 'definitely-wrong-synthetic-password'
    $null = & (Join-Path $PgBin 'psql.exe') @psqlBase -c 'SELECT 1'
    $wrongPasswordExit = $LASTEXITCODE
    $env:PGPASSWORD = $savedPassword
    if ($wrongPasswordExit -eq 0) { throw 'SCRAM check failed: a wrong password was accepted.' }

    # Test environment (values live only in this process's environment).
    $env:PENCIL2_TEST_POSTGRES19_CS = "Host=127.0.0.1;Port=$script:SourcePort;Database=postgres;Username=$($script:LabAdminUser);Password=$($script:LabPassword)"
    $env:PENCIL2_REQUIRE_POSTGRES_TESTS = '1'
    $env:PENCIL2_TEST_PG_BIN = $PgBin
    $env:PENCIL2_WAVE9_WORK_DIR = $workDir
    $env:PENCIL2_WAVE9_ARCHIVE_DIR = $archiveDir
    $env:PENCIL2_WAVE10_WORK_DIR = $workDir
    $env:PENCIL2_WAVE10_ARCHIVE_DIR = $archiveDir

    $artifacts = if ($NoBuild) {
        if ([string]::IsNullOrWhiteSpace($ExistingArtifactsPath)) {
            throw '-ExistingArtifactsPath is required with -NoBuild (an already-built artifacts folder; it is never deleted in this mode).'
        }
        (Resolve-Path -LiteralPath $ExistingArtifactsPath).Path
    }
    else {
        Join-Path ([System.IO.Path]::GetFullPath($env:TEMP)) ('pencil2-wal-artifacts-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    }
    $trxPath = Join-Path $script:EvidenceDir 'dotnet-test.trx'
    $rawLog = Join-Path $script:EvidenceDir 'dotnet-test.raw.log'
    if (Test-Path -LiteralPath $rawLog -PathType Leaf) { Remove-Item -LiteralPath $rawLog -Force }
    $testProject = Join-Path $script:RepoRoot 'dotnet\tests\Pencil2.Server.Tests\Pencil2.Server.Tests.csproj'
    $testArgs = @('test', $testProject, '--filter', 'Wave9WalRecoveryExperimentTests',
        '--artifacts-path', $artifacts, '-p:XunitMaxParallelThreads=1',
        '--logger', "trx;LogFileName=$trxPath", '--logger', 'console;verbosity=detailed')
    if ($NoBuild) { $testArgs += '--no-build' }
    & dotnet @testArgs 2>&1 | Tee-Object -FilePath $rawLog
    $script:TestExit = $LASTEXITCODE
    if (-not $NoBuild -and (Test-Path -LiteralPath $artifacts -PathType Container)) {
        Remove-Item -LiteralPath $artifacts -Recurse -Force
    }

    # Redact the synthetic password from the evidence log before keeping it.
    $logText = Get-Content -Raw -LiteralPath $rawLog
    $logText = $logText.Replace($script:LabPassword, '[REDACTED]')
    Set-Content -LiteralPath (Join-Path $script:EvidenceDir 'dotnet-test.log') -Value $logText -Encoding utf8
    Remove-Item -LiteralPath $rawLog -Force

    # File integrity after the test (restored cluster already stopped by it):
    # verify the base-backup manifest and hash every archived WAL segment.
    $verify = Invoke-Tool (Join-Path $PgBin 'pg_verifybackup.exe') @((Join-Path $workDir 'base-backup'))
    $script:VerifyExit = $verify.ExitCode
    $script:Segments = @(Get-ChildItem -LiteralPath $archiveDir -File | Sort-Object Name | ForEach-Object {
        [ordered]@{ name = $_.Name; bytes = $_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    })

    $stopState = Stop-OwnSourceCluster $sourceData
    if (-not $KeepLabRoot) {
        $tempRoot = [System.IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
        $fullLab = [System.IO.Path]::GetFullPath($script:LabRoot)
        if (-not $fullLab.StartsWith($tempRoot + '\', [System.StringComparison]::OrdinalIgnoreCase) -or
            -not (Split-Path -Leaf $fullLab).StartsWith($LabPrefix, [System.StringComparison]::Ordinal) -or
            -not (Test-Path -LiteralPath (Join-Path $fullLab $script:MarkerName) -PathType Leaf)) {
            throw "Refusing to delete lab directory: marker/path identity check failed ($fullLab)."
        }
        Remove-Item -LiteralPath $fullLab -Recurse -Force
    }
    Write-Summary $stopState
    Write-Output "WAVE9-WAL-EXPERIMENT testExit=$($script:TestExit) pgVerifyBackupExit=$($script:VerifyExit) segments=$($script:Segments.Count) sourceState=$stopState labDeleted=$(-not $KeepLabRoot)"
    if ($script:TestExit -ne 0) { exit $script:TestExit }
    if ($script:VerifyExit -ne 0) { exit 3 }
    exit 0
}
catch {
    $message = $_.Exception.Message.Replace($script:LabPassword, '[REDACTED]')
    Write-Output "WAVE9-WAL-EXPERIMENT FAILED: $message"
    try {
        if ($script:LabRoot -and (Test-Path -LiteralPath (Join-Path $script:LabRoot 'source-data') -PathType Container)) {
            $null = Stop-OwnSourceCluster (Join-Path $script:LabRoot 'source-data')
        }
    }
    catch { Write-Output 'WAVE9-WAL-EXPERIMENT cleanup-stop failed (see report).' }
    if ($script:LabRoot -and $script:SourcePort) {
        try { Write-Summary 'failed-cleaned' } catch { }
    }
    exit 1
}
finally {
    Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    Remove-Item Env:PENCIL2_TEST_POSTGRES19_CS -ErrorAction SilentlyContinue
    Remove-Item Env:PENCIL2_WAVE9_WORK_DIR -ErrorAction SilentlyContinue
    Remove-Item Env:PENCIL2_WAVE9_ARCHIVE_DIR -ErrorAction SilentlyContinue
    Remove-Item Env:PENCIL2_WAVE10_WORK_DIR -ErrorAction SilentlyContinue
    Remove-Item Env:PENCIL2_WAVE10_ARCHIVE_DIR -ErrorAction SilentlyContinue
}
