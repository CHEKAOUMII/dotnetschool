#!/usr/bin/env python3
"""Mandatory multi-school test gate over VSTest TRX results (spec 2.3).

CI (the PostgreSQL 19 job in .github/workflows/dotnet.yml) runs this after
the multi-school test step. The gate fails when any required acceptance test
is missing from the TRX files produced by that same run, was skipped
(outcome NotExecuted) or failed -- even if `dotnet test` itself exited 0,
which is exactly what happens for skipped tests. It never reads secrets or
connection strings; it only inspects test names and outcomes.

Usage:
    python3 verify_required_tests.py <trx-glob-or-path> [<trx> ...]
        [--required <fully-qualified-test-name> ...]
        [--list-required]
    python3 verify_required_tests.py --acceptance-timing timing.trx server.trx desktop.trx

With no --required flags, DEFAULT_REQUIRED_TESTS (the wave-2 batches 02-04
mandatory set, including MultiSchool.HostTests.ConcurrentSchools and
MultiSchool.HostTests.T23ConcurrentRegistration) is enforced.
"""

from __future__ import annotations

import argparse
import glob
import json
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

PASS_OUTCOME = "Passed"

FIXTURE_TESTS = "Pencil2.Server.Tests.MultiSchool.FixtureTests"
ARCHITECTURE_TESTS = "Pencil2.Server.Tests.MultiSchool.ArchitectureTests"
HOST_TESTS = "Pencil2.Server.Tests.MultiSchool.HostTests"
SCHOOL = "Pencil2.Server.Tests.MultiSchool"
TIMING = f"{SCHOOL}.TenantAuthTests.T02LoginFailureTimingIsUniformAcrossRounds"
MATRIX = Path(__file__).with_name("multi_school_acceptance.json")

# VSTest writes one result per xUnit theory row. A single passing example
# must not stand in for the full list of approved and rejected spellings.
MINIMUM_CASES = {
    f"{SCHOOL}.LoginCodeTests.NormalizeAcceptedSpellingsMapToCanonicalForm": 15,
    f"{SCHOOL}.LoginCodeTests.NormalizeSpellingsThatDifferOnlyByCaseDigitsOrOuterSpacesCollide": 5,
    f"{SCHOOL}.LoginCodeTests.NormalizeUnapprovedSpellingsThrowArgumentException": 32,
}

