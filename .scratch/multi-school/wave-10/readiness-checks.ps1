<#
.SYNOPSIS
  Wave-10 readiness/regression runner (agent-8). LOCAL SYNTHETIC LAB ONLY.

.DESCRIPTION
  Creates a private disposable PostgreSQL 19.0 lab on 127.0.0.1 (loopback,
  SCRAM-SHA-256) from the prescribed binaries, runs the safe readiness
  groups sequentially with -p:XunitMaxParallelThreads=1 and
  PENCIL2_REQUIRE_POSTGRES_TESTS=1, then stops ONLY its own postmaster
  (verified pid + data path inside the lab) and deletes the lab.

  Hard guarantees:
  * Never connects to production (https://nibras.flashhub.net/) or deploys.
  * Never prints connection strings, passwords or tokens (test TRX files
    stay inside the disposable lab and are deleted with it; copy a TRX out
    beforehand with -KeepLab if you need the evidence file).
  * Never edits appsettings.json (ServerPilot.Enabled stays as shipped).
  * No git write operations of any kind.
  * The prescribed PG19 binaries directory is never deleted.

.NOTES
  Known expected failure on the wave-9 tree: the Wave10 cycle-1 cross-tenant
  session assertion expects exact 401 but the server answers 503
  (gap G-1 in readiness-checklist.ar.md). This script exits non-zero while
  that gap stands; that is the honest result, not a script bug.
#>
[CmdletBinding()]
param(
    [string]$BinDir = (Join-Path $env:TEMP 'pencil2-phase6-pg19-30252879f72d4f5fa252ed9a36f34a5d\pgsql\bin'),
    [string]$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path,
    [switch]$KeepLab
)

$ErrorActionPreference = 'Stop'

# --- verify prescribed binaries are really PostgreSQL 19.0 -----------------
$postgresExe = Join-Path $BinDir 'postgres.exe'
if (-not (Test-Path $postgresExe)) { throw "PG binaries not found: $BinDir" }
& $postgresExe --version | Out-Null
$version = (& $postgresExe --version)
if ($version -notmatch '19\.0') { throw "Expected PostgreSQL 19.0 binaries, got: $version" }

# --- create private lab ----------------------------------------------------
$rand = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$lab = Join-Path $env:TEMP "pencil2-wave10-readiness-lab-$rand"
$data = Join-Path $lab 'data'
New-Item -ItemType Directory -Path $data -Force | Out-Null
$pwFile = Join-Path $lab 'pw.txt'
$pw = 'W10Lab#' + [Guid]::NewGuid().ToString('N').Substring(0, 16) + '!'
Set-Content -Path $pwFile -Value $pw -NoNewline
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

$cs = "Host=127.0.0.1;Port=$port;Database=postgres;Username=postgres;Password=$pw;Pooling=false"
$env:PENCIL2_TEST_POSTGRES19_CS = $cs
$env:PENCIL2_TEST_POSTGRES_CS = $cs
$env:PENCIL2_REQUIRE_POSTGRES_TESTS = '1'

Write-Host "Lab: $lab (port $port, pid $($proc.Id)) — synthetic data only"
$failed = 0
try {
    $groups = @(
        @{ Name = 'wave10-readiness'; Filter = 'FullyQualifiedName~Wave10ReadinessRegressionTests|FullyQualifiedName~Wave10DefaultOffPolicyTests' }
        @{ Name = 'wave9-integration-baseline'; Filter = 'FullyQualifiedName~Wave9IntegrationVerificationTests|FullyQualifiedName~Wave9DefaultOffPolicyTests' }
        @{ Name = 'g2-regression'; Filter = 'FullyQualifiedName~Batch15WiredSubscriptionTests|FullyQualifiedName~Batch15SubscriptionIsolatedTests|FullyQualifiedName~RegistrySchemaTests|FullyQualifiedName~RoutingTests' }
    )
    foreach ($group in $groups) {
        Write-Host "`n=== $($group.Name) ==="
        dotnet test (Join-Path $RepoRoot 'dotnet\tests\Pencil2.Server.Tests\Pencil2.Server.Tests.csproj') `
            --filter $group.Filter -p:XunitMaxParallelThreads=1 `
            --logger "trx;LogFileName=$(Join-Path $lab ($group.Name + '.trx'))"
        if ($LASTEXITCODE -ne 0) { $failed++ }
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
    if (-not $KeepLab) {
        # Lab dir is by construction under %TEMP% with our unique prefix.
        if ($lab.StartsWith($env:TEMP, [System.StringComparison]::OrdinalIgnoreCase) -and
            (Split-Path $lab -Leaf) -like 'pencil2-wave10-readiness-lab-*') {
            Remove-Item -Recurse -Force $lab
            Write-Host "`nLab removed: $lab"
        }
    } else {
        Write-Host "`nLab kept (--KeepLab): $lab"
    }
}

# Binaries must still be intact.
& $postgresExe --version
if ($failed -gt 0) { Write-Host "`nFAILED groups: $failed (see checklist gap register)"; exit 1 }
Write-Host "`nAll groups passed."
exit 0
