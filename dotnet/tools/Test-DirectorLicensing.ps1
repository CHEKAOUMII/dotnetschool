<#
.SYNOPSIS
    Unit 18 focused executable acceptance harness for director personal licensing.

.DESCRIPTION
    Runs the DirectorLicenseEndToEnd integration tests (composition /
    capabilities / invalid activation, anti-rollback V22/V25/V30, pure and
    live PostgreSQL 19) together with the neighbouring coverage guards
    (Batch15 write-path inventory, DirectorLicense baseline V01/V24) against
    a disposable loopback PostgreSQL 19 server supplied through
    PENCIL2_TEST_POSTGRES19_CS, with PENCIL2_REQUIRE_POSTGRES_TESTS=1.

    The gate is TRX-based, not exit-code based: it parses the TRX produced
    by THIS run and fails when any required test is missing, skipped
    (outcome other than Passed / notExecuted counter above zero), or failed,
    when the TRX counters disagree with the result rows, or when a coverage
    guard class produced no passing case at all. Connection-string values
    are never printed; TRX files are written outside the source tree.

    This harness deliberately does NOT claim V01-V31 coverage. It executes
    its own slice (V01 composition, V22/V25/V30 anti-rollback) plus the
    named neighbouring guards; the remaining V-cases belong to the unit
    test classes run by the parent's full-suite pass and are listed as gaps
    in the output.

.PARAMETER ResultsDirectory
    Directory for TRX output. Defaults to a fresh folder under %TEMP%.

.PARAMETER FullServerSuite
    Also run the whole Pencil2.Server.Tests project unfiltered (verification.md
    full-suite shape) into full-server.trx and apply the same no-skip gate
    to it. Off by default because it is slow.

.EXAMPLE
    $env:PENCIL2_TEST_POSTGRES19_CS = 'Host=127.0.0.1;Port=5432;Database=postgres;Username=...;Password=...'
    ./dotnet/tools/Test-DirectorLicensing.ps1
#>
[CmdletBinding()]
param(
    [string]$ResultsDirectory,
    [switch]$FullServerSuite
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir '..\..')).Path
$testProject = Join-Path $repoRoot 'dotnet\tests\Pencil2.Server.Tests\Pencil2.Server.Tests.csproj'

# Required tests owned by this harness (fully qualified; theory rows are
# matched on the part before '('). Keep in sync with
# DirectorLicenseEndToEnd*Tests.cs -- a renamed or deleted test must fail
# this gate, not vanish silently.
$requiredTests = @(
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.V01E2EDisabledByDefaultNoDirectorRoutesExistingSurfaceKept',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.V01E2EDisabledExplicitFalseIgnoresInvalidDirectorSettingsAndMapsNothing',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.InvalidActivationEnabledWithoutSubscriptionEnforcementFailsClosedAndRegistersNothing',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.InvalidActivationEnabledWithEnforcementAbsentFailsClosedAndRegistersNothing',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.InvalidActivationEnabledMissingEachConnectionFailsClosedWithoutEchoingSecrets',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.InvalidActivationEnabledWhitespaceConnectionValueFailsClosed',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.InvalidActivationEnabledHostBootThrowsBeforeAnyAppExists',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.V25E2EEnabledCapabilitiesAnswersWithoutSchoolCodeOrSession',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.V25E2EEnabledProtectedRoutesRejectUnauthenticated',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.V25E2EEnabledRouteInventoryContainsContractSurfaceExactlyOnce',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.V25E2EEnabledPlatformWebAssetServedOutsideTenantPipeline',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndCompositionTests.V01E2EDisabledPlatformWebAssetRouteAbsent',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V25PureLegacyModeLegacyGovernsAndPersonalFactsGrantNothing',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V25PureShadowModeLegacyGovernsPersonalIsComparisonOnly',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V22PurePersonalModeLegacyRecordIsIgnoredEntirely',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V22PureFrozenAndUnknownModesFailClosedWithValidFacts',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V30PureCutoffEffectiveByStoredInstantAndAssignmentVersionPin',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V30PureOperationalSuspensionWinsAndTrialNeverOpensSchool',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V25LivePersonalTenantGovernsWhileLegacyNeighborStaysLegacy',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V22LiveDbGuardsRejectRollbackRemigrationPreservesCutover',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V30LiveEvaluatorRechecksAfterCutoffVersionBumpAndExpiryInstant',
    'Pencil2.Server.Tests.DirectorLicensing.DirectorLicenseEndToEndAntiRollbackTests.V30LiveSchoolSessionRecheckedPerRequestAfterRegistrySuspension'
)