DEFAULT_REQUIRED_TESTS = (
    # MultiSchoolFixture environment handling (no database needed).
    f"{FIXTURE_TESTS}.LoopbackValidationAcceptsLoopbackHostsAndRejectsRemoteHosts",
    f"{FIXTURE_TESTS}.MissingEnvironmentReturnsNullInOptionalModeAndThrowsWhenRequired",
    f"{FIXTURE_TESTS}.RequiredModeFlagAcceptsOnlyOneOrTrue",
    f"{FIXTURE_TESTS}.PostgreSql19RequirementAcceptsOnlyVersion19Range",
    f"{FIXTURE_TESTS}.OwnedResourceNamesAreStrictlyValidated",
    # MultiSchoolFixture provisioned environment + restricted roles (T29).
    f"{FIXTURE_TESTS}.CreateAsyncExposesDistinctLimitedAndAdminConnectionStrings",
    f"{FIXTURE_TESTS}.RegistryStartsEmptyAndRoutingViewIsReadableByRouter",
    f"{FIXTURE_TESTS}.AuditAppenderInsertsAndSupportReadsWhileRouterCannotReadAudit",
    f"{FIXTURE_TESTS}.T29SupportCannotUpdateDeleteOrTruncateAuditEvents",
    f"{FIXTURE_TESTS}.T29AppenderCannotReadUpdateOrDeleteAuditEvents",
    f"{FIXTURE_TESTS}.T29RouterCannotModifyAuditEventsOrTenants",
    f"{FIXTURE_TESTS}.T29SchoolRoleCannotConnectToRegistryDatabase",
    f"{FIXTURE_TESTS}.T29ReviewerRecordsDeniedChangesThroughTheAppendOnlyRole",
    f"{FIXTURE_TESTS}.SchoolIdentityContainsExactlyOneRowMatchingFixtureTenant",
    f"{FIXTURE_TESTS}.SchoolRoleCanSelectIdentityButCannotModifyIt",
    f"{FIXTURE_TESTS}.SchoolRoleCanSelectMigrationHistoryAndPerformDataDmlInOwnDatabase",
    f"{FIXTURE_TESTS}.SchoolRoleCannotPerformDdlOrModifyMigrationHistory",
    f"{FIXTURE_TESTS}.SchoolRoleCannotConnectToOtherSchoolDatabase",
    f"{FIXTURE_TESTS}.SecondFixtureProvisionsDisjointResourcesAndDisposingItLeavesFirstIntact",
    # Architecture guards (spec 2.3).
    f"{ARCHITECTURE_TESTS}.SchoolConnectionCreationIsConfinedToApprovedFactoriesAndTools",
    f"{ARCHITECTURE_TESTS}.ProductionSourceDoesNotHardcodePostgreSqlCredentialsOutsideDesignTimeTools",
    f"{ARCHITECTURE_TESTS}.EndpointHandlersDoNotOpenRawPostgreSqlConnections",
    f"{ARCHITECTURE_TESTS}.TenantFactoriesResolveScopeBeforeBuildingContexts",
    f"{ARCHITECTURE_TESTS}.TenantPathHasNoSharedMutableStaticSchoolState",
    f"{ARCHITECTURE_TESTS}.RegistrySchemaExposesTheProvisioningContractUsedByTheFixture",
    f"{ARCHITECTURE_TESTS}.MultiSchoolFixtureFailsClosedWithoutLoopbackSyntheticEnvironment",
    # Host-level acceptance and live registry checks for batches 02-04.
    f"{HOST_TESTS}.ConcurrentSchools",
    f"{HOST_TESTS}.T23ConcurrentRegistration",
    f"{HOST_TESTS}.FailedWorkRollsBackBothStores",
    f"{HOST_TESTS}.NestedOperationIsRejectedBeforeResolvingAnotherSchool",
    f"{HOST_TESTS}.SessionRevocationCommitsOnlyInItsOwnSchoolAndRollsBackWithTheUnit",
    f"{HOST_TESTS}.RegistryFailureStopsNewWorkWithoutAffectingLiveness",
    f"{SCHOOL}.RegistrySchemaTests.MigrateAsyncIsRepeatableAndCreatesTenantsRoutingAndAuditWithSpecColumns",
    f"{SCHOOL}.RegistrySchemaTests.TenantInsertAppliesDefaultsAndRejectsConflictsAndInvalidValues",
    f"{SCHOOL}.RegistrySchemaTests.RevisionProtectionStaleWriterLosesAndGuardedColumnsCannotRegressOrChange",
    f"{SCHOOL}.RegistrySchemaTests.GrantAsyncGivesRouterAppenderAndSupportOnlyTheirSeparatedPrivileges",
    f"{SCHOOL}.RegistrySchemaTests.AuditEventsAreInsertOnlyWithNullableErrorCodeAndDefaultTimestamp",
    f"{SCHOOL}.RegistrySchemaTests.SchoolIdentityMigrationCreatesSingletonIdentityOutsidePublicAndIsImmutable",
    *MINIMUM_CASES,
    f"{SCHOOL}.RoutingTests.ResolveAsyncCredentialCancellationDoesNotExposeResolverDetails",
    f"{SCHOOL}.RoutingTests.ResolveAsyncNonActiveTenantThrowsNotActiveWithoutResolvingCredentials",
    f"{SCHOOL}.RoutingTests.ResolveAsyncCredentialPointingAtWrongDatabaseThrowsVerificationWithoutLeakingSecrets",
    f"{SCHOOL}.RoutingTests.ResolveAsyncInvalidLoginCodeThrowsArgumentExceptionWithoutTouchingRegistryOrCredentials",
    f"{SCHOOL}.RoutingTests.ResolveAsyncWrongTenantIdentityInSchoolDatabaseThrowsVerification",
    f"{SCHOOL}.RoutingTests.ResolveAsyncMissingTenantIdentityInSchoolDatabaseThrowsVerification",
    f"{SCHOOL}.RoutingTests.ResolveAsyncIncompleteMigrationHistoryThrowsVerification",
    f"{SCHOOL}.RoutingTests.ResolveAsyncUnknownExtraMigrationInHistoryThrowsVerification",
    f"{SCHOOL}.RoutingTests.ResolveAsyncLiveRegistryChangeIsObservedByNextResolve",
    f"{SCHOOL}.RoutingTests.ResolveAsyncCredentialResolverFailureThrows503WithoutLeakingResolverMessage",
    f"{SCHOOL}.TenantScopeTests.InheritedAsyncLocalFlowRefusesAccessAfterDisposal",
    f"{SCHOOL}.TenantScopeTests.TenantAmbientRefusesEveryAccessWithoutAnEnteredOperation",
    f"{SCHOOL}.TenantScopeTests.StampRejectsPostgreSqlContextTargetingAnotherDataSource",
    f"{SCHOOL}.TenantScopeTests.ConcurrentFlowsKeepSeparateTenantOperations",
    f"{SCHOOL}.TenantScopeTests.CancellationRevokesFactoryAccessAndAnotherHostCannotBorrowTheOperation",
    f"{SCHOOL}.TenantFactoryTests.EscapedContextFromPreviousOperationFailsInNextOperation",
    f"{SCHOOL}.TenantFactoryTests.CreateDbContextWithoutTenantScopeFailsClosedForBothFactories",
    f"{ARCHITECTURE_TESTS}.TenantRegistrationDoesNotShareSchoolState",
    "Pencil2.Server.Tests.OperationInventoryPostgreSqlTests.RegisteredMutationsHaveASingleCanonicalOperationOrAnExplicitException",
    "Pencil2.Migrator.Tests.SchoolOperatorTests.O01ConcurrentResumeAfterEveryCheckpointDoesNotReplaceDirector",
    "Pencil2.Migrator.Tests.SchoolOperatorTests.ConcurrentProvisioningRejectsCrossSchoolConnectionsInBothDirections",
    "Pencil2.Migrator.Tests.SchoolOperatorTests.O02UnrelatedDatabaseIsNotModified",
    "Pencil2.Migrator.Tests.SchoolFleetPostgresTests.O03DriftBlocksFleetThenResumeAfterRepairCompletesOnlyMissingSteps",
    "Pencil2.Migrator.Tests.SchoolFleetPostgresTests.O09TwoCompatibleSchemasServeAndFleetMigratesOldToHead",
    "Pencil2.Migrator.Tests.SchoolFleetRunnerTests.O03PartialFailureStopsBatchAndRecordsActualProgress",
    "Pencil2.Migrator.Tests.SchoolFleetRunnerTests.O09RollbackWindowStopsBatchBeforeReserveIsConsumed",
    "Pencil2.Infrastructure.Tests.PostgreSql.PostgresMigrationTests.BlankInstallMigratesEmptyDatabaseToLatestWithHistoryAndConstraints",
    "Pencil2.Infrastructure.Tests.PostgreSql.PostgresMigrationTests.RepeatMigrationRunAtLatestIsNoOp",
    # Wave-8 independent contract/regression set (pure; server TRX).
    f"{SCHOOL}.Wave8ContractRegressionTests.StoredGraceWithoutGraceEndFailsClosedInBothLayers",
    f"{SCHOOL}.Wave8ContractRegressionTests.DatelessContractFailsClosedGateOn",
    f"{SCHOOL}.Wave8ContractRegressionTests.ForeignTenantSubscriptionNeverGovernsGateOnButGateOffParityHolds",
    f"{SCHOOL}.Wave8ContractRegressionTests.DerivedExpiredIsReadOnlyAndNeverDeletesData",
    f"{SCHOOL}.Wave8ContractRegressionTests.UndefinedOperationalStateDeniesInBothGatePositions",
    f"{SCHOOL}.Wave8ContractRegressionTests.DecisionTextNeverCarriesTenantOrSecretMaterial",
    f"{SCHOOL}.Wave8ContractRegressionTests.InvitationResponsesCarryNoSecretShapedMember",
    f"{SCHOOL}.Wave8ContractRegressionTests.InvitationOptionsDefaultToDisabled",
    f"{SCHOOL}.Wave8RecoveryStaticTests.PitrScriptIsProbeOnlySimulationAndRejectsOperationalAcceptanceClaims",
    f"{SCHOOL}.Wave8RecoveryStaticTests.EncryptedRoundtripScriptRejectsCorruptionAndStaysLoopbackOnly",
    f"{SCHOOL}.Wave8RecoveryStaticTests.BackupScriptStreamsAgeEncryptionInsideMoroccoWithRetention",
    f"{SCHOOL}.Wave8RecoveryStaticTests.WalChainCheckerIsReadOnlyEvidenceValidation",
    f"{SCHOOL}.Wave8RecoveryStaticTests.Batch11LabHelpersFailExplicitlyWhenAgeOrPgToolsAreMissing",
    f"{SCHOOL}.Wave8RecoveryStaticTests.CiExcludesOnlyLabHostRecoveryTestsByName",
    f"{SCHOOL}.Wave8RecoveryStaticTests.CiRunsLogicalRecoveryTestsWithProvisionedTools",
    # Wave-8 migrator invitation-schema contracts (pure; provisioning TRX).
    "Pencil2.Migrator.Tests.Wave8InvitationContractTests.MigrationStoresOnlyFingerprintsWithLifetimeAndUniquenessGuards",
    "Pencil2.Migrator.Tests.Wave8InvitationContractTests.MigrationHeaderKeepsFeatureDisabledAndLifetimeUnapproved",
    "Pencil2.Migrator.Tests.Wave8InvitationContractTests.StoreEmbeddedSchemaMatchesMigrationContract",
    # Review #7: logical backup/restore recovery is executable CI. The hosted
    # postgres19 job provisions age + PostgreSQL 19 client tools and runs
    # these; the gate fails when any is missing/skipped/failed in the TRX of
    # this same (commit-matched) run. The solo Batch11O06 load measurement,
    # the physical-WAL driver lab and the Windows-pwsh runbook guards stay
    # lab-host mandatory (pinned by CiExcludesOnlyLabHostRecoveryTestsByName).
    f"{SCHOOL}.Batch11LocalCompletionTests.AgeRoundTripRestoresNonEmptySchoolDatabaseAndPermanentFilesIntoSeparateEmptyDatabase",
    f"{SCHOOL}.Batch11LocalCompletionTests.PointInTimeRestoreInvalidatesPreRestoreSessionByAccessGenerationWhileHealthySchoolKeepsWorking",
    f"{SCHOOL}.Batch11LocalCompletionTests.RestoreMeasurementLargerSyntheticDatasetAgeRoundTripTimingRecordedWithoutAcceptance",
    f"{SCHOOL}.Batch11LocalCompletionTests.RepresentativeSchoolVolumeAgeRoundTripTimingRecordedWithoutAcceptance",
    f"{SCHOOL}.Batch11HttpAfterWalRestoreTests.HttpLoginReadWriteAfterPointInTimeRestoreOfSchoolBWhileSchoolAUnaffected",
    f"{SCHOOL}.Batch11O04EncryptedBackupTests.O04OneFailingTargetIsIsolatedAndHealthyTargetsStayRecoverable",
    # Review #6: activation without matching backup evidence is blocked, and
    # resume after repair does not replace the first directeur.
    "Pencil2.Migrator.Tests.SchoolOperatorTests.MissingBackupEvidenceBlocksActivationThenResumeAfterRepairDoesNotReplaceDirector",
    f"{SCHOOL}.ProductionMultiSchoolCompositionTests.ProductionHostServesTwoIsolatedSchoolsWithFullRouteSurface",
    f"{SCHOOL}.HostTests.ReadOnlyCalendarGetDoesNotSettleExpiredReopeningInStorage",
    f"{SCHOOL}.TenantMinimumVersionReview5Tests.ActiveCompositionCannotLowerServerMinimum",
    # Wave-9/10 integration cycles (wave-11; names verified verbatim in the
    # test sources and against the wave-11 coordinator TRX runs). These pin
    # the live cycle + default-off methods so their deletion/rename cannot
    # pass CI silently (spec 2.3). Wave-10 left this list at the wave-2
    # batches 02-04 set; wave-11 closes that deletion-blindness for the
    # wave-9/10 cycle classes only.
    f"{SCHOOL}.Wave9Integration.Wave9IntegrationVerificationTests.InvitationToLoginToUserAdminTwoSchoolsStayIsolatedWhenChainedOnOneHost",
    f"{SCHOOL}.Wave9Integration.Wave9IntegrationVerificationTests.SubscriptionExpiryAndRecoveryOperationalSuspensionWinsOverRenewalOtherSchoolUnaffected",
    f"{SCHOOL}.Wave9Integration.Wave9IntegrationVerificationTests.GateOnMissingSubscriptionFailsClosedForThatTenantOnly",
    f"{SCHOOL}.Wave9Integration.Wave9IntegrationVerificationTests.SubscriptionPolicyEnabledOnCombinedHostDeniesExpiredSchoolWriteOnly",
    f"{SCHOOL}.Wave9Integration.Wave9IntegrationVerificationTests.FlagsDisabledByDefaultInvitationsUnmappedAndGateOffIgnoresExpiredSubscription",
    f"{SCHOOL}.Wave9Integration.Wave9DefaultOffPolicyTests.FeatureOptionsDefaultToDisabled",
    f"{SCHOOL}.Wave9Integration.Wave9DefaultOffPolicyTests.WritePathInventoryCoversEveryWriteVerbRoute",
    f"{SCHOOL}.Wave9Integration.Wave9DefaultOffPolicyTests.ShippedConfigFilesKeepFeaturesOffAndDesktopInServerPilotMode",
    f"{SCHOOL}.Wave10.Wave10ReadinessRegressionTests.InviteActivateFirstSetupLoginAndUserAdminCycleKeepsTwoSchoolsIsolated",
    f"{SCHOOL}.Wave10.Wave10ReadinessRegressionTests.ExpiredSubscriptionRealWriteDeniedWithCodeAndEmptyReadBackActiveSchoolSucceeds",
    f"{SCHOOL}.Wave10.Wave10ReadinessRegressionTests.OperationalSuspensionThenReactivationKillsOldSessionAndAdmitsFreshLoginOnly",
    f"{SCHOOL}.Wave10.Wave10ReadinessRegressionTests.DefaultsDisabledAbsentKeysChangeNoBehaviourExpiredSchoolWritesFully",
    f"{SCHOOL}.Wave10.Wave10DefaultOffPolicyTests.FeatureOptionsDefaultToDisabled",
    f"{SCHOOL}.Wave10.Wave10DefaultOffPolicyTests.WritePathInventoryCoversEveryWriteVerbRoute",
    f"{SCHOOL}.Wave10.Wave10DefaultOffPolicyTests.ShippedConfigFilesKeepFeaturesOffAndDesktopInServerPilotMode",
)


