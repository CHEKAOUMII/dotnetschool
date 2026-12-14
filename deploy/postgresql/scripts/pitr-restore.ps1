#Requires -Version 7.0
<#
.SYNOPSIS
  Batch 11 / O05 (simulation only): point-in-time recovery (PITR) drill for
  PostgreSQL 19 on a disposable Windows lab cluster, for ONE target at a
  time (school B database, or the central registry database), measuring
  data loss (RPO) and recovery duration (RTO) against the PROPOSED D03
  targets. A passed drill is never an operational acceptance.

.DESCRIPTION
  Modes:
    InitSource      Create a synthetic source cluster (loopback only) with
                    wal_level=replica and archive_command copying WAL
                    segments into the lab archive directory, plus three
                    synthetic databases (registry, school A, school B),
                    each with a pitr_probe table and one baseline row.
    BaseBackup      CHECKPOINT + WAL switch, then pg_basebackup (plain,
                    --write-manifest) into the lab directory.
    Exercise        Independent drill for -TargetKind SchoolB|Registry:
                    commit a before-target marker (the recovery target),
                    switch/archive WAL, commit after-target markers
                    (including continued writes in school A), stamp the
                    simulated fault, then restore a SEPARATE lab cluster
                    from the base backup with restore_command +
                    recovery_target_time + recovery_target_action=promote,
                    verify login/read/write/match inside the restored
                    target database, extract that one database with
                    pg_dump into the lab, and confirm school A on the
                    untouched source cluster kept working. The report is
                    REJECTED (exit 1) when any measurement is missing or
                    exceeds the proposed target, the WAL archive check
                    fails, or a step fails.
    EvaluateReport  Re-validate any O05 report JSON: recompute RPO/RTO
                    from the timestamps, reject missing measurements,
                    target overruns, reports not marked simulationOnly,
                    or reports claiming operational acceptance.
    StopClusters    Stop the source and any restored lab clusters.
    Cleanup         Stop clusters; with -RemoveLabRoot, delete the lab
                    directory (guarded by the lab marker file and the
                    TEMP root check).

  Proposed D03 targets (lab contract, NOT signed operational targets):
  RPO 15 minutes for each of registry and school; RTO 2 hours for a
  school, 30 minutes for the registry. Every report carries
  simulationOnly=true and acceptedForOperations=false.

  Synthetic data only, loopback only. Passwords are read from the
  environment variable named by -AdminPasswordEnvVar (default
  PENCIL2_LAB_PG_PASSWORD), never from arguments, never printed, never
  written into lab files. Without it the drill uses trust auth on
  loopback and says so in lab-info.json. This script never touches
  production configuration or any existing cluster.
#>
[CmdletBinding()]
param(
    [ValidateSet('InitSource', 'BaseBackup', 'Exercise', 'EvaluateReport', 'StopClusters', 'Cleanup')]
    [string]$Mode = 'Exercise',

    [string]$LabRoot,
    [string]$PgBin,
    [int]$SourcePort,
    [int]$RestorePort,
    [string]$AdminUser = 'pencil2_lab_admin',
    [string]$AdminPasswordEnvVar = 'PENCIL2_LAB_PG_PASSWORD',

    [ValidateSet('SchoolB', 'Registry')]
    [string]$TargetKind,

    [string]$ReportPath,
    [string]$JsonOutputPath,
    [string]$PermanentManifestPath,

    [switch]$Force,
    [switch]$KeepRestoredRunning,
    [switch]$RemoveLabRoot,
    [switch]$AllowNonTempLabRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$script:ProposedRpoMinutes = 15
$script:ProposedSchoolRtoMinutes = 120
$script:ProposedRegistryRtoMinutes = 30
$script:DbRegistry = 'pencil2_lab_registry'
$script:DbSchoolA = 'pencil2_lab_school_a'
$script:DbSchoolB = 'pencil2_lab_school_b'
$script:MarkerFileName = 'pencil2-pitr-lab.marker'

function Fail-Usage([string]$Message) {
    Write-Error "USAGE: $Message"
    exit 2
}

function Resolve-ToolDirectory([string]$ExplicitBin, [string]$InfoBin) {
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($ExplicitBin)) { $candidates += $ExplicitBin }
    if (-not [string]::IsNullOrWhiteSpace($env:PENCIL2_PG19_BIN)) { $candidates += $env:PENCIL2_PG19_BIN }
    if (-not [string]::IsNullOrWhiteSpace($InfoBin)) { $candidates += $InfoBin }
    $candidates += 'C:\Users\cheka\AppData\Local\Temp\pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin'
    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate -PathType Container)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    return $null
}

function Invoke-Captured([string]$FilePath, [string[]]$Arguments) {
    $output = & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code ${LASTEXITCODE}: $FilePath"
    }
    return (@($output) -join "`n").Trim()
}

