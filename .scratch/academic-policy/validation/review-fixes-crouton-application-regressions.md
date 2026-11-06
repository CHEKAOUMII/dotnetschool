# Review fixes — Crouton Application regression lane (NOT RUN)

Date: 2026-11-06. Implementer: Crouton Alpha Free max fix dispatch. Parent Sol owns all builds/tests/acceptance. No dotnet/build/test/format was run by this lane; every test below is PROPOSED NOT RUN, never claimed green.

Scope: the 26 Application regression-gate failures from the parent fresh repro (`dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release -m:1 -warnaserror`, TRX `review-fixes-tests/review-fixes-application-before-regression-repair.trx`, log `review-fixes-application-before-regression-repair.log`): 1,956 passed / 26 failed / 0 skipped / 1,982 total. This lane owns only the dispatched Application test files plus the new shared fixed clock. It built on the shared dirty checkout at `checkpoints/review-fixes-start-20261106-154800`; it did not reset, clean, revert, commit, or push anything, and did not edit App sources/App.Tests, Infrastructure, schema/dependencies, docs/issues/plan, or the academic correction files (`StudentMovementCorrection.cs`, `ProfileCorrection.cs`). The only report written is this file.

## Exact files changed

Tests (5 edited + 1 new):

- `dotnet/tests/Pencil2.Application.Tests/Auth/FixedTestClock.cs` (new) — shared deterministic clock.
- `dotnet/tests/Pencil2.Application.Tests/Students/StudentMovementCommandTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/Students/StudentCommandStatusValidationTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/Teachers/TeachersClockTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs`
- `dotnet/tests/Pencil2.Application.Tests/Architecture/ApplicationAuthorizationArchitectureTests.cs`

Production Application files: none edited. Source diagnosis (below) proved no production regression: in all three clock cases the service already forwards its injected `TimeProvider` to its `AcademicWriteGuard`, and in the architecture cases the flagged production code is genuine authorization machinery / a null plan / established guard helpers. No shared-hook patch is supplied.

## Baseline failure inventory (26)

| Group | Count | Tests |
| --- | --- | --- |
| StudentMovementCommandTests | 6 | InternalMovement, Departure, Arrival, ForeignCycle, UnknownCode, YearClear |
| StudentCommandStatusValidationTests | 1 | UpdateStatusWithInactiveOrInvalidCodeReturnsInvalidStatusFailure |
| TeachersClockTests | 2 | AddingATeacherUsesTheInjectedClock, UpdatingATeacherUsesTheInjectedClock |
| ImportStageTokenTests | 13 | DoubleCommit, FileChanged, ExpiredToken, ActiveCommit, CancelledCommit, DiscardDuringCommit, CommitRevalidates, ActorUserId, ActorCycle, InvalidateSwitch, InvalidatePreserves, ContextChangeCancelled, ContextChangePreview |
| ApplicationAuthorizationArchitectureTests | 4 | InjectsActorProvider, AuthorizationCallNamesCapability, WriteServiceSourceNamesCapability, WriteMethodCallsGuard |

## Root causes — test harness vs production

Common guard fact: `AcademicWriteGuard.EvaluateYear` (AcademicWriteGuard.cs:262-264) allows a write only when `year == SchoolYearCalendar.FromTimeProvider(_clock)`, where the school year runs 1 Aug–31 Jul (`SchoolYearCalendar.FromDate`). At the repro date (Nov 2026) the system current year is `2026/2027`. A fixture year of `2025/2026` is therefore a previous year and is refused with `BusinessRuleException` / `NON_CURRENT_SCHOOL_YEAR` unless a confirmed correction operation is present. None of the failing harnesses supplied one — correctly, because they test ordinary current-year writes, not corrections.

### Students (7) — test harness

