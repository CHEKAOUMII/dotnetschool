# Crouton Infrastructure regression repairs — 2026-11-06

Status: source-only delivery. No dotnet/build/test/format command was run by this task (parent owns all such commands).
Parent must independently review diffs and rerun the full Infrastructure suite; no green claim is made here.

Baseline repro: `.scratch/academic-policy/validation/review-tests/review-infrastructure.trx`
(1,062 pass / 37 fail / 0 skip / 1,099 total). Counts reconciled per owned file:
AbsenceServiceAtomicity 8, AbsencePersistence 3, StudentCommandAtomicity 6, FkMatrix 2,
SchoolHoliday 1, Staff 1, DbContextLease 1, LookupPlumbing 1, ImportAudit 1,
GradeImportCommit 9, FetTimetable 1, PprTeachers 3 = 37.

Continued the failed AGY partial edit in `Data/AbsenceServiceAtomicityTests.cs` (Year already
`2025/2026`, `TestClock` added but unused) by completing clock injection; absorbed its
slash-year change as the correct canonical form. All other edits are behavioral fixture repairs,
except the LookupPlumbing draft-referrer and DbContextLease allowlist entries described below.
No production file was edited; no Application/App code, DbContext/EfUnitOfWork/guard/audit
shared files, movement/profile correction code/tests, plan/issues/review docs, schema, or
dependencies were touched. No assertion was weakened, no skip added.

## Root cause (common)

`AcademicWriteGuard.EvaluateYear` validates canonical `YYYY/YYYY` (`SchoolYearCalendar.ValidateSchoolYear`),
derives the current year from the injected `TimeProvider` (Aug–Jul rule), and refuses
non-current years (`NON_CURRENT_SCHOOL_YEAR`) or closed years (`YEAR_CLOSED`) before any
atomicity/rollback logic. The frozen tests used H2-2025 data years with the system clock
(2026-11-06 ⇒ current `2026/2027`) — or, in two files, the hyphen form `2025-2026`, which
fails validation (`INVALID_SCHOOL_YEAR`) — so every write returned early at the guard.
Two services also default to a null calendar snapshot, which the guard treats as closed.
`ClosedYearBackstop` is skipped in these harnesses (no snapshot accessor installed), so the
blocker is the Application guard, not the EF backstop.

## Behavioral fixture repairs (all 37)

### Absence (11)

- `Data/AbsenceServiceAtomicityTests.cs` (8): injected the existing fixed `TestClock`
  (2025-10-15, ⇒ `2025/2026`) as the `AbsenceService` time provider at all 4 construction
  sites (helper + `WritesUseTheActorCycle…` + 2 concurrent local services). The default guard
  shares that clock, so `SaveBulk`/`ReplaceByYear`/`RecordDailySave`/`ImportMonthly` now reach
  validation, the injected mid-batch failure, and rollback assertions. Dates: `2025-10-07`
  (Tue, past vs 10-15); `Month="2025-10"` is `YYYY-MM` per `AbsenceMonth` and stays valid.
- `Data/AbsencePersistenceTests.cs` (3): `Year` `2025-2026` → `2025/2026`; added `TestClock`
  2025-12-01 (covers the 2025-11-12 manual-month case, all dates past, same current year)
  and injected it in `CreateService`. The year string is an opaque repo key elsewhere, so
  direct-repo tests are unaffected; service tests now pass the guard to reach daily/monthly
  delta and session-status logic.
- `Data/SchoolHolidayValidationTests.cs` (1): replaced `TimeProvider.System` with `TestClock`
  2025-11-20 (after the 2025-11-18 Tue holiday, in-year) so `RecordDailySaveAsync` reaches
  `ValidateDailyDate` and returns `HOLIDAY` instead of the guard refusal.

### Student commands (8)

- `Data/StudentCommandAtomicityTests.cs` (6): added `TestClock` 2025-10-15 and passed it as
  `clock:` to `StudentCommandService` (its default guard shares that clock). `AddMovement`
  departure `2025-10-05`, `DeleteByYear`, and `BulkUpsert` now reach the unit so the injected
  status/cascade failures prove rollback and the counting-factory single-context assertion
  still exercises the real year clear.
- `Data/FkMatrixTests.cs` (2): added the same `TestClock` and passed it to all 4
  `StudentCommandService` constructions in the level-freeze tests. Create/Bulk now pass the
  guard and prove `Level` is ignored; the two `UpdateAsync` tests had no year trigger
  (null existing) and are unchanged in behavior.

### Staff (1)

