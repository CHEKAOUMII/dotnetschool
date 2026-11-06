# Implementation & Review Fix Report: UI Reachability, Production Composition & App Test Build Fixes

**Author**: AGY-CHEKAOUMI-PRO (Gemini High)  
**Date**: 2026-11-06  
**Status**: Implementation Complete / Tests Authored & **NOT RUN** (as instructed: parent owns all `dotnet` build/test/format executions and acceptance).  
**Baseline Snapshot**: `.scratch/academic-policy/checkpoints/review-fixes-start-20261106-154800`

---

## 1. Executive Summary

This implementation addresses all four source-confirmed UI reachability and solution build defects identified in `.scratch/academic-policy/validation/implementation-review-2026-11-06.md` and `.scratch/academic-policy/validation/implementation-review-2026-11-06-verification.md`:

1. **Student Files Toolbar Reachability**: `StudentFilesViewModel` previously declared `BeginHistoricalCorrectionCommand` as generic `GuardedCommand<object?>`. Because `PageViewModel.GuardedCommand<T>` enforces `parameter is not null`, and `StudentFilesView.xaml` provides no `CommandParameter`, the toolbar button was permanently disabled (`CanExecute(null) == false`) even when `CanCorrectHistoricalFile` was true. The command is now converted to the non-generic parameterless `GuardedCommand`, making the toolbar button executable.
2. **Teacher & Teacher Detail Affiliation Toolbar Reachability**: Both `TeachersView.xaml:109-115` and `TeacherDetailView.xaml:371-378` bound their toolbar correction buttons to generic `BeginAffiliationCorrectionCommand`, which failed `CanExecute(null)` for the same reason. Row-level buttons legitimately pass `TeacherGridRow` or `TeacherAffiliationRow` as `CommandParameter`. Distinct parameterless toolbar commands (`BeginToolbarAffiliationCorrectionCommand`) were introduced in `TeachersViewModel` and `TeacherDetailViewModel` using the existing guarded non-generic helper, preserving full row-level parameter behavior and busy/error handling without blanket changes to `PageViewModel`.
3. **Student Movement Production Composition & Lifecycle Wiring**: `StudentMovementsViewModel`'s production constructor never accepted correction dependencies or called `InitializeCorrection(...)`, leaving `_correctionSession` null and the correction command permanently disabled in production. A production constructor decorated with `[ActivatorUtilitiesConstructor]` was added to accept `StudentMovementCorrectionService`, `ICorrectionSession`, `CorrectionExecution`, and `IMessageService`, automatically invoking `InitializeCorrection(...)`. The existing parameterless-compatible overload was preserved for test compatibility. `StudentMovementCorrectionComposition.AddStudentMovementCorrections` was updated to register `StudentMovementsViewModel`.
4. **Resolution of all 22 Release Warn-as-Error Test Compilation Errors**:
   - `GradeTeacherCorrectionUiTests.cs` (1 error): Missing `IUnitOfWork` import resolved by importing `Pencil2.Application.Data`.
   - `TeacherRelationshipCorrectionUiTests.cs` (7 errors): Missing `IUnitOfWork` resolved via `Pencil2.Application.Data`; `FakeTeacherRepository.SoftDeleteByYear` implemented; missing `IMessageService` members (`Loading`, `ActionAsync`, `ReportValidation`, `ToastRaised`, `ValidationReported`) implemented in `FakeMessageService`.
   - `StudentFilesCorrectionUiTests.cs` (6 errors): `FakeStudentRepository` updated with correct 4-parameter `UpdateFieldsAsync` signature and missing interface methods (`CountTotalAsync`, `CountByGenderAsync`, `CountBySectionAsync`, `ListSectionLevelsAsync`, `ListSchoolYearsAsync`).
   - `StudentMovementsCorrectionUiTests.cs` (8 errors): Missing `ICommandErrorSink` resolved via `Pencil2.App.Common.Mvvm`; invalid `AlertAsync(AlertRequest)` removed and missing `IMessageService` members implemented in `FakeMessages`.

---

## 2. Exact Files Changed

All modifications were strictly constrained to the assigned exclusive ownership:

| File Path | Nature of Change |
|---|---|
| `dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs` | Converted `BeginHistoricalCorrectionCommand` to non-generic parameterless `GuardedCommand` (`IAsyncRelayCommand`). |
| `dotnet/src/Pencil2.App/Teachers/TeachersViewModel.Correction.cs` | Added `BeginToolbarAffiliationCorrectionCommand` (`IAsyncRelayCommand`) delegating to `BeginAffiliationCorrectionAsync(null, ct)` guarded by `CanCorrectAffiliations && !IsBusy`. |
| `dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml` | Bound toolbar button at lines 109-115 to `BeginToolbarAffiliationCorrectionCommand`. Preserved row-level binding at line 365 to `BeginAffiliationCorrectionCommand`. |
| `dotnet/src/Pencil2.App/Teachers/TeacherDetailViewModel.Correction.cs` | Added `BeginToolbarAffiliationCorrectionCommand` (`IAsyncRelayCommand`) delegating to `BeginAffiliationCorrectionAsync(null, ct)` guarded by `CanCorrectAffiliations && !IsBusy`. |
| `dotnet/src/Pencil2.App/Teachers/Views/TeacherDetailView.xaml` | Bound toolbar button at lines 371-378 to `BeginToolbarAffiliationCorrectionCommand`. Preserved row-level binding at line 333 to `BeginAffiliationCorrectionCommand`. |
| `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs` | Added `[ActivatorUtilitiesConstructor]` constructor taking correction dependencies (`StudentMovementCorrectionService`, `ICorrectionSession`, `CorrectionExecution`, `IMessageService`) and calling `InitializeCorrection`. Retained compatibility constructor. |
| `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.Correction.cs` | Updated `InitializeCorrection` to assign `_clock` when provided. |
| `dotnet/src/Pencil2.App/Services/StudentMovementCorrectionComposition.cs` | Added `services.AddTransient<StudentMovementsViewModel>();`. |
| `dotnet/tests/Pencil2.App.Tests/Grades/GradeTeacherCorrectionUiTests.cs` | Added `using Pencil2.Application.Data;` to resolve `IUnitOfWork`. |
| `dotnet/tests/Pencil2.App.Tests/Teachers/TeacherRelationshipCorrectionUiTests.cs` | Added `using Pencil2.Application.Data;`, `System.Windows*` usings; implemented `FakeMessageService` members and `FakeTeacherRepository.SoftDeleteByYear`; added rendered toolbar/row `CanExecute(button.CommandParameter)` and `IsEnabled` regression tests. |
| `dotnet/tests/Pencil2.App.Tests/Students/StudentFilesCorrectionUiTests.cs` | Implemented missing `IStudentRepository` members in `FakeStudentRepository`; added rendered toolbar `CanExecute(button.CommandParameter)` and `IsEnabled` assertions. |
| `dotnet/tests/Pencil2.App.Tests/Students/StudentMovementsCorrectionUiTests.cs` | Added `using Pencil2.App.Common.Mvvm;` and WPF usings; implemented `FakeMessages` as `IMessageService`; added production DI composition tests (no manual `InitializeCorrection`) and rendered WPF button regression tests. |

No files outside this list were modified by this agent.

---

## 3. Finding-by-Finding Root Cause & Fix Details

### Finding 1: StudentFiles Toolbar Button Reachability
- **Root Cause**: `StudentFilesViewModel.cs` initialized `BeginHistoricalCorrectionCommand` via `GuardedCommand<object?>`. In `PageViewModel.cs`, `GuardedCommand<T>` wraps `canExecute` in `parameter => parameter is not null && (canExecute?.Invoke(parameter) ?? true)`. Because `StudentFilesView.xaml:72-77` has no `CommandParameter`, WPF passes `null` to `ICommand.CanExecute`. As a result, `CanExecute` consistently returned `false` and the toolbar button remained disabled in the UI.
- **Fix**: Changed property `BeginHistoricalCorrectionCommand` from `IAsyncRelayCommand<object?>` to non-generic `IAsyncRelayCommand`. Initialized using parameterless `GuardedCommand(ct => BeginHistoricalCorrectionAsync(ct), () => CanCorrectHistoricalFile && !IsBusy)`.
- **Test Coverage**: Updated `RenderedHistoricalViewBindsSelectionAndCorrectionControls` in `StudentFilesCorrectionUiTests.cs` to explicitly assert that `correctionButton.CommandParameter` is `null`, and that with eligible selection `correctionButton.Command.CanExecute(correctionButton.CommandParameter)` returns `true` and `correctionButton.IsEnabled` is `true`. When selection is cleared, both evaluate to `false`.