# Neighbouring coverage guards that must each contribute at least one
# passing case to the same TRX (matched by substring, so their internal
# method renames do not silently empty the class).
$coverageGuards = @(
    'Batch15SubscriptionWriteCoverageTests',
    'Batch15WiredSubscriptionTests',
    'DirectorLicenseBaselineV01Tests',
    'DirectorLicenseBaselineV24Tests'
)

function Test-LoopbackConnectionString([string]$ConnectionString) {
    # Mirror of MultiSchoolFixture.IsLoopbackConnectionString, simplified:
    # every Host= segment must be loopback-only; a missing Host fails closed.
    # The value itself is never echoed.
    $foundHost = $false
    foreach ($segment in ($ConnectionString -split ';')) {
        $eq = $segment.IndexOf('=')
        if ($eq -le 0) { continue }
        $key = $segment.Substring(0, $eq).Trim()
        if ($key -ieq 'Host' -or $key -ieq 'Server') {
            $foundHost = $true
            $value = $segment.Substring($eq + 1).Trim().Trim('"', "'")
            foreach ($part in ($value -split ',')) {
                $candidate = $part.Trim().Trim('[', ']')
                $isLoopback = $candidate -ieq 'localhost'
                if (-not $isLoopback) {
                    $ip = $null
                    if ([System.Net.IPAddress]::TryParse($candidate, [ref]$ip)) {
                        $isLoopback = [System.Net.IPAddress]::IsLoopback($ip)
                    }
                }
                if (-not $isLoopback) { return $false }
            }
        }
    }
    return $foundHost
}

function Get-TrxResults([string]$Path) {
    [xml]$report = Get-Content -LiteralPath $Path -Raw -Encoding UTF8
    $ns = New-Object System.Xml.XmlNamespaceManager($report.NameTable)
    $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $summary = $report.SelectSingleNode('//t:ResultSummary', $ns)
    if ($null -eq $summary) { throw "TRX $Path has no ResultSummary." }
    $counters = $summary.SelectSingleNode('t:Counters', $ns)
    $rows = @($report.SelectNodes('//t:UnitTestResult', $ns) | ForEach-Object {
        [pscustomobject]@{ Name = [string]$_.testName; Outcome = [string]$_.outcome }
    })
    [pscustomobject]@{
        Counters = $counters
        Rows     = $rows
        SummaryOutcome = [string]$summary.outcome
    }
}

