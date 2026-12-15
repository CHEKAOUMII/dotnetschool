#Requires -Version 7.0
<#
.SYNOPSIS
  Batch 4 recovery rehearsal on a private Windows PostgreSQL 19 cluster.

.DESCRIPTION
  Builds one disposable loopback cluster, seeds a synthetic registry and two
  school databases plus storage files, then proves dump/restore, physical
  point-in-time recovery, tenant isolation, destination checks, integrity
  alarms, and rollback of the restored copies. School A on the source cluster
  stays available.

  The script reuses pg_dump, pg_restore, pg_basebackup, pg_verifybackup, age,
  wal-archive-check.ps1, and check-wal-chain.ps1. It does not call backup.sh:
  that job uses docker compose and the deploy environment.

  Default mode None does nothing and exits 2. Mode Run requires
  -ConfirmSyntheticLab SYNTHETIC-LAB-ONLY-CONFIRMED. The lab is created under
  %TEMP%, contacted only at 127.0.0.1, and deleted at the end unless -KeepLab
  is set. Passwords and the throwaway age key stay in memory and are removed
  before the report is written.

  A passing run is a lab measurement only. It does not sign D03 and it does
  not accept the result for production.
#>
[CmdletBinding()]
param(
    [ValidateSet('None', 'Run', 'Cleanup')]
    [string]$Mode = 'None',
    [string]$LabRoot,
    [string]$PgBin,
    [string]$AgeBin,
    [string]$ReportPath,
    [string]$OpsRoot,
    [string]$ConfirmSyntheticLab,
    [string]$ConfirmDestructiveCleanup,
    [switch]$KeepLab
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$script:SyntheticConfirmation = 'SYNTHETIC-LAB-ONLY-CONFIRMED'
$script:DestructiveConfirmation = 'DELETE-OWN-LAB-CONFIRMED'
$script:MarkerName = 'pencil2-recovery-rehearsal.marker'
$script:MarkerPrefix = 'Pencil2 recovery rehearsal lab (synthetic only)'
$script:DbRegistry = 'pencil2_lab_registry'
$script:DbSchoolA = 'pencil2_lab_school_a'
$script:DbSchoolB = 'pencil2_lab_school_b'
$script:DbSchoolBRecovered = 'pencil2_lab_school_b_recovered'
$script:DbRegistryRecovered = 'pencil2_lab_registry_recovered'
$script:AdminUser = 'pencil2_rehearsal_admin'
$script:RouterRole = 'pencil2_rehearsal_router'
$script:RoleA = 'pencil2_rehearsal_school_a'
$script:RoleB = 'pencil2_rehearsal_school_b'
$script:TenantA = '11111111-1111-4111-8111-111111111111'
$script:TenantB = '22222222-2222-4222-8222-222222222222'
$script:SessionA = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'
$script:SessionB = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'
$script:ProposedRpoSeconds = 900
$script:ProposedSchoolRtoSeconds = 7200
$script:ProposedRegistryRtoSeconds = 1800
$script:Secrets = New-Object System.Collections.Generic.List[string]
$script:SavedEnv = @{}
$script:LabRoot = $null
$script:Report = $null
$script:Failure = $null
$script:Pwsh = (Get-Process -Id $PID).Path

function Fail-Usage([string]$Message) {
    [Console]::Error.WriteLine("USAGE: $Message")
    exit 2
}

function Redact([string]$Text) {
    if ([string]::IsNullOrEmpty($Text)) { return '' }
    $clean = $Text
    foreach ($secret in $script:Secrets) {
        if (-not [string]::IsNullOrEmpty($secret)) { $clean = $clean.Replace($secret, '***') }
    }
    return $clean
}

function Save-Utf8([string]$Path, [string]$Text) {
    $parent = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    $utf8 = New-Object System.Text.UTF8Encoding $false
    [System.IO.File]::WriteAllText($Path, $Text, $utf8)
}

function Get-OpsRootPath {
    if (-not [string]::IsNullOrWhiteSpace($OpsRoot)) {
        if (-not [System.IO.Path]::IsPathRooted($OpsRoot)) { Fail-Usage '-OpsRoot must be absolute.' }
        return [System.IO.Path]::GetFullPath($OpsRoot).TrimEnd('\')
    }
    return [System.IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
}

function Resolve-PgBin {
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($PgBin)) { $candidates += $PgBin }
    if (-not [string]::IsNullOrWhiteSpace($env:PENCIL2_PG19_BIN)) { $candidates += $env:PENCIL2_PG19_BIN }
    $candidates += (Join-Path $env:TEMP 'pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin')
    foreach ($candidate in $candidates) {
        $initdb = Join-Path $candidate 'initdb.exe'
        if (Test-Path -LiteralPath $initdb -PathType Leaf) { return (Resolve-Path -LiteralPath $candidate).Path }
    }
    throw 'PostgreSQL 19 bin directory not found. Pass -PgBin or set PENCIL2_PG19_BIN.'
}

function Resolve-AgeBin {
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($AgeBin)) { $candidates += $AgeBin }
    if (-not [string]::IsNullOrWhiteSpace($env:PENCIL2_TEST_AGE_BIN)) { $candidates += $env:PENCIL2_TEST_AGE_BIN }
    $candidates += 'D:\NibrasPublish\recovery-tools\age'
    foreach ($candidate in $candidates) {
        if ((Test-Path -LiteralPath (Join-Path $candidate 'age.exe') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $candidate 'age-keygen.exe') -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    throw 'age.exe and age-keygen.exe were not found. Pass -AgeBin or set PENCIL2_TEST_AGE_BIN.'
}

function New-LabSecret {
    $value = 'Lab' + [guid]::NewGuid().ToString('N') + '9'
    $script:Secrets.Add($value) | Out-Null
    return $value
}

function Format-SqlLiteral([string]$Value) {
    return "'" + $Value.Replace("'", "''") + "'"
}

function Get-FreeLoopbackPort {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { return ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port }
    finally { $listener.Stop() }
}

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Invoke-Process {
    param(
        [string]$File,
        [string[]]$Arguments,
        [string]$Stdin,
        [string]$Password,
        [int]$TimeoutSec = 180
    )
    # Passwords never go in the command line. SQL is a short-lived file passed
    # to psql -f; every other tool is invoked without stdin.
    $sqlFile = $null
    $previousPassword = $env:PGPASSWORD
    $previousApp = $env:PGAPPNAME
    try {
        if (-not [string]::IsNullOrEmpty($Password)) { $env:PGPASSWORD = $Password }
        $env:PGAPPNAME = 'pencil2-recovery-rehearsal'
        $invokeArgs = @($Arguments)
        if (-not [string]::IsNullOrEmpty($Stdin)) {
            $folder = if (-not [string]::IsNullOrWhiteSpace($script:LabRoot)) { $script:LabRoot } else { [System.IO.Path]::GetTempPath() }
            $sqlFile = Join-Path $folder ('.sql-' + [guid]::NewGuid().ToString('N') + '.tmp')
            Save-Utf8 $sqlFile $Stdin
            $invokeArgs += @('-f', $sqlFile)
        }
        $stdout = New-Object System.Collections.Generic.List[string]
        $stderr = New-Object System.Collections.Generic.List[string]
        & $File @invokeArgs 2>&1 | ForEach-Object {
            if ($_ -is [System.Management.Automation.ErrorRecord]) { $stderr.Add($_.ToString()) }
            else { $stdout.Add([string]$_) }
        }
        return @{
            Exit = $LASTEXITCODE
            Out  = ((@($stdout) -join "`n").Trim())
            Err  = ((@($stderr) -join "`n").Trim())
        }
    }
    finally {
        if (-not [string]::IsNullOrWhiteSpace($sqlFile) -and (Test-Path -LiteralPath $sqlFile)) {
            Remove-Item -LiteralPath $sqlFile -Force -ErrorAction SilentlyContinue
        }
        if ([string]::IsNullOrEmpty($previousPassword)) { Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue }
        else { $env:PGPASSWORD = $previousPassword }
        if ([string]::IsNullOrEmpty($previousApp)) { Remove-Item Env:PGAPPNAME -ErrorAction SilentlyContinue }
        else { $env:PGAPPNAME = $previousApp }
    }
}

function Invoke-Psql {
    param(
        [string]$ToolDir,
        [int]$Port,
        [string]$Database,
        [string]$Sql,
        [string]$User = $script:AdminUser,
        [string]$Password = $env:PGPASSWORD,
        [switch]$Scalar
    )
    $psqlArgs = @('-h', '127.0.0.1', '-p', [string]$Port, '-U', $User, '-d', $Database, '-X', '-w', '-v', 'ON_ERROR_STOP=1')
    if ($Scalar) { $psqlArgs += @('-t', '-A') }
    $result = Invoke-Process -File (Join-Path $ToolDir 'psql.exe') -Arguments $psqlArgs -Stdin $Sql -Password $Password
    return @{ Exit = $result.Exit; Out = $result.Out; Err = (Redact ($result.Err + "`n" + $result.Out)) }
}

function Assert-Sql {
    param([string]$ToolDir, [int]$Port, [string]$Database, [string]$Sql, [switch]$Scalar, [string]$User, [string]$Password)
    $bound = @{ ToolDir = $ToolDir; Port = $Port; Database = $Database; Sql = $Sql; Scalar = [bool]$Scalar }
    if (-not [string]::IsNullOrWhiteSpace($User)) { $bound.User = $User }
    if (-not [string]::IsNullOrWhiteSpace($Password)) { $bound.Password = $Password }
    $result = Invoke-Psql @bound
    if ($result.Exit -ne 0) { throw "psql failed on ${Database}: $($result.Err)" }
    return $result.Out
}

function Assert-Denied {
    param([string]$ToolDir, [int]$Port, [string]$Database, [string]$Sql, [string]$User, [string]$Password, [string]$Label)
    $result = Invoke-Psql -ToolDir $ToolDir -Port $Port -Database $Database -Sql $Sql -User $User -Password $Password -Scalar
    if ($result.Exit -eq 0) { throw "$Label was allowed; isolation failed." }
    if ($result.Err -notmatch 'permission denied') { throw "$Label failed for an unexpected reason: $($result.Err)" }
}

function Convert-ToolJson([string]$Text) {
    $start = $Text.IndexOf('{')
    $end = $Text.LastIndexOf('}')
    if ($start -lt 0 -or $end -le $start) { throw 'Tool did not return JSON.' }
    return ($Text.Substring($start, $end - $start + 1) | ConvertFrom-Json)
}

function Invoke-Sibling([string]$ScriptName, [string[]]$Arguments) {
    $scriptPath = Join-Path $PSScriptRoot $ScriptName
    if (-not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) { throw "Missing sibling script: $ScriptName" }
    return Invoke-Process -File $script:Pwsh -Arguments (@('-NoProfile', '-File', $scriptPath) + $Arguments) -Stdin $null -TimeoutSec 180
}

function Wait-Ready([string]$ToolDir, [int]$Port) {
    $ready = Join-Path $ToolDir 'pg_isready.exe'
    for ($attempt = 1; $attempt -le 60; $attempt++) {
        $result = Invoke-Process -File $ready -Arguments @('-h', '127.0.0.1', '-p', [string]$Port, '-t', '2') -Stdin $null -TimeoutSec 15
        if ($result.Exit -eq 0) { return }
        Start-Sleep -Seconds 1
    }
    throw "PostgreSQL did not become ready on 127.0.0.1:$Port"
}

function Start-LabPostgres([string]$ToolDir, [string]$DataDir, [string]$LogPath) {
    # pg_ctl start detaches postgres. A redirected pipeline would stay open
    # because the server inherits those handles, so wait on the launcher only.
    $parent = Split-Path -Parent $LogPath
    New-Item -ItemType Directory -Path $parent -Force | Out-Null
    $ctl = Join-Path $ToolDir 'pg_ctl.exe'
    $launcher = Start-Process -FilePath $ctl -ArgumentList @('-D', $DataDir, '-l', $LogPath, '-w', '-t', '120', 'start') -WindowStyle Hidden -PassThru
    if (-not $launcher.WaitForExit(130000) -or $launcher.ExitCode -ne 0) {
        throw "pg_ctl start failed (exit $($launcher.ExitCode)). See $LogPath"
    }
}

function Stop-OwnedCluster([string]$ToolDir, [string]$DataDir, [string]$LabRootFull) {
    $pidPath = Join-Path $DataDir 'postmaster.pid'
    if (-not (Test-Path -LiteralPath $pidPath -PathType Leaf)) { return 'absent' }
    $fullData = [System.IO.Path]::GetFullPath($DataDir)
    $fullLab = [System.IO.Path]::GetFullPath($LabRootFull)
    if (-not $fullData.StartsWith($fullLab + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to stop a data directory outside the lab: $fullData"
    }
    $lines = @(Get-Content -LiteralPath $pidPath)
    if ($lines.Count -lt 2) { throw "Refusing to stop: malformed postmaster.pid under $fullData" }
    $pidValue = 0
    if (-not [int]::TryParse($lines[0].Trim(), [ref]$pidValue) -or $pidValue -le 0) {
        throw "Refusing to stop: postmaster.pid has no process id under $fullData"
    }
    $recorded = [System.IO.Path]::GetFullPath($lines[1].Trim())
    if (-not [string]::Equals($recorded, $fullData, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to stop: postmaster.pid data directory does not match this lab cluster.'
    }
    $proc = Get-Process -Id $pidValue -ErrorAction SilentlyContinue
    if ($null -eq $proc) {
        Remove-Item -LiteralPath $pidPath -Force
        return 'already-stopped'
    }
    if ($proc.ProcessName -ne 'postgres') {
        throw "Refusing to stop pid ${pidValue}: it is $($proc.ProcessName), not postgres."
    }
    $ctl = Join-Path $ToolDir 'pg_ctl.exe'
    $launcher = Start-Process -FilePath $ctl -ArgumentList @('-D', $fullData, '-m', 'fast', '-w', '-t', '60', 'stop') -WindowStyle Hidden -PassThru
    if (-not $launcher.WaitForExit(90000) -or $launcher.ExitCode -ne 0) {
        throw "pg_ctl stop failed for $fullData (exit $($launcher.ExitCode))."
    }
    return 'stopped'
}

function Stop-LabPostmasters([string]$ToolDir, [string]$Root) {
    $stopped = @()
    $pidFiles = @(Get-ChildItem -LiteralPath $Root -Recurse -Force -Filter 'postmaster.pid' -File -ErrorAction SilentlyContinue)
    foreach ($pidFile in $pidFiles) {
        $stopped += (Stop-OwnedCluster $ToolDir $pidFile.Directory.FullName $Root)
    }
    return @($stopped)
}

function Test-LabMarker([string]$Root) {
    $marker = Join-Path $Root $script:MarkerName
    if (-not (Test-Path -LiteralPath $marker -PathType Leaf)) { return $false }
    $text = Get-Content -Raw -LiteralPath $marker
    return $text.StartsWith($script:MarkerPrefix)
}

function Remove-OwnedLab([string]$ToolDir, [string]$Root) {
    $full = [System.IO.Path]::GetFullPath($Root)
    $ops = Get-OpsRootPath
    if (-not $full.StartsWith($ops + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to delete a lab outside the operations root.'
    }
    if (-not (Test-LabMarker $full)) { throw 'Refusing to delete a directory without the rehearsal marker.' }
    if (-not [string]::IsNullOrWhiteSpace($ToolDir)) { Stop-LabPostmasters $ToolDir $full | Out-Null }
    $remaining = @(Get-ChildItem -LiteralPath $full -Recurse -Force -Filter 'postmaster.pid' -File -ErrorAction SilentlyContinue)
    if ($remaining.Count -gt 0) { throw 'Refusing to delete the lab while a postmaster.pid remains.' }
    $reparse = @(Get-ChildItem -LiteralPath $full -Recurse -Force -ErrorAction SilentlyContinue | Where-Object {
            ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0
        })
    if ($reparse.Count -gt 0) { throw 'Refusing to delete a lab that contains a reparse point.' }
    Remove-Item -LiteralPath $full -Recurse -Force
}

function Write-Helpers([string]$HelpersDir) {
    New-Item -ItemType Directory -Path $HelpersDir -Force | Out-Null
    $archive = Join-Path $HelpersDir 'wal-archive.cmd'
    $restore = Join-Path $HelpersDir 'wal-restore.cmd'
    Set-Content -LiteralPath $archive -Encoding ascii -Value @(
        '@echo off',
        'if "%~3"=="" exit /b 2',
        'if not exist "%~3" mkdir "%~3" || exit /b 1',
        'if exist "%~3\%~2" exit /b 0',
        'copy /Y "%~1" "%~3\%~2" >nul || exit /b 1',
        'exit /b 0'
    )
    Set-Content -LiteralPath $restore -Encoding ascii -Value @(
        '@echo off',
        'if "%~3"=="" exit /b 2',
        'if not exist "%~3\%~2" exit /b 1',
        'copy /Y "%~3\%~2" "%~1" >nul || exit /b 1',
        'exit /b 0'
    )
    return @{ Archive = $archive; Restore = $restore }
}

function Switch-Wal([string]$ToolDir, [int]$Port, [string]$ArchiveDir) {
    $segment = Assert-Sql $ToolDir $Port 'postgres' 'SELECT pg_walfile_name(pg_current_wal_lsn())' -Scalar
    $null = Assert-Sql $ToolDir $Port 'postgres' 'SELECT pg_switch_wal()'
    $path = Join-Path $ArchiveDir $segment.Trim()
    for ($attempt = 1; $attempt -le 60; $attempt++) {
        if (Test-Path -LiteralPath $path -PathType Leaf) { return $segment.Trim() }
        Start-Sleep -Seconds 1
    }
    throw "WAL segment $($segment.Trim()) was not archived within 60 seconds."
}

function Copy-PermanentTree([string]$Source, [string]$Destination) {
    $excluded = @('staged-uploads', 'import-previews', 'temp-outputs')
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    foreach ($file in @(Get-ChildItem -LiteralPath $Source -Recurse -File)) {
        $relative = $file.FullName.Substring($Source.Length).TrimStart('\')
        $skip = $false
        foreach ($part in ($relative -split '\\')) {
            if ($excluded -contains $part) { $skip = $true }
        }
        if ($skip) { continue }
        $target = Join-Path $Destination $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
    }
}

function New-IntegrityBundle([string]$Directory, [string]$TenantId, [string]$FilePath, [string]$SegmentPath, [string]$SegmentName, [string]$NowUtc) {
    New-Item -ItemType Directory -Path (Join-Path $Directory 'files'), (Join-Path $Directory 'wal\archive_status') -Force | Out-Null
    $fileName = 'before.txt'
    Copy-Item -LiteralPath $FilePath -Destination (Join-Path $Directory "files\$fileName") -Force
    Copy-Item -LiteralPath $SegmentPath -Destination (Join-Path $Directory "wal\$SegmentName") -Force
    Set-Content -LiteralPath (Join-Path $Directory "wal\archive_status\$SegmentName.done") -Encoding ascii -Value 'done'
    $fileItem = Get-Item -LiteralPath (Join-Path $Directory "files\$fileName")
    $walItem = Get-Item -LiteralPath (Join-Path $Directory "wal\$SegmentName")
    $document = [ordered]@{
        schema        = 1
        tenantId      = $TenantId
        measuredAtUtc = $NowUtc
        files         = @([ordered]@{ name = $fileName; size = [long]$fileItem.Length; sha256 = (Get-Sha256 $fileItem.FullName) })
        wal           = [ordered]@{
            firstSegment        = $SegmentName
            lastSegment         = $SegmentName
            lastRecoverableAtUtc = $NowUtc
            segments            = @([ordered]@{ name = $SegmentName; size = [long]$walItem.Length; sha256 = (Get-Sha256 $walItem.FullName) })
            archiveStatus       = @([ordered]@{ name = $SegmentName; status = 'done' })
        }
    }
    Save-Utf8 (Join-Path $Directory 'integrity.json') (($document | ConvertTo-Json -Depth 6 -Compress) + "`n")
}

function Invoke-ChainCheck([string]$Bundle, [string]$State, [string]$TenantId) {
    $result = Invoke-Sibling 'check-wal-chain.ps1' @('-BundleDir', $Bundle, '-StateDir', $State, '-TenantId', $TenantId)
    $parsed = $null
    try { $parsed = Convert-ToolJson ($result.Out + "`n" + $result.Err) } catch { $parsed = $null }
    $reason = if ($null -ne $parsed -and $null -ne $parsed.PSObject.Properties['reason']) { [string]$parsed.reason } else { '' }
    return @{ Exit = $result.Exit; Reason = $reason }
}

function Protect-Dump {
    param([string]$AgeDir, [string]$PlainPath, [string]$ArchivePath, [string]$KeyFile, [string]$Recipient)
    $age = Join-Path $AgeDir 'age.exe'
    $encrypt = Invoke-Process -File $age -Arguments @('-r', $Recipient, '-o', $ArchivePath, $PlainPath) -Stdin $null
    if ($encrypt.Exit -ne 0) { throw 'age encryption failed.' }
    $hash = Get-Sha256 $ArchivePath
    $name = [System.IO.Path]::GetFileName($ArchivePath)
    Save-Utf8 "$ArchivePath.sha256" "$hash  $name`n"
    $sidecar = @((Get-Content -Raw -LiteralPath "$ArchivePath.sha256") -split '\s+' | Where-Object { $_ -ne '' })
    if ($sidecar.Count -ne 2 -or $sidecar[1] -cne $name -or $sidecar[0].ToLowerInvariant() -cne (Get-Sha256 $ArchivePath)) {
        throw "SHA-256 sidecar mismatch for $name"
    }
    $corrupt = "$ArchivePath.corrupt"
    $corruptOut = "$ArchivePath.corrupt.out"
    Copy-Item -LiteralPath $ArchivePath -Destination $corrupt -Force
    $stream = [System.IO.File]::Open($corrupt, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite)
    try {
        [void]$stream.Seek([long]($stream.Length / 2), [System.IO.SeekOrigin]::Begin)
        $byte = $stream.ReadByte()
        [void]$stream.Seek(-1, [System.IO.SeekOrigin]::Current)
        $stream.WriteByte([byte]($byte -bxor 0xFF))
    }
    finally { $stream.Dispose() }
    $rejected = Invoke-Process -File $age -Arguments @('-d', '-i', $KeyFile, '-o', $corruptOut, $corrupt) -Stdin $null
    if ($rejected.Exit -eq 0) { throw 'age accepted a corrupted archive.' }
    Remove-Item -LiteralPath $corrupt, $corruptOut -Force -ErrorAction SilentlyContinue
    return $hash
}

$script:RegistrySql = @'
CREATE SCHEMA IF NOT EXISTS registry;
REVOKE ALL ON SCHEMA registry FROM PUBLIC;
CREATE TABLE IF NOT EXISTS registry.tenants (
    tenant_id uuid NOT NULL,
    login_code_normalized text NOT NULL,
    tenant_kind text NOT NULL,
    school_code_normalized text NULL,
    school_code_verified_at timestamptz NULL,
    display_name text NOT NULL,
    status text NOT NULL DEFAULT 'Provisioning',
    cluster_id text NOT NULL,
    database_name text NOT NULL,
    credential_ref text NOT NULL,
    credential_version bigint NOT NULL DEFAULT 1,
    schema_version text NULL,
    verified_at timestamptz NULL,
    access_generation bigint NOT NULL DEFAULT 1,
    revision bigint NOT NULL DEFAULT 1,
    created_at_utc timestamptz NOT NULL DEFAULT now(),
    updated_at_utc timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT pk_tenants PRIMARY KEY (tenant_id),
    CONSTRAINT ck_tenants_login_code_normalized CHECK (login_code_normalized ~ '^[A-Z0-9]+(-[A-Z0-9]+)*$'),
    CONSTRAINT ck_tenants_tenant_kind CHECK (tenant_kind IN ('Production', 'Trial', 'Training', 'Demo')),
    CONSTRAINT ck_tenants_status CHECK (status IN ('Provisioning', 'Active', 'Suspended', 'Maintenance', 'AwaitingActivation', 'Archived')),
    CONSTRAINT ck_tenants_display_name CHECK (btrim(display_name) <> ''),
    CONSTRAINT ck_tenants_school_code CHECK (school_code_normalized IS NULL OR (school_code_normalized <> '' AND school_code_normalized = upper(btrim(school_code_normalized)))),
    CONSTRAINT ck_tenants_access_generation CHECK (access_generation >= 1),
    CONSTRAINT ck_tenants_revision CHECK (revision >= 1)
);
CREATE TABLE IF NOT EXISTS registry.audit_events (
    operation_id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    actor text NOT NULL,
    action text NOT NULL,
    reason text NOT NULL,
    outcome text NOT NULL,
    error_code text NULL,
    occurred_at_utc timestamptz NOT NULL DEFAULT now()
);
CREATE OR REPLACE FUNCTION registry.tenants_before_update_guard()
RETURNS trigger LANGUAGE plpgsql AS $guard$
BEGIN
    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id THEN
        RAISE EXCEPTION 'registry.tenants.tenant_id is immutable' USING ERRCODE = '42501';
    END IF;
    IF NEW.access_generation < OLD.access_generation THEN
        RAISE EXCEPTION 'registry.tenants.access_generation cannot decrease' USING ERRCODE = '42501';
    END IF;
    IF (NEW.status = 'Suspended' AND OLD.status <> 'Suspended')
       OR (NEW.cluster_id, NEW.database_name, NEW.credential_ref, NEW.credential_version)
          IS DISTINCT FROM (OLD.cluster_id, OLD.database_name, OLD.credential_ref, OLD.credential_version)
    THEN
        NEW.access_generation := greatest(NEW.access_generation, OLD.access_generation + 1);
    END IF;
    NEW.revision := OLD.revision + 1;
    NEW.updated_at_utc := clock_timestamp();
    RETURN NEW;
END
$guard$;
DROP TRIGGER IF EXISTS tenants_before_update ON registry.tenants;
CREATE TRIGGER tenants_before_update
    BEFORE UPDATE ON registry.tenants
    FOR EACH ROW EXECUTE FUNCTION registry.tenants_before_update_guard();
CREATE OR REPLACE VIEW registry.routing AS
SELECT tenant_id, login_code_normalized, status, cluster_id, database_name,
       credential_ref, credential_version, revision, access_generation,
       tenant_kind, school_code_normalized
FROM registry.tenants;
REVOKE ALL ON registry.tenants FROM PUBLIC;
REVOKE ALL ON registry.routing FROM PUBLIC;
REVOKE ALL ON registry.audit_events FROM PUBLIC;
'@

function Get-SchoolSql([string]$Code, [string]$Baseline, [string]$SessionId, [string]$UserLabel) {
    return @"
CREATE TABLE school_identity (key text PRIMARY KEY, value text NOT NULL);
CREATE TABLE rehearsal_rows (id integer PRIMARY KEY, phase text NOT NULL, marker text NOT NULL);
CREATE TABLE server_sessions (
    session_id uuid PRIMARY KEY,
    user_label text NOT NULL,
    access_generation bigint NOT NULL CHECK (access_generation >= 1)
);
INSERT INTO school_identity(key, value) VALUES ('school_code', '$Code');
INSERT INTO rehearsal_rows(id, phase, marker) VALUES (1, 'baseline', '$Baseline');
INSERT INTO server_sessions(session_id, user_label, access_generation) VALUES ('$SessionId', '$UserLabel', 1);
"@
}

function Invoke-Run {
    if ($ConfirmSyntheticLab -cne $script:SyntheticConfirmation) {
        Fail-Usage "Mode Run requires -ConfirmSyntheticLab '$($script:SyntheticConfirmation)'."
    }
    if ([string]::IsNullOrWhiteSpace($ReportPath) -or -not [System.IO.Path]::IsPathRooted($ReportPath)) {
        Fail-Usage '-ReportPath must be an absolute path outside the lab.'
    }
    $reportFull = [System.IO.Path]::GetFullPath($ReportPath)
    foreach ($name in @('PGHOST', 'PGHOSTADDR', 'PGPORT', 'PGDATABASE', 'PGUSER', 'PGPASSWORD', 'PGSERVICE', 'PGPASSFILE', 'PGSERVICEFILE')) {
        $script:SavedEnv[$name] = [Environment]::GetEnvironmentVariable($name)
        Remove-Item -Path "Env:$name" -ErrorAction SilentlyContinue
    }

    $toolDir = Resolve-PgBin
    $ageDir = Resolve-AgeBin
    $initdb = Join-Path $toolDir 'initdb.exe'
    $postgres = Join-Path $toolDir 'postgres.exe'
    foreach ($exe in @('initdb.exe', 'postgres.exe', 'pg_ctl.exe', 'psql.exe', 'pg_isready.exe', 'pg_dump.exe', 'pg_restore.exe', 'pg_basebackup.exe', 'pg_verifybackup.exe')) {
        if (-not (Test-Path -LiteralPath (Join-Path $toolDir $exe) -PathType Leaf)) { throw "Missing $exe" }
    }
    $initVersion = (Invoke-Process -File $initdb -Arguments @('--version') -Stdin $null -TimeoutSec 30).Out
    $serverVersion = (Invoke-Process -File $postgres -Arguments @('--version') -Stdin $null -TimeoutSec 30).Out
    if ($initVersion -notmatch '\b19\.' -or $serverVersion -notmatch '\b19\.') {
        throw "This rehearsal requires PostgreSQL 19. initdb='$initVersion' postgres='$serverVersion'"
    }
    $ageVersion = (Invoke-Process -File (Join-Path $ageDir 'age.exe') -Arguments @('--version') -Stdin $null -TimeoutSec 30).Out
    $binaryBefore = [ordered]@{ initdb = (Get-Sha256 $initdb); postgres = (Get-Sha256 $postgres) }

    if ([string]::IsNullOrWhiteSpace($LabRoot)) {
        $script:LabRoot = Join-Path (Get-OpsRootPath) ('pencil2-recovery-rehearsal-' + [guid]::NewGuid().ToString('N').Substring(0, 12))
    }
    else {
        if (-not [System.IO.Path]::IsPathRooted($LabRoot)) { Fail-Usage '-LabRoot must be absolute.' }
        $script:LabRoot = [System.IO.Path]::GetFullPath($LabRoot)
    }
    $root = $script:LabRoot
    $ops = Get-OpsRootPath
    if (-not $root.StartsWith($ops + '\', [System.StringComparison]::OrdinalIgnoreCase) -or [string]::Equals($root, $ops, [System.StringComparison]::OrdinalIgnoreCase)) {
        Fail-Usage '-LabRoot must be a dedicated directory under the operations root.'
    }
    if ($reportFull.StartsWith($root + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        Fail-Usage '-ReportPath must not be inside the lab directory.'
    }
    if (Test-Path -LiteralPath $root) { throw "Lab path already exists: $root" }

    $adminPassword = New-LabSecret
    $routerPassword = New-LabSecret
    $passwordA = New-LabSecret
    $passwordB = New-LabSecret
    $env:PGPASSWORD = $adminPassword
    $sourcePort = Get-FreeLoopbackPort
    $restorePort = Get-FreeLoopbackPort
    $started = [DateTimeOffset]::UtcNow
    $script:Report = [ordered]@{
        schema                 = 'pencil2.recovery-rehearsal.v1'
        generatedAtUtc         = $null
        startedAtUtc           = $started.ToString('o')
        status                 = 'failed'
        simulationOnly         = $true
        acceptedForOperations  = $false
        d03Judged              = $false
        decisionsSigned        = $false
        loopbackOnly           = $true
        authMode               = 'scram-sha-256'
        postgresVersion        = $serverVersion
        ageVersion             = $ageVersion
        sourcePort             = $sourcePort
        restorePort            = $restorePort
        labRoot                = $root
        labDeleted             = $false
        tools                  = [ordered]@{
            pgDump          = $true
            pgRestore       = $true
            pgBasebackup    = $true
            pgVerifybackup  = $true
            walArchiveCheck = $true
            checkWalChain   = $true
            age             = $true
            backupSh        = $false
            backupShReason  = 'backup.sh uses docker compose and the deploy environment, so it was not executed against this private cluster.'
        }
        checks                 = [ordered]@{}
        timingsMs              = [ordered]@{}
        alarms                 = [ordered]@{}
        limits                 = [ordered]@{
            fullSchoolSchema              = $false
            httpLogin                     = $false
            offHostMoroccoCopy            = $false
            plannedMaintenanceMeasured    = $false
            authorizationCutoffMeasured   = $false
            productionDataTouched         = $false
            note                          = 'Lab subset only: registry.tenants, registry.routing, rehearsal rows, sessions, and synthetic files. Login is a SQL role connection, not an HTTP session.'
        }
        proposedLimits         = [ordered]@{
            rpoSeconds          = $script:ProposedRpoSeconds
            schoolRtoSeconds    = $script:ProposedSchoolRtoSeconds
            registryRtoSeconds  = $script:ProposedRegistryRtoSeconds
            signed              = $false
        }
    }
    Write-Output "REHEARSAL lab=$root sourcePort=$sourcePort restorePort=$restorePort"

    New-Item -ItemType Directory -Path $root -Force | Out-Null
    Save-Utf8 (Join-Path $root $script:MarkerName) "$($script:MarkerPrefix), created $($started.ToString('o'))`n"
    $sourceData = Join-Path $root 'source-data'
    $archiveDir = Join-Path $root 'wal-archive'
    $storage = Join-Path $root 'storage'
    $helpers = Write-Helpers (Join-Path $root 'helpers')
    $pwfile = Join-Path $root '.pwfile.tmp'
    $initWatch = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        Save-Utf8 $pwfile $adminPassword
        $init = Invoke-Process -File $initdb -Arguments @(
            '-D', $sourceData, '-U', $script:AdminUser, '--encoding=UTF8', '--locale=C', '--data-checksums',
            '--auth-host=scram-sha-256', '--auth-local=trust', '--pwfile', $pwfile) -Stdin $null -TimeoutSec 120
        if ($init.Exit -ne 0) { throw "initdb failed. $(Redact $init.Err)" }
    }
    finally {
        if (Test-Path -LiteralPath $pwfile) { Remove-Item -LiteralPath $pwfile -Force }
    }
    $archiveHelper = $helpers.Archive.Replace('\', '/')
    $archiveSlash = $archiveDir.Replace('\', '/')
    Add-Content -LiteralPath (Join-Path $sourceData 'postgresql.conf') -Encoding utf8 -Value @(
        '',
        '# BEGIN pencil2-recovery-rehearsal source',
        'wal_level = replica',
        'archive_mode = on',
        "archive_command = 'call `"$archiveHelper`" `"%p`" `"%f`" `"$archiveSlash`"'",
        "listen_addresses = '127.0.0.1'",
        "port = $sourcePort",
        'max_wal_senders = 10',
        'log_statement = none',
        'log_min_duration_statement = -1',
        '# END pencil2-recovery-rehearsal source'
    )
    Start-LabPostgres $toolDir $sourceData (Join-Path $root 'logs\source.log')
    Wait-Ready $toolDir $sourcePort
    $initWatch.Stop()
    $script:Report.timingsMs['initMs'] = [long]$initWatch.ElapsedMilliseconds
    Write-Output "PHASE init $($script:Report.timingsMs['initMs'])ms"

    $seedWatch = [System.Diagnostics.Stopwatch]::StartNew()
    foreach ($database in @($script:DbRegistry, $script:DbSchoolA, $script:DbSchoolB)) {
        $null = Assert-Sql $toolDir $sourcePort 'postgres' "CREATE DATABASE $database"
        $null = Assert-Sql $toolDir $sourcePort 'postgres' "REVOKE CONNECT ON DATABASE $database FROM PUBLIC"
    }
    $null = Assert-Sql $toolDir $sourcePort $script:DbRegistry $script:RegistrySql
    $null = Assert-Sql $toolDir $sourcePort $script:DbRegistry @"
INSERT INTO registry.tenants (
    tenant_id, login_code_normalized, tenant_kind, school_code_normalized, school_code_verified_at,
    display_name, status, cluster_id, database_name, credential_ref, schema_version, verified_at, access_generation)
VALUES
    ('$($script:TenantA)', 'LAB-A', 'Demo', 'LABCODEA', now(), 'Synthetic Lab A', 'Active', 'lab-cluster', '$($script:DbSchoolA)', 'lab-ref-a', 'rehearsal-subset', now(), 1),
    ('$($script:TenantB)', 'LAB-B', 'Demo', 'LABCODEB', now(), 'Synthetic Lab B', 'Active', 'lab-cluster', '$($script:DbSchoolB)', 'lab-ref-b', 'rehearsal-subset', now(), 1);
"@
    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolA (Get-SchoolSql 'LABCODEA' 'school-a-baseline' $script:SessionA 'synthetic-a')
    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolB (Get-SchoolSql 'LABCODEB' 'school-b-baseline' $script:SessionB 'synthetic-b')
    $null = Assert-Sql $toolDir $sourcePort 'postgres' @"
CREATE ROLE $($script:RouterRole) LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD $(Format-SqlLiteral $routerPassword);
CREATE ROLE $($script:RoleA) LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD $(Format-SqlLiteral $passwordA);
CREATE ROLE $($script:RoleB) LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD $(Format-SqlLiteral $passwordB);
GRANT CONNECT ON DATABASE $($script:DbRegistry) TO $($script:RouterRole);
GRANT CONNECT ON DATABASE $($script:DbSchoolA) TO $($script:RoleA);
GRANT CONNECT ON DATABASE $($script:DbSchoolB) TO $($script:RoleB);
"@
    $null = Assert-Sql $toolDir $sourcePort $script:DbRegistry "GRANT USAGE ON SCHEMA registry TO $($script:RouterRole); GRANT SELECT ON registry.routing TO $($script:RouterRole);"
    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "GRANT USAGE ON SCHEMA public TO $($script:RoleA); GRANT SELECT, INSERT ON school_identity, rehearsal_rows, server_sessions TO $($script:RoleA);"
    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolB "GRANT USAGE ON SCHEMA public TO $($script:RoleB); GRANT SELECT, INSERT ON school_identity, rehearsal_rows, server_sessions TO $($script:RoleB);"

    $readA = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "SELECT marker FROM rehearsal_rows WHERE id = 1" -Scalar -User $script:RoleA -Password $passwordA
    if ($readA -ne 'school-a-baseline') { throw "School A role could not read its baseline marker ('$readA')." }
    Assert-Denied $toolDir $sourcePort $script:DbSchoolB 'SELECT 1' $script:RoleA $passwordA 'School A connection to school B'
    Assert-Denied $toolDir $sourcePort $script:DbRegistry 'SELECT 1' $script:RoleB $passwordB 'School B connection to the registry'
    Assert-Denied $toolDir $sourcePort $script:DbRegistry 'SELECT count(*) FROM registry.tenants' $script:RouterRole $routerPassword 'Router select on registry.tenants'
    $routed = Assert-Sql $toolDir $sourcePort $script:DbRegistry "SELECT database_name || '|' || school_code_normalized FROM registry.routing WHERE login_code_normalized = 'LAB-B'" -Scalar -User $script:RouterRole -Password $routerPassword
    if ($routed -ne "$($script:DbSchoolB)|LABCODEB") { throw "Router destination read mismatch ('$routed')." }
    $script:Report.checks['isolationBeforeBackup'] = $true

    $fileA = Join-Path $storage "$($script:TenantA)\permanent\before.txt"
    $fileB = Join-Path $storage "$($script:TenantB)\permanent\before.txt"
    $fileR = Join-Path $storage 'registry\permanent\before.txt'
    $transient = Join-Path $storage "$($script:TenantA)\staged-uploads\transient.txt"
    Save-Utf8 $fileA "synthetic-before-a`n"
    Save-Utf8 $fileB "synthetic-before-b`n"
    Save-Utf8 $fileR "synthetic-before-registry`n"
    Save-Utf8 $transient "synthetic-transient-excluded`n"
    $seedWatch.Stop()
    $script:Report.timingsMs['seedMs'] = [long]$seedWatch.ElapsedMilliseconds
    Write-Output "PHASE seed $($script:Report.timingsMs['seedMs'])ms"

    $null = Assert-Sql $toolDir $sourcePort 'postgres' 'CHECKPOINT'
    $null = Switch-Wal $toolDir $sourcePort $archiveDir
    $backupDir = Join-Path $root 'base-backup'
    $backupWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $base = Invoke-Process -File (Join-Path $toolDir 'pg_basebackup.exe') -Arguments @(
        '-h', '127.0.0.1', '-p', [string]$sourcePort, '-U', $script:AdminUser, '-D', $backupDir,
        '-F', 'plain', '--manifest-checksums=SHA256', '--checkpoint=fast', '-w') -Stdin $null -TimeoutSec 180
    if ($base.Exit -ne 0) { throw "pg_basebackup failed. $(Redact $base.Err)" }
    $backupWatch.Stop()
    $verifyWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $verify = Invoke-Process -File (Join-Path $toolDir 'pg_verifybackup.exe') -Arguments @($backupDir) -Stdin $null -TimeoutSec 120
    $verifyWatch.Stop()
    $script:Report.timingsMs['baseBackupMs'] = [long]$backupWatch.ElapsedMilliseconds
    $script:Report.timingsMs['pgVerifyBackupMs'] = [long]$verifyWatch.ElapsedMilliseconds
    $script:Report.checks['pgVerifyBackupExit'] = $verify.Exit
    if ($verify.Exit -ne 0) { throw "pg_verifybackup failed. $(Redact $verify.Err)" }
    Write-Output "PHASE base-backup $($script:Report.timingsMs['baseBackupMs'])ms verify $($script:Report.timingsMs['pgVerifyBackupMs'])ms"

    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "INSERT INTO rehearsal_rows(id, phase, marker) VALUES (101, 'before-target', 'school-a-before')"
    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolB "INSERT INTO rehearsal_rows(id, phase, marker) VALUES (101, 'before-target', 'school-b-before')"
    $null = Assert-Sql $toolDir $sourcePort $script:DbRegistry @"
INSERT INTO registry.audit_events(operation_id, tenant_id, actor, action, reason, outcome)
VALUES ('33333333-3333-4333-8333-333333333333', '$($script:TenantB)', 'rehearsal', 'marker', 'synthetic', 'before');
"@
    Start-Sleep -Seconds 1
    $targetText = Assert-Sql $toolDir $sourcePort 'postgres' "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US') || '+00'" -Scalar
    $targetTime = [DateTimeOffset]::Parse($targetText, [System.Globalization.CultureInfo]::InvariantCulture)
    $null = Assert-Sql $toolDir $sourcePort 'postgres' 'CHECKPOINT'
    $null = Switch-Wal $toolDir $sourcePort $archiveDir

    $snapshot = Join-Path $root 'storage-at-target'
    Copy-PermanentTree $storage $snapshot
    $manifestPath = Join-Path $root 'reports\files-at-target.json'
    $manifestRun = Invoke-Sibling 'wal-archive-check.ps1' @('-Mode', 'CreateManifest', '-BaseDir', $snapshot, '-ManifestPath', $manifestPath)
    if ($manifestRun.Exit -ne 0) { throw "CreateManifest failed. $(Redact $manifestRun.Err)" }
    $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    $manifestPaths = @($manifest.files | ForEach-Object { [string]$_.path })
    if (@($manifestPaths | Where-Object { $_ -like '*staged-uploads*' -or $_ -like '*after.txt*' }).Count -gt 0) {
        throw 'Target file manifest includes a transient or post-target file.'
    }
    if (-not (Test-Path -LiteralPath $transient -PathType Leaf)) { throw 'Transient file is missing from live storage.' }
    $script:Report.checks['transientFileExcluded'] = $true
    $script:Report.checks['targetFileCount'] = $manifestPaths.Count

    $dumpDir = Join-Path $root 'dumps'
    $keyDir = Join-Path $root '.age-run'
    New-Item -ItemType Directory -Path $dumpDir, $keyDir -Force | Out-Null
    $keyFile = Join-Path $keyDir 'key.txt'
    $keygen = Invoke-Process -File (Join-Path $ageDir 'age-keygen.exe') -Arguments @('-o', $keyFile) -Stdin $null
    if ($keygen.Exit -ne 0 -or -not (Test-Path -LiteralPath $keyFile)) { throw 'age-keygen failed.' }
    $script:Secrets.Add((Get-Content -Raw -LiteralPath $keyFile).Trim()) | Out-Null
    $recipientResult = Invoke-Process -File (Join-Path $ageDir 'age-keygen.exe') -Arguments @('-y', $keyFile) -Stdin $null
    $recipient = $recipientResult.Out.Trim()
    if ($recipient -notmatch '^age1[0-9a-z]+$') { throw 'age-keygen did not yield an age1 recipient.' }
    $script:Secrets.Add($recipient) | Out-Null
    $dumpWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $archives = [ordered]@{}
    foreach ($database in @($script:DbRegistry, $script:DbSchoolA, $script:DbSchoolB)) {
        $plain = Join-Path $dumpDir "$database.dump"
        $dumped = Invoke-Process -File (Join-Path $toolDir 'pg_dump.exe') -Arguments @(
            '-h', '127.0.0.1', '-p', [string]$sourcePort, '-U', $script:AdminUser, '-d', $database,
            '-F', 'c', '-w', '-f', $plain) -Stdin $null -TimeoutSec 180
        if ($dumped.Exit -ne 0) { throw "pg_dump failed for $database. $(Redact $dumped.Err)" }
        $plainHash = Get-Sha256 $plain
        $archive = Join-Path $dumpDir "$database.dump.age"
        $archiveHash = Protect-Dump -AgeDir $ageDir -PlainPath $plain -ArchivePath $archive -KeyFile $keyFile -Recipient $recipient
        $archives[$database] = [ordered]@{ plainSha256 = $plainHash; archiveSha256 = $archiveHash; archiveBytes = (Get-Item -LiteralPath $archive).Length }
    }
    $dumpWatch.Stop()
    $script:Report.timingsMs['logicalDumpAndEncryptMs'] = [long]$dumpWatch.ElapsedMilliseconds
    $script:Report['archives'] = $archives
    $script:Report.checks['encryptionRoundTrip'] = $true
    Write-Output "PHASE logical-backup $($script:Report.timingsMs['logicalDumpAndEncryptMs'])ms"

    $offhost = Join-Path $root 'offhost-staging'
    New-Item -ItemType Directory -Path $offhost -Force | Out-Null
    foreach ($database in @($archives.Keys)) {
        Copy-Item -LiteralPath (Join-Path $dumpDir "$database.dump.age") -Destination $offhost -Force
        Copy-Item -LiteralPath (Join-Path $dumpDir "$database.dump.age.sha256") -Destination $offhost -Force
        $copied = Get-Sha256 (Join-Path $offhost "$database.dump.age")
        if ($copied -cne $archives[$database].archiveSha256) { throw "Local staging copy hash mismatch for $database" }
    }
    Copy-Item -LiteralPath $manifestPath -Destination $offhost -Force
    $script:Report.checks['localStagingCopyVerified'] = $true
    $script:Report.limits['offHostMoroccoCopy'] = $false
    $script:Report.limits['localStagingMeaning'] = 'offhost-staging is another directory on this same workstation. It is not a copy inside Morocco.'

    Start-Sleep -Seconds 1
    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "INSERT INTO rehearsal_rows(id, phase, marker) VALUES (102, 'after-target', 'school-a-after')"
    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolB "INSERT INTO rehearsal_rows(id, phase, marker) VALUES (102, 'after-target', 'school-b-after')"
    $null = Assert-Sql $toolDir $sourcePort $script:DbRegistry @"
INSERT INTO registry.audit_events(operation_id, tenant_id, actor, action, reason, outcome)
VALUES ('44444444-4444-4444-8444-444444444444', '$($script:TenantB)', 'rehearsal', 'marker', 'synthetic', 'after');
"@
    Save-Utf8 (Join-Path $storage "$($script:TenantB)\permanent\after.txt") "synthetic-after-b`n"
    Save-Utf8 (Join-Path $storage 'registry\permanent\after.txt') "synthetic-after-registry`n"
    Save-Utf8 (Join-Path $storage "$($script:TenantA)\permanent\continued.txt") "synthetic-a-continued`n"
    $faultAt = [DateTimeOffset]::UtcNow
    $null = Switch-Wal $toolDir $sourcePort $archiveDir
    $fingerprintAtTarget = Assert-Sql $toolDir $sourcePort $script:DbSchoolB "SELECT md5(coalesce(string_agg(id::text || ':' || marker, ',' ORDER BY id), '')) FROM rehearsal_rows WHERE id < 102" -Scalar
    $sourceFingerprintBeforeRollback = Assert-Sql $toolDir $sourcePort $script:DbSchoolB "SELECT md5(coalesce(string_agg(id::text || ':' || marker, ',' ORDER BY id), '')) FROM rehearsal_rows" -Scalar

    $walJson = Join-Path $root 'reports\wal-check.json'
    $walRun = Invoke-Sibling 'wal-archive-check.ps1' @(
        '-Mode', 'Check', '-PgBin', $toolDir, '-ArchiveDir', $archiveDir, '-JsonOutputPath', $walJson,
        '-FaultAtUtc', $faultAt.ToString('o'), '-MaxArchiveLagMinutes', '15', '-ManifestPath', $manifestPath,
        '-BaseDir', $snapshot, '-CheckLive', '-PgHost', '127.0.0.1', '-PgPort', [string]$sourcePort,
        '-PgUser', $script:AdminUser, '-PgDatabase', 'postgres')
    $walReport = Get-Content -Raw -LiteralPath $walJson | ConvertFrom-Json
    $script:Report.timingsMs['archiveLagSeconds'] = $walReport.archiveLagSeconds
    $script:Report.checks['walArchiveCheckExit'] = $walRun.Exit
    $script:Report.checks['walSegmentCount'] = $walReport.segmentCount
    if ($walRun.Exit -ne 0) { throw "wal-archive-check rejected the archive (exit $($walRun.Exit))." }

    $segment = [string]$walReport.latestSegment
    $segmentPath = Join-Path $archiveDir $segment
    $nowUtc = [DateTimeOffset]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
    $goodBundle = Join-Path $root 'integrity-good'
    New-IntegrityBundle $goodBundle $script:TenantB $fileB $segmentPath $segment $nowUtc
    $good = Invoke-ChainCheck $goodBundle (Join-Path $root 'integrity-state-good') $script:TenantB
    if ($good.Exit -ne 0 -or $good.Reason -ne 'ok') { throw "Expected a clean integrity check, got exit $($good.Exit) reason $($good.Reason)" }

    $missingBundle = Join-Path $root 'integrity-missing'
    Copy-Item -LiteralPath $goodBundle -Destination $missingBundle -Recurse -Force
    Remove-Item -LiteralPath (Join-Path $missingBundle 'files\before.txt') -Force
    $missing = Invoke-ChainCheck $missingBundle (Join-Path $root 'integrity-state-missing') $script:TenantB
    if ($missing.Exit -eq 0 -or $missing.Reason -ne 'permanent-file-missing') {
        throw "Missing-file alarm was not raised (exit $($missing.Exit) reason $($missing.Reason))."
    }

    $brokenBundle = Join-Path $root 'integrity-gap'
    New-Item -ItemType Directory -Path (Join-Path $brokenBundle 'files'), (Join-Path $brokenBundle 'wal') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $brokenBundle 'files\before.txt') -Encoding ascii -Value 'gap'
    $gapFile = Get-Item -LiteralPath (Join-Path $brokenBundle 'files\before.txt')
    $one = Join-Path $brokenBundle 'wal\000000010000000000000001'
    $three = Join-Path $brokenBundle 'wal\000000010000000000000003'
    Set-Content -LiteralPath $one -Encoding ascii -Value 'one'
    Set-Content -LiteralPath $three -Encoding ascii -Value 'three'
    $gapDoc = [ordered]@{
        schema = 1; tenantId = $script:TenantB; measuredAtUtc = $nowUtc
        files = @([ordered]@{ name = 'before.txt'; size = [long]$gapFile.Length; sha256 = (Get-Sha256 $gapFile.FullName) })
        wal = [ordered]@{
            firstSegment = '000000010000000000000001'; lastSegment = '000000010000000000000003'; lastRecoverableAtUtc = $nowUtc
            segments = @(
                [ordered]@{ name = '000000010000000000000001'; size = [long](Get-Item $one).Length; sha256 = (Get-Sha256 $one) },
                [ordered]@{ name = '000000010000000000000003'; size = [long](Get-Item $three).Length; sha256 = (Get-Sha256 $three) }
            )
            archiveStatus = @(
                [ordered]@{ name = '000000010000000000000001'; status = 'done' },
                [ordered]@{ name = '000000010000000000000003'; status = 'done' }
            )
        }
    }
    Save-Utf8 (Join-Path $brokenBundle 'integrity.json') (($gapDoc | ConvertTo-Json -Depth 6 -Compress) + "`n")
    $broken = Invoke-ChainCheck $brokenBundle (Join-Path $root 'integrity-state-gap') $script:TenantB
    if ($broken.Exit -eq 0 -or $broken.Reason -ne 'wal-chain-gap') {
        throw "Broken-chain alarm was not raised (exit $($broken.Exit) reason $($broken.Reason))."
    }

    $corruptCopy = Join-Path $offhost "$($script:DbSchoolB).dump.age.tampered"
    Copy-Item -LiteralPath (Join-Path $offhost "$($script:DbSchoolB).dump.age") -Destination $corruptCopy -Force
    $tamper = [System.IO.File]::Open($corruptCopy, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite)
    try {
        [void]$tamper.Seek([long]($tamper.Length / 2), [System.IO.SeekOrigin]::Begin)
        $tamperByte = $tamper.ReadByte()
        [void]$tamper.Seek(-1, [System.IO.SeekOrigin]::Current)
        $tamper.WriteByte([byte]($tamperByte -bxor 0xFF))
    }
    finally { $tamper.Dispose() }
    $schoolBSidecar = ((Get-Content -Raw -LiteralPath (Join-Path $offhost "$($script:DbSchoolB).dump.age.sha256")) -split '\s+' | Where-Object { $_ -ne '' })[0]
    $tamperedHash = Get-Sha256 $corruptCopy
    $schoolAIntact = (Get-Sha256 (Join-Path $offhost "$($script:DbSchoolA).dump.age")) -ceq $archives[$script:DbSchoolA].archiveSha256
    $registryIntact = (Get-Sha256 (Join-Path $offhost "$($script:DbRegistry).dump.age")) -ceq $archives[$script:DbRegistry].archiveSha256
    if (-not $schoolAIntact -or -not $registryIntact -or $tamperedHash -ceq $schoolBSidecar) {
        throw 'Single-target corruption did not leave the other archives intact.'
    }
    $script:Report.alarms = [ordered]@{
        missingFile       = $missing.Reason
        brokenChain       = $broken.Reason
        cleanBundle       = $good.Reason
        singleTarget      = 'school-b-encrypted-archive-fingerprint-mismatch'
        otherTargetsIntact = @($script:DbRegistry, $script:DbSchoolA)
        namedTenant       = $script:TenantB
    }
    $script:Report.checks['alarms'] = $true
    Write-Output 'PHASE alarms'

    $detectedAt = [DateTimeOffset]::UtcNow
    $restoredData = Join-Path $root 'restored-data'
    New-Item -ItemType Directory -Path $restoredData -Force | Out-Null
    Copy-Item -Path (Join-Path $backupDir '*') -Destination $restoredData -Recurse -Force
    foreach ($stale in @('postmaster.pid', 'postmaster.opts')) {
        $stalePath = Join-Path $restoredData $stale
        if (Test-Path -LiteralPath $stalePath) { Remove-Item -LiteralPath $stalePath -Force }
    }
    $restoreHelper = $helpers.Restore.Replace('\', '/')
    Add-Content -LiteralPath (Join-Path $restoredData 'postgresql.conf') -Encoding utf8 -Value @(
        '',
        '# BEGIN pencil2-recovery-rehearsal restored',
        "port = $restorePort",
        "listen_addresses = '127.0.0.1'",
        'archive_mode = off',
        "restore_command = 'call `"$restoreHelper`" `"%p`" `"%f`" `"$archiveSlash`"'",
        "recovery_target_time = '$targetText'",
        "recovery_target_action = 'promote'",
        'recovery_target_inclusive = on',
        'hot_standby = on',
        '# END pencil2-recovery-rehearsal restored'
    )
    Save-Utf8 (Join-Path $restoredData 'recovery.signal') ''
    $sourceSystem = Assert-Sql $toolDir $sourcePort 'postgres' 'SELECT system_identifier::text FROM pg_control_system()' -Scalar
    $restoreWatch = [System.Diagnostics.Stopwatch]::StartNew()
    Start-LabPostgres $toolDir $restoredData (Join-Path $root 'logs\restored.log')
    $sourceProbes = 0
    $promoted = $false
    for ($attempt = 1; $attempt -le 90; $attempt++) {
        $probe = Invoke-Psql -ToolDir $toolDir -Port $sourcePort -Database $script:DbSchoolA -Sql 'SELECT count(*) FROM rehearsal_rows' -Scalar
        if ($probe.Exit -eq 0) { $sourceProbes++ }
        $recovery = Invoke-Psql -ToolDir $toolDir -Port $restorePort -Database 'postgres' -Sql 'SELECT pg_is_in_recovery()' -Scalar
        if ($recovery.Exit -eq 0 -and $recovery.Out -eq 'f') { $promoted = $true; break }
        Start-Sleep -Seconds 2
    }
    if (-not $promoted) { throw 'Restored cluster did not promote within 180 seconds.' }
    $restoreWatch.Stop()
    if ($sourceProbes -lt 1) { throw 'School A on the source cluster did not answer during restore.' }
    $restoredSystem = Assert-Sql $toolDir $restorePort 'postgres' 'SELECT system_identifier::text FROM pg_control_system()' -Scalar
    if ($restoredSystem -ne $sourceSystem) { throw 'Restored cluster system_identifier does not match the source.' }
    $script:Report.timingsMs['restoreUntilReadyMs'] = [long]$restoreWatch.ElapsedMilliseconds
    Write-Output "PHASE pitr-ready $($script:Report.timingsMs['restoreUntilReadyMs'])ms probes=$sourceProbes"
    $script:Report.checks['sourceAvailableDuringRestore'] = $true
    $script:Report.checks['clusterIdentityMatch'] = $true
    $script:Report.checks['sourceProbesDuringRestore'] = $sourceProbes

    $schoolWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $login = Assert-Sql $toolDir $restorePort $script:DbSchoolB 'SELECT 1' -Scalar -User $script:RoleB -Password $passwordB
    if ($login -ne '1') { throw 'Restored school B role login failed.' }
    $before = Assert-Sql $toolDir $restorePort $script:DbSchoolB "SELECT marker FROM rehearsal_rows WHERE id = 101" -Scalar
    $after = Assert-Sql $toolDir $restorePort $script:DbSchoolB "SELECT count(*) FROM rehearsal_rows WHERE id = 102" -Scalar
    if ($before -ne 'school-b-before' -or $after -ne '0') { throw "Restored school B content mismatch (before='$before', afterCount='$after')." }
    $restoredFingerprint = Assert-Sql $toolDir $restorePort $script:DbSchoolB "SELECT md5(coalesce(string_agg(id::text || ':' || marker, ',' ORDER BY id), '')) FROM rehearsal_rows" -Scalar
    if ($restoredFingerprint -ne $fingerprintAtTarget) { throw 'Restored school B fingerprint does not match the target-time fingerprint.' }
    $null = Assert-Sql $toolDir $restorePort $script:DbSchoolB "INSERT INTO rehearsal_rows(id, phase, marker) VALUES (201, 'post-restore', 'restored-b-write')" -User $script:RoleB -Password $passwordB
    $written = Assert-Sql $toolDir $restorePort $script:DbSchoolB "SELECT marker FROM rehearsal_rows WHERE id = 201" -Scalar -User $script:RoleB -Password $passwordB
    if ($written -ne 'restored-b-write') { throw 'Post-restore write on school B was not readable.' }
    $schoolWatch.Stop()
    $schoolVerifiedAt = [DateTimeOffset]::UtcNow
    $script:Report.timingsMs['schoolLoginReadWriteMatchMs'] = [long]$schoolWatch.ElapsedMilliseconds

    $sourceAfter = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "SELECT marker FROM rehearsal_rows WHERE id = 102" -Scalar
    if ($sourceAfter -ne 'school-a-after') { throw 'Source school A lost its post-target row.' }
    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "INSERT INTO rehearsal_rows(id, phase, marker) VALUES (103, 'continued', 'school-a-during-restore')" -User $script:RoleA -Password $passwordA
    $script:Report.checks['schoolAContinued'] = $true

    $registryWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $registryAfter = Assert-Sql $toolDir $restorePort $script:DbRegistry "SELECT count(*) FROM registry.audit_events WHERE outcome = 'after'" -Scalar
    $registryBefore = Assert-Sql $toolDir $restorePort $script:DbRegistry "SELECT count(*) FROM registry.audit_events WHERE outcome = 'before'" -Scalar
    if ($registryAfter -ne '0' -or $registryBefore -ne '1') { throw "Restored registry audit mismatch (before=$registryBefore, after=$registryAfter)." }
    $generationBefore = Assert-Sql $toolDir $restorePort $script:DbRegistry "SELECT access_generation::text FROM registry.tenants WHERE login_code_normalized = 'LAB-B'" -Scalar
    $sessionGeneration = Assert-Sql $toolDir $restorePort $script:DbSchoolB "SELECT access_generation::text FROM server_sessions WHERE session_id = '$($script:SessionB)'" -Scalar
    if ($generationBefore -ne '1' -or $sessionGeneration -ne '1') { throw 'Expected generation 1 on the restored registry and school B session.' }
    $null = Assert-Sql $toolDir $restorePort $script:DbRegistry "UPDATE registry.tenants SET access_generation = access_generation + 1 WHERE login_code_normalized = 'LAB-B'"
    $generationBumped = Assert-Sql $toolDir $restorePort $script:DbRegistry "SELECT access_generation::text FROM registry.tenants WHERE login_code_normalized = 'LAB-B'" -Scalar
    $oldSessionValid = ($generationBumped -eq $sessionGeneration)
    if ($oldSessionValid -or $generationBumped -ne '2') { throw 'Previous school B session was still valid after the generation bump.' }
    $null = Assert-Sql $toolDir $restorePort $script:DbSchoolB "INSERT INTO server_sessions(session_id, user_label, access_generation) VALUES ('cccccccc-cccc-4ccc-8ccc-cccccccccccc', 'synthetic-b-new', $generationBumped)" -User $script:RoleB -Password $passwordB
    $newGeneration = Assert-Sql $toolDir $restorePort $script:DbSchoolB "SELECT access_generation::text FROM server_sessions WHERE session_id = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc'" -Scalar
    $statusBeforeSuspend = Assert-Sql $toolDir $restorePort $script:DbRegistry "SELECT status FROM registry.tenants WHERE login_code_normalized = 'LAB-B'" -Scalar
    if ($statusBeforeSuspend -ne 'Active' -or $newGeneration -ne $generationBumped) { throw 'New school B session was not accepted while the tenant was active.' }
    $null = Assert-Sql $toolDir $restorePort $script:DbRegistry "UPDATE registry.tenants SET status = 'Suspended' WHERE login_code_normalized = 'LAB-B'"
    $suspended = Assert-Sql $toolDir $restorePort $script:DbRegistry "SELECT status || '|' || access_generation::text FROM registry.tenants WHERE login_code_normalized = 'LAB-B'" -Scalar
    $generationA = Assert-Sql $toolDir $restorePort $script:DbRegistry "SELECT status || '|' || access_generation::text FROM registry.tenants WHERE login_code_normalized = 'LAB-A'" -Scalar
    if ($suspended -ne 'Suspended|3' -or $generationA -ne 'Active|1') { throw "Suspension result was '$suspended' and school A was '$generationA'." }
    $decrease = Invoke-Psql -ToolDir $toolDir -Port $restorePort -Database $script:DbRegistry -Sql "UPDATE registry.tenants SET access_generation = access_generation - 1 WHERE login_code_normalized = 'LAB-A'"
    if ($decrease.Exit -eq 0 -or $decrease.Err -notmatch 'cannot decrease') { throw 'Decreasing access_generation was not rejected.' }
    $sourceStillActive = Assert-Sql $toolDir $sourcePort $script:DbRegistry "SELECT status || '|' || access_generation::text FROM registry.tenants WHERE login_code_normalized = 'LAB-B'" -Scalar
    if ($sourceStillActive -ne 'Active|1') { throw "Source registry for school B changed ($sourceStillActive)." }
    $registryWatch.Stop()
    $registryVerifiedAt = [DateTimeOffset]::UtcNow
    $script:Report.timingsMs['registryInvalidationAndSuspendMs'] = [long]$registryWatch.ElapsedMilliseconds
    $script:Report.checks['previousSessionRejected'] = $true
    $script:Report.checks['newSessionAcceptedWhileActive'] = $true
    $script:Report.checks['suspendedSessionRejected'] = $true
    $script:Report.checks['schoolAGenerationUnchanged'] = $true
    $script:Report.checks['sourceRegistryUnchanged'] = $true

    $logicalWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $decryptedB = Join-Path $dumpDir "$($script:DbSchoolB).decrypted.dump"
    $decryptedR = Join-Path $dumpDir "$($script:DbRegistry).decrypted.dump"
    foreach ($pair in @(
            @{ Archive = "$($script:DbSchoolB).dump.age"; Out = $decryptedB; Expected = $archives[$script:DbSchoolB].plainSha256 },
            @{ Archive = "$($script:DbRegistry).dump.age"; Out = $decryptedR; Expected = $archives[$script:DbRegistry].plainSha256 })) {
        $decrypt = Invoke-Process -File (Join-Path $ageDir 'age.exe') -Arguments @('-d', '-i', $keyFile, '-o', $pair.Out, (Join-Path $dumpDir $pair.Archive)) -Stdin $null
        if ($decrypt.Exit -ne 0) { throw 'age decryption failed for a genuine archive.' }
        if ((Get-Sha256 $pair.Out) -cne $pair.Expected) { throw 'Decrypted dump hash does not match the original pg_dump.' }
    }
    $null = Assert-Sql $toolDir $sourcePort 'postgres' "CREATE DATABASE $($script:DbSchoolBRecovered)"
    $null = Assert-Sql $toolDir $sourcePort 'postgres' "CREATE DATABASE $($script:DbRegistryRecovered)"
    $restoreB = Invoke-Process -File (Join-Path $toolDir 'pg_restore.exe') -Arguments @(
        '-h', '127.0.0.1', '-p', [string]$sourcePort, '-U', $script:AdminUser, '-d', $script:DbSchoolBRecovered,
        '-w', '--no-owner', '--no-privileges', '--exit-on-error', $decryptedB) -Stdin $null -TimeoutSec 180
    if ($restoreB.Exit -ne 0) { throw "pg_restore of school B failed. $(Redact $restoreB.Err)" }
    $restoreR = Invoke-Process -File (Join-Path $toolDir 'pg_restore.exe') -Arguments @(
        '-h', '127.0.0.1', '-p', [string]$sourcePort, '-U', $script:AdminUser, '-d', $script:DbRegistryRecovered,
        '-w', '--no-owner', '--no-privileges', '--exit-on-error', $decryptedR) -Stdin $null -TimeoutSec 180
    if ($restoreR.Exit -ne 0) { throw "pg_restore of the registry failed. $(Redact $restoreR.Err)" }
    $logicalFingerprint = Assert-Sql $toolDir $sourcePort $script:DbSchoolBRecovered "SELECT md5(coalesce(string_agg(id::text || ':' || marker, ',' ORDER BY id), '')) FROM rehearsal_rows" -Scalar
    $logicalAfter = Assert-Sql $toolDir $sourcePort $script:DbSchoolBRecovered "SELECT count(*) FROM rehearsal_rows WHERE id = 102" -Scalar
    $logicalRegistryAfter = Assert-Sql $toolDir $sourcePort $script:DbRegistryRecovered "SELECT count(*) FROM registry.audit_events WHERE outcome = 'after'" -Scalar
    if ($logicalFingerprint -ne $fingerprintAtTarget -or $logicalAfter -ne '0' -or $logicalRegistryAfter -ne '0') {
        throw 'Logical restore content does not match the target-time dumps.'
    }
    $logicalWatch.Stop()
    $script:Report.timingsMs['logicalRestoreMs'] = [long]$logicalWatch.ElapsedMilliseconds
    $script:Report.checks['logicalRestoreMatch'] = $true
    Write-Output "PHASE logical-restore $($script:Report.timingsMs['logicalRestoreMs'])ms"

    $liveDestination = Assert-Sql $toolDir $sourcePort $script:DbRegistry "SELECT database_name || '|' || school_code_normalized FROM registry.routing WHERE login_code_normalized = 'LAB-B'" -Scalar
    $recoveredIdentity = Assert-Sql $toolDir $sourcePort $script:DbSchoolBRecovered "SELECT value FROM school_identity WHERE key = 'school_code'" -Scalar
    $liveIdentityA = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "SELECT value FROM school_identity WHERE key = 'school_code'" -Scalar
    $swapped = ($liveDestination.Split('|')[1] -eq $liveIdentityA)
    $retarget = ($liveDestination.Split('|')[0] -eq $script:DbSchoolBRecovered)
    if ($swapped -or $retarget -or $recoveredIdentity -ne 'LABCODEB' -or $liveDestination -ne "$($script:DbSchoolB)|LABCODEB") {
        throw 'Destination check failed to keep school B pointed at its original database.'
    }
    $script:Report.checks['destinationMatch'] = $true
    $script:Report.checks['swappedSchoolCodeRefused'] = (-not $swapped)
    $script:Report.checks['recoveredDatabaseNotRetargeted'] = (-not $retarget)

    $recoveredFiles = Join-Path $root 'files-recovered'
    Copy-PermanentTree $snapshot $recoveredFiles
    $recoveredManifest = Join-Path $root 'reports\files-recovered-check.json'
    $fileCheck = Invoke-Sibling 'wal-archive-check.ps1' @(
        '-Mode', 'Check', '-ArchiveDir', $archiveDir, '-ManifestPath', $manifestPath, '-BaseDir', $recoveredFiles,
        '-JsonOutputPath', $recoveredManifest, '-FaultAtUtc', $faultAt.ToString('o'), '-PgBin', $toolDir)
    if ($fileCheck.Exit -ne 0) { throw 'Recovered file manifest did not match the target snapshot.' }
    $continuedLive = Test-Path -LiteralPath (Join-Path $storage "$($script:TenantA)\permanent\continued.txt") -PathType Leaf
    $afterInSnapshot = Test-Path -LiteralPath (Join-Path $recoveredFiles "$($script:TenantB)\permanent\after.txt") -PathType Leaf
    if (-not $continuedLive -or $afterInSnapshot) { throw 'File rollback snapshot did not preserve live school A and exclude school B post-target files.' }
    $script:Report.checks['fileSnapshotMatch'] = $true
    $script:Report.checks['liveSchoolAFileKept'] = $true

    Assert-Denied $toolDir $sourcePort $script:DbSchoolB 'SELECT 1' $script:RoleA $passwordA 'School A connection to school B after restore'
    $script:Report.checks['isolationAfterRestore'] = $true

    $rollbackWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $null = Assert-Sql $toolDir $sourcePort 'postgres' "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname IN ('$($script:DbSchoolBRecovered)', '$($script:DbRegistryRecovered)') AND pid <> pg_backend_pid()"
    $null = Assert-Sql $toolDir $sourcePort 'postgres' "DROP DATABASE $($script:DbSchoolBRecovered)"
    $null = Assert-Sql $toolDir $sourcePort 'postgres' "DROP DATABASE $($script:DbRegistryRecovered)"
    $null = Stop-OwnedCluster $toolDir $restoredData $root
    $sourceFingerprintAfter = Assert-Sql $toolDir $sourcePort $script:DbSchoolB "SELECT md5(coalesce(string_agg(id::text || ':' || marker, ',' ORDER BY id), '')) FROM rehearsal_rows" -Scalar
    $sourceAStill = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "SELECT marker FROM rehearsal_rows WHERE id = 103" -Scalar
    if ($sourceFingerprintAfter -ne $sourceFingerprintBeforeRollback -or $sourceAStill -ne 'school-a-during-restore') {
        throw 'Rollback changed the surviving source databases.'
    }
    $null = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "INSERT INTO rehearsal_rows(id, phase, marker) VALUES (104, 'after-rollback', 'school-a-after-rollback')" -User $script:RoleA -Password $passwordA
    $afterRollback = Assert-Sql $toolDir $sourcePort $script:DbSchoolA "SELECT marker FROM rehearsal_rows WHERE id = 104" -Scalar
    if ($afterRollback -ne 'school-a-after-rollback') { throw 'School A did not accept a write after rollback.' }
    $rollbackWatch.Stop()
    $script:Report.timingsMs['rollbackMs'] = [long]$rollbackWatch.ElapsedMilliseconds
    $script:Report.checks['rollbackLeftSourceIntact'] = $true
    Write-Output "PHASE rollback $($script:Report.timingsMs['rollbackMs'])ms"

    $rpoSeconds = [long][Math]::Round(($faultAt - $targetTime).TotalSeconds)
    if ($rpoSeconds -lt 0) { $rpoSeconds = 0 }
    $schoolRto = [long][Math]::Round(($schoolVerifiedAt - $detectedAt).TotalSeconds)
    $registryRto = [long][Math]::Round(($registryVerifiedAt - $detectedAt).TotalSeconds)
    $script:Report['measurement'] = [ordered]@{
        recoveryTargetUtc          = $targetTime.ToString('o')
        faultAtUtc                 = $faultAt.ToString('o')
        detectedAtUtc              = $detectedAt.ToString('o')
        schoolVerifiedAtUtc        = $schoolVerifiedAt.ToString('o')
        registryVerifiedAtUtc      = $registryVerifiedAt.ToString('o')
        rpoSeconds                 = $rpoSeconds
        schoolRtoSeconds           = $schoolRto
        registryRtoSeconds         = $registryRto
        rtoClockShared             = $true
        doNotAddSchoolAndRegistryRto = $true
        lostRows                   = 'school B and registry rows committed after the recovery target'
        keptRows                   = 'source school A post-target and post-restore rows'
    }
    $within = ($rpoSeconds -le $script:ProposedRpoSeconds) -and
        ($schoolRto -le $script:ProposedSchoolRtoSeconds) -and
        ($registryRto -le $script:ProposedRegistryRtoSeconds) -and
        ([long]$walReport.archiveLagSeconds -le $script:ProposedRpoSeconds)
    $script:Report['withinProposedTargets'] = $within
    $script:Report.checks['ageKeyDeleted'] = $false
    if (-not $within) { throw 'A measured value exceeded a proposed D03 lab limit. The report records the overrun.' }

    Remove-Item -LiteralPath $keyDir -Recurse -Force
    Remove-Item -LiteralPath $decryptedB, $decryptedR -Force -ErrorAction SilentlyContinue
    foreach ($database in @($archives.Keys)) {
        Remove-Item -LiteralPath (Join-Path $dumpDir "$database.dump") -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $keyFile) { throw 'Throwaway age key was not deleted.' }
    $script:Report.checks['ageKeyDeleted'] = $true
    $binaryAfter = [ordered]@{ initdb = (Get-Sha256 $initdb); postgres = (Get-Sha256 $postgres) }
    if ($binaryBefore.initdb -cne $binaryAfter.initdb -or $binaryBefore.postgres -cne $binaryAfter.postgres) {
        throw 'PostgreSQL binaries changed during the rehearsal.'
    }
    $script:Report['binarySha256Unchanged'] = $true
    $script:Report.status = 'ok'
}

function Write-ReportFile {
    if ($null -eq $script:Report) { return }
    $script:Report['generatedAtUtc'] = [DateTimeOffset]::UtcNow.ToString('o')
    $script:Report['failureMessage'] = $script:Failure
    $json = $script:Report | ConvertTo-Json -Depth 8
    $json = Redact $json
    if ([string]::IsNullOrWhiteSpace($ReportPath)) { return }
    Save-Utf8 ([System.IO.Path]::GetFullPath($ReportPath)) ($json + "`n")
}

if ($Mode -eq 'None') {
    Fail-Usage "Pass -Mode Run -ConfirmSyntheticLab '$($script:SyntheticConfirmation)' -ReportPath <absolute path> to run the synthetic rehearsal."
}
if ($Mode -eq 'Cleanup') {
    if ($ConfirmSyntheticLab -cne $script:SyntheticConfirmation -or $ConfirmDestructiveCleanup -cne $script:DestructiveConfirmation) {
        Fail-Usage "Cleanup requires both confirmation phrases and an owned -LabRoot."
    }
    if ([string]::IsNullOrWhiteSpace($LabRoot)) { Fail-Usage '-LabRoot is required for Cleanup.' }
    $toolDir = Resolve-PgBin
    Remove-OwnedLab $toolDir ([System.IO.Path]::GetFullPath($LabRoot))
    Write-Output "Deleted owned rehearsal lab."
    exit 0
}

$exitCode = 1
try {
    Invoke-Run
    $exitCode = 0
}
catch {
    $script:Failure = Redact $_.Exception.Message
    [Console]::Error.WriteLine("REHEARSAL FAILED: $($script:Failure)")
    $exitCode = 1
}
finally {
    $deleted = $false
    if (-not [string]::IsNullOrWhiteSpace($script:LabRoot) -and (Test-Path -LiteralPath $script:LabRoot) -and (Test-LabMarker $script:LabRoot)) {
        try {
            $toolDir = Resolve-PgBin
            if (-not $KeepLab) {
                Remove-OwnedLab $toolDir $script:LabRoot
                $deleted = -not (Test-Path -LiteralPath $script:LabRoot)
            }
            else {
                Stop-LabPostmasters $toolDir $script:LabRoot | Out-Null
            }
        }
        catch {
            $cleanupFailure = Redact $_.Exception.Message
            if ([string]::IsNullOrWhiteSpace($script:Failure)) { $script:Failure = $cleanupFailure }
            else { $script:Failure = "$($script:Failure) Cleanup: $cleanupFailure" }
            $exitCode = 1
            if ($null -ne $script:Report) { $script:Report.status = 'failed' }
        }
    }
    if ($null -ne $script:Report) { $script:Report.labDeleted = $deleted }
    try { Write-ReportFile } catch {
        [Console]::Error.WriteLine("REHEARSAL FAILED: could not write the report. $(Redact $_.Exception.Message)")
        $exitCode = 1
    }
    if ($script:SavedEnv.Count -gt 0) {
        foreach ($name in @($script:SavedEnv.Keys)) {
            $saved = $script:SavedEnv[$name]
            if ([string]::IsNullOrEmpty($saved)) { Remove-Item -Path "Env:$name" -ErrorAction SilentlyContinue }
            else { Set-Item -Path "Env:$name" -Value $saved }
        }
    }
}
if ($exitCode -eq 0) { Write-Output 'REHEARSAL OK' }
exit $exitCode