`StudentCommandService` already forwards the clock: ctor line 57-58 stores `clock ?? TimeProvider.System` and builds the default guard with that same clock. The tests constructed the service with only `(repo, actor, unit)`, so the guard used the system clock (`2026/2027`) while every fixture used `2025/2026`. The guard therefore refused before the intended behavior in each case: movement insert/section/status side-effects and year-clear never ran, the status test never reached `INVALID_STATUS` validation (guard for the existing student's year runs at StudentCommands.cs:244, before status parsing at 256-264), and the foreign-cycle / unknown-code tests surfaced `BusinessRuleException` instead of the intended `AuthorizationException` / `StudentValidationException` (the guard at line 403 runs before ownership resolution at 419-428). Production is correct; the harness supplied no clock.

### Teachers (2) — test harness, production forwards correctly

`TeacherService` ctor line 98-100 also forwards the injected clock to the default guard. The tests injected `FixedNow = 2030-01-02`, whose current year is `2029/2030` (Jan 2030 → start year 2029), but `Upsert()` and the existing teacher used `2025/2026`. `Add`/`Update` call `_guard.Require(ForYear(TeachersWrite, upsert.SchoolYear))` first (TeacherService.cs:149, 174), so they refused before any timestamp was set. Production correctly uses the injected clock for both the guard and the `CreatedAt`/`UpdatedAt` stamps; the fixture year simply did not match the clock's year.

### Import stage tokens (13) — test harness, Preview exits before the reader

`ImportPipeline` ctor line 300-301 forwards `clock ?? TimeProvider.System` to its default guard. `PreviewWithRowsAsync` evaluates that guard for the context year at ImportPipeline.cs:386-395 and returns `Failed(...)` (Token = null) when refused, before selecting a reader at 399-410. The tests used context year `2025/2026` and passed no clock (or, in the expiry tests, a stage-store clock of `2026-10-24` that was never passed to the pipeline), so Preview failed at the guard with the system year `2026/2027`. Consequences, all observed in the TRX: `preview.Token` is null (`Assert.NotNull` failures), `CommitAsync(preview.Token!)` throws `ArgumentNullException` for `token`, and in `ContextChangeDuringPreviewPreventsLateTokenFromBeingCommitted` the `PausedReader.Started` task is never set because the reader is never reached, so the 10-second `WaitAsync` times out. Production Preview/Commit guard behavior is correct; the harness neither injected a clock nor aligned the stage-store clock with the context year. No behavioral assertion (token ownership, source re-check, revalidation, lifetime, concurrency, cancellation, context generation) was altered.

### Architecture (4) — scanner classification limits, production correct

Full TRX offender lists:

- `EveryWriteServiceSourceNamesACapability`: `NullFetMappingCorrectionPlanScope` only.
- `EveryApplicationWriteMethodCallsAuthorizationGuardOrIsJustified`: `AffiliationService.CaptureCorrectionAsync`, `TeacherService.CaptureCorrectionAsync`, `StudentMovementCorrectionService.ReadSnapshotAsync`, `FetSectionMappingService.CaptureCorrectionAsync`, `FetTeacherMappingService.CaptureCorrectionAsync`, the four `NullFetMappingCorrectionPlanScope` methods, `PendingCorrection.Confirm/Dispose`, `ConfirmedCorrection.Matches/ExecuteAsync×2/Dispose`.
- `EveryWriteServiceEitherInjectsTheActorProviderOrIsJustified`: `ConfirmedCorrection`, `CorrectionExecution`, `PendingCorrection`, `NullFetMappingCorrectionPlanScope`.
- `EveryAuthorizationCallNamesASpecificCapability`: `CorrectionExecution.cs:46 AccessPolicy.Require(actor, operation.Capability)` and `:121 !AccessPolicy.IsAllowed(actor, Operation.Capability)`.

Each flagged production item is a genuine established boundary the text scanner did not understand, not an unguarded write:

- `CaptureCorrectionAsync` (Affiliation/Teacher/FET section/FET teacher) performs no persistence write: it captures a snapshot/request. Affiliation/Teacher route through private `RequireCorrectionActor`, which checks previous-year, `Capability.YearReopen` + the write capability, and cycle; the FET services route through private `GetReadableDestinationAsync`, the read counterpart of the already-allowed `GetWritableDestinationAsync`, which checks the `settings-imports` page and cycle. The scanner's allowed-helper list contained the writable variant but not these two established helpers. (AssignmentReview's `CaptureCorrectionAsync` uses the same `RequireCorrectionActor` and is covered by the same helper entry.)
- `StudentMovementCorrectionService.ReadSnapshotAsync` is a pure read delegating to `IStudentMovementCorrectionStore.ReadSnapshotAsync`; it is the only service `Read*` method and matches no read prefix (`Get/List/Count/Find/Load/Preview/Validate/Search` — `Read` is absent).
- `CorrectionExecution` takes `ICorrectionSession` in its primary constructor. `ICorrectionSession : IActorProvider`, so it does resolve the actor from the provider; the scanner required the exact `IActorProvider` type. Its `Prepare` already calls `AccessPolicy.Require` (YearReopen + the operation capability) and passes the write-method check.
- `PendingCorrection` / `ConfirmedCorrection` are authorization tokens with internal constructors only callable from `CorrectionExecution` / `PendingCorrection.Confirm`. They hold the session and the prepared operation; `Confirm`/`Matches`/`ExecuteAsync` call `RequireValid`, which re-checks actor, cycle, stamp, closed state, `YearReopen`, and the operation capability. They write no persistence themselves. The scanner classifies them as write services because `Confirm`/`Matches`/`ExecuteAsync`/`Dispose` match no read prefix.
- `NullFetMappingCorrectionPlanScope` (IFetMappingCorrectionPlanScope.cs:79-124) is the documented null plan for unit tests outside EF: `EnterTeacherPlan`/`EnterSectionPlan` return a no-op `IDisposable`, `ExecuteAtomicallyAsync` runs the supplied operation, `RequireCompletedAsync` returns a completed task. It names no `Capability.` and calls no guard because it writes nothing.
- The two `CorrectionExecution` capability calls delegate to the typed `Capability` member of the already-built `CorrectionOperation` (`operation.Capability` / `Operation.Capability`). That operation is constructed with a literal `Capability.*` at its call sites, exactly as `AcademicWriteGuard` delegates to `intent.Capability` (which the scanner previously accepted only because of a trailing `// Capability. delegation` comment). The scanner required the literal text `Capability.` on the same line.