def test_key(test_name: str) -> str:
    """Strip theory parameters so plain and data-driven results share a key."""
    return test_name.split("(", 1)[0].strip()


def matches(required: str, actual: str) -> bool:
    return test_key(required) == test_key(actual)


def expand_paths(patterns: list[str]) -> tuple[list[Path], list[str]]:
    """Expand TRX paths/globs; returns (files, problems for unmatched patterns)."""
    files: list[Path] = []
    problems: list[str] = []
    seen: set[Path] = set()
    for pattern in patterns:
        matched = sorted(glob.glob(pattern, recursive=True))
        if not matched and Path(pattern).is_file():
            matched = [pattern]
        if not matched:
            problems.append(f"no TRX file matched pattern: {pattern}")
            continue
        for candidate in matched:
            path = Path(candidate)
            if not path.is_file():
                continue
            resolved = path.resolve()
            if resolved not in seen:
                seen.add(resolved)
                files.append(path)
    return files, problems


def collect_results(path: Path) -> list[tuple[str, str]]:
    """Return (testName, outcome) pairs from one TRX document."""
    tree = ET.parse(path)
    results: list[tuple[str, str]] = []
    summaries = [element for element in tree.getroot()
                 if element.tag.rsplit("}", 1)[-1] == "ResultSummary"]
    # VSTest reports class teardown failures at run level even when every case passed.
    if len(summaries) != 1 or summaries[0].get("outcome") not in ("Completed", "Passed"):
        raise ValueError("missing or unsuccessful TRX run summary")
    for element in tree.findall("./{*}Results/{*}UnitTestResult"):
        name = element.get("testName") or ""
        outcome = element.get("outcome") or ""
        if not name:
            raise ValueError("missing TRX case name")
        results.append((name, outcome))
    if not results:
        raise ValueError("empty TRX results")
    counters = summaries[0].findall("{*}Counters")
    if len(counters) != 1:
        raise ValueError("missing or duplicate TRX counters")
    counts = counters[0].attrib
    if (any(int(counts.get(key, "-1")) != len(results) for key in ("total", "executed", "passed"))
            or "failed" not in counts
            or any(int(value) != 0 for key, value in counts.items() if key not in ("total", "executed", "passed"))):
        raise ValueError("incomplete or unsuccessful TRX counters")
    return results