function Test-TrxGate {
    param(
        [string]$Path,
        [string[]]$Required,
        [string[]]$Guards,
        [switch]$RequireAllPassed
    )

    $failures = [System.Collections.Generic.List[string]]::new()
    if (-not (Test-Path -LiteralPath $Path)) {
        return @("missing TRX file: $Path")
    }

    try {
        $trx = Get-TrxResults $Path
    }
    catch {
        return @("could not parse TRX $Path`: $($_.Exception.Message)")
    }

    $c = $trx.Counters
    $total = [int]$c.total; $executed = [int]$c.executed; $passed = [int]$c.passed
    $failed = [int]$c.failed; $notExecuted = [int]$c.notExecuted

    Write-Host ("TRX {0}: total={1} executed={2} passed={3} failed={4} notExecuted(skipped)={5} runOutcome={6}" -f `
        (Split-Path -Leaf $Path), $total, $executed, $passed, $failed, $notExecuted, $trx.SummaryOutcome)

    if ($total -ne $trx.Rows.Count) {
        $failures.Add("TRX counters disagree with result rows (total=$total rows=$($trx.Rows.Count)).")
    }
    if ($failed -ne 0) { $failures.Add("TRX reports $failed failed test(s).") }
    if ($notExecuted -ne 0) {
        $failures.Add("TRX reports $notExecuted skipped/not-executed test(s); required-mode runs must not skip.")
    }
    if ($RequireAllPassed) {
        foreach ($row in $trx.Rows) {
            if ($row.Outcome -ne 'Passed') {
                $failures.Add("non-passed result ($($row.Outcome)): $($row.Name)")
            }
        }
    }

    $passedNames = @{}
    foreach ($row in $trx.Rows) {
        if ($row.Outcome -eq 'Passed') {
            $key = ($row.Name -split '\(', 2)[0].Trim()
            $passedNames[$key] = $true
        }
    }

    foreach ($name in $Required) {
        if (-not $passedNames.ContainsKey($name)) {
            $failures.Add("required test missing or not passed: $name")
        }
    }

    foreach ($guard in $Guards) {
        $hit = $trx.Rows | Where-Object { $_.Outcome -eq 'Passed' -and $_.Name.Contains($guard) } | Select-Object -First 1
        if ($null -eq $hit) {
            $failures.Add("coverage guard produced no passing case: $guard")
        }
    }

    return $failures.ToArray()
}

# ------------------------------------------------------------------ preflight

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'dotnet SDK not found on PATH.'
}
if ([string]::IsNullOrWhiteSpace($env:PENCIL2_TEST_POSTGRES19_CS)) {
    throw 'PENCIL2_TEST_POSTGRES19_CS is not set. Point it at a disposable loopback PostgreSQL 19 server (synthetic data only); the value is never logged by this script.'
}
if (-not (Test-LoopbackConnectionString $env:PENCIL2_TEST_POSTGRES19_CS)) {
    throw 'PENCIL2_TEST_POSTGRES19_CS must name loopback hosts only (127.0.0.1, ::1, localhost); refusing to run.'
}
if (-not (Test-Path -LiteralPath $testProject)) {
    throw "Server test project not found: $testProject"
}

if ([string]::IsNullOrWhiteSpace($ResultsDirectory)) {
    $ResultsDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ('pencil2-director-licensing-' + [guid]::NewGuid().ToString('N'))
}
New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
Write-Host "Results directory: $ResultsDirectory"
Write-Host ("dotnet: {0}" -f (dotnet --version))

$previousRequire = $env:PENCIL2_REQUIRE_POSTGRES_TESTS
$env:PENCIL2_REQUIRE_POSTGRES_TESTS = '1'
$failures = [System.Collections.Generic.List[string]]::new()

try {
    $focusFilter = 'FullyQualifiedName~DirectorLicenseEndToEnd|FullyQualifiedName~Batch15SubscriptionWriteCoverageTests|FullyQualifiedName~Batch15WiredSubscriptionTests|FullyQualifiedName~DirectorLicenseBaseline'
    $focusTrx = Join-Path $ResultsDirectory 'director-licensing-e2e.trx'

    Write-Host '--- Focused director-licensing run (required mode) ---'
    & dotnet test $testProject --filter $focusFilter `
        --logger "trx;LogFileName=$(Split-Path -Leaf $focusTrx)" `
        --results-directory $ResultsDirectory
    $focusExit = $LASTEXITCODE
    if ($focusExit -ne 0) {
        $failures.Add("dotnet test (focused) exited $focusExit.")
    }

    foreach ($f in (Test-TrxGate -Path $focusTrx -Required $requiredTests -Guards $coverageGuards)) {
        $failures.Add($f)
    }

    if ($FullServerSuite) {
        $fullTrx = Join-Path $ResultsDirectory 'full-server.trx'
        Write-Host '--- Full Pencil2.Server.Tests run (required mode) ---'
        & dotnet test $testProject `
            --logger "trx;LogFileName=$(Split-Path -Leaf $fullTrx)" `
            --results-directory $ResultsDirectory
        $fullExit = $LASTEXITCODE
        if ($fullExit -ne 0) {
            $failures.Add("dotnet test (full server suite) exited $fullExit.")
        }
        foreach ($f in (Test-TrxGate -Path $fullTrx -Required $requiredTests -Guards @() -RequireAllPassed)) {
            $failures.Add($f)
        }
    }
}
finally {
    if ($null -eq $previousRequire) {
        Remove-Item Env:PENCIL2_REQUIRE_POSTGRES_TESTS -ErrorAction SilentlyContinue
    }
    else {
        $env:PENCIL2_REQUIRE_POSTGRES_TESTS = $previousRequire
    }
}

Write-Host ''
Write-Host 'Coverage statement (honest scope of this harness):'
Write-Host '  Executed here: V01 composition/disabled-default, invalid activation settings,'
Write-Host '  /api/v1/capabilities + protected-route classification (V25), anti-rollback'
Write-Host '  guards V22/V25/V30 at pure-evaluator, live-DB and HTTP-recheck layers, plus'
Write-Host '  Batch15 write-path inventory and DirectorLicenseBaseline V01/V24 guards.'
Write-Host '  NOT executed here (owned by unit classes / parent full run): V02-V21 except the'
Write-Host '  remigration-preservation assertion folded into V22, V23, V24 beyond baseline,'
Write-Host '  V26-V29, V31, Windows-client journeys, and HTTP-level Personal-mode school'
Write-Host '  enforcement (tenant-path wiring is beyond the layers available to this harness).'

if ($failures.Count -gt 0) {
    Write-Host ''
    Write-Host 'Director licensing acceptance gate FAILED:'
    foreach ($failure in $failures) {
        Write-Host "  - $failure"
    }
    exit 1
}

Write-Host ''
Write-Host 'Director licensing acceptance gate passed: all required tests present, passed, zero skipped.'
exit 0