No fake `Require` call was added to production for the scanner, and no real write service was exempted.

## Fixes

### Shared clock

`Auth/FixedTestClock.cs`: `public sealed class FixedTestClock(DateTimeOffset now) : TimeProvider` with mutable `Now`, `GetUtcNow() => Now`, and `LocalTimeZone => TimeZoneInfo.Utc` so `FromTimeProvider`'s year is host-time-zone independent. Mutable `Now` serves the stage-lifetime tests that advance time after preview. Used by all four owned test files; the private duplicate `FixedClock` classes in `TeachersClockTests` and `ImportStageTokenTests` were removed.

### Students

`StudentMovementCommandTests`: every `StudentCommandService` construction now passes `clock: CurrentYearClock()` (2025-10-24 09:00 UTC, inside `2025/2026` and consistent with the October-2025 movement dates). All six original tests keep their original assertions (movement insert + section move, departure inactivation, arrival reactivation, foreign-cycle refusal before any write, unknown-code validation message, year-clear inside the unit). Added `MovementForNonCurrentYearIsRefusedBeforeAnyWrite` (2024/2025 request under the 2025 clock → `BusinessRuleException`/`NonCurrentYear`, no movement/section/status writes) to prove the year guard itself was not masked.

`StudentCommandStatusValidationTests`: `CreateService` now injects the same 2025-10-24 clock. The original `INVALID_STATUS` (inactive, unknown) and valid `dropout` assertions are unchanged and now run after the guard passes for the fake student's `2025/2026` year.

