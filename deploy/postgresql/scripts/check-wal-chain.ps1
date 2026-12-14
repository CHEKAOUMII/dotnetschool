<#
.SYNOPSIS
    O10 backup-integrity / WAL-chain check for one tenant bundle (batch 11).

.DESCRIPTION
    Read-only mirror of `monitor.py integrity` for the Windows PostgreSQL 19
    laboratory: validates that no permanent file and no WAL segment listed in
    <BundleDir>/integrity.json is missing or has a different SHA-256/size, that
    the WAL segment sequence from firstSegment to lastSegment is continuous,
    that every segment in that range has archive_status "done" (in the evidence
    and, when <BundleDir>/wal/archive_status exists, as a .done file), and that
    lastRecoverableAtUtc is within the proposed D03 lab RPO (default 15
    minutes; a design target for measurement, not operational acceptance).

    This script never connects to a database, never restores anything, and
    never prints file contents, student data, connection strings, or secrets.
    On rejection it writes a tenant-named alarm record
    (<StateDir>/<tenant>.integrity.json, appended to integrity-alarms.jsonl),
    removes the tenant's integrity-success stamp so backup success cannot be
    declared again until a clean re-check, and exits 1. On success it writes
    the success stamp and exits 0. Exit 2 means the alarm state itself could
    not be written (still no success is declared).

    Separation of authority: this checker is the monitoring role. Executing a
    restore stays with the separately authorized restore-verification path.

.PARAMETER BundleDir
    Directory holding integrity.json plus files/ and wal/ payloads.

.PARAMETER StateDir
    Private alarm state directory written by this checker.

.PARAMETER TenantId
    Optional expected tenant; a mismatch with the evidence is rejected.

.PARAMETER EvidenceDir
    Optional directory that also receives a sanitized integrity.json status.

.PARAMETER RpoMinutes
    Maximum allowed age of lastRecoverableAtUtc at check time (default 15).

.PARAMETER NowUtc
    Optional ISO-8601 UTC check instant for reproducible laboratory runs.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$BundleDir,
    [Parameter(Mandatory = $true)][string]$StateDir,
    [string]$TenantId,
    [string]$EvidenceDir,
    [int]$RpoMinutes = 15,
    [string]$NowUtc
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:Reason = 'evidence-invalid'
$script:Tenant = $null
$script:Detail = $null
$script:MeasuredAt = $null
$script:LastRecoverableAt = $null

function Resolve-Now {
    if ([string]::IsNullOrEmpty($NowUtc)) { return [DateTime]::UtcNow }
    $parsed = [DateTime]::MinValue
    if (-not [DateTime]::TryParse($NowUtc, [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal, [ref]$parsed)) {
        throw 'invalid-now'
    }
    return $parsed.ToUniversalTime()
}

function Test-Tenant([object]$Value) {
    return ($Value -is [string]) -and ($Value -cmatch '^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$')
}

function Reject([string]$Reason, [string]$Detail) {
    $script:Reason = $Reason
    if (-not [string]::IsNullOrEmpty($Detail)) { $script:Detail = $Detail }
    throw $Reason
}

function Get-BaseName([string]$Name) {
    $leaf = $Name -replace '[\\/].*$', ''
    $parts = $Name -split '[\\/]'
    return $parts[$parts.Count - 1]
}

function Test-EntryName([object]$Entry) {
    $name = $Entry.name
    if ($name -isnot [string] -or [string]::IsNullOrEmpty($name)) { return $false }
    if ($name.StartsWith('/') -or $name.StartsWith('\') -or $name.Contains('\')) { return $false }
    foreach ($part in ($name -split '/')) { if ($part -eq '..') { return $false } }
    $size = $Entry.size
    if ($size -isnot [long] -and $size -isnot [int]) { return $false }
    if ([long]$size -lt 0) { return $false }
    return ($Entry.sha256 -is [string]) -and ($Entry.sha256 -cmatch '^[0-9a-fA-F]{64}$')
}

function Test-PayloadFile([string]$Root, [string]$Name, [object]$Entry, [string]$MissingReason, [string]$CorruptReason) {
    $target = Join-Path $Root $Name
    if ((Test-Path -LiteralPath $target) -eq $false) { Reject $MissingReason (Get-BaseName $Name) }
    $item = Get-Item -LiteralPath $target -Force
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or $item.PSIsContainer) {
        Reject 'evidence-invalid' $null
    }
    if ($item.Length -ne [long]$Entry.size) { Reject $CorruptReason (Get-BaseName $Name) }
    $actual = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -cne ([string]$Entry.sha256).ToLowerInvariant()) { Reject $CorruptReason (Get-BaseName $Name) }
}

function Write-AtomicJson([string]$Path, [System.Collections.IDictionary]$Document) {
    $dir = Split-Path -Parent $Path
    [void](New-Item -ItemType Directory -Force -Path $dir)
    $tmp = Join-Path $dir ('.' + [IO.Path]::GetFileName($Path) + '.' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        ($Document | ConvertTo-Json -Compress) + "`n" | Set-Content -LiteralPath $tmp -Encoding UTF8 -NoNewline
        if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Force }
        Move-Item -LiteralPath $tmp -Destination $Path
    } finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
    }
}