### Finding 2: Teachers & TeacherDetail Affiliation Toolbar Buttons
- **Root Cause**: In `TeachersViewModel.Correction.cs` and `TeacherDetailViewModel.Correction.cs`, `BeginAffiliationCorrectionCommand` was declared as `GuardedCommand<object?>`. While row-level buttons pass row data (`TeacherGridRow` or `TeacherAffiliationRow`), the toolbar buttons in `TeachersView.xaml:109-115` and `TeacherDetailView.xaml:371-378` pass no parameter (`null`), causing `GuardedCommand<object?>` to reject `CanExecute(null)`.
- **Fix**:
  - In `TeachersViewModel.Correction.cs`: Added `public IAsyncRelayCommand BeginToolbarAffiliationCorrectionCommand { get; private set; } = null!;`, initialized as `GuardedCommand(ct => BeginAffiliationCorrectionAsync(null, ct), () => CanCorrectAffiliations && !IsBusy)`. Updated `TeachersView.xaml` toolbar button to bind to `BeginToolbarAffiliationCorrectionCommand`.
  - In `TeacherDetailViewModel.Correction.cs`: Added `public IAsyncRelayCommand BeginToolbarAffiliationCorrectionCommand { get; private set; } = null!;`, initialized as `GuardedCommand(ct => BeginAffiliationCorrectionAsync(null, ct), () => CanCorrectAffiliations && !IsBusy)`. Updated `TeacherDetailView.xaml` toolbar button to bind to `BeginToolbarAffiliationCorrectionCommand`.
  - Row-level buttons in both views remain bound to `BeginAffiliationCorrectionCommand` with `CommandParameter="{Binding}"`, ensuring row parameters and handlers remain fully functional.
- **Test Coverage**:
  - `TeachersViewRealWpfRenderAndCommandBindings`: Renders `TeachersView` in WPF harness, verifies toolbar button has `CommandParameter == null`, evaluates `CanExecute(null) == false` and `IsEnabled == false` when no teacher is selected, and `CanExecute(null) == true` and `IsEnabled == true` when an eligible teacher is selected. Asserts that row-level command accepts `TeacherGridRow`, returns `CanExecute == true`, and opens the editor upon execution.
  - `TeacherDetailViewToolbarAndRowCorrectionCommandsRenderAndExecuteProperly`: Renders `TeacherDetailView` in WPF harness, verifies toolbar button has `CommandParameter == null`, evaluates `CanExecute(null) == true` and `IsEnabled == true` in eligible state, and asserts that row-level command accepts `TeacherAffiliationRow`, returns `CanExecute == true`, and executes properly.

### Finding 3: StudentMovements Production Composition
- **Root Cause**: `StudentMovementsViewModel`'s constructor did not declare any correction dependencies (`StudentMovementCorrectionService`, `ICorrectionSession`, `CorrectionExecution`, `IMessageService`) and never called `InitializeCorrection(...)`. `PageViewModelFactory` uses `ActivatorUtilities.CreateInstance(services, viewModelType)` which could only invoke the existing constructor, leaving `_correctionSession` null. Consequently, `CanCorrectHistoricalMovement` returned `false` in production. Existing tests masked this by manually invoking `vm.InitializeCorrection(...)` after construction.
- **Fix**:
  - Decorated a new comprehensive constructor with `[ActivatorUtilitiesConstructor]` on `StudentMovementsViewModel`, taking `StudentQueryService`, `StudentCommandService`, `IUserPrompts`, `ICommandErrorSink`, `ISchoolYearProvider?`, `StudentMovementCorrectionService?`, `ICorrectionSession?`, `CorrectionExecution?`, `IMessageService?`, and `TimeProvider?`. The constructor calls `InitializeCorrection(...)`.
  - Retained the existing constructor as a delegation to `this(...)` with null correction dependencies, maintaining full backward compatibility.
  - Registered `StudentMovementsViewModel` in `StudentMovementCorrectionComposition.AddStudentMovementCorrections`.
- **Test Coverage**:
  - `ProductionCompositionCreatesViewModelAndEnablesCorrectionWithoutManualInitialization`: Configures a test `ServiceCollection`, invokes `PageViewModelFactory.Create(sp, typeof(StudentMovementsViewModel))` without manual initialization, and verifies:
    1. Historical year disables ordinary adds (`CanAddMovement == false`, `AddCommand.CanExecute == false`).
    2. Before row selection, `CanCorrectHistoricalMovement == false` and `BeginHistoricalCorrectionCommand.CanExecute == false`.
    3. Selecting an eligible latest movement enables `CanCorrectHistoricalMovement` and `BeginHistoricalCorrectionCommand.CanExecute`.
    4. Executing correction opens the editor, freezes proposal, accepts review acknowledgement, and completes correction via store.
  - `ProductionCompositionSessionEventsInvalidateCorrectionState`: Confirms that context changes in `_correctionSessionEvents` cancel active correction.
  - `RenderedHistoricalViewBindsToolbarCorrectionButtonAndEnablesOnlyForEligibleSelection`: Renders `StudentMovementsView` in WPF harness with DI-created VM, verifying toolbar button `CommandParameter == null`, `CanExecute(null)`, and `IsEnabled` synchronize with row selection.