### Teachers

`TeachersClockTests`: fixture year aligned to the injected clock's year — `Upsert()` and the existing teacher in the update test now use `2029/2030` (the current year for the preserved `FixedNow = 2030-01-02`). Timestamp assertions (`CreatedAt`/`UpdatedAt == FixedNow.UtcDateTime`) are unchanged, and the notifications test now uses the same shared clock. Added `AddingATeacherForNonCurrentYearIsRefused` (old `2025/2026` fixture year under the 2030 clock → `NonCurrentYear`, nothing added) as the negative control proving the guard still works.

### Import stage tokens

`ImportStageTokenTests`: `Pipeline(...)` helper now takes an optional `FixedTestClock`, defaults to `CurrentYearClock()` (2025-10-24, inside the `2025/2026` context year), passes it as the pipeline `clock`, and creates the default stage store from the same instance when no store is supplied. Every direct `new ImportPipeline(...)` construction (actor-user divergence, actor-cycle divergence, invalidate-replay, paused-reader context-change) now shares one `CurrentYearClock()` instance between the stage store and the pipeline. The expiry / active-commit / invalidate-in-flight tests pass that same instance to both store and pipeline and advance `clock.Now`, so stage lifetime and the guard observe one instant; their previous `2026-10-24` instants (whose current year is `2026/2027`, not the context year) were replaced. `StoreHoldsAFullFolderOfLivePreviewsForThirtyMinutes` uses the same clock factory for consistency (it has no guard path). All original token ownership / source / revalidation / lifetime / concurrency / cancellation / context-generation assertions are preserved verbatim; no assertion was changed to accept a null token. Added `PreviewForNonCurrentYearReturnsFailureWithoutToken` (2024/2025 context under the 2025 clock → `Failure` with `NonCurrentYear`, Token null, committer untouched) to prove Preview's destination-year guard is still enforced.

### Architecture scanner

`ApplicationAuthorizationArchitectureTests`:

- `RequireCorrectionActor` and `GetReadableDestinationAsync` added to both `PrivateGuardHelpers` and `AllowedGuardHelpers`. `EveryPrivateGuardHelperCallsAccessPolicyOrAcademicWriteGuard` now verifies every definition of both helpers in `src` still calls `AccessPolicy` (all three `RequireCorrectionActor` definitions and all three `GetReadableDestinationAsync` definitions do). No real write service is exempted: the capture methods remain write-scanned and must call one of these verified helpers.
- `KnownReadOnlyMethods` = exactly `{"ReadSnapshotAsync"}`, honored by `IsReadMethod` and `ScanSampleSource`. Exact-name rather than a new `Read` prefix, so any future `Read*` write is still scanned as a write. Justified in comments: it is the only service `Read*` method (verified by source search) and delegates to the store read.
- `HasActorProvider` now also accepts `ICorrectionSession` (which extends `IActorProvider`), so `CorrectionExecution` is checked rather than justified away.
- `NamesSpecificCapability(line)` extracted and used by `EveryAuthorizationCallNamesASpecificCapability`: a call names a specific capability as a literal (`Capability.*`) or as the typed member carried by an already-built operation/intent (`.Capability`, covering `operation.Capability`, `Operation.Capability`, `intent.Capability`). A bare variable/enum still fails.
- Narrow `Justified` entries (with source-backed reasons) only for the two authorization tokens and the null plan: `PendingCorrection`, `ConfirmedCorrection`, `NullFetMappingCorrectionPlanScope`. The stale-entry check still applies to all three (each is a scanned write service by shape), and `CorrectionExecution` is deliberately not justified so its capability source and guard calls remain scanned.
- New scanner regression tests: `ScannerPassesOnEstablishedCorrectionGuardHelpersAndSnapshotRead` (capture-via-helper and `ReadSnapshotAsync` pass; an unrelated `ReadAnythingElse` in the same sample is still flagged, proving the exemption is not a blanket `Read` prefix) and `ScannerAcceptsOperationCapabilityButRejectsGenericCapability` (literal and `.Capability` pass; bare `capability` / `someEnum` fail).

