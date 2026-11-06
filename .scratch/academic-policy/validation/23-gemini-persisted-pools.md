# 23 — Gemini High: independent persisted pool multiplicity and repeated-verification repair

Date: 2026-11-05.
Implementer: AGY-CHEKAOUMI-PRO / gemini-3.8-flash (thinking_level high).
Reviewer: Sol (parent, sole build/test runner).
Scope: Ticket 23 — RulePackageCorrectionPlan persisted pools and package regression tests.
Canonical Status: `ready-for-agent` preserved.
Execution: All tests explicitly **NOT RUN**.

## Summary of changes

### 1. Root cause addressed
In `RulePackageCorrectionPlan`, `AllowsNewRow` previously consumed `_coefficientPool`, `_examCountPool`, `_weightPool`, and `_policyPool` as pending ChangeTracker effects were validated. `VerifySuccessorType` then selected those exact same mutated dictionaries as `newPool` and attempted to call `ConsumeNewRow` again on independently read persisted rows. As a result, legitimate rows had a remaining counter of 0 and failed with:
`The confirmed package successor contains an unreviewed row.`
Furthermore, repeated calls to `RequireCompletedAsync` mutated permanent expectations, preventing independent repeated verification.

### 2. Implementation details
In `dotnet/src/Pencil2.Infrastructure/Data/StageRules/RulePackageCorrectionPlan.cs`:
- **Separated permanent expectations from pending validation bookkeeping:**
  - Defined immutable expectation dictionaries: `_expectedCoefficients`, `_expectedExamCounts`, `_expectedWeights`, `_expectedPolicies`. These are derived at construction directly from the reviewed `RulePackage` and are never mutated.
  - Defined mutable pending validation counters: `_pendingCoefficients`, `_pendingExamCounts`, `_pendingWeights`, `_pendingPolicies`. These are initialized from the expected counts and are decremented by `AllowsNewRow` as ChangeTracker entities are processed.
- **Fresh local multiset per verification:**
  - Added `CreateExpectedPool(string type)` which creates a new `Dictionary<string, int>` populated from the immutable expected dictionaries.
  - In `VerifySuccessorType`, `Dictionary<string, int> newPool = CreateExpectedPool(type);` initializes a fresh local multiset for each check.
- **Two-way verification & missing/duplicate/altered row detection:**
  - Persisted rows consumed via `ConsumeNewRow(newPool, key)`. Any extra, duplicate, or altered row causes `ConsumeNewRow` to return `false` and throw `The confirmed package successor contains an unreviewed row.` (or unreviewed policy).
  - At the end of `VerifySuccessorType`, `if (newPool.Values.Any(count => count != 0))` verifies that all expected rows were persisted, throwing `The confirmed package publication missed reviewed rows.` if any reviewed row was missing.
  - In `RequireCompletedAsync`, `_pending*.Values.Any(count => count != 0)` verifies that all reviewed rows passed through ChangeTracker pending validation.
- **Independent repeated verification:**
  - Because `_expected*` dictionaries are immutable and `newPool` and `frozenByType` are created/cloned afresh for each call, repeated calls to `RequireCompletedAsync` or `VerifySuccessorType` succeed without mutating permanent expectations.

### 3. Preserved parent mechanics
- Static `AuditAssert.ParseContentHash` (ordinary static class, not nested extension method).
- Required `Encryption` and `Lookups` imports.
- Long ticks timestamp variables.
- `Database.CurrentTransaction!.RollbackAsync()`.
- Static/parameterized trigger and query SQL without interpolated IDs.
- Await-return stamp in `VerifyAssignmentsAsync`.
- String indexer on `PropertyValues`.
- `CycleProfileAssignment` alias.
- Ambient `ConfirmedCorrection` instance binding, actor/reason/roles/stamp/destination, trusted frozen old state, closed-only source selection, no historical auto-seed, one-shot token, savepoint rollback, and current-year publication behavior.

### 4. Tests delivered in `dotnet/tests/Pencil2.Infrastructure.Tests/StageRules/HistoricalRulePackageTests.cs`
- `HistoricalPublishCreatesSuccessorAndPreservesHistory`: Positive historical publication creating successor and preserving history.
- `HistoricalEmptyCategoryPackagePublishesAndPreservesOtherCycles`: Verifies that a package with empty categories (`coefficients = []`, `counts = []`, `weights = []`) publishes cleanly, tombstones old selected-cycle rules, and preserves other cycles' rules and policies.
- `MixedCycleHistoricalPublicationPreservesOtherCycleRulesAndPolicy`: Verifies that updating a target cycle preserves other cycles' rules and policies byte-for-byte in the successor.
- `RepeatedPersistedVerificationIsIndependentAndDoesNotMutateExpectations`: Verifies that calling `plan.RequireCompletedAsync` multiple times on the same plan succeeds independently without mutating expectations.
- `MissingPersistedRowFailsGuardedVerificationAndRollsBack` (with `hostileReached` marker): Hostile deletion of a persisted row from the DB before `RequireCompletedAsync` fails with `The confirmed package publication missed reviewed rows.`, reaching the hostile assertion step and rolling back.
- `DuplicatePersistedRowFailsGuardedVerificationAndRollsBack` (with `hostileReached` marker): Hostile insertion of a duplicate persisted row directly via SQL fails with `The confirmed package successor contains an unreviewed row.`, reaching the hostile assertion step and rolling back.
- `AlteredPersistedRowFailsGuardedVerificationAndRollsBack` (with `hostileReached` marker): Hostile modification of a persisted row's coefficient to an unreviewed value fails with `The confirmed package successor contains an unreviewed row.`, reaching the hostile assertion step and rolling back.

## Exact touched files

1. `dotnet/src/Pencil2.Infrastructure/Data/StageRules/RulePackageCorrectionPlan.cs`
2. `dotnet/tests/Pencil2.Infrastructure.Tests/StageRules/HistoricalRulePackageTests.cs`
3. `.scratch/academic-policy/issues/23-historical-rule-package-correction.md`
4. `.scratch/academic-policy/validation/23-gemini-persisted-pools.md`

## Tests NOT RUN

No dotnet commands (build, test, format, MSBuild) were executed. All tests are delivered as source code explicitly **NOT RUN**.

## Parent commands for verification

```powershell
# Build normal Release solution
dotnet build dotnet/Pencil2.sln -c Release --no-restore -m:1 -warnaserror -v:q

# Run package-lane Infrastructure tests
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release --no-build --no-restore -m:1 --filter 'FullyQualifiedName~HistoricalRulePackageTests|FullyQualifiedName~RulePackagePublicationTests|FullyQualifiedName~HistoricalRuleCorrectionTests' -v:q

# Run package-lane UI tests
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj -c Release --no-build --no-restore -m:1 --filter 'FullyQualifiedName~HistoricalRulePackageUiTests|FullyQualifiedName~RulePackageUiTests|FullyQualifiedName~HistoricalRuleCorrectionUiTests' -v:q
```

## Risks and boundaries

- **Shared guards boundary:** The implementation relies on the parent's merged guard hooks (`AcademicWriteGuard`, `ClosedYearBackstop`, `RulePolicyWriteGuard`). No shared guard files were touched in this task.
- **Transaction boundary:** Service owns its own `DbContext` and private transaction with completion verification right before commit.
