# UI / build repair — Crouton Free max child return (NOT RUN)

Status: Source repair complete by child. Runtime NOT RUN (parent owns all dotnet/build/test/format; no green/build claims here).
Scope: App correction UI sources/tests only. Application/Infrastructure production + tests untouched. No commit/push/migration/dependency/live-DB.

## Source checkpoint and baseline
- Before-source baseline: `.scratch/academic-policy/checkpoints/review-fixes-start-20261106-154800`
- Quota-return checkpoint: `.scratch/academic-policy/checkpoints/review-fixes-quota-return-20261106-162707`
- Failure log addressed line-by-line: `.scratch/academic-policy/validation/review-fixes-quota-return-build.log` (47 errors, 0 warnings; identical to `review-fixes-solution-build.log`)
- Prior AGY UI report reviewed: `validation/review-fixes-agy-ui-build.md`. Parent Auth-import + WPF-await fixes preserved. Prior UI production code (parameterless StudentFiles command, separate teacher toolbar commands, movement DI ctor + composition) left as-is — verified correct against actual APIs.

## Files changed (5 owned test files; no production files touched by this child)
- `dotnet/tests/Pencil2.App.Tests/Grades/GradeTeacherCorrectionUiTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Students/StudentFilesCorrectionUiTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Students/StudentMovementsCorrectionUiTests.cs`
- `dotnet/tests/Pencil2.App.Tests/Teachers/TeacherRelationshipCorrectionUiTests.cs`
- `dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfileCorrectionUiTests.cs`

Production `StudentMovementsViewModel` already has the correct shape (6-param delegating ctor + `[ActivatorUtilitiesConstructor]` 10-param layering correction deps) and `StudentMovementCorrectionComposition` already registers the VM, so no production edit was necessary; old direct test ctors remain usable and DI still picks the full ctor. Teacher toolbar (`BeginToolbarAffiliationCorrectionCommand`) and StudentFiles parameterless guarded-command production wiring were already correct and are preserved unchanged.

## 47 errors addressed (each verified against the actual API in source, not invented)
### GradeTeacherCorrectionUiTests.cs (3)
- `Pencil2DbContextFactory` ctor now passes `encryptionEnabled: false` (3rd positional param) — matches `Pencil2DbContextFactory(string, Func<byte[]?>, bool, ...)` and `ServiceCollectionExtensions` usage.
- `LoadCommand` is `ICommand`; test now `Assert.IsType<IAsyncRelayCommand>(Vm.LoadCommand)` then `ExecuteAsync`. Added `using CommunityToolkit.Mvvm.Input;`. No new `ICommand` extension; runtime behavior untouched.
- `GradeTeacherCorrectionSnapshot.CycleCode` is non-null `string` but `GradeRecord.CycleCode` is `string?`; snapshot now uses `Row.CycleCode ?? Cycle` (row is seeded with `Cycle`).

### StudentFilesCorrectionUiTests.cs (7: 3 Rows + 6 ExecuteAsync sites = reported 6 ExecuteAsync + 3 Rows; 9 occurrences covering 7+ log lines)
- `StudentFilesViewModel.Rows` is `{ get; private set; }`. All `Vm.Rows = Repo.Rows` assignments removed; seeding now goes through the real `LoadAsync()` path:
  - `DocumentSelectionModes...` → `async Task` + `await Vm.LoadAsync()` + `Vm.Rows[0]`.
  - `CanCorrectHistoricalFileGuards...` Theory → `async Task` + `await Vm.LoadAsync()`.
  - Rendered WPF test (sync `WpfTestApp.Run`) → `LoadAsync().GetAwaiter().GetResult()`.
- `StudentFileCorrectionEditorViewModel.ConfirmCommand` is `ICommand` (backed by `AsyncRelayCommand`); all six `ConfirmCommand.ExecuteAsync` sites now use `Assert.IsType<IAsyncRelayCommand>(...ConfirmCommand).ExecuteAsync(null)` (asserts the real async interface at the call site; also `!` on nullable `CorrectionEditor`). `BeginHistoricalCorrectionCommand` is already `IAsyncRelayCommand`, untouched.

### StudentMovementsCorrectionUiTests.cs (4: UserError + ConfirmResult + confirmed + CA1861)
- `FakeErrorSink.Describe` now returns `new UserError(ErrorKind.Unexpected, exception.Message, MessageSeverity.Error, null, string.Empty)` — matches `UserError(ErrorKind, string, MessageSeverity, string?, string)` and `RecordingErrorSink` neighbor.
- `FakeMessages.Result` now `new ConfirmResult(true, "...", false)` — matches `ConfirmResult(bool, string?, bool)`.
- `confirmed` CS0219: editor test is now `async Task`, executes the real `ConfirmCommand` via `Assert.IsType<IAsyncRelayCommand>`, asserts `False` before / `True` after — meaningful use, no suppression.
- CA1861: `new[] { "1BAC-1", "1BAC-2" }` replaced with `private static readonly string[] CanonicalSections = ["1BAC-1", "1BAC-2"]` (editor takes `IReadOnlyList<string>`, does not mutate).

