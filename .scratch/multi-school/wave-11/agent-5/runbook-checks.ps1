<#
.SYNOPSIS
  Wave-11 track-5 coordinator runner (DRAFT prepared by agent-5). LOCAL
  SYNTHETIC LAB ONLY. Run only after Wave 10 is delivered/frozen.

.DESCRIPTION
  Default (no switches): prints refusal and exits 2, creates nothing.
  -DryRun: prints the ordered plan and exits 0, creates nothing.
  -ConfirmSyntheticLab: creates one private disposable PostgreSQL 19.0 lab
  on 127.0.0.1 (loopback, SCRAM-SHA-256) from the prescribed binaries,
  runs the groups sequentially with -p:XunitMaxParallelThreads=1 and
  PENCIL2_REQUIRE_POSTGRES_TESTS=1, stops ONLY its own postmaster
  (verified pid + data path), then deletes the lab (unless -KeepLab).

  Hard guarantees (mirrors wave-10 readiness-checks.ps1):
  * Never connects to production (https://nibras.flashhub.net/) or deploys.
  * Never prints connection strings, passwords or tokens.
  * Never edits any appsettings.json (ServerPilot.Enabled stays as shipped).
  * No git write operations. Prescribed PG binaries are never deleted.
  * WAL group and O06 group each run alone, O06 last (wave-9/10 convention).

.NOTES
  Prerequisite merges (coordinator, after Wave 10): copy
  drafts/HostTests.Wave11E2E.cs into Pencil2.Server.Tests/MultiSchool/ and
  resolve gap G-1 (exact cross-session code), or group 'wave11-e2e' will
  legitimately fail at E2E-02. That failure is the honest signal, not a bug.
#>
[CmdletBinding()]
param(
    [string]$BinDir = (Join-Path $env:TEMP 'pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin'),
    [switch]$ConfirmSyntheticLab,
    [switch]$DryRun,
    [switch]$KeepLab
)

$ErrorActionPreference = 'Stop'
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path

$plan = @(
    @{ Name = 'wave11-e2e';        Filter = 'FullyQualifiedName~Wave11TwoSchoolE2E' }
    @{ Name = 'wave10-readiness';  Filter = 'FullyQualifiedName~Wave10ReadinessRegressionTests|FullyQualifiedName~Wave10DefaultOffPolicyTests' }
    @{ Name = 'wave9-integration'; Filter = 'FullyQualifiedName~Wave9IntegrationVerificationTests|FullyQualifiedName~Wave9DefaultOffPolicyTests' }
    @{ Name = 'g2-regression';     Filter = 'FullyQualifiedName~Batch15WiredSubscriptionTests|FullyQualifiedName~Batch15SubscriptionIsolatedTests|FullyQualifiedName~RegistrySchemaTests|FullyQualifiedName~RoutingTests' }
    @{ Name = 'backup-o04-o08';    Filter = 'FullyQualifiedName~Batch11O04EncryptedBackupTests|FullyQualifiedName~Batch11O08EmptyClusterRebuildTests' }
    @{ Name = 'o06-last-alone';    Filter = 'FullyQualifiedName~Batch11O06ConnectionBudgetTests' }
)
$walNote = 'WAL (alone, before O06): .scratch/multi-school/wave-9/recovery-experiment/run-wal-recovery-experiment.ps1'
$appNote = 'G3 app tests (separate project, after server groups): dotnet test dotnet/tests/Pencil2.App.Tests (filter/expectations per wave-10 readiness checklist)'

if ($DryRun) {
    Write-Host 'DRY RUN — plan only, nothing will be created or run:'
    $plan | ForEach-Object { Write-Host "  [$($_.Name)] $($_.Filter)" }
    Write-Host "  [$walNote]"
    Write-Host "  [$appNote]"
    exit 0
}
if (-not $ConfirmSyntheticLab) {
    Write-Error 'Refusing to run without -ConfirmSyntheticLab (synthetic loopback lab only). Use -DryRun to review the plan.'
    exit 2
}

# --- verify prescribed binaries are really PostgreSQL 19.0 -------------------
$postgresExe = Join-Path $BinDir 'postgres.exe'
if (-not (Test-Path $postgresExe)) { throw "PG binaries not found: $BinDir" }
if ((& $postgresExe --version) -notmatch '19\.0') { throw 'Expected PostgreSQL 19.0 binaries.' }

# --- create private lab -------------------------------------------------------
$rand = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$lab = Join-Path $env:TEMP "pencil2-wave11-agent5-lab-$rand"
$data = Join-Path $lab 'data'
New-Item -ItemType Directory -Path $data -Force | Out-Null
$pwFile = Join-Path $lab 'pw.txt'
$pw = 'W11Lab#' + [Guid]::NewGuid().ToString('N').Substring(0, 16) + '!'
Set-Content -Path $pwFile -Value $pw -NoNewLine
& (Join-Path $BinDir 'initdb.exe') -D $data -U postgres --pwfile=$pwFile --auth=scram-sha-256 --encoding=UTF8 | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'initdb failed' }