function Write-Record([bool]$Ok) {
    $tenant = $script:Tenant
    if ([string]::IsNullOrEmpty($tenant)) { $tenant = 'unknown' }
    $record = [ordered]@{
        schema        = 1
        status        = $(if ($Ok) { 'ok' } else { 'failed' })
        incident      = "backup-integrity-$tenant"
        tenantId      = $tenant
        stage         = 'integrity'
        reason        = $(if ($Ok) { 'ok' } else { $script:Reason })
        measuredAtUtc = $(if ($script:MeasuredAt) { $script:MeasuredAt.ToString('yyyy-MM-ddTHH:mm:ssZ') } else { $script:Now.ToString('yyyy-MM-ddTHH:mm:ssZ') })
        checkedAtUtc  = $script:Now.ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    if (-not [string]::IsNullOrEmpty($script:Detail)) { $record['detail'] = $script:Detail }
    if ($script:LastRecoverableAt) { $record['lastRecoverableAtUtc'] = $script:LastRecoverableAt.ToString('yyyy-MM-ddTHH:mm:ssZ') }
    Write-AtomicJson (Join-Path $StateDir "$tenant.integrity.json") $record
    $successPath = Join-Path $StateDir "$tenant.integrity-success.json"
    if ($Ok) {
        Write-AtomicJson $successPath $record
    } else {
        if (Test-Path -LiteralPath $successPath) { Remove-Item -LiteralPath $successPath -Force }
        ($record | ConvertTo-Json -Compress) + "`n" |
            Out-File -FilePath (Join-Path $StateDir 'integrity-alarms.jsonl') -Encoding UTF8 -Append
    }
    if (-not [string]::IsNullOrEmpty($EvidenceDir)) {
        Write-AtomicJson (Join-Path $EvidenceDir 'integrity.json') $record
    }
    return $record
}

try {
    $script:Now = Resolve-Now
} catch {
    Write-Error 'integrity arguments are invalid' -ErrorAction Continue
    exit 2
}
$exitCode = 1
try {
    if ($RpoMinutes -lt 1 -or $RpoMinutes -gt 1440) { throw 'invalid-rpo' }
    if (-not [string]::IsNullOrEmpty($TenantId) -and -not (Test-Tenant $TenantId)) { throw 'invalid-tenant' }
    if ([string]::IsNullOrEmpty($TenantId) -eq $false) { $script:Tenant = $TenantId }

    $evidencePath = Join-Path $BundleDir 'integrity.json'
    if ((Test-Path -LiteralPath $evidencePath) -eq $false) { Reject 'evidence-missing' $null }
    $evidenceItem = Get-Item -LiteralPath $evidencePath -Force
    if (($evidenceItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or $evidenceItem.PSIsContainer -or $evidenceItem.Length -gt 65536) {
        Reject 'evidence-invalid' $null
    }
    $doc = Get-Content -LiteralPath $evidencePath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($doc.schema -ne 1) { Reject 'evidence-invalid' $null }
    if (-not (Test-Tenant $doc.tenantId)) { Reject 'evidence-invalid' $null }
    $script:Tenant = [string]$doc.tenantId
    if (-not [string]::IsNullOrEmpty($TenantId) -and $TenantId -cne $script:Tenant) { Reject 'evidence-invalid' $null }

    $measured = [DateTime]::MinValue
    if (-not [DateTime]::TryParse([string]$doc.measuredAtUtc, [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal, [ref]$measured)) {
        Reject 'evidence-invalid' $null
    }
    $script:MeasuredAt = $measured.ToUniversalTime()
    if ($script:MeasuredAt -gt $script:Now.AddMinutes(2)) { Reject 'evidence-invalid' $null }

    $seenFiles = [Collections.Generic.HashSet[string]]::new()
    foreach ($entry in @($doc.files)) {
        if (-not (Test-EntryName $entry)) { Reject 'evidence-invalid' $null }
        if (-not $seenFiles.Add([string]$entry.name)) { Reject 'evidence-invalid' $null }
        Test-PayloadFile (Join-Path $BundleDir 'files') ([string]$entry.name) $entry `
            'permanent-file-missing' 'permanent-file-fingerprint-mismatch'
    }

    $wal = $doc.wal
    if ($null -eq $wal) { Reject 'evidence-invalid' $null }
    $first = ([string]$wal.firstSegment).ToUpperInvariant()
    $last = ([string]$wal.lastSegment).ToUpperInvariant()
    if ($first -cnotmatch '^[0-9A-F]{24}$' -or $last -cnotmatch '^[0-9A-F]{24}$') { Reject 'evidence-invalid' $null }
    if ($first.Substring(0, 16) -cne $last.Substring(0, 16)) { Reject 'wal-chain-gap' $last }
    $startSeg = [Convert]::ToInt64($first.Substring(16, 8), 16)
    $endSeg = [Convert]::ToInt64($last.Substring(16, 8), 16)
    if ($endSeg -lt $startSeg) { Reject 'wal-chain-gap' $last }
    $expected = [Collections.Generic.List[string]]::new()
    for ($segno = $startSeg; $segno -le $endSeg; $segno++) {
        $expected.Add($first.Substring(0, 16) + $segno.ToString('X8'))
    }
    $listed = @{}
    foreach ($entry in @($wal.segments)) {
        if (-not (Test-EntryName $entry)) { Reject 'evidence-invalid' $null }
        $segName = ([string]$entry.name).ToUpperInvariant()
        if ($segName -cnotmatch '^[0-9A-F]{24}$') { Reject 'evidence-invalid' $null }
        if ($listed.ContainsKey($segName)) { Reject 'wal-chain-gap' $segName }
        $listed[$segName] = $entry
    }
    if ($listed.Count -eq 0) { Reject 'evidence-invalid' $null }
    foreach ($wanted in $expected) {
        if (-not $listed.ContainsKey($wanted)) { Reject 'wal-chain-gap' $wanted }
    }
    foreach ($segName in $listed.Keys) {
        if (-not $expected.Contains($segName)) { Reject 'wal-chain-gap' $segName }
    }

    $archived = @{}
    foreach ($entry in @($wal.archiveStatus)) {
        $segName = ([string]$entry.name).ToUpperInvariant()
        if ($segName -cnotmatch '^[0-9A-F]{24}$' -or $entry.status -isnot [string]) { Reject 'evidence-invalid' $null }
        $archived[$segName] = [string]$entry.status
    }
    foreach ($wanted in $expected) {
        if (-not $archived.ContainsKey($wanted) -or $archived[$wanted] -cne 'done') { Reject 'wal-archive-gap' $wanted }
    }
    foreach ($segName in $archived.Keys) {
        if (-not $expected.Contains($segName)) { Reject 'wal-archive-gap' $segName }
    }

    $statusDir = Join-Path (Join-Path $BundleDir 'wal') 'archive_status'
    if (Test-Path -LiteralPath $statusDir) {
        foreach ($wanted in $expected) {
            if ((Test-Path -LiteralPath (Join-Path $statusDir "$wanted.done")) -eq $false) { Reject 'wal-archive-gap' $wanted }
        }
    }

    foreach ($segName in $expected) {
        Test-PayloadFile (Join-Path $BundleDir 'wal') $segName $listed[$segName] `
            'wal-segment-missing' 'wal-segment-corrupt'
    }

    $lastRecoverable = [DateTime]::MinValue
    if (-not [DateTime]::TryParse([string]$wal.lastRecoverableAtUtc, [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::AssumeUniversal -bor [Globalization.DateTimeStyles]::AdjustToUniversal, [ref]$lastRecoverable)) {
        Reject 'evidence-invalid' $null
    }
    $script:LastRecoverableAt = $lastRecoverable.ToUniversalTime()
    if ($script:LastRecoverableAt -gt $script:Now.AddMinutes(2)) { Reject 'evidence-invalid' $null }
    if ($script:Now - $script:LastRecoverableAt -gt [TimeSpan]::FromMinutes($RpoMinutes)) {
        Reject 'wal-recoverable-stale' $expected[$expected.Count - 1]
    }

    $record = Write-Record $true
    $exitCode = 0
} catch {
    $message = $_.Exception.Message
    if ($message -in @('evidence-missing', 'evidence-invalid', 'permanent-file-missing',
            'permanent-file-fingerprint-mismatch', 'wal-chain-gap', 'wal-archive-gap',
            'wal-segment-missing', 'wal-segment-corrupt', 'wal-recoverable-stale')) {
        $script:Reason = $message
    } elseif ($message -eq 'invalid-rpo' -or $message -eq 'invalid-tenant' -or $message -eq 'invalid-now') {
        Write-Error 'integrity arguments are invalid' -ErrorAction Continue
        exit 2
    } else {
        $script:Reason = 'evidence-invalid'
    }
    try {
        $record = Write-Record $false
    } catch {
        Write-Error 'integrity state unavailable' -ErrorAction Continue
        exit 2
    }
}

$report = [ordered]@{
    status        = $record.status
    incident      = $record.incident
    tenantId      = $record.tenantId
    stage         = 'integrity'
    reason        = $record.reason
    measuredAtUtc = $record.measuredAtUtc
    checkedAtUtc  = $record.checkedAtUtc
}
if ($record.Contains('detail')) { $report['detail'] = $record.detail }
if ($record.Contains('lastRecoverableAtUtc')) { $report['lastRecoverableAtUtc'] = $record.lastRecoverableAtUtc }
$report | ConvertTo-Json
exit $exitCode
