<#
.SYNOPSIS
  Wave-11 coordinator final verification runner. LOCAL SYNTHETIC LAB ONLY.

.DESCRIPTION
  Creates a private disposable PostgreSQL 19.0 lab on 127.0.0.1 (loopback,
  SCRAM-SHA-256) from the prescribed binaries, runs the named groups
  SEQUENTIALLY (each its own dotnet test invocation + TRX preserved under
  .scratch/multi-school/wave-11/coordinator-runs/), then stops ONLY its own
  postmaster (verified pid + data path inside the lab) and deletes the lab.

  Hard guarantees (wave-10 readiness-checks.ps1 pattern):
  * Never connects to production (https://nibras.flashhub.net/) or deploys.
  * Never prints connection strings, passwords or tokens.
  * Never edits appsettings.json (ServerPilot.Enabled stays as shipped).
  * No git write operations of any kind.
  * The prescribed PG19 binaries directory is never modified or deleted.
  * O06 groups run solo only (one group per invocation recommended).

.PARAMETER Groups
  Comma-separated group names: pure-server, e2e, g1, weak-pins, g2,
  copies-pitr, t02, migrator-live, o06.
.PARAMETER TrxPrefix
  Optional prefix so repeated solo runs (o06-run1/o06-run2) keep separate TRX.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string[]]$Groups,
    [string]$TrxPrefix = '',
    [string]$BinDir = (Join-Path $env:TEMP 'pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin'),
    [string]$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
)

$ErrorActionPreference = 'Stop'
$EvidenceDir = Join-Path $RepoRoot '.scratch\multi-school\wave-11\coordinator-runs'
New-Item -ItemType Directory -Path $EvidenceDir -Force | Out-Null

$serverTests = Join-Path $RepoRoot 'dotnet\tests\Pencil2.Server.Tests\Pencil2.Server.Tests.csproj'
$migratorTests = Join-Path $RepoRoot 'dotnet\tests\Pencil2.Migrator.Tests\Pencil2.Migrator.Tests.csproj'

$groupDefs = [ordered]@{
    'pure-server'    = @{ Project = $serverTests;   Filter = 'FullyQualifiedName~Wave11LifecycleCompositionGapTests|FullyQualifiedName~ArchitectureTests' }
    'e2e'            = @{ Project = $serverTests;   Filter = 'FullyQualifiedName~Wave11TwoSchoolE2E' }
    'g1'             = @{ Project = $serverTests;   Filter = 'FullyQualifiedName~Wave10FirstSetupProgressAuthTests|FullyQualifiedName~FirstSetupProgressEndpointContractTests|FullyQualifiedName~FirstSetupProgressPostgreSqlTests|FullyQualifiedName~Wave10CandidateCompositionTests|FullyQualifiedName~Wave10SubscriptionSeedingSchedulingTests|FullyQualifiedName~Wave9SubscriptionLedgerTests|FullyQualifiedName~Wave10PlatformOperatorMfaTests|FullyQualifiedName~Wave9PlatformAdminSoDTests|FullyQualifiedName~Wave10SupportDurableAuditTests|FullyQualifiedName~Batch12aSecurityDefensiveTests|FullyQualifiedName~Batch12aO11SupportAndIncidentTests|FullyQualifiedName~Wave10SubscriptionExportDeliveryTests|FullyQualifiedName~Wave10ReadinessRegressionTests|FullyQualifiedName~Wave10DefaultOffPolicyTests|FullyQualifiedName~Wave9IntegrationVerification|FullyQualifiedName~Wave9DefaultOffPolicyTests|FullyQualifiedName~Batch15SubscriptionWriteCoverageTests|FullyQualifiedName~ArchitectureTests' }
    'weak-pins'      = @{ Project = $serverTests;   Filter = 'FullyQualifiedName~T05PasswordChangeReferenceCannotCrossSchools|FullyQualifiedName~T07ConcurrentDisableOfLastDirecteurs|FullyQualifiedName~Batch05T06T07LastDirectorRace' }
    'g2'             = @{ Project = $serverTests;   Filter = 'FullyQualifiedName~Batch15WiredSubscriptionTests|FullyQualifiedName~Batch15SubscriptionIsolatedTests|FullyQualifiedName~RegistrySchemaTests|FullyQualifiedName~RoutingTests' }
    'copies-pitr'    = @{ Project = $serverTests;   Filter = 'FullyQualifiedName~Batch11O04EncryptedBackupTests|FullyQualifiedName~Batch11O08EmptyClusterRebuildTests|FullyQualifiedName~Batch11O10IntegrityMonitoringTests|FullyQualifiedName~Wave10WalRecoveryRunbookTests' }
    't02'            = @{ Project = $serverTests;   Filter = 'FullyQualifiedName~T02LoginFailureTimingIsUniformAcrossRounds' }
    'migrator-live'  = @{ Project = $migratorTests; Filter = 'FullyQualifiedName~SchoolOperatorTests|FullyQualifiedName~SchoolFleetPostgresTests|FullyQualifiedName~Batch14WiredInvitationTests' }
    'o06'            = @{ Project = $serverTests;   Filter = 'FullyQualifiedName~Batch11O06ConnectionBudgetTests' }
}
foreach ($g in $Groups) {
    if (-not $groupDefs.Contains($g)) { throw "Unknown group '$g'. Known: $($groupDefs.Keys -join ', ')" }
}