def acceptance_failures(timing: Path, patterns: list[str]) -> list[str]:
    """Check full display names, including every approved xUnit theory row."""
    files, failures = expand_paths(patterns)
    try:
        matrix = json.loads(MATRIX.read_text(encoding="utf-8"))
        if not isinstance(matrix, dict) or set(matrix) != {f"T{i:02}" for i in range(1, 31)}:
            return ["acceptance matrix must contain exactly T01 through T30"]
        for key, names in matrix.items():
            if (not isinstance(names, list) or not names
                    or not all(isinstance(n, str) and n.strip() for n in names)
                    or len(names) != len(set(names))):
                return [f"invalid or empty acceptance mapping: {key}"]
        if TIMING not in matrix["T02"] or collect_results(timing) != [(TIMING, PASS_OUTCOME)]:
            return ["T02 timing must pass alone in its own TRX"]
        passed = {TIMING}
        for path in files:
            for name, outcome in collect_results(path):
                if name == TIMING:
                    failures.append(f"T02 timing mixed with other runs: {path}")
                if outcome != PASS_OUTCOME:
                    failures.append(f"{path}: {outcome or 'unknown'}: {name}")
                else:
                    passed.add(name)
        for key, names in matrix.items():
            failures.extend(f"{key} missing required case: {n}" for n in names if n not in passed)
    except (ET.ParseError, OSError, ValueError) as exc:
        failures.append(f"invalid acceptance evidence: {exc}")
    return failures


