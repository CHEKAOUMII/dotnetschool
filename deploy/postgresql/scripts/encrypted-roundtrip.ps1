#Requires -Version 7.0
<#
.SYNOPSIS
  Batch 11 / O04 (proof only): encrypted backup round-trip drill on Windows -
  pg_dump (custom format) of the synthetic source database, age encryption
  with a throwaway keypair, SHA-256 sidecar integrity check, rejection of a
  corrupted ciphertext copy, age decryption, pg_restore into the synthetic
  restored database, and an exact row comparison of public.probe.

.DESCRIPTION
  This script proves only the O04 encrypted-roundtrip mechanics on synthetic
  data. A passed run is NOT operational acceptance: it does not cover
  production targets, off-host/Morocco copies, retention, permanent files,
  sessions, or the proposed D03 operational targets.

  Contract (everything is prepared by the caller; this script creates no
  cluster and no database):
    -PgBin    Directory holding pg_dump.exe, pg_restore.exe and psql.exe.
    -AgeBin   Directory holding age.exe and age-keygen.exe.
    -LabRoot  Absolute directory receiving the encrypted archive, its
              .sha256 sidecar and o04-report.json. Temporary key/plaintext
              files live in a short-lived run subdirectory that is deleted
              in the finally block.
    -Port     Loopback PostgreSQL port; the server is only ever contacted
              at 127.0.0.1.
    PGUSER / PGPASSWORD are read from the environment only (PGPASSWORD is
    inherited by the PostgreSQL tools and is never printed, passed as an
    argument, or written to any file).

  Exactly two pre-existing databases are used, by these fixed names:
  synthetic_source (dumped, never created/dropped) and synthetic_restored
  (the only restore target). Provide a nonempty public.probe
  in the source and an empty restore target.

  A throwaway age keypair is generated inside the run directory with
  age-keygen; the recipient is derived with age-keygen -y and kept only in
  memory. Neither the secret key nor the recipient is ever printed, and
  the run directory (key, plaintext dumps, corrupted copy) is removed
  before exit, on success and on failure alike.

  Corruption rejection is part of the proof: one byte in the middle of a
  copy of the encrypted archive is flipped and age decryption of that copy
  must fail; if it succeeds, the drill fails instead of reporting PASS.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PgBin,
    [Parameter(Mandatory = $true)][string]$AgeBin,
    [Parameter(Mandatory = $true)][string]$LabRoot,
    [Parameter(Mandatory = $true)][ValidateRange(1, 65535)][int]$Port
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$script:SourceDatabase = 'synthetic_source'
$script:RestoredDatabase = 'synthetic_restored'
$script:Loopback = '127.0.0.1'
$script:ArchiveName = 'synthetic_source.dump.age'

function Fail-Usage([string]$Message) {
    Write-Error "USAGE: $Message" -ErrorAction Continue
    exit 2
}

function Resolve-ToolDirectory([string]$BinDir, [string]$Label) {
    if ([string]::IsNullOrWhiteSpace($BinDir) -or
        -not (Test-Path -LiteralPath $BinDir -PathType Container)) {
        Fail-Usage "$Label directory not found: $BinDir"
    }
    return (Resolve-Path -LiteralPath $BinDir).Path
}

function Resolve-Tool([string]$ToolDir, [string]$ExeName) {
    $path = Join-Path $ToolDir $ExeName
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        Fail-Usage "Required tool not found: $ExeName"
    }
    return $path
}

function Invoke-Checked([string]$ExePath, [string[]]$Arguments, [string]$Step) {
    # Tool output is discarded: age-keygen reports key material on its
    # output streams and that output must never reach the console/log.
    $null = & $ExePath @Arguments 2>$null
    if ($LASTEXITCODE -ne 0) {
        throw "$Step failed (exit $LASTEXITCODE): $([System.IO.Path]::GetFileName($ExePath))"
    }
}

function Invoke-CapturedText([string]$ExePath, [string[]]$Arguments, [string]$Step) {
    $output = & $ExePath @Arguments 2>$null
    if ($LASTEXITCODE -ne 0) {
        throw "$Step failed (exit $LASTEXITCODE): $([System.IO.Path]::GetFileName($ExePath))"
    }
    return (@($output) -join "`n").Trim()
}

