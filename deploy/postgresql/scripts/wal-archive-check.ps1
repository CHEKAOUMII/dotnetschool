#Requires -Version 7.0
<#
.SYNOPSIS
  Batch 11 / O05 + O10 (simulation only): verify continuity of a local
  PostgreSQL 19 WAL archive directory and, optionally, a permanent-files
  manifest (presence, size, SHA-256 fingerprint).

.DESCRIPTION
  Modes:
    Check           - list WAL segments per timeline, detect numeric gaps,
                      measure archive lag against -FaultAtUtc (proposed
                      D03 RPO bound, default 15 minutes), and verify
                      -ManifestPath when supplied. Optional -CheckLive
                      also queries pg_stat_archiver / wal_level /
                      archive_mode on a loopback lab cluster.
    CreateManifest  - write a manifest {files:[{path,sizeBytes,sha256}]}
                      for every file under -BaseDir (the format Check
                      understands), for O05/O10 file matching.

  Exit codes: 0 = within the proposed bounds, 1 = rejected (gap, lag,
  missing/mismatched manifest file, live archiver failure), 2 = usage.
  A pass is NEVER an operational acceptance: the report always carries
  simulationOnly=true and acceptedForOperations=false. D03 targets are
  proposed lab targets only until the responsible operators sign them.
  Synthetic lab data only; never point this at a production archive.
  Passwords are never accepted as arguments or printed: for -CheckLive
  supply PGPASSWORD through the environment only.