def evaluate(patterns: list[str], required: list[str] | tuple[str, ...]) -> list[str]:
    """Return gate failure messages; an empty list means the gate passes."""
    failures: list[str] = []
    files, problems = expand_paths(patterns)
    failures.extend(problems)
    if not files:
        failures.append("no TRX files were provided or matched; required tests cannot be verified")

    results: list[tuple[str, str]] = []
    for path in files:
        try:
            results.extend(collect_results(path))
        except (ET.ParseError, OSError, ValueError) as exc:
            failures.append(f"could not parse TRX file {path}: {exc}")

    for required_name in required:
        matched = [(name, outcome) for name, outcome in results if matches(required_name, name)]
        if not matched:
            failures.append(f"missing required test: {required_name}")
            continue
        minimum = MINIMUM_CASES.get(required_name, 1)
        distinct = len({name for name, _ in matched})
        if distinct < minimum:
            failures.append(f"incomplete required test: {required_name} ({distinct}/{minimum} distinct cases)")
        for name, outcome in matched:
            if outcome != PASS_OUTCOME:
                failures.append(
                    f"required test did not pass (outcome={outcome or 'unknown'}): {name}"
                )
    return failures


def run(patterns: list[str], required: list[str] | tuple[str, ...]) -> int:
    failures = evaluate(patterns, required)
    if failures:
        print("Mandatory multi-school test gate FAILED:", file=sys.stderr)
        for failure in failures:
            print(f"  - {failure}", file=sys.stderr)
        return 1
    print(
        f"Mandatory multi-school test gate passed: "
        f"{len(required)} required test(s) present and passing."
    )
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Fail unless every mandatory multi-school test is present "
        "and Passed in the given TRX file(s)."
    )
    parser.add_argument(
        "trx",
        nargs="*",
        help="TRX file path(s) or glob pattern(s), e.g. "
        "'tests/Pencil2.Server.Tests/**/TestResults/postgres19-multischool.trx'.",
    )
    parser.add_argument(
        "--required",
        action="append",
        dest="required_tests",
        metavar="TEST_NAME",
        help="Required fully qualified test name (repeatable). "
        "Overrides the default mandatory set when provided.",
    )
    parser.add_argument(
        "--list-required",
        action="store_true",
        help="Print the default mandatory test list and exit.",
    )
    parser.add_argument("--acceptance-timing", type=Path, metavar="T02_TRX",
                        help="Check T01-T30 with this isolated timing run and the listed server and desktop runs")
    args = parser.parse_args(argv)
    if args.acceptance_timing and (args.required_tests or args.list_required):
        parser.error("acceptance requires the complete matrix")

    if args.list_required:
        for name in DEFAULT_REQUIRED_TESTS:
            print(name)
        return 0

    if not args.trx:
        parser.error("at least one TRX path or glob pattern is required")

    if args.acceptance_timing:
        failures = acceptance_failures(args.acceptance_timing, args.trx)
        if failures:
            print("\n".join(failures), file=sys.stderr)
            return 1
        print("T01-T30 passed, including isolated T02 timing.")
        return 0

    required = args.required_tests if args.required_tests else list(DEFAULT_REQUIRED_TESTS)
    return run(args.trx, required)


if __name__ == "__main__":
    sys.exit(main())