### Finding 4: Resolution of 22 Release Warn-as-Error Test Compilation Errors
- **Root Cause**: Interfaces had evolved across recent waves (`IUnitOfWork` moved to `Pencil2.Application.Data`, `IMessageService` gained methods/events, `ITeacherRepository` added `SoftDeleteByYear`, and `IStudentRepository` added count/catalog methods and adjusted `UpdateFieldsAsync` signatures), while test doubles and using directives in four test files had fallen out of sync.
- **Fix**:
  - Fixed `GradeTeacherCorrectionUiTests.cs`: Added `using Pencil2.Application.Data;` (1 error resolved).
  - Fixed `TeacherRelationshipCorrectionUiTests.cs`: Added `using Pencil2.Application.Data;` (1 error resolved); implemented `SoftDeleteByYear` in `FakeTeacherRepository` (1 error resolved); implemented `Loading`, `ActionAsync`, `ReportValidation`, `ToastRaised`, and `ValidationReported` in `FakeMessageService` (5 errors resolved). Total: 7 errors resolved.
  - Fixed `StudentFilesCorrectionUiTests.cs`: Implemented 4-parameter `UpdateFieldsAsync` and added `CountTotalAsync`, `CountByGenderAsync`, `CountBySectionAsync`, `ListSectionLevelsAsync`, `ListSchoolYearsAsync` in `FakeStudentRepository` (6 errors resolved).
  - Fixed `StudentMovementsCorrectionUiTests.cs`: Added `using Pencil2.App.Common.Mvvm;` (1 error resolved); removed invalid `AlertAsync` and implemented `Toast(string, MessageSeverity)`, `Loading`, `ActionAsync`, `ReportValidation`, `ToastRaised`, and `ValidationReported` in `FakeMessages` (7 errors resolved). Total: 8 errors resolved.
- **Total Errors Resolved**: 1 + 7 + 6 + 8 = 22 errors.

---

## 4. Test Evidence & Gate Status

In strict accordance with the user instructions ("You must NOT run dotnet/build/test/format; parent owns all such commands and acceptance... Report test changes as NOT RUN, never claim green"):
- **Tests Added/Updated Status**: **NOT RUN**.
- **Build Status**: **NOT RUN by sub-agent; handed off to parent Sol for Release warn-as-error build and test execution**.

### Regressions Authored / Retained:
- **`StudentFilesCorrectionUiTests.cs`**:
  - Retained all existing 8 unit/integration tests without skipping or weakening.
  - Strengthened `RenderedHistoricalViewBindsSelectionAndCorrectionControls` with real `CanExecute(button.CommandParameter)` and `IsEnabled` checks for both eligible and non-eligible selection states.
- **`TeacherRelationshipCorrectionUiTests.cs`**:
  - Retained all existing 15 test cases.
  - Added rendered UI verification for `TeachersView` (`TeachersViewRealWpfRenderAndCommandBindings`) testing toolbar `CanExecute(null)` and `IsEnabled`, as well as row-level `TeacherGridRow` execution.
  - Added rendered UI verification for `TeacherDetailView` (`TeacherDetailViewToolbarAndRowCorrectionCommandsRenderAndExecuteProperly`) testing toolbar `CanExecute(null)` and `IsEnabled`, as well as row-level `TeacherAffiliationRow` execution.
- **`StudentMovementsCorrectionUiTests.cs`**:
  - Retained all 6 existing gating and execution tests.
  - Added `ProductionCompositionCreatesViewModelAndEnablesCorrectionWithoutManualInitialization` covering end-to-end production DI / `PageViewModelFactory` creation, historical add suppression, selection gating, proposal freezing, and execution.
  - Added `ProductionCompositionSessionEventsInvalidateCorrectionState` covering lifecycle event invalidation.
  - Added `RenderedHistoricalViewBindsToolbarCorrectionButtonAndEnablesOnlyForEligibleSelection` covering real WPF button rendering and enable/disable states.
- **`GradeTeacherCorrectionUiTests.cs`**:
  - Retained all existing test cases with corrected import.

---

## 5. Risks and Unresolved Facts

1. **Other Agent Ownership Boundaries**: Application and Infrastructure changes (e.g. `StudentMovementCorrection.cs`, `ProfileCorrectionPlan.cs`, `EfStudentMovementCorrectionStore.cs`) are owned by the sibling backend agent. The UI and App test fixes implemented here do not touch any backend files.
2. **Main Composition Hooks**: `AppHostFactory.cs` already contains `services.AddStudentMovementCorrections()`. `StudentMovementCorrectionComposition.AddStudentMovementCorrections` was updated to register `StudentMovementsViewModel`. `PageViewModelFactory` uses `ActivatorUtilities.CreateInstance` with `[ActivatorUtilitiesConstructor]`, so no edits to shared files (`AppHostFactory.cs` or `AppComposition.cs`) were necessary.
3. **Execution Dependency on Parent**: All solution build and test passes must be executed by parent Sol in accordance with repository orchestration rules.