function Assert-SafeLabRoot([string]$Path) {
    if (-not [System.IO.Path]::IsPathRooted($Path)) {
        Fail-Usage '-LabRoot must be an absolute path.'
    }
    if ($Path.Contains("'") -or $Path.Contains('"')) {
        Fail-Usage '-LabRoot must not contain quote characters (PostgreSQL archive/restore command quoting).'
    }
    if (-not $AllowNonTempLabRoot) {
        $tempRoot = [System.IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
        $full = [System.IO.Path]::GetFullPath($Path)
        if (-not ($full.StartsWith($tempRoot + '\', [System.StringComparison]::OrdinalIgnoreCase) -or
                  [string]::Equals($full, $tempRoot, [System.StringComparison]::OrdinalIgnoreCase))) {
            Fail-Usage '-LabRoot must be under TEMP for this synthetic drill (pass -AllowNonTempLabRoot only on a disposable lab machine).'
        }
    }
}

function Save-JsonFile([string]$Path, $Value) {
    $parent = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    Set-Content -LiteralPath $Path -Value (ConvertTo-Json -InputObject $Value -Depth 8) -Encoding utf8
}

function Get-LabInfo([string]$Root) {
    $infoPath = Join-Path $Root 'lab-info.json'
    if (-not (Test-Path -LiteralPath $infoPath -PathType Leaf)) {
        throw "Lab info not found ($infoPath). Run -Mode InitSource first."
    }
    return (Get-Content -Raw -LiteralPath $infoPath | ConvertFrom-Json)
}

function Setup-LabPassword($Info) {
    $secret = [Environment]::GetEnvironmentVariable($AdminPasswordEnvVar)
    if (-not [string]::IsNullOrEmpty($secret)) {
        $env:PGPASSWORD = $secret
        return $true
    }
    if ($null -ne $Info -and $Info.PSObject.Properties['authMode'] -and $Info.authMode -eq 'scram-sha-256') {
        throw "Lab cluster uses SCRAM auth; set $AdminPasswordEnvVar in the environment (value is never printed)."
    }
    return $false
}

function Require-Pg19Tools([string]$ToolDir) {
    foreach ($exe in @('initdb.exe', 'pg_ctl.exe', 'psql.exe', 'pg_basebackup.exe', 'pg_isready.exe', 'pg_dump.exe')) {
        if (-not (Test-Path -LiteralPath (Join-Path $ToolDir $exe) -PathType Leaf)) {
            throw "Required PostgreSQL tool not found: $exe under $ToolDir"
        }
    }
    $version = Invoke-Captured (Join-Path $ToolDir 'initdb.exe') @('--version')
    if ($version -notmatch '\b19\.') {
        throw "This drill requires PostgreSQL 19 tools; initdb reported: $version"
    }
    return $version
}

function Get-PsqlArgs([int]$Port, [string]$User, [string]$Database) {
    return @('-h', '127.0.0.1', '-p', [string]$Port, '-U', $User, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-t', '-A')
}

function Invoke-SqlScalar([string]$ToolDir, [int]$Port, [string]$User, [string]$Database, [string]$Sql) {
    $psql = Join-Path $ToolDir 'psql.exe'
    return Invoke-Captured $psql ((Get-PsqlArgs $Port $User $Database) + @('-c', $Sql))
}

function Invoke-SqlStatement([string]$ToolDir, [int]$Port, [string]$User, [string]$Database, [string]$Sql) {
    $psql = Join-Path $ToolDir 'psql.exe'
    $null = Invoke-Captured $psql ((Get-PsqlArgs $Port $User $Database) + @('-c', $Sql))
}

function Wait-ServerReady([string]$ToolDir, [int]$Port) {
    $pgIsReady = Join-Path $ToolDir 'pg_isready.exe'
    for ($attempt = 1; $attempt -le 60; $attempt++) {
        $null = & $pgIsReady -h 127.0.0.1 -p $Port -t 2
        if ($LASTEXITCODE -eq 0) { return }
        Start-Sleep -Seconds 1
    }
    throw "PostgreSQL did not become ready on 127.0.0.1:$Port"
}

function Wait-ArchiveSegment([string]$ArchiveDir, [string]$SegmentName) {
    $segmentPath = Join-Path $ArchiveDir $SegmentName
    for ($attempt = 1; $attempt -le 60; $attempt++) {
        if (Test-Path -LiteralPath $segmentPath -PathType Leaf) { return }
        Start-Sleep -Seconds 1
    }
    throw "WAL segment $SegmentName was not archived into $ArchiveDir within 60 seconds."
}

function Switch-WalAndWait([string]$ToolDir, [int]$Port, [string]$User, [string]$ArchiveDir) {
    $segment = Invoke-SqlScalar $ToolDir $Port $User 'postgres' 'SELECT pg_walfile_name(pg_current_wal_lsn())'
    Invoke-SqlStatement $ToolDir $Port $User 'postgres' 'SELECT pg_switch_wal()'
    Wait-ArchiveSegment $ArchiveDir $segment
}

function Write-WalHelperCommands([string]$HelpersDir) {
    New-Item -ItemType Directory -Path $HelpersDir -Force | Out-Null
    $archiveHelper = Join-Path $HelpersDir 'wal-archive.cmd'
    $restoreHelper = Join-Path $HelpersDir 'wal-restore.cmd'
    Set-Content -LiteralPath $archiveHelper -Encoding ascii -Value @(
        '@echo off',
        'rem %1=%p (WAL path relative to the data directory) %2=%f (segment) %3=archive dir',
        'if "%~3"=="" exit /b 2',
        'if not exist "%~3" mkdir "%~3" || exit /b 1',
        'if exist "%~3\%~2" exit /b 0',
        'copy /Y "%~1" "%~3\%~2" >nul || exit /b 1',
        'exit /b 0'
    )
    Set-Content -LiteralPath $restoreHelper -Encoding ascii -Value @(
        '@echo off',
        'rem %1=%p (restore target) %2=%f (segment) %3=archive dir; missing segment = end of archive',
        'if "%~3"=="" exit /b 2',
        'if not exist "%~3\%~2" exit /b 1',
        'copy /Y "%~3\%~2" "%~1" >nul || exit /b 1',
        'exit /b 0'
    )
    return @{ Archive = $archiveHelper; Restore = $restoreHelper }
}

function Add-PostgresConfBlock([string]$DataDir, [string[]]$Lines) {
    $confPath = Join-Path $DataDir 'postgresql.conf'
    Add-Content -LiteralPath $confPath -Encoding utf8 -Value $Lines
}

function Invoke-WalArchiveCheck([string]$ToolDir, [string]$ArchiveDir, [string]$OutputJson, [string]$FaultAtIso, [string]$ManifestPath) {
    $checkScript = Join-Path $PSScriptRoot 'wal-archive-check.ps1'
    if (-not (Test-Path -LiteralPath $checkScript -PathType Leaf)) {
        throw "Sibling wal-archive-check.ps1 not found next to pitr-restore.ps1."
    }
    $checkArgs = @('-NoProfile', '-File', $checkScript, '-Mode', 'Check',
        '-PgBin', $ToolDir, '-ArchiveDir', $ArchiveDir, '-JsonOutputPath', $OutputJson,
        '-FaultAtUtc', $FaultAtIso, '-MaxArchiveLagMinutes', [string]$script:ProposedRpoMinutes)
    if (-not [string]::IsNullOrWhiteSpace($ManifestPath)) {
        $checkArgs += @('-ManifestPath', $ManifestPath)
    }
    $null = & pwsh @checkArgs
    return $LASTEXITCODE
}

function Stop-ClusterDir([string]$ToolDir, [string]$DataDir) {
    if (-not (Test-Path -LiteralPath (Join-Path $DataDir 'postmaster.pid') -PathType Leaf)) { return $false }
    $pgCtl = Join-Path $ToolDir 'pg_ctl.exe'
    $null = & $pgCtl -D $DataDir -m fast -w -t 60 stop
    return ($LASTEXITCODE -eq 0)
}

function Start-LabPostgres([string]$Ctl, [string]$DataPath, [string]$LogPath) {
    # PostgreSQL inherits console pipes from pg_ctl. Wait only for the launcher.
    $launcher = Start-Process -FilePath $Ctl -ArgumentList @('-D', ('"{0}"' -f $DataPath), '-l', ('"{0}"' -f $LogPath), '-w','-t','120','start') -WindowStyle Hidden -PassThru
    if (-not $launcher.WaitForExit(130000) -or $launcher.ExitCode -ne 0) { throw "PostgreSQL startup failed. Check the lab log." }
}
function Invoke-InitSource {
    if ($SourcePort -le 0 -or $SourcePort -gt 65535) { Fail-Usage '-SourcePort (1-65535) is required for InitSource.' }
    if ([string]::IsNullOrWhiteSpace($LabRoot)) {
        $LabRoot = Join-Path ([System.IO.Path]::GetFullPath($env:TEMP)) ('pencil2-pitr-lab-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    }
    $LabRoot = [System.IO.Path]::GetFullPath($LabRoot)
    Assert-SafeLabRoot $LabRoot
    $markerPath = Join-Path $LabRoot $script:MarkerFileName
    if (Test-Path -LiteralPath $markerPath -PathType Leaf) {
        throw "Lab already initialized at $LabRoot. Use a new -LabRoot or -Mode Cleanup."
    }
    $toolDir = Resolve-ToolDirectory $PgBin $null
    if ($null -eq $toolDir) { Fail-Usage 'PostgreSQL tools directory not found; pass -PgBin or set PENCIL2_PG19_BIN.' }
    $null = Require-Pg19Tools $toolDir

    $passwordSecret = [Environment]::GetEnvironmentVariable($AdminPasswordEnvVar)
    $authMode = if ([string]::IsNullOrEmpty($passwordSecret)) { 'trust' } else { 'scram-sha-256' }
    if ($authMode -eq 'trust') {
        Write-Warning 'No lab password in environment: using TRUST auth on loopback for synthetic lab data only. Set PENCIL2_LAB_PG_PASSWORD for SCRAM.'
    }
    else {
        $env:PGPASSWORD = $passwordSecret
    }

    $sourceData = Join-Path $LabRoot 'source-data'
    $archiveDir = Join-Path $LabRoot 'wal-archive'
    $helpersDir = Join-Path $LabRoot 'helpers'
    New-Item -ItemType Directory -Path $LabRoot, $archiveDir, (Join-Path $LabRoot 'logs'), (Join-Path $LabRoot 'reports') -Force | Out-Null
    Set-Content -LiteralPath $markerPath -Encoding utf8 -Value "Pencil2 PITR lab (synthetic only), created $([DateTimeOffset]::UtcNow.ToString('o'))"
    $helpers = Write-WalHelperCommands $helpersDir

    $initdb = Join-Path $toolDir 'initdb.exe'
    $initdbArgs = @('-D', $sourceData, '-U', $AdminUser, '--encoding=UTF8', '--locale=C',
        "--auth-host=$(if ($authMode -eq 'scram-sha-256') { 'scram-sha-256' } else { 'trust' })", '--auth-local=trust')
    $pwfile = Join-Path $LabRoot '.pwfile.tmp'
    try {
        if ($authMode -eq 'scram-sha-256') {
            Set-Content -LiteralPath $pwfile -Encoding ascii -Value $passwordSecret -NoNewline
            $initdbArgs += @('--pwfile', $pwfile)
        }
        $null = Invoke-Captured $initdb $initdbArgs
    }
    finally {
        if (Test-Path -LiteralPath $pwfile -PathType Leaf) { Remove-Item -LiteralPath $pwfile -Force }
    }

    Add-PostgresConfBlock $sourceData @(
        '',
        '# BEGIN pencil2-pitr-lab (generated by pitr-restore.ps1; synthetic lab only)',
        'wal_level = replica',
        'archive_mode = on',
        ("archive_command = 'call `"{0}`" `"%p`" `"%f`" `"{1}`"'" -f $helpers.Archive.Replace('\','/'), $archiveDir.Replace('\','/')),
        "listen_addresses = '127.0.0.1'",
        "port = $SourcePort",
        'hot_standby = on',
        '# END pencil2-pitr-lab'
    )

    $info = [ordered]@{
        labRoot          = $LabRoot
        pgBin            = $toolDir
        sourceDataDir    = $sourceData
        archiveDir       = $archiveDir
        sourcePort       = $SourcePort
        adminUser        = $AdminUser
        authMode         = $authMode
        databases        = @($script:DbRegistry, $script:DbSchoolA, $script:DbSchoolB)
        initializedAtUtc = [DateTimeOffset]::UtcNow.ToString('o')
        simulationOnly   = $true
        acceptedForOperations = $false
    }
    Save-JsonFile (Join-Path $LabRoot 'lab-info.json') $info

    $pgCtl = Join-Path $toolDir 'pg_ctl.exe'
    Start-LabPostgres $pgCtl $sourceData (Join-Path $LabRoot 'logs\source-start.log')
    Wait-ServerReady $toolDir $SourcePort

    $baselines = [ordered]@{
        $script:DbRegistry = 'registry-baseline'
        $script:DbSchoolA  = 'school-a-baseline'
        $script:DbSchoolB  = 'school-b-baseline'
    }
    foreach ($database in $baselines.Keys) {
        Invoke-SqlStatement $toolDir $SourcePort $AdminUser 'postgres' "CREATE DATABASE `"$database`""
        Invoke-SqlStatement $toolDir $SourcePort $AdminUser $database "CREATE TABLE IF NOT EXISTS pitr_probe (id integer PRIMARY KEY, marker text NOT NULL, committed_at timestamptz NOT NULL DEFAULT clock_timestamp()); INSERT INTO pitr_probe(id, marker) VALUES (1, '$($baselines[$database])') ON CONFLICT (id) DO NOTHING;"
    }
    Invoke-SqlStatement $toolDir $SourcePort $AdminUser 'postgres' 'CHECKPOINT'
    Switch-WalAndWait $toolDir $SourcePort $AdminUser $archiveDir

    $checkJson = Join-Path $LabRoot 'reports\init-source-wal-check.json'
    $checkExit = Invoke-WalArchiveCheck $toolDir $archiveDir $checkJson ([DateTimeOffset]::UtcNow.ToString('o')) $null
    if ($checkExit -ne 0) {
        throw "Initial WAL archive check failed (exit $checkExit). Source cluster left running for diagnosis; see $checkJson"
    }
    Write-Output "PITR lab source ready on 127.0.0.1:$SourcePort (auth=$authMode). LabRoot=$LabRoot"
    Write-Output "Next: -Mode BaseBackup, then -Mode Exercise -TargetKind SchoolB, and separately -TargetKind Registry."
}

function Invoke-BaseBackup {
    if ([string]::IsNullOrWhiteSpace($LabRoot)) { Fail-Usage '-LabRoot is required for BaseBackup.' }
    $LabRoot = [System.IO.Path]::GetFullPath($LabRoot)
    $info = Get-LabInfo $LabRoot
    $null = Setup-LabPassword $info
    $toolDir = Resolve-ToolDirectory $PgBin ([string]$info.pgBin)
    if ($null -eq $toolDir) { Fail-Usage 'PostgreSQL tools directory not found.' }
    $null = Require-Pg19Tools $toolDir
    $port = [int]$info.sourcePort
    $user = [string]$info.adminUser

    Invoke-SqlStatement $toolDir $port $user 'postgres' 'CHECKPOINT'
    Switch-WalAndWait $toolDir $port $user ([string]$info.archiveDir)

    $baseDir = Join-Path $LabRoot 'base-backup'
    if (Test-Path -LiteralPath $baseDir) {
        if (-not $Force) { throw "Base backup already exists at $baseDir. Re-run with -Force to replace it." }
        Remove-Item -LiteralPath $baseDir -Recurse -Force
    }
    $basebackup = Join-Path $toolDir 'pg_basebackup.exe'
    $null = Invoke-Captured $basebackup @('-h', '127.0.0.1', '-p', [string]$port, '-U', $user, '-D', $baseDir,
        '-F', 'plain', '--manifest-checksums=SHA256', '--checkpoint=fast', '--progress', '--verbose')
    $manifestExists = Test-Path -LiteralPath (Join-Path $baseDir 'backup_manifest') -PathType Leaf
    $labelExists = Test-Path -LiteralPath (Join-Path $baseDir 'backup_label') -PathType Leaf
    if (-not $labelExists) { throw "pg_basebackup did not produce backup_label under $baseDir" }
    $backupInfo = [ordered]@{
        baseDir          = $baseDir
        completedAtUtc   = [DateTimeOffset]::UtcNow.ToString('o')
        manifestWritten  = $manifestExists
        backupLabel      = $true
        walArchiveDir    = [string]$info.archiveDir
        simulationOnly   = $true
        acceptedForOperations = $false
    }
    Save-JsonFile (Join-Path $LabRoot 'backup-info.json') $backupInfo
    Write-Output "Base backup written to $baseDir (manifest=${manifestExists})."
}

function Get-TargetDatabases([string]$Kind) {
    if ($Kind -eq 'Registry') {
        return @{ Target = $script:DbRegistry; Baseline = 'registry-baseline' }
    }
    return @{ Target = $script:DbSchoolB; Baseline = 'school-b-baseline' }
}

function Add-RestoredClusterRecord([string]$Root, [string]$DataDir, [string]$Kind) {
    $statePath = Join-Path $Root 'state\restored-clusters.json'
    $records = @()
    if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        $existing = Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json
        $records = @($existing)
    }
    $records += [ordered]@{ dataDir = $DataDir; targetKind = $Kind; createdAtUtc = [DateTimeOffset]::UtcNow.ToString('o') }
    Save-JsonFile $statePath @($records)
}

function Invoke-Exercise {
    if ([string]::IsNullOrWhiteSpace($LabRoot)) { Fail-Usage '-LabRoot is required for Exercise.' }
    if ([string]::IsNullOrWhiteSpace($TargetKind)) { Fail-Usage '-TargetKind (SchoolB|Registry) is required for Exercise.' }
    if ($RestorePort -le 0 -or $RestorePort -gt 65535) { Fail-Usage '-RestorePort (1-65535, free loopback port) is required for Exercise.' }
    $LabRoot = [System.IO.Path]::GetFullPath($LabRoot)
    $info = Get-LabInfo $LabRoot
    $null = Setup-LabPassword $info
    $toolDir = Resolve-ToolDirectory $PgBin ([string]$info.pgBin)
    if ($null -eq $toolDir) { Fail-Usage 'PostgreSQL tools directory not found.' }
    $null = Require-Pg19Tools $toolDir
    $backupInfoPath = Join-Path $LabRoot 'backup-info.json'
    if (-not (Test-Path -LiteralPath $backupInfoPath -PathType Leaf)) {
        throw 'No base backup found. Run -Mode BaseBackup first.'
    }
    $backupInfo = Get-Content -Raw -LiteralPath $backupInfoPath | ConvertFrom-Json
    $baseDir = [string]$backupInfo.baseDir
    if (-not (Test-Path -LiteralPath (Join-Path $baseDir 'backup_label') -PathType Leaf)) {
        throw "Base backup at $baseDir has no backup_label. Re-run -Mode BaseBackup."
    }
    if (-not [string]::IsNullOrWhiteSpace($PermanentManifestPath) -and
        -not (Test-Path -LiteralPath $PermanentManifestPath -PathType Leaf)) {
        throw "Permanent-files manifest not found: $PermanentManifestPath"
    }

    $map = Get-TargetDatabases $TargetKind
    $targetDb = [string]$map.Target
    $baseline = [string]$map.Baseline
    $otherDb = $script:DbSchoolA
    $sourcePort = [int]$info.sourcePort
    $user = [string]$info.adminUser
    $archiveDir = [string]$info.archiveDir
    $stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmss')
    $kindLower = $TargetKind.ToLowerInvariant()
    $rtoLimitMinutes = if ($TargetKind -eq 'Registry') { $script:ProposedRegistryRtoMinutes } else { $script:ProposedSchoolRtoMinutes }

    $report = [ordered]@{
        schema               = 'pencil2.o05-pitr-report.v1'
        generatedAtUtc       = [DateTimeOffset]::UtcNow.ToString('o')
        kind                 = $TargetKind
        targetKind           = $TargetKind
        targetDatabase       = $targetDb
        otherDatabaseContinuityChecked = $otherDb
        simulationOnly       = $true
        acceptedForOperations = $false
        disclaimer           = 'Simulated lab PITR exercise only (synthetic data, loopback). Within the proposed D03 targets is not operational acceptance or sign-off.'
        proposedTargets      = [ordered]@{ rpoMinutes = $script:ProposedRpoMinutes; rtoMinutes = $rtoLimitMinutes; note = 'Proposed D03 lab targets; not signed operational targets.' }
        faultAtUtc           = $null
        lastRecoverableAtUtc = $null
        detectedAtUtc        = $null
        verifiedAtUtc        = $null
        rpoSeconds           = $null
        rtoSeconds           = $null
        withinProposedTargets = $false
        rejectionReasons     = @()
    }
    $reportPath = if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
        [System.IO.Path]::GetFullPath($ReportPath)
    }
    else {
        Join-Path $LabRoot "reports\o05-$kindLower-$stamp.json"
    }

    $faultAt = $null
    $detectedAt = $null
    $verifiedAt = $null
    $targetTime = $null
    $restoredData = $null
    $restoredStarted = $false
    $archiveCheckExit = $null
    $reasons = @()

    try {
        foreach ($db in @($targetDb, $otherDb)) {
            Invoke-SqlStatement $toolDir $sourcePort $user $db 'DELETE FROM pitr_probe WHERE id IN (101, 102, 103, 201)'
        }
        Invoke-SqlStatement $toolDir $sourcePort $user $targetDb "INSERT INTO pitr_probe(id, marker) VALUES (101, 'before-target')"
        Invoke-SqlStatement $toolDir $sourcePort $user $otherDb "INSERT INTO pitr_probe(id, marker) VALUES (101, 'before-target-other')"
        $targetTimeText = Invoke-SqlScalar $toolDir $sourcePort $user $targetDb "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US') || '+00'"
        $targetTime = [DateTimeOffset]::Parse($targetTimeText, [System.Globalization.CultureInfo]::InvariantCulture)

        Invoke-SqlStatement $toolDir $sourcePort $user 'postgres' 'CHECKPOINT'
        Switch-WalAndWait $toolDir $sourcePort $user $archiveDir

        Invoke-SqlStatement $toolDir $sourcePort $user $targetDb "INSERT INTO pitr_probe(id, marker) VALUES (102, 'after-target-lost')"
        Invoke-SqlStatement $toolDir $sourcePort $user $otherDb "INSERT INTO pitr_probe(id, marker) VALUES (102, 'other-after-target')"
        $faultAt = [DateTimeOffset]::UtcNow
        Switch-WalAndWait $toolDir $sourcePort $user $archiveDir

        $walCheckJson = Join-Path $LabRoot "reports\o05-$kindLower-$stamp-wal-check.json"
        $archiveCheckExit = Invoke-WalArchiveCheck $toolDir $archiveDir $walCheckJson $faultAt.ToString('o') $PermanentManifestPath
        $report['walArchiveCheckExitCode'] = $archiveCheckExit
        $report['walArchiveCheckReportPath'] = $walCheckJson
        $report['permanentManifestPath'] = if ([string]::IsNullOrWhiteSpace($PermanentManifestPath)) { $null } else { $PermanentManifestPath }
        if ($archiveCheckExit -ne 0) { $reasons += 'wal-archive-check-rejected' }

        $detectedAt = [DateTimeOffset]::UtcNow
        $restoredParent = Join-Path $LabRoot "restored-$kindLower-$stamp"
        $restoredData = Join-Path $restoredParent 'data'
        New-Item -ItemType Directory -Path $restoredData -Force | Out-Null
        Copy-Item -Path (Join-Path $baseDir '*') -Destination $restoredData -Recurse -Force
        $pidPath = Join-Path $restoredData 'postmaster.pid'
        if (Test-Path -LiteralPath $pidPath -PathType Leaf) { Remove-Item -LiteralPath $pidPath -Force }

        $helpersDir = Join-Path $LabRoot 'helpers'
        $helpers = Write-WalHelperCommands $helpersDir
        Add-PostgresConfBlock $restoredData @(
            '',
            '# BEGIN pencil2-pitr-lab restored exercise (generated; synthetic lab only)',
            "port = $RestorePort",
            "listen_addresses = '127.0.0.1'",
            'archive_mode = off',
        ("restore_command = 'call `"{0}`" `"%p`" `"%f`" `"{1}`"'" -f $helpers.Restore.Replace('\','/'), $archiveDir.Replace('\','/')),
            "recovery_target_time = '$targetTimeText'",
            "recovery_target_action = 'promote'",
            'hot_standby = on',
            '# END pencil2-pitr-lab restored exercise'
        )
        [System.IO.File]::WriteAllText((Join-Path $restoredData 'recovery.signal'), '')
        Add-RestoredClusterRecord $LabRoot $restoredData $TargetKind

        $pgCtl = Join-Path $toolDir 'pg_ctl.exe'
        $restoreLog = Join-Path $LabRoot "logs\restored-$kindLower-$stamp.log"
        $restoredStarted = $true
        Start-LabPostgres $pgCtl $restoredData $restoreLog

        $promoted = $false
        for ($attempt = 1; $attempt -le 90; $attempt++) {
            try {
                $inRecovery = Invoke-SqlScalar $toolDir $RestorePort $user 'postgres' 'SELECT pg_is_in_recovery()'
                if ($inRecovery -eq 'f') { $promoted = $true; break }
            }
            catch { }
            Start-Sleep -Seconds 2
        }
        if (-not $promoted) { throw "Restored cluster on port $RestorePort did not promote within 180 seconds (see $restoreLog)." }

        $loginCheck = Invoke-SqlScalar $toolDir $RestorePort $user $targetDb 'SELECT 1'
        if ($loginCheck -ne '1') { throw 'Post-restore login/read check failed (SELECT 1).' }
        $beforeMarker = Invoke-SqlScalar $toolDir $RestorePort $user $targetDb 'SELECT marker FROM pitr_probe WHERE id = 101'
        if ($beforeMarker -ne 'before-target') { throw "Post-restore match failed: before-target marker reads '$beforeMarker'." }
        $afterCount = Invoke-SqlScalar $toolDir $RestorePort $user $targetDb 'SELECT count(*) FROM pitr_probe WHERE id = 102'
        if ($afterCount -ne '0') { throw "Post-restore check failed: after-target row is present (count=$afterCount)." }
        $baselineMarker = Invoke-SqlScalar $toolDir $RestorePort $user $targetDb 'SELECT marker FROM pitr_probe WHERE id = 1'
        if ($baselineMarker -ne $baseline) { throw "Post-restore baseline match failed: '$baselineMarker'." }
        Invoke-SqlScalar $toolDir $RestorePort $user $targetDb "INSERT INTO pitr_probe(id, marker) VALUES (201, 'post-restore-write-check')" | Out-Null
        $writeMarker = Invoke-SqlScalar $toolDir $RestorePort $user $targetDb 'SELECT marker FROM pitr_probe WHERE id = 201'
        if ($writeMarker -ne 'post-restore-write-check') { throw 'Post-restore write check failed.' }

        $extractDir = Join-Path $LabRoot "extracted-$kindLower-$stamp"
        New-Item -ItemType Directory -Path $extractDir -Force | Out-Null
        $dumpPath = Join-Path $extractDir "$targetDb-pitr_probe.sql"
        $pgDump = Join-Path $toolDir 'pg_dump.exe'
        $null = Invoke-Captured $pgDump @('-h', '127.0.0.1', '-p', [string]$RestorePort, '-U', $user, '-d', $targetDb, '--table=pitr_probe', "--file=$dumpPath")
        if (-not (Test-Path -LiteralPath $dumpPath -PathType Leaf) -or (Get-Item -LiteralPath $dumpPath).Length -eq 0) {
            throw 'Single-database extraction (pg_dump) produced no output.'
        }
        $report['extractedDatabaseDump'] = [ordered]@{
            path   = $dumpPath
            sha256 = (Get-FileHash -LiteralPath $dumpPath -Algorithm SHA256).Hash.ToLowerInvariant()
        }

        $otherAfter = Invoke-SqlScalar $toolDir $sourcePort $user $otherDb 'SELECT marker FROM pitr_probe WHERE id = 102'
        if ($otherAfter -ne 'other-after-target') { throw "School A continuity check failed on the source cluster: '$otherAfter'." }
        Invoke-SqlScalar $toolDir $sourcePort $user $otherDb "INSERT INTO pitr_probe(id, marker) VALUES (103, 'other-continuity-after-restore')" | Out-Null
        $otherWrite = Invoke-SqlScalar $toolDir $sourcePort $user $otherDb 'SELECT marker FROM pitr_probe WHERE id = 103'
        if ($otherWrite -ne 'other-continuity-after-restore') { throw 'School A post-exercise write check failed on the source cluster.' }

        $verifiedAt = [DateTimeOffset]::UtcNow
    }
    catch {
        $message = $_.Exception.Message
        Write-Output "EXERCISE FAILED: $message"
        $reasons += 'exercise-step-failed'
        $report['failureMessage'] = $message
    }

    $stopped = $false
    if ($restoredStarted -and -not $KeepRestoredRunning -and -not [string]::IsNullOrWhiteSpace($restoredData)) {
        try { $stopped = Stop-ClusterDir $toolDir $restoredData } catch { $stopped = $false }
        if (-not $stopped) { $reasons += 'restored-cluster-stop-failed' }
    }
    elseif ($restoredStarted -and $KeepRestoredRunning) {
        $stopped = $false
    }

    $report['faultAtUtc'] = if ($null -ne $faultAt) { $faultAt.ToString('o') } else { $null }
    $report['lastRecoverableAtUtc'] = if ($null -ne $targetTime) { $targetTime.ToString('o') } else { $null }
    $report['detectedAtUtc'] = if ($null -ne $detectedAt) { $detectedAt.ToString('o') } else { $null }
    $report['verifiedAtUtc'] = if ($null -ne $verifiedAt) { $verifiedAt.ToString('o') } else { $null }
    $report['baseBackupDir'] = $baseDir
    $report['restoredDataDir'] = $restoredData
    $report['restoredClusterPort'] = $RestorePort
    $report['restoredClusterStopped'] = $stopped
    $report['postRestoreOperatorContract'] = @(
        'Before any routing: bump the registry access_generation for the restored tenant and invalidate/delete pre-restore school sessions (see C# Batch11 O05 tests).',
        'Verify the permanent-files manifest (presence/size/SHA-256) for the restored school; a mismatch blocks routing.',
        'Review pending operation receipts and drafts created after the recovery target; never replay them automatically.',
        'This lab cluster is never wired to production routing; extract the single database and discard the lab cluster after review.'
    )

    if ($null -eq $faultAt -or $null -eq $targetTime -or $null -eq $detectedAt -or $null -eq $verifiedAt) {
        $reasons += 'measurement-missing'
    }
    else {
        $rpoSeconds = [long][Math]::Round(($faultAt - $targetTime).TotalSeconds)
        $rtoSeconds = [long][Math]::Round(($verifiedAt - $detectedAt).TotalSeconds)
        $report['rpoSeconds'] = $rpoSeconds
        $report['rtoSeconds'] = $rtoSeconds
        if ($rpoSeconds -lt 0) { $reasons += 'measurement-negative-rpo' }
        if ($rpoSeconds -gt ($script:ProposedRpoMinutes * 60)) { $reasons += 'rpo-exceeds-proposed-target' }
        if ($rtoSeconds -lt 0) { $reasons += 'measurement-negative-rto' }
        if ($rtoSeconds -gt ($rtoLimitMinutes * 60)) { $reasons += 'rto-exceeds-proposed-target' }
    }
    if ($null -eq $archiveCheckExit) { $reasons += 'wal-archive-check-not-run' }

    $uniqueReasons = @($reasons | Select-Object -Unique)
    $report['rejectionReasons'] = $uniqueReasons
    $within = ($uniqueReasons.Count -eq 0)
    $report['withinProposedTargets'] = $within
    $report['generatedAtUtc'] = [DateTimeOffset]::UtcNow.ToString('o')
    Save-JsonFile $reportPath $report
    Write-Output ($report | ConvertTo-Json -Depth 8)
    Write-Output "O05 report written: $reportPath (withinProposedTargets=$within, simulationOnly=true, acceptedForOperations=false)"
    if ($within) { exit 0 } else { exit 1 }
}

function Get-ReportProperty($Object, [string]$Name) {
    if ($null -eq $Object) { return $null }
    $prop = $Object.PSObject.Properties[$Name]
    if ($null -eq $prop) { return $null }
    return $prop.Value
}

function Invoke-EvaluateReport {
    if ([string]::IsNullOrWhiteSpace($ReportPath)) { Fail-Usage '-ReportPath is required for EvaluateReport.' }
    $fullReportPath = [System.IO.Path]::GetFullPath($ReportPath)
    $reasons = @()
    $kind = $null
    $rpoSeconds = $null
    $rtoSeconds = $null
    $rtoLimitMinutes = $null

    if (-not (Test-Path -LiteralPath $fullReportPath -PathType Leaf)) {
        $reasons += 'report-file-missing'
    }
    else {
        $doc = Get-Content -Raw -LiteralPath $fullReportPath | ConvertFrom-Json
        $kindValue = Get-ReportProperty $doc 'targetKind'
        if ($null -eq $kindValue) { $kindValue = Get-ReportProperty $doc 'kind' }
        $kind = [string]$kindValue
        if ($kind -eq 'SchoolB' -or $kind -eq 'School') { $rtoLimitMinutes = $script:ProposedSchoolRtoMinutes }
        elseif ($kind -eq 'Registry') { $rtoLimitMinutes = $script:ProposedRegistryRtoMinutes }
        else { $reasons += 'unknown-target-kind' }

        if ((Get-ReportProperty $doc 'simulationOnly') -ne $true) { $reasons += 'report-not-marked-simulation-only' }
        if ((Get-ReportProperty $doc 'acceptedForOperations') -eq $true) { $reasons += 'report-claims-operational-acceptance' }

        $parsed = @{}
        foreach ($field in @('faultAtUtc', 'lastRecoverableAtUtc', 'detectedAtUtc', 'verifiedAtUtc')) {
            $raw = Get-ReportProperty $doc $field
            if ([string]::IsNullOrWhiteSpace([string]$raw)) {
                $reasons += "measurement-missing:$field"
            }
            else {
                try {
                    $parsed[$field] = [DateTimeOffset]::Parse([string]$raw, [System.Globalization.CultureInfo]::InvariantCulture)
                }
                catch {
                    $reasons += "measurement-unparseable:$field"
                }
            }
        }
        if ($parsed.ContainsKey('faultAtUtc') -and $parsed.ContainsKey('lastRecoverableAtUtc')) {
            $rpoSeconds = [long][Math]::Round(($parsed['faultAtUtc'] - $parsed['lastRecoverableAtUtc']).TotalSeconds)
            if ($rpoSeconds -lt 0) { $reasons += 'measurement-negative-rpo' }
            if ($rpoSeconds -gt ($script:ProposedRpoMinutes * 60)) { $reasons += 'rpo-exceeds-proposed-target' }
        }
        if ($parsed.ContainsKey('detectedAtUtc') -and $parsed.ContainsKey('verifiedAtUtc')) {
            $rtoSeconds = [long][Math]::Round(($parsed['verifiedAtUtc'] - $parsed['detectedAtUtc']).TotalSeconds)
            if ($rtoSeconds -lt 0) { $reasons += 'measurement-negative-rto' }
            if ($null -ne $rtoLimitMinutes -and $rtoSeconds -gt ($rtoLimitMinutes * 60)) { $reasons += 'rto-exceeds-proposed-target' }
        }
        if ($parsed.Count -lt 4) { $reasons += 'measurement-missing' }
    }

    $uniqueReasons = @($reasons | Select-Object -Unique)
    $within = ($uniqueReasons.Count -eq 0)
    $verdict = [ordered]@{
        schema                    = 'pencil2.o05-report-evaluation.v1'
        generatedAtUtc            = [DateTimeOffset]::UtcNow.ToString('o')
        reportPath                = $fullReportPath
        targetKind                = $kind
        rpoSeconds                = $rpoSeconds
        rtoSeconds                = $rtoSeconds
        proposedTargets           = [ordered]@{ rpoMinutes = $script:ProposedRpoMinutes; rtoMinutes = $rtoLimitMinutes }
        withinProposedTargets     = $within
        simulationOnly            = $true
        acceptedForOperations     = $false
        rejectionReasons          = $uniqueReasons
    }
    if (-not [string]::IsNullOrWhiteSpace($JsonOutputPath)) {
        Save-JsonFile ([System.IO.Path]::GetFullPath($JsonOutputPath)) $verdict
    }
    Write-Output ($verdict | ConvertTo-Json -Depth 8)
    if ($within) { exit 0 } else { exit 1 }
}

function Invoke-StopClusters {
    if ([string]::IsNullOrWhiteSpace($LabRoot)) { Fail-Usage '-LabRoot is required for StopClusters/Cleanup.' }
    $LabRoot = [System.IO.Path]::GetFullPath($LabRoot)
    $info = $null
    try { $info = Get-LabInfo $LabRoot } catch { }
    $toolDir = Resolve-ToolDirectory $PgBin $(if ($null -ne $info) { [string]$info.pgBin } else { $null })
    if ($null -eq $toolDir) { Fail-Usage 'PostgreSQL tools directory not found.' }
    $stoppedCount = 0
    $targets = @()
    if ($null -ne $info) { $targets += [string]$info.sourceDataDir }
    else {
        $fallbackSource = Join-Path $LabRoot 'source-data'
        if (Test-Path -LiteralPath (Join-Path $fallbackSource 'postmaster.pid') -PathType Leaf) { $targets += $fallbackSource }
    }
    $statePath = Join-Path $LabRoot 'state\restored-clusters.json'
    if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        foreach ($record in @(Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json)) {
            $targets += [string]$record.dataDir
        }
    }
    foreach ($dataDir in @($targets | Select-Object -Unique)) {
        if (Stop-ClusterDir $toolDir $dataDir) { $stoppedCount++ }
    }
    Write-Output "Stopped $stoppedCount lab cluster(s) under $LabRoot."
}

function Invoke-Cleanup {
    Invoke-StopClusters
    if (-not $RemoveLabRoot) {
        Write-Output 'Lab files kept. Re-run with -RemoveLabRoot to delete the lab directory.'
        return
    }
    $LabRoot = [System.IO.Path]::GetFullPath($LabRoot)
    Assert-SafeLabRoot $LabRoot
    $markerPath = Join-Path $LabRoot $script:MarkerFileName
    if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) {
        throw "Refusing to delete ${LabRoot}: lab marker file $script:MarkerFileName not found."
    }
    Remove-Item -LiteralPath $LabRoot -Recurse -Force
    Write-Output "Removed lab directory $LabRoot."
}

switch ($Mode) {
    'InitSource'     { Invoke-InitSource }
    'BaseBackup'     { Invoke-BaseBackup }
    'Exercise'       { Invoke-Exercise }
    'EvaluateReport' { Invoke-EvaluateReport }
    'StopClusters'   { Invoke-StopClusters }
    'Cleanup'        { Invoke-Cleanup }
}