function Get-PsqlArguments([string]$Database, [string]$Sql) {
    return @('-h', $script:Loopback, '-p', [string]$Port, '-U', $script:PgUser,
        '-X', '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-t', '-A', '-c', $Sql)
}

function Get-SqlScalar([string]$Psql, [string]$Database, [string]$Sql) {
    return (Invoke-CapturedText $Psql (Get-PsqlArguments $Database $Sql) 'psql query').Trim()
}

function Get-ProbeRows([string]$Psql, [string]$Database) {
    $sql = "SELECT id::text || ':' || coalesce(encode(convert_to(marker,'UTF8'),'hex'),'-') FROM public.probe ORDER BY id"
    $text = Invoke-CapturedText $Psql (Get-PsqlArguments $Database $sql) 'probe row read'
    if ([string]::IsNullOrWhiteSpace($text)) { return [string[]]@() }
    return [string[]]@($text -split "`n" | ForEach-Object { $_.TrimEnd("`r") })
}

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Save-JsonFile([string]$Path, $Value) {
    Set-Content -LiteralPath $Path -Value (ConvertTo-Json -InputObject $Value -Depth 8) -Encoding utf8
}

# --- Usage-level validation (exit 2, before any drill work) ---------------

if (-not [System.IO.Path]::IsPathRooted($LabRoot)) {
    Fail-Usage '-LabRoot must be an absolute path.'
}
$script:LabRootFull = [System.IO.Path]::GetFullPath($LabRoot)
if ([string]::Equals($script:LabRootFull.TrimEnd('\'),
        [System.IO.Path]::GetPathRoot($script:LabRootFull).TrimEnd('\'),
        [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail-Usage '-LabRoot must not be a filesystem root.'
}
if ((Test-Path -LiteralPath $script:LabRootFull -PathType Leaf)) {
    Fail-Usage '-LabRoot exists as a file, not a directory.'
}
New-Item -ItemType Directory -Path $script:LabRootFull -Force | Out-Null

# Credentials come from the environment only. PGPASSWORD is not read into a
# variable, never printed, and never passed as an argument; the PostgreSQL
# tools inherit it from this process environment.
$script:PgUser = $env:PGUSER
if ([string]::IsNullOrWhiteSpace($script:PgUser)) {
    Fail-Usage 'PGUSER must be set in the environment.'
}
if ([string]::IsNullOrEmpty($env:PGPASSWORD)) {
    Fail-Usage 'PGPASSWORD must be set in the environment (its value is never printed).'
}

$pgBinDir = Resolve-ToolDirectory $PgBin '-PgBin'
$ageBinDir = Resolve-ToolDirectory $AgeBin '-AgeBin'
$pgDump = Resolve-Tool $pgBinDir 'pg_dump.exe'
$pgRestore = Resolve-Tool $pgBinDir 'pg_restore.exe'
$psql = Resolve-Tool $pgBinDir 'psql.exe'
$ageExe = Resolve-Tool $ageBinDir 'age.exe'
$ageKeygenExe = Resolve-Tool $ageBinDir 'age-keygen.exe'

# --- Drill ------------------------------------------------------------------

$reasons = [System.Collections.Generic.List[string]]::new()
$report = [ordered]@{
    schema                   = 'pencil2.o04-encrypted-roundtrip-report.v1'
    proof                    = 'O04'
    generatedAtUtc           = [DateTimeOffset]::UtcNow.ToString('o')
    status                   = 'failed'
    host                     = $script:Loopback
    port                     = $Port
    sourceDatabase           = $script:SourceDatabase
    restoredDatabase         = $script:RestoredDatabase
    sourceRowCount           = 0
    restoredRowCount         = 0
    rowsMatch                = $false
    archiveSha256            = $null
    archiveSizeBytes         = 0
    integritySidecarVerified = $false
    plaintextSha256          = $null
    decryptedSha256          = $null
    corruptionRejected       = $false
    simulationOnly           = $true
    acceptedForOperations    = $false
    rejectionReasons         = @()
}
$runDir = $null
$exitCode = 1

try {
    if ($env:PGHOSTADDR -and $env:PGHOSTADDR -ne $script:Loopback -or $env:PGSERVICE) { throw 'unexpected PostgreSQL routing override' }
    # Both databases must already exist (prepared by the caller). Connecting
    # is the existence proof; this script never creates or drops a database.
    foreach ($database in @($script:SourceDatabase, $script:RestoredDatabase)) {
        if ((Get-SqlScalar $psql $database 'SELECT 1') -ne '1') {
            throw "database $database did not answer SELECT 1 on $($script:Loopback):$Port"
        }
    }

    if ((Get-SqlScalar $psql $script:RestoredDatabase "SELECT count(*) FROM pg_class WHERE relnamespace = 'public'::regnamespace") -ne '0') {
        throw 'restore requires an empty public schema'
    }
    $sourceRows = @(Get-ProbeRows $psql $script:SourceDatabase)
    $report['sourceRowCount'] = $sourceRows.Count
    if ($sourceRows.Count -lt 1) {
        throw 'source public.probe has no test rows to round-trip'
    }

    # Short-lived run directory: key material and plaintext dumps live and
    # die here; only the encrypted archive, its sidecar and the report are
    # kept under LabRoot.
    $runDir = Join-Path $script:LabRootFull ('.o04-run-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $runDir -Force | Out-Null
    $keyFile = Join-Path $runDir 'age-key.txt'
    $plainDump = Join-Path $runDir 'synthetic_source.dump'
    $decryptedDump = Join-Path $runDir 'synthetic_source.decrypted.dump'
    $corruptArchive = Join-Path $runDir 'corrupted.dump.age'
    $corruptOutput = Join-Path $runDir 'corrupted.dump'
    $archivePath = Join-Path $script:LabRootFull $script:ArchiveName
    $sidecarPath = "$archivePath.sha256"

    Invoke-Checked $ageKeygenExe @('-o', $keyFile) 'age-keygen'
    if (-not (Test-Path -LiteralPath $keyFile -PathType Leaf)) {
        throw 'age-keygen did not produce a key file'
    }
    $recipient = (Invoke-CapturedText $ageKeygenExe @('-y', $keyFile) 'age-keygen recipient derivation').Trim()
    if ($recipient -cnotmatch '^age1[0-9a-z]+$') {
        throw 'age-keygen did not yield a usable age1 recipient'
    }

    Invoke-Checked $pgDump @('-h', $script:Loopback, '-p', [string]$Port, '-U', $script:PgUser,
        '-d', $script:SourceDatabase, '-F', 'c', '--no-owner', '--no-privileges',
        '-f', $plainDump) 'pg_dump'
    if (-not (Test-Path -LiteralPath $plainDump -PathType Leaf) -or
        (Get-Item -LiteralPath $plainDump).Length -eq 0) {
        throw 'pg_dump produced no output'
    }
    $report['plaintextSha256'] = Get-Sha256 $plainDump

    if (Test-Path -LiteralPath $archivePath -PathType Leaf) { Remove-Item -LiteralPath $archivePath -Force }
    if (Test-Path -LiteralPath $sidecarPath -PathType Leaf) { Remove-Item -LiteralPath $sidecarPath -Force }
    Invoke-Checked $ageExe @('-r', $recipient, '-o', $archivePath, $plainDump) 'age encryption'
    if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf) -or
        (Get-Item -LiteralPath $archivePath).Length -eq 0) {
        throw 'age encryption produced no archive'
    }
    $report['archiveSha256'] = Get-Sha256 $archivePath
    $report['archiveSizeBytes'] = (Get-Item -LiteralPath $archivePath).Length
    Set-Content -LiteralPath $sidecarPath -Encoding ascii `
        -Value "$($report['archiveSha256'])  $($script:ArchiveName)"
    $sidecarTokens = ((Get-Content -Raw -LiteralPath $sidecarPath) -split '\s+') |
        Where-Object { $_ -ne '' }
    if ($sidecarTokens.Count -ne 2 -or $sidecarTokens[1] -cne $script:ArchiveName -or
        $sidecarTokens[0].ToLowerInvariant() -cne (Get-Sha256 $archivePath)) {
        throw 'encrypted archive failed its SHA-256 sidecar integrity check'
    }
    $report['integritySidecarVerified'] = $true

    # Corruption must be rejected: flip one byte in the middle of a copy of
    # the ciphertext and require age decryption of that copy to fail.
    Copy-Item -LiteralPath $archivePath -Destination $corruptArchive -Force
    $stream = [System.IO.File]::Open($corruptArchive, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite)
    try {
        if ($stream.Length -lt 2) { throw 'encrypted archive too small for corruption probe' }
        [void]$stream.Seek([long]($stream.Length / 2), [System.IO.SeekOrigin]::Begin)
        $originalByte = $stream.ReadByte()
        [void]$stream.Seek(-1, [System.IO.SeekOrigin]::Current)
        $stream.WriteByte([byte]($originalByte -bxor 0xFF))
    }
    finally {
        $stream.Dispose()
    }
    $null = & $ageExe @('-d', '-i', $keyFile, '-o', $corruptOutput, $corruptArchive) 2>$null
    if ($LASTEXITCODE -eq 0) {
        throw 'corrupted encrypted archive was accepted by age decryption'
    }
    $report['corruptionRejected'] = $true
    if (Test-Path -LiteralPath $corruptOutput -PathType Leaf) {
        Remove-Item -LiteralPath $corruptOutput -Force
    }

    # Genuine decrypt must reproduce the plaintext dump byte-for-byte.
    Invoke-Checked $ageExe @('-d', '-i', $keyFile, '-o', $decryptedDump, $archivePath) 'age decryption'
    $report['decryptedSha256'] = Get-Sha256 $decryptedDump
    if ($report['decryptedSha256'] -cne $report['plaintextSha256']) {
        throw 'decrypted dump hash differs from the original pg_dump hash'
    }

    # Full restore into the pre-existing restored database only. Dropping
    # just public.probe first keeps a re-run repeatable; no other success
    # path creates or drops databases.

    Invoke-Checked $pgRestore @('-h', $script:Loopback, '-p', [string]$Port, '-U', $script:PgUser,
        '-d', $script:RestoredDatabase, '--format=custom', '--no-owner',
        '--no-privileges', '--single-transaction', '--exit-on-error', $decryptedDump) 'pg_restore'

    $restoredRows = @(Get-ProbeRows $psql $script:RestoredDatabase)
    $report['restoredRowCount'] = $restoredRows.Count
    $rowsMatch = ($restoredRows.Count -eq $sourceRows.Count)
    if ($rowsMatch) {
        for ($i = 0; $i -lt $sourceRows.Count; $i++) {
            if ($sourceRows[$i] -cne $restoredRows[$i]) { $rowsMatch = $false; break }
        }
    }
    $report['rowsMatch'] = $rowsMatch
    if (-not $rowsMatch) {
        throw "restored public.probe rows differ from source (source=$($sourceRows.Count), restored=$($restoredRows.Count))"
    }

    $report['status'] = 'ok'
    $exitCode = 0
}
catch {
    $message = $_.Exception.Message
    Write-Output "O04 FAILED: $message"
    $reasons.Add('roundtrip-failed') | Out-Null
    $report['failureMessage'] = $message
}
finally {
    # The run directory holds the throwaway secret key and every plaintext
    # dump. Remove it unconditionally, guarded to LabRoot itself.
    if (-not [string]::IsNullOrWhiteSpace($runDir) -and
        (Test-Path -LiteralPath $runDir -PathType Container)) {
        $runFull = [System.IO.Path]::GetFullPath($runDir)
        $rootPrefix = $script:LabRootFull.TrimEnd('\') + '\'
        if ($runFull.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $runFull -Recurse -Force
        }
    }
}

$report['rejectionReasons'] = @($reasons)
$report['generatedAtUtc'] = [DateTimeOffset]::UtcNow.ToString('o')
$reportPath = Join-Path $script:LabRootFull 'o04-report.json'
Save-JsonFile $reportPath $report

Write-Output ($report | ConvertTo-Json -Depth 8)
Write-Output "O04 report written: $reportPath (status=$($report['status']), simulationOnly=true, acceptedForOperations=false)"
exit $exitCode