### TeacherRelationshipCorrectionUiTests.cs (remainder)
- `TestCommandErrorSink` (11 sites) → `RecordingErrorSink` (actual test double in `TestDoubles`; already imported). `RecordingErrorSink.Describe` shape matches the real `ICommandErrorSink`.
- `LoadTeacherAsync(id, year)` does not exist. Actual API is `TeacherDetailViewModel.LoadAsync(int, ct)`, which loads by id and takes the year from the repo teacher. All six sites now `LoadAsync(10)`. Historical/current-year guard test now genuinely switches the repo teacher's `SchoolYear` to `CurrentYear` and reloads (mirrors `TeacherDetailEditTests.LoadAsync` pattern), preserving the guard assertion instead of faking a year parameter.
- `FakeMessageService.NextConfirmResult` + Dismissed `false`.
- IDE0011 x2: braces added to `if (existing is null) { ... } else { ... }` and `if (existing is not null) { ... }` in `FakeAffiliationRepository`.
- Nullability CS8619: `Task.FromResult<AffiliationCorrectionSnapshot?>(Snapshot ?? new AffiliationCorrectionSnapshot(...))`.
- `FakeAssignmentReviewRepository.Assignments` read-only: `Assignments = [assignRow]` replaced with `assignRepo.Assignments.Add(assignRow)`.
- Assignment row CS1503: `new TeacherAssignmentRow(id, ...)` replaced with `Assert.Single(vm.AssignmentRows)` after `LoadAsync` — uses the exact production-built row (id 55) the test needs.
- `TeacherAffiliationRow` 5-arg ctor is `(CycleCode, Source, IsActive, Note, CanRemove)`: test now `new TeacherAffiliationRow(Cycle, AffiliationSource.Manual, true, "Existing note", true)`.

### StudentProfileCorrectionUiTests.cs (6: 4 ExecuteAsync + 2 missing types)
- `ProfileTabCorrectionEditorViewModel.ConfirmCommand` is `ICommand` (backed by `AsyncRelayCommand`); all four sites now `Assert.IsType<IAsyncRelayCommand>(...ConfirmCommand)`.
- Added missing usings `using Pencil2.Application.Data;` (`IUnitOfWork`), `using Pencil2.Infrastructure.Data;` (`AmbientDbScope`), plus `using CommunityToolkit.Mvvm.Input;` for `IAsyncRelayCommand`.

## New test issues fixed beyond compilation (parent-flagged)
1. **Movement production-DI tests**: registration order flipped — `AddStudentMovementCorrections()` now runs BEFORE test-boundary overrides, so the fake `IStudentMovementCorrectionStore` (last registration) wins over `EfStudentMovementCorrectionStore`. A fixed `FixedSchoolYearProvider` (`Pencil2.App.Common.Session.ISchoolYearProvider`) is registered — required by the `[ActivatorUtilitiesConstructor]` despite nullable annotation. The 3× repeated setup is consolidated into one `CreateProductionServices(...)` helper reflecting production composition (production-first, boundary overrides after). Tests still construct via the real `PageViewModelFactory` with NO manual `InitializeCorrection`, assert editor persistence through the boundary fake, and now additionally assert `Assert.Empty(errors.Errors)`. Guard/security assertions unchanged.
2. **WPF async tests**: parent's `async Task` + `await WpfTestApp.Run(async () => ...)` pattern preserved; no `async void` introduced. (`WpfTestApp.Run(Func<T>)` returns `T`, so `await Run(async () => ...)` is the existing working pattern.)
3. **Rendered button tests**: kept and strengthened (unchanged in substance) — drive eligible selection/clear, call `CanExecute(button.CommandParameter)`, assert `IsEnabled`, and exercise the row-level route (`BeginAffiliationCorrectionCommand.CanExecute(gridRow/affRow)` + `ExecuteAsync`). Students/Teachers/Teachers-detail rendered tests all retain this.
4. **Command split preserved**: StudentFiles keeps the non-generic parameterless guarded command; Teachers/TeacherDetail keep separate parameterless `BeginToolbarAffiliationCorrectionCommand` + parameterized row commands. No `PageViewModel` null-policy change.
5. **Movement ctor layering preserved** (see above): no new registration added; existing `AddTransient<StudentMovementsViewModel>()` retained; session cancellation + corrected injected clock (`InitializeCorrection(..., _clock)`) untouched.
6. **Helper restraint**: only one small fixture (`CreateProductionServices` + `FixedSchoolYearProvider` + `CanonicalSections`) added inside `StudentMovementsCorrectionUiTests.cs`; no broad `TestSupport` edits. Persistence stays at the test boundary; entities/session/proposals real. Guard assertions not weakened; no new skips.

## Runtime status (honest)
- Tests NOT RUN by child (per instructions; parent owns all dotnet/build/test/format commands). No build-green claim made.
- Full behavioral assertions preserved: historical/year/role guards, mandatory-reason, cancellation, session/context drift, mid-dialog mutation rejection, disposal invalidation, single-write assertions, rendered `CanExecute`/`IsEnabled` gating.
- Remaining risks for parent gate: (a) DI resolution of `StudentCommandService`/`StudentMovementCorrectionService` transient graph under the helper (all required services registered; optional `IStudentFileCorrectionStore?` defaults to null — parent run will confirm); (b) `Assert.Single(vm.AssignmentRows)` depends on `AssignmentReviewService.GetForTeacherAsync` over the fake repo (same path used by `TeacherDetailEditTests`); (c) real `LoadAsync()` in StudentFiles reads via `StudentQueryService` over `FakeStudentRepository.ListFilesByYearAsync` — same data as before, but parent run confirms no other VM state dependency.

## Parent gate handoff
Please run normal solution `Release -m:1 -warnaserror` plus focused App correction tests (StudentProfile/Files/Movement/TeacherRelationship/GradeTeacher), then full App suite, and record actual results. If any remaining compile error points outside the five owned test files or into production, please return it with the full log line — this child will not touch Application/Infrastructure.