#>
[CmdletBinding()]
param(
    [ValidateSet('Check', 'CreateManifest')]
    [string]$Mode = 'Check',

    # PostgreSQL 19 binaries. Default is the coordinator lab contract path.
    [string]$PgBin,

    # Check: WAL archive directory written by archive_command.
    [string]$ArchiveDir,

    # CreateManifest: root that manifest paths are relative to.
    # Check: root that manifest paths are relative to (default: manifest dir).
    [string]$BaseDir,

    [string]$ManifestPath,

    # ISO-8601 UTC instant of the simulated fault; archive lag is measured
    # from the newest archived segment up to this instant.
    [string]$FaultAtUtc,

    # Proposed D03 RPO bound for the archive lag.
    [int]$MaxArchiveLagMinutes = 15,

    [string]$JsonOutputPath,

    [switch]$CheckLive,
    [string]$PgHost = '127.0.0.1',
    [int]$PgPort,
    [string]$PgUser,
    [string]$PgDatabase = 'postgres'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$script:SegmentNamePattern = '^[0-9A-Fa-f]{24}(\.[0-9A-Fa-f]{8})?$'
$script:HistoryNamePattern = '^[0-9A-Fa-f]{8}\.history$'

function Fail-Usage([string]$Message) {
    Write-Error "USAGE: $Message"
    exit 2
}

function Resolve-ToolDirectory([string]$ExplicitBin) {
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($ExplicitBin)) { $candidates += $ExplicitBin }
    if (-not [string]::IsNullOrWhiteSpace($env:PENCIL2_PG19_BIN)) { $candidates += $env:PENCIL2_PG19_BIN }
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

function Get-Sha256Hex([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-ManifestProp($Object, [string]$Name) {
    if ($null -eq $Object) { return $null }
    $prop = $Object.PSObject.Properties[$Name]
    if ($null -eq $prop) { return $null }
    return $prop.Value
}

function Get-ManifestEntries($Manifest) {
    # Supports pencil2.wal-archive-manifest.v1 ({files:[...]}), a bare array
    # of entries, or a plain { relativePath: sha256 } map.
    $entries = @()
    if ($null -eq $Manifest) { return $entries }
    if ($Manifest -is [System.Array]) {
        foreach ($item in $Manifest) {
            $sizeValue = Get-ManifestProp $item 'sizeBytes'
            $entries += [pscustomobject]@{
                Path      = [string](Get-ManifestProp $item 'path')
                SizeBytes = if ($null -ne $sizeValue) { [long]$sizeValue } else { -1 }
                Sha256    = [string](Get-ManifestProp $item 'sha256')
            }
        }
        return $entries
    }
    $filesProp = $Manifest.PSObject.Properties['files']
    if ($null -ne $filesProp -and $null -ne $filesProp.Value) {
        foreach ($item in @($filesProp.Value)) {
            $sizeValue = Get-ManifestProp $item 'sizeBytes'
            $entries += [pscustomobject]@{
                Path      = [string](Get-ManifestProp $item 'path')
                SizeBytes = if ($null -ne $sizeValue) { [long]$sizeValue } else { -1 }
                Sha256    = [string](Get-ManifestProp $item 'sha256')
            }
        }
        return $entries
    }
    foreach ($prop in $Manifest.PSObject.Properties) {
        $entries += [pscustomobject]@{
            Path      = [string]$prop.Name
            SizeBytes = -1
            Sha256    = [string]$prop.Value
        }
    }
    return $entries
}

function New-Report([string]$Schema) {
    return [ordered]@{
        schema                    = $Schema
        generatedAtUtc            = [DateTimeOffset]::UtcNow.ToString('o')
        simulationOnly            = $true
        acceptedForOperations     = $false
        disclaimer                = 'Simulated lab exercise only. Proposed D03 targets are not operational acceptance and this report is not a sign-off.'
        withinProposedBounds      = $false
        rejectionReasons          = @()
    }
}

function Write-ReportAndExit($Report, [int]$ExitCode) {
    $json = $Report | ConvertTo-Json -Depth 8
    if (-not [string]::IsNullOrWhiteSpace($JsonOutputPath)) {
        $parent = Split-Path -Parent $JsonOutputPath
        if (-not [string]::IsNullOrWhiteSpace($parent)) {
            New-Item -ItemType Directory -Path $parent -Force | Out-Null
        }
        Set-Content -LiteralPath $JsonOutputPath -Value $json -Encoding utf8
    }
    Write-Output $json
    exit $ExitCode
}

if ($Mode -eq 'CreateManifest') {
    if ([string]::IsNullOrWhiteSpace($BaseDir)) { Fail-Usage '-BaseDir is required for CreateManifest.' }
    if ([string]::IsNullOrWhiteSpace($ManifestPath)) { Fail-Usage '-ManifestPath is required for CreateManifest.' }
    if (-not (Test-Path -LiteralPath $BaseDir -PathType Container)) { Fail-Usage "-BaseDir not found: $BaseDir" }
    $root = (Resolve-Path -LiteralPath $BaseDir).Path
    $manifestFullPath = [System.IO.Path]::GetFullPath($ManifestPath)
    $files = @()
    foreach ($file in (Get-ChildItem -LiteralPath $root -Recurse -File | Sort-Object FullName)) {
        if ([string]::Equals($file.FullName, $manifestFullPath, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
        $relative = $file.FullName.Substring($root.Length).TrimStart('\', '/') -replace '\\', '/'
        $files += [ordered]@{
            path      = $relative
            sizeBytes = [long]$file.Length
            sha256    = Get-Sha256Hex $file.FullName
        }
    }
    $manifest = [ordered]@{
        schema       = 'pencil2.wal-archive-manifest.v1'
        generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('o')
        baseDir      = $root
        files        = $files
    }
    $manifestParent = Split-Path -Parent $manifestFullPath
    if (-not [string]::IsNullOrWhiteSpace($manifestParent)) {
        New-Item -ItemType Directory -Path $manifestParent -Force | Out-Null
    }
    Set-Content -LiteralPath $manifestFullPath -Value ($manifest | ConvertTo-Json -Depth 6) -Encoding utf8
    $report = New-Report 'pencil2.wal-archive-manifest-report.v1'
    $report['withinProposedBounds'] = $true
    $report['manifestPath'] = $manifestFullPath
    $report['manifestFileCount'] = $files.Count
    Write-ReportAndExit $report 0
}

# ---- Mode: Check -------------------------------------------------------
if ([string]::IsNullOrWhiteSpace($ArchiveDir)) { Fail-Usage '-ArchiveDir is required for Check.' }
if ($MaxArchiveLagMinutes -lt 0) { Fail-Usage '-MaxArchiveLagMinutes must be non-negative.' }

$faultAt = $null
if (-not [string]::IsNullOrWhiteSpace($FaultAtUtc)) {
    try {
        $faultAt = [DateTimeOffset]::Parse($FaultAtUtc, [System.Globalization.CultureInfo]::InvariantCulture)
    }
    catch {
        Fail-Usage "-FaultAtUtc is not a valid ISO-8601 timestamp: $FaultAtUtc"
    }
    $faultAt = $faultAt.ToUniversalTime()
}

$report = New-Report 'pencil2.wal-archive-check.v1'
$reasons = @()
$report['archiveDir'] = $ArchiveDir
$report['faultAtUtc'] = if ($null -ne $faultAt) { $faultAt.ToString('o') } else { $null }
$report['maxArchiveLagMinutes'] = $MaxArchiveLagMinutes

$segments = @()
$histories = @()
if (-not (Test-Path -LiteralPath $ArchiveDir -PathType Container)) {
    $reasons += 'archive-dir-missing'
}
else {
    $seen = @{}
    foreach ($file in (Get-ChildItem -LiteralPath $ArchiveDir -File)) {
        if ($file.Name -match $script:HistoryNamePattern) {
            $histories += $file.Name
            continue
        }
        if ($file.Name -notmatch $script:SegmentNamePattern) { continue }
        $baseName = $file.Name.Substring(0, 24).ToUpperInvariant()
        if ($seen.ContainsKey($baseName)) { continue }
        $seen[$baseName] = $true
        $segments += [pscustomobject]@{
            Name               = $baseName
            Timeline           = $baseName.Substring(0, 8)
            Index              = [Convert]::ToUInt64($baseName.Substring(8, 16), 16)
            LastWriteTimeUtc   = $file.LastWriteTimeUtc
            SizeBytes          = [long]$file.Length
        }
    }
}

$report['segmentCount'] = $segments.Count
$report['historyFiles'] = @($histories)
$gaps = @()
$timelineSummaries = @()
$latestSegment = $null
if ($segments.Count -eq 0) {
    $reasons += 'no-wal-segments-in-archive'
}
else {
    foreach ($group in ($segments | Group-Object Timeline | Sort-Object Name)) {
        $ordered = @($group.Group | Sort-Object Index)
        for ($i = 1; $i -lt $ordered.Count; $i++) {
            $expected = $ordered[$i - 1].Index + 1
            if ($ordered[$i].Index -ne $expected) {
                $gaps += ('timeline {0}: gap after segment {1}' -f $group.Name, $ordered[$i - 1].Name)
            }
        }
        $timelineSummaries += [ordered]@{
            timeline       = $group.Name
            segmentCount   = $ordered.Count
            firstSegment   = $ordered[0].Name
            latestSegment  = $ordered[$ordered.Count - 1].Name
        }
        $candidate = $ordered[$ordered.Count - 1]
        if ($null -eq $latestSegment -or
            [string]::CompareOrdinal($candidate.Timeline, $latestSegment.Timeline) -gt 0 -or
            ($candidate.Timeline -eq $latestSegment.Timeline -and $candidate.Index -gt $latestSegment.Index)) {
            $latestSegment = $candidate
        }
    }
}
if ($gaps.Count -gt 0) { $reasons += 'wal-archive-gap-detected' }
$report['timelines'] = $timelineSummaries
$report['gaps'] = $gaps
$report['latestSegment'] = if ($null -ne $latestSegment) { $latestSegment.Name } else { $null }
$report['latestSegmentArchivedAtUtc'] = if ($null -ne $latestSegment) { ([DateTimeOffset]$latestSegment.LastWriteTimeUtc).ToString('o') } else { $null }

$lagSeconds = $null
if ($null -ne $faultAt -and $null -ne $latestSegment) {
    $lagSeconds = [long][Math]::Round(($faultAt - [DateTimeOffset]$latestSegment.LastWriteTimeUtc).TotalSeconds)
    if ($lagSeconds -lt 0) { $lagSeconds = 0 }
    if ($lagSeconds -gt ($MaxArchiveLagMinutes * 60)) { $reasons += 'archive-lag-exceeds-proposed-rpo' }
}
elseif ($null -ne $faultAt) {
    $reasons += 'archive-lag-unmeasurable-no-segments'
}
$report['archiveLagSeconds'] = $lagSeconds

$manifestProblems = @()
if (-not [string]::IsNullOrWhiteSpace($ManifestPath)) {
    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) {
        $manifestProblems += 'manifest-missing'
    }
    else {
        $manifestRoot = $BaseDir
        if ([string]::IsNullOrWhiteSpace($manifestRoot)) {
            $manifestRoot = Split-Path -Parent ([System.IO.Path]::GetFullPath($ManifestPath))
        }
        $manifest = Get-Content -Raw -LiteralPath $ManifestPath | ConvertFrom-Json
        foreach ($entry in @(Get-ManifestEntries $manifest)) {
            $relative = ([string]$entry.Path).TrimStart('/', '\')
            $fullPath = Join-Path $manifestRoot ($relative -replace '/', '\')
            if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
                $manifestProblems += "manifest-file-missing:$relative"
                continue
            }
            $actualSize = [long](Get-Item -LiteralPath $fullPath).Length
            if ($entry.SizeBytes -ge 0 -and $actualSize -ne $entry.SizeBytes) {
                $manifestProblems += "manifest-size-mismatch:$relative"
                continue
            }
            $actualHash = Get-Sha256Hex $fullPath
            if (-not [string]::Equals($actualHash, ([string]$entry.Sha256).ToLowerInvariant(), [System.StringComparison]::Ordinal)) {
                $manifestProblems += "manifest-fingerprint-mismatch:$relative"
            }
        }
    }
}
if ($manifestProblems.Count -gt 0) { $reasons += 'permanent-file-manifest-rejected' }
$report['manifestProblems'] = $manifestProblems

$live = $null
if ($CheckLive) {
    if ($PgPort -le 0) { Fail-Usage '-PgPort is required with -CheckLive.' }
    if ([string]::IsNullOrWhiteSpace($PgUser)) { Fail-Usage '-PgUser is required with -CheckLive.' }
    $toolDir = Resolve-ToolDirectory $PgBin
    if ($null -eq $toolDir) { Fail-Usage 'PostgreSQL tools directory not found; pass -PgBin or set PENCIL2_PG19_BIN.' }
    $psql = Join-Path $toolDir 'psql.exe'
    if (-not (Test-Path -LiteralPath $psql -PathType Leaf)) { Fail-Usage "psql.exe not found under $toolDir" }
    $commonArgs = @('-h', $PgHost, '-p', [string]$PgPort, '-U', $PgUser, '-d', $PgDatabase, '-v', 'ON_ERROR_STOP=1', '-t', '-A')
    try {
        $walLevel = Invoke-Captured $psql ($commonArgs + @('-c', 'SHOW wal_level'))
        $archiveMode = Invoke-Captured $psql ($commonArgs + @('-c', 'SHOW archive_mode'))
        $archiver = Invoke-Captured $psql ($commonArgs + @('-F', '|', '-c', "SELECT archived_count, failed_count, coalesce(last_archived_wal,''), coalesce(last_failed_wal,'') FROM pg_stat_archiver"))
        $parts = $archiver.Split('|')
        $live = [ordered]@{
            walLevel       = $walLevel
            archiveMode    = $archiveMode
            archivedCount  = if ($parts.Count -gt 0) { $parts[0] } else { '' }
            failedCount    = if ($parts.Count -gt 1) { $parts[1] } else { '' }
            lastArchivedWal = if ($parts.Count -gt 2) { $parts[2] } else { '' }
            lastFailedWal  = if ($parts.Count -gt 3) { $parts[3] } else { '' }
        }
        if ($walLevel -notin @('replica', 'logical')) { $reasons += 'live-wal-level-not-replica-or-logical' }
        if ($archiveMode -ne 'on') { $reasons += 'live-archive-mode-not-on' }
        if ($live.failedCount -ne '0') { $reasons += 'live-archiver-has-failures' }
        if (-not [string]::IsNullOrWhiteSpace([string]$live.lastFailedWal)) { $reasons += 'live-archiver-last-failed-wal-present' }
    }
    catch {
        $live = [ordered]@{ error = 'live-query-failed' }
        $reasons += 'live-check-failed'
    }
}
$report['liveCheck'] = $live

$report['rejectionReasons'] = @($reasons | Select-Object -Unique)
$report['withinProposedBounds'] = ($reasons.Count -eq 0)
Write-ReportAndExit $report ($(if ($reasons.Count -eq 0) { 0 } else { 1 }))
