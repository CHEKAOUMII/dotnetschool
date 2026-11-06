# 31 — Crouton runtime repairs (compile, hostile fixtures, confirmation lifetime)

Date: 2026-11-06. Sub-agent repairs within lane 31 only; no dotnet/MSBuild/build/test/format run (ALL tests source only, NOT RUN). Parent owns all runs and acceptance. Shared guard/backstop/interceptor/DbContext/publisher/DI, `StudentCommands.cs`, and other lanes untouched.

## Preserved from prior wave

- AGY frozen-audit repair read/reviewed and preserved intact: independent frozen expected audit time/content plus `savedAudit` identity at final commit in `StudentMovementCorrectionPlan.cs`; `MatchesExpectedAudit` uses frozen fields, not mutable `_audit`.
- Full changed+unchanged mapped movement/student/timeline comparisons preserved (`VerifyFullScopeAsync`).
- Synchronous `plan.Activate()` after async trusted factory in `EfStudentMovementCorrectionStore.ApplyAsync` preserved.
- Incomplete plans removed / success retained through actual outer commit (`Dispose` removes only uncompleted plans) preserved.
- Parent's manual strict guard caller descriptor, exact backstop + managed interceptor + production DI already integrated; old 31 patch was corrupt and was not recreated.

## Compile repairs (actual solution errors from `26-31-solution-build.log`)

- `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs`: removed duplicated usings (`System.Windows.Input`, `Pencil2.App.Common.Mvvm`, `Pencil2.App.Navigation`, `Pencil2.App.Services`, `Pencil2.Application.Students` `CS0105`), retaining `CommunityToolkit.Mvvm.Input` and `Pencil2.Domain.Calendar`.
- `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.Correction.cs`: replaced nonexistent `ICorrectionSession.HasCapability` (`CS1061`) with real `AccessPolicy.IsAllowed(actor, Capability...)` on `_correctionSession.Current` for `StudentsWrite` + `YearReopen`, matching `StudentFilesViewModel` pattern; returns `false` on `AuthorizationException`/`ArgumentException`. No invented API.
- `dotnet/src/Pencil2.App/Students/StudentMovementCorrectionEditorViewModel.cs`: fixed `CA1822` on bound `MovementTypes`, `Statuses`, `WarningNotice` without suppressions or static conversion. Added instance readonly fields (`_movementTypes`, `_statuses`, `_warningNotice` + const `WarningText`) initialized in the constructor from the existing statics; properties now return the instance fields, preserving real XAML `{Binding}` instance paths.

## Infrastructure test repairs

File: `dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentMovementCorrectionIntegrationTests.cs`

### Invented navigation (7 sites)

- `StudentMovement.Student` does not exist in the real model (`StudentMovement` has only `StudentId`). Fixed all 7 sites (`SeedAsync`, legacy, unchanged-movement, non-latest x2, date-cross x2) by saving the student first, then assigning `StudentId = student.Id` and saving movements. No navigation invented; actual generated `Id` used.

### `BusinessRuleException` API + year authority

- Fixed `ex.ErrorCode` (`CS1061`) to `ex.Code` (real `UserFacingException.Code`).
- Removed stale `CurrentSchoolYear = "2025/2026"` which contradicts `TickingClock` (Nov 2026). `DirectStoreRefusesCurrentOrFutureSchoolYear` now derives `currentYear` from the injected `harness.Clock` via `SchoolYearCalendar.FromTimeProvider`, uses in-year `ProposedMovementDate` (Sep 15 of the current year), and also covers the following future year with its in-year date.

### Schema-valid hostile fixtures (no FK/guard disables, no wrong exceptions)

- `SeedAsync` now seeds FK-satisfying unreviewed targets for hostile mutations: `Cycle "college"` and `Section "OTHER"` (`HistoricalYear`, `qualifiant`, `LevelCode "1BAC"` with real `EducationLevel`), so `UPDATE students SET section='OTHER'` and `UPDATE student_movements SET cycle_code='college'` hit the real final-scope gate instead of a raw FK failure.
- Legacy test seeds a `Section` with the exact raw legacy code (`"  RAW_LEGACY_SECTION  "`, `LevelCode "1BAC"`) to satisfy the optional `(Section, CycleCode, SchoolYear)` FK while still exercising retained-raw-section behavior (unchanged `Section` bypasses the canonical check).
- Post-completion hostile SQL uses actual TEXT slug codes: `movement_type='departure'` (was `2`), `status='dropout'` (was `2`), both valid via `MovementTypeCodes`/`StudentStatusCodes` and distinct from the corrected `internal`/`active`.
- All hostile timestamp literals use canonical UTC-ms text (`yyyy-MM-ddTHH:mm:ss.fffZ`, e.g. `2024-01-01T00:00:00.000Z`, `2026-11-06T05:00:00.000Z`, extra-audit insert `2026-11-06T01:00:00.000Z`).
- Fixed audit-tamper targeting: the post-completion helper previously updated `reason LIKE '%Authorized%'` while its own `Reason` was `"Post completion tamper test"` (0 rows, gate never hit). Helper reason is now `"Authorized historical latest movement correction - Post completion tamper test"` so the update touches the correction audit and the final-commit `InvalidOperationException` is the intended gate, with `hostileReached` observed.