$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
$listener.Stop()
Add-Content -Path (Join-Path $data 'postgresql.conf') -Value "`nlisten_addresses = '127.0.0.1'`nport = $port`n"

$proc = Start-Process -FilePath $postgresExe -ArgumentList @('-D', $data) `
    -RedirectStandardOutput (Join-Path $lab 'pg.out.log') `
    -RedirectStandardError (Join-Path $lab 'pg.err.log') -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 3

$env:PENCIL2_TEST_POSTGRES19_CS = "Host=127.0.0.1;Port=$port;Database=postgres;Username=postgres;Password=$pw;Pooling=false"
$env:PENCIL2_TEST_POSTGRES_CS = $env:PENCIL2_TEST_POSTGRES19_CS
$env:PENCIL2_REQUIRE_POSTGRES_TESTS = '1'
Write-Host "Lab: $lab (port $port, pid $($proc.Id)) — synthetic data only"

$failed = 0
try {
    $serverTests = Join-Path $RepoRoot 'dotnet\tests\Pencil2.Server.Tests\Pencil2.Server.Tests.csproj'
    foreach ($group in $plan) {
        if ($group.Name -eq 'o06-last-alone') { Write-Host "`n$walNote" }
        Write-Host "`n=== $($group.Name) ==="
        dotnet test $serverTests --filter $group.Filter -p:XunitMaxParallelThreads=1 `
            --logger "trx;LogFileName=$(Join-Path $lab ($group.Name + '.trx'))"
        if ($LASTEXITCODE -ne 0) { $failed++ }
    }
    Write-Host "`n$appNote"
}
finally {
    $pidFile = Join-Path $data 'postmaster.pid'
    if (Test-Path $pidFile) {
        $lines = Get-Content $pidFile
        $labPid = [int]$lines[0]
        $normalize = { param($p) ($p.Trim() -replace '\\', '/').TrimEnd('/').ToLowerInvariant() }
        if ($labPid -eq $proc.Id -and ((& $normalize $lines[1]) -eq (& $normalize $data))) {
            & (Join-Path $BinDir 'pg_ctl.exe') -D $data -m fast stop | Out-Null
        } else {
            throw "Refusing to stop pid ${labPid}: postmaster.pid identity does not match this lab."
        }
    }
    if (-not $KeepLab) {
        if ($lab.StartsWith($env:TEMP, [System.StringComparison]::OrdinalIgnoreCase) -and
            (Split-Path $lab -Leaf) -like 'pencil2-wave11-agent5-lab-*') {
            Remove-Item -Recurse -Force $lab
            Write-Host "`nLab removed: $lab"
        }
    } else { Write-Host "`nLab kept (-KeepLab): $lab" }
}

& $postgresExe --version
if ($failed -gt 0) { Write-Host "`nFAILED groups: $failed (see wave-11 agent-5 report gaps)"; exit 1 }
Write-Host "`nAll groups passed."
exit 0