## Self-review (clean-code-guard / test-guard)

- Clean-code: names state intent (`CurrentYearClock`, `FixedClock`, `FixedTestClock`, `NamesSpecificCapability`, `KnownReadOnlyMethods`); comments explain why (guard year vs fixture year, internal-constructor token ownership, null-plan no-op) not what; no `helper`/`manager`/`data` naming; no new abstraction beyond the one shared clock the dispatch allows; no broad catch-all, no hardcoded success return, no swallowed exception, no fake scanner `Require`. Multi-parameter constructors untouched. Production behavior is preserved exactly — no production file changed, so no refactoring/bugfix bundling.
- Test-guard: every change asserts observable behavior (repo writes, `TeacherFailure`/timestamps, `ImportPreview.Token`/`Failure.Code`, scanner offender lists) through the real services and real guard; no mocks of internal classes were added and the existing fakes are unchanged in contract. Each new test answers "what bug does no other test catch?" (non-current-year refusal per service, scanner helpers vs blanket-prefix, operation-capability vs generic capability). No test was skipped, deleted, or weakened; refusal/atomicity assertions (foreign-cycle, unknown-code, invalid-status, double-commit, expiry, invalidation) keep their original strength. The new architecture sample tests follow the file's existing `ScanSampleSource` convention.

## Verification: NOT RUN

This lane ran no dotnet/build/test/format command (parent was running other tests). Parent must run, at minimum:

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj -c Release -m:1 -warnaserror --logger "trx;LogFileName=review-fixes-application-after-regression-repair.trx" --results-directory .scratch/academic-policy/validation/review-fixes-tests
```

then the normal full gates. No pass count is claimed here; the 26 fixes are intended to flip the 26 listed failures (plus the 5 new tests: 1 movement, 1 teacher, 1 import, 2 architecture) but runtime proof is parent-owned. In particular parent should confirm: (a) the architecture `EveryPrivateGuardHelper...` test still passes with the two new helpers across all `src` files, (b) the new `ScannerPassesOnEstablishedCorrectionGuardHelpersAndSnapshotRead` sample produces exactly one offender, and (c) Import `ContextChangeDuringPreview...` no longer times out (reader is now reached).

## Remaining issues / risks for parent

- NOT RUN (above). In particular the new tests and the scanner changes are compile- and behavior-unproven until the parent run.
- The architecture scanner remains a text scanner: it trusts that `RequireCorrectionActor` / `GetReadableDestinationAsync` definitions call `AccessPolicy` (verified by the private-helper test) and that `.Capability` is set from a literal at construction sites. A caller could in principle construct a `CorrectionOperation` with a wrong capability; that is a data-flow property the scanner cannot check and was already true for `intent.Capability`.
- `KnownReadOnlyMethods` exempts `ReadSnapshotAsync` by exact name in any service. Today only `StudentMovementCorrectionService` has that method; if a future write service reuses the name for a write, it would be wrongly exempted. Parent may prefer a production `[ReadOnlyOperation]` attribute on that method instead (not done here because `StudentMovementCorrection.cs` was out of this lane's edit scope).
- `AssignmentReviewService.CaptureCorrectionAsync` was not in the original TRX offender list even though it also routes through `RequireCorrectionActor`; it is covered by the new helper entry either way, but parent may want to confirm why the extractor did not flag it.
- `FixedTestClock` duplicates the shape of several other private `FixedClock` classes elsewhere in the test project (out of this lane's ownership). Consolidating those is a possible follow-up but was deliberately not done.
- No whole-feature or whole-suite green claim is made. The review's Infrastructure/App findings and the six intentional persistence regressions from `implementation-review-2026-11-06.md` are outside this lane.