### Concurrent-change / timeline drift

- `CorrectRefusesConcurrentModificationOfStudent` and `CorrectRefusesTimelineDriftWithAddedMovement` previously used `harness.Scope.Lease().Context.SaveChangesAsync()` — ordinary historical guarded writes that the `ClosedYearBackstop` would refuse with `BusinessRuleException` before reaching the intended concurrent-change check. Both now use `database.Open()` seed context (no snapshot accessor, no production bypass) or equivalent independent write to simulate valid drift, so the intended `InvalidOperationException` (`student record was modified concurrently` / `timeline was modified concurrently`) is hit.
- All initial seeds previously done via `harness.Scope.Lease()` (same guard block) were also converted to `db.Open()` with student-first saves.

### Nested retry / outer lifetime

- Rewrote `NestedSavepointFailurePreservesOuterCallerWorkAndAllowsRetry` per `GradeTeacher`/`Profile` pattern: actual `outer` context + `BeginTransactionAsync` + `AmbientDbScope.Enter`, caller `EducationSubject "PRE_SUBJECT"` work **before** confirmation, failed attempt after phase-one updates asserting exact `DbUpdateException` at the real audit trigger (`fail_phase2_audit`), fresh successful confirmation with `outer.RequireValidCorrections()` and `transaction.CommitAsync` **inside** `confirmed.ExecuteAsync` (alive through final check + actual commit), no unrelated post-work while active (removed `"POST_SUBJECT"` work; asserts it is absent).

### Before-completion frozen-audit proof (new)

- Added `HookClock` (mirroring `StudentFileCorrectionIntegrationTests`) and `BeforeCompletionAuditTamperFailsAsync` helper: after the phase-two audit is persisted, the next clock read fires synchronized `ExecuteSqlRaw` + `EntityEntry<AuditLogEntry>.Reload()` on the tracked correction audit, proving frozen expectations are not redefined by persisted tampering.
- Three new tests: payload (`before_json`/`after_json`), time (`utc_at`), identity (`entity_id`), each asserting `hostileReached`, intended `InvalidOperationException` containing `"audit"` (not guard refusal), and rollback (movement still `Arrival`/`"Arrival raw note"`, no correction audit).

## Files actually changed in this session

1. `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs`
2. `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.Correction.cs`
3. `dotnet/src/Pencil2.App/Students/StudentMovementCorrectionEditorViewModel.cs`
4. `dotnet/tests/Pencil2.Infrastructure.Tests/Data/StudentMovementCorrectionIntegrationTests.cs`
5. `.scratch/academic-policy/validation/31-crouton-runtime-repairs.md` (this report)
6. `.scratch/academic-policy/issues/31-historical-student-movement-correction.md` (Delivery + Comments only, `Status: ready-for-agent` preserved)

Untouched (preserved): `StudentMovementCorrectionPlan.cs`, `EfStudentMovementCorrectionStore.cs`, `StudentMovementCorrection.cs`, `StudentMovementCorrectionComposition.cs`, `StudentMovementCorrectionEditorView.xaml[.cs]`, `StudentMovementsView.xaml`, `StudentMovementCorrectionTests.cs`, `StudentMovementsCorrectionUiTests.cs`.

## Remaining limits

- ALL new/changed tests are **PROPOSED NOT RUN**; this agent ran no dotnet/build/test/format.
- No full-solution or movement persistence/UI pass claimed; whole 01/05/24 acceptance remains open until parent normal Release `-warnaserror` gates pass.
- Policy unchanged: only the latest live movement plus explicitly reviewed annual `Student.Section`/`Status`; older/deleted history preserved; no replay/inverse guesses.
- No shared-file edits, schema/deps/live-DB changes, or invented APIs, suppressions, or tracker detach/clear introduced.