- `Data/StaffRepositoriesRoundTripTests.cs::ResolveGradesUpdatesIdentityAndCreatesManagerReviewSuggestions`:
  `AssignmentReviewService` defaults to a null snapshot (guard ⇒ `YEAR_CLOSED`). Injected a
  fixed clock (2025-10-15, reusing the file's `MutableClock`) and an explicit
  `AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock)`.
  Capability checks (manager + `GradesWrite`/`TeachersWrite`) still fire; the test reaches
  `ListUnresolvedTeacherAsync`/`ResolveTeacherAsync` and its 2-updated/1-suggestion assertions.
  Flag for parent: this mirrors other services' permissive default but is NOT a production
  change — production wiring must supply the real calendar snapshot; see Risks.

### Import pipelines (13 of the 37)

- `ImportCenter/ImportAuditAtomicityTests.cs` (1): year `2025-2026` → `2025/2026`; injected
  `TestClock` 2025-10-15 into `ImportPipeline`. The commit now passes the guard, runs the
  committer inside the unit, and the `InvalidOperationException` audit fault propagates
  (it is not an "expected" `UserFacingException`, so the pipeline's `catch (Exception)`
  rethrows) with the inserted cycle rolled back.
- `ImportCenter/GradeImportCommitTests.cs` (9): added `TestClock` 2025-10-15 and injected it
  into every clock-bearing dependency: `GradeService`, `GradesCommitter`, `GradeImportUndoService`,
  `EfImportAuditSink`, and `ImportPipeline`. All three guards default to permissive snapshots
  sharing their clock, so commit/undo/audit-fault paths execute; the `NON_CURRENT_SCHOOL_YEAR`
  early return that produced the `Assert.Null`/`GRADE_CHANGES_UNCONFIRMED` failures is gone.
  Term-lock/concurrency semantics are untouched (no term check exists in this path).
- `ImportCenter/FetTimetableCommitIntegrationTests.cs` (1): injected `TestClock` into
  `FetTimetableCommitter` and `ImportPipeline`. Commit now reaches the audit fault and the
  timetable write rolls back; the direct committer test keeps its save/readback assertions.
- `ImportCenter/PprTeachersCommitTests.cs` (3): `AffiliationService` also defaults to a null
  snapshot (⇒ `YEAR_CLOSED` in `AddManualAsync`/`ApplyMinistryImportAsync`, including via
  `PprTeachersCommitter`). Added `TestClock` + `CreateAffiliations` helper injecting
  `AcademicWriteGuard(actor, Permissive…, clock)` and the clock, and used it for all 7
  constructions (the 4 previously-passing ones that never reached the guard are behaviorally
  unchanged). Injected the same clock into the pipeline audit test. The viewer-capability
  test still expects `AuthorizationException` (capability fires before the year check).

### Context lease (1)

- `Data/DbContextLeaseAllowlistTests.cs`: legitimate independent usage, not a bad scope.
  `EfRulePackageService` has no `AmbientDbScope` dependency — it receives only the factory.
  Two calls (`PreviewAsync`, `ListRevisionsAsync`, `ExportAsync`) are standalone reads outside
  any unit; `PublishAsync`/`PublishHistoricalAsync` own their context so
  `RuleRevisionPublisher.InTransactionAsync(db, …)` can run its transaction on exactly that
  context. Converting to a lease would require DI changes outside this lane. Added one
  narrow allowlist entry with that source-backed reason; no glob broadening.

## Non-behavioral / non-clock fixes

- `Lookups/LookupPlumbingTests.WildcardChecksRejectStarReferrers` (1): seeded `RuleSet` now
  carries `Status = "draft"`. `WorkflowRuleRowGuard` (published-row guard) blocks
  `CoefficientRule` inserts into `active`/`closed` sets; the default `RuleSet.Status` is
  `"active"`, so the old seed could never persist the wildcard rule row. `draft` is the
  production successor status (see `RuleCorrectionPlan`), so the probe still proves rule
  tables are exempt from the `'*'` CHECKs while published immutability stays intact.
  The other `RuleSets.Add` in the same file adds header+rows in one `SaveChanges`
  (new-header exclusion) and is untouched. No published row is edited.

## Exact files changed (12)

- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/AbsenceServiceAtomicityTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/AbsencePersistenceTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentCommandAtomicityTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/FkMatrixTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/SchoolHolidayValidationTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/StaffRepositoriesRoundTripTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Data/DbContextLeaseAllowlistTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/Lookups/LookupPlumbingTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/ImportAuditAtomicityTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/GradeImportCommitTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/FetTimetableCommitIntegrationTests.cs`
- `dotnet/tests/Pencil2.Infrastructure.Tests/ImportCenter/PprTeachersCommitTests.cs`

No production source file was edited. No narrow parent hook patch is needed: every repair
stays inside owned test files using existing public injection seams (`TimeProvider`,
`IAcademicWriteGuard`, `PermissiveSchoolYearCalendarSnapshot`).

## Tests NOT RUN

No `dotnet` build/test/format command was run (forbidden in this lane). Parent must run at
minimum:

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj -c Release -m:1 -warnaserror --filter "FullyQualifiedName~AbsenceServiceAtomicityTests|FullyQualifiedName~AbsencePersistenceTests|FullyQualifiedName~StudentCommandAtomicityTests|FullyQualifiedName~FkMatrixTests|FullyQualifiedName~SchoolHolidayValidationTests|FullyQualifiedName~StaffRepositoriesRoundTripTests|FullyQualifiedName~DbContextLeaseAllowlistTests|FullyQualifiedName~LookupPlumbingTests|FullyQualifiedName~ImportAuditAtomicityTests|FullyQualifiedName~GradeImportCommitTests|FullyQualifiedName~FetTimetableCommitIntegrationTests|FullyQualifiedName~PprTeachersCommitTests"
```

then the full Infrastructure gate.

## Risks / residual concerns

- `AssignmentReviewService` and `AffiliationService` default their guard to a null snapshot
  (fail-closed `YEAR_CLOSED`), unlike sibling services that default to permissive. If
  production DI ever constructs them without an explicit guard, every write will fail.
  This delivery does not change that (out of lane); parent may wish to file a leaf fix.
- Fixed clocks make the current year `2025/2026` deterministically. If the team later adds a
  test that intentionally exercises the non-current-year refusal in these files, it must
  use a separate service instance with a different clock — do not weaken these fixtures.
- `GradeImportCommitTests` uses `EnsureCreated` (not migrations) — unchanged; only clocks moved.
- `LookupPlumbingTests` still uses hyphen years for the `CHECK`-probe sections; that is
  intentional (probes FK/CHECK behavior, guards skip without a snapshot accessor) and the
  `RulePolicyWriteGuard` only inspects `RuleCyclePolicy`, not `CoefficientRule`.
- Shared checkout contains many unrelated dirty files (App/Application/Domain); this lane
  touched only the 12 files above and this report.