# --- verify prescribed binaries are really PostgreSQL 19.0 -----------------
$postgresExe = Join-Path $BinDir 'postgres.exe'
if (-not (Test-Path $postgresExe)) { throw "PG binaries not found: $BinDir" }
$version = (& $postgresExe --version)
if ($version -notmatch '19\.0') { throw "Expected PostgreSQL 19.0 binaries, got: $version" }
Write-Host "Binaries: $version"

# --- create private lab ----------------------------------------------------
$rand = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$lab = Join-Path $env:TEMP "pencil2-wave11-coordinator-lab-$rand"
$data = Join-Path $lab 'data'
New-Item -ItemType Directory -Path $data -Force | Out-Null
$pwFile = Join-Path $lab 'pw.txt'
$pw = 'W11Lab#' + [Guid]::NewGuid().ToString('N').Substring(0, 16) + '!'
Set-Content -Path $pwFile -Value $pw -NoNewline
& (Join-Path $BinDir 'initdb.exe') -D $data -U postgres --pwfile=$pwFile --auth=scram-sha-256 --encoding=UTF8 | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'initdb failed' }
Remove-Item -Force $pwFile

$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
$listener.Stop()
Add-Content -Path (Join-Path $data 'postgresql.conf') -Value "`nlisten_addresses = '127.0.0.1'`nport = $port`n"

$proc = Start-Process -FilePath $postgresExe -ArgumentList @('-D', $data) `
    -RedirectStandardOutput (Join-Path $lab 'pg.out.log') `
    -RedirectStandardError (Join-Path $lab 'pg.err.log') -PassThru -WindowStyle Hidden

$ready = $false
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Seconds 1
    & (Join-Path $BinDir 'pg_isready.exe') -h 127.0.0.1 -p $port -q
    if ($LASTEXITCODE -eq 0) { $ready = $true; break }
}
if (-not $ready) { throw "Lab postmaster did not become ready on port $port" }

$cs = "Host=127.0.0.1;Port=$port;Database=postgres;Username=postgres;Password=$pw;Pooling=false"
$env:PENCIL2_TEST_POSTGRES19_CS = $cs
$env:PENCIL2_TEST_POSTGRES_CS = $cs
$env:PENCIL2_REQUIRE_POSTGRES_TESTS = '1'
$env:PENCIL2_TEST_PG_BIN = $BinDir

Write-Host "Lab: $lab (port $port, pid $($proc.Id)) — synthetic data only, groups: $($Groups -join ',')"
$failed = @()
try {
    foreach ($group in $Groups) {
        $def = $groupDefs[$group]
        $trxName = ($TrxPrefix + $group + '.trx')
        Write-Host "`n=== $group (trx: $trxName) ==="
        dotnet test $def.Project --no-build `
            --filter $def.Filter -p:XunitMaxParallelThreads=1 `
            --results-directory $EvidenceDir `
            --logger "trx;LogFileName=$trxName"
        if ($LASTEXITCODE -ne 0) { $failed += $group; Write-Host "GROUP FAILED: $group (exit $LASTEXITCODE)" }
    }
}
finally {
    # --- stop ONLY this lab's postmaster, after verifying identity ---------
    $pidFile = Join-Path $data 'postmaster.pid'
    if (Test-Path $pidFile) {
        $lines = Get-Content $pidFile
        $labPid = [int]$lines[0]
        $normalize = { param($p) ($p.Trim() -replace '\\', '/').TrimEnd('/').ToLowerInvariant() }
        $labDataPath = & $normalize $lines[1]
        if ($labPid -eq $proc.Id -and $labDataPath -eq (& $normalize $data)) {
            & (Join-Path $BinDir 'pg_ctl.exe') -D $data -m fast stop | Out-Null
        } else {
            throw "Refusing to stop pid ${labPid}: postmaster.pid identity does not match this lab."
        }
    }
    if ($lab.StartsWith($env:TEMP, [System.StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path $lab -Leaf) -like 'pencil2-wave11-coordinator-lab-*') {
        Remove-Item -Recurse -Force $lab
        Write-Host "`nLab removed: $lab"
    } else {
        throw "Refusing to delete lab dir outside expected %TEMP% prefix: $lab"
    }
}

# Binaries must still be intact.
& $postgresExe --version
if ($failed.Count -gt 0) { Write-Host "`nFAILED groups: $($failed -join ', ')"; exit 1 }
Write-Host "`nAll requested groups passed."
exit 0
