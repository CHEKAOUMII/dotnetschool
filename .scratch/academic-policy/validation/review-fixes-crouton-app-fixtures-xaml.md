# Crouton App fixtures / XAML / lifecycle repair — 2026-11-06

Status: implementation complete, **not built or tested by child** (parent owns all
`dotnet`/build/test/format). No green claim. No reset/clean/revert/commit/push/schema/
dependencies/live DB. No edits to plan/issues/review evidence or other task reports.

## Files changed (exact)

### XAML design rules — R2/R6 (spacing scale `0,4,8,12,16,24,32`)

All off-scale values were moved to the nearest in-scale token, preserving layout,
bindings, styles and text. No allowlist, no new style framework, no cosmetic redesign.

- `dotnet/src/Pencil2.App/Absences/Views/DailyAbsencesView.xaml`
  `Margin="0,6,0,0"` → `Margin="0,8,0,0"`;
  `Margin="0,0,10,8"` → `Margin="0,0,8,8"`;
  `Margin="0,10,0,0"` → `Margin="0,8,0,0"`.
- `dotnet/src/Pencil2.App/Grades/Views/GradeTeacherCorrectionEditorView.xaml`
  `Margin="0,6,0,0"` → `Margin="0,8,0,0"`.
- `dotnet/src/Pencil2.App/StageRules/Views/StageRulesView.xaml`
  two `Margin="0,6,0,0"` → `Margin="0,8,0,0"`;
  three `Margin="0,10,0,0"` → `Margin="0,8,0,0"`;
  `Margin="0,2,0,2"` → `Margin="0,4,0,4"`.
- `dotnet/src/Pencil2.App/StudentProfile/Views/StudentProfileIssuanceHistoryDialog.xaml`
  `Foreground="Crimson"` → `Foreground="{DynamicResource Pencil.Danger}"`
  (`Pencil.Danger` is the existing `Pencil2.UI` theme token, required by
  `ViewSmokeTests.KeyDynamicResourcesResolveInBothThemes`; matches `StageRules`
  diagnostic text and `InfoBar` Danger severity);
  `Padding="6,4"` → `Padding="8,4"`;
  `Margin="0,0,0,6"` → `Margin="0,0,0,8"`;
  `Margin="0,2,0,2"` → `Margin="0,4,0,4"`.
- `dotnet/src/Pencil2.App/Students/Views/StudentFileCorrectionEditorView.xaml`
  `Margin="0,6,0,0"` → `Margin="0,8,0,0"`.
- `dotnet/src/Pencil2.App/Students/Views/StudentFilesView.xaml`
  `Margin="0,6,0,0"` → `Margin="0,8,0,0"`;
  `Margin="0,0,0,2"` → `Margin="0,0,0,4"`.
- `dotnet/src/Pencil2.App/Students/Views/StudentMovementCorrectionEditorView.xaml`
  `Margin="0,6,0,0"` → `Margin="0,8,0,0"`;
  two `Margin="0,4,0,2"` → `Margin="0,4,0,4"`.
- `dotnet/src/Pencil2.App/Students/Views/StudentMovementsView.xaml`
  `Padding="8,6"` → `Padding="8,8"`.
- `dotnet/src/Pencil2.App/Teachers/Views/TeacherAffiliationCorrectionEditorView.xaml`
  `Margin="0,6,0,0"` → `Margin="0,8,0,0"`;
  two `Margin="0,0,0,6"` → `Margin="0,0,0,8"`.
- `dotnet/src/Pencil2.App/Teachers/Views/TeacherAssignmentCorrectionEditorView.xaml`
  `Margin="0,6,0,0"` → `Margin="0,8,0,0"`.
  Preserved: parent-corrected static converter resources and the local
  `AssignmentConfidenceSelectionConverter` key/bindings, `CanExecute`/`IsEnabled`
  and teacher row/toolbar routes.

### StudentProfile derived-property contract

- `dotnet/tests/Pencil2.App.Tests/StudentProfile/StudentProfileViewModelTests.cs`
  `KeyFieldsRaisePropertyChangedWhenNavigationSetsThem`: kept the key-field
  assertions (`StudentCode`, `SchoolYear`, `StudentCode` value) and updated the
  exact-count expectation to the actual derived contract. `SchoolYear` now also
  raises `CanCorrectHistoricalTab` + `HasCorrectionEditor` (`RaiseCorrectionState`)
  for the year change and again for the `CanWriteProfile` it drives, before
  `ReadOnlyReason`. New expected sequence (8 entries):
  `StudentCode, SchoolYear, CanCorrectHistoricalTab, HasCorrectionEditor,
  CanWriteProfile, CanCorrectHistoricalTab, HasCorrectionEditor, ReadOnlyReason`.
  No production notification was suppressed.

### ImportCenter clock alignment (NON_CURRENT_SCHOOL_YEAR stops)

- `dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterViewModelTests.cs`
  - Added private `AcademicYear2024Clock` (`2024-11-05`, UTC) alongside the
    existing `AcademicYear2025Clock` double; both make `SchoolYearCalendar`
    return the declared session year as current (Aug–Jul rule).
  - `CreateGradesPipeline(host, metadata, clock?)`: passes the shared
    `clock` to `ImportPipeline(clock:)` and `stages: new ImportStageStore(clock)`
    so the destination/commit guard (`AcademicWriteGuard` via `Permissive`
    snapshot + injected clock), the stage store, and the VM share one clock.
    Default `null` preserves the system-clock behaviour for the passing
    `2026/2027` cases (`ActivateAsyncClears…`, `DestinationContextChange…`).
  - `CreateGradesImportVm(..., clock?)` and `CreateImportVm(..., clock?)` pass
    `clock:` to the VM (used by the FET cycle-switch path; kept aligned even
    when the single-file Grades path does not read it).
  - `CommitUserFacingFailure…` / `CommitDatabaseFailure…` (context `2025/2026`):
    new `AcademicYear2025Clock()` shared between pipeline, stage store and VM,
    so `CommitAsync` reaches the injected `ThrowingCommitter` fault instead of
    stopping at `NON_CURRENT_SCHOOL_YEAR`. Source/destination authorization,
    the `Import_Error_IMPORT_ROLLBACK` / `KnownFailureKeys.DuplicateRecord` +
    reference assertions, and the throw-text exclusion are unchanged.
  - `DestinationMismatch…`, `SwitchBannerHasNoButtonWhenTargetCycleIsNotAllowed`,
    `SwitchBannerNotesWhenTargetDestinationHasNoStudents` (session `2024/2025`,
    file `2025/2026` or cycle `3AC`): new shared `AcademicYear2024Clock()` for
    pipeline + stage + VM. The destination guard now passes, NotesCC preflight
    produces the `DestinationSwitch`, and the banner / `CanSwitch` / not-allowed /
    no-students-note assertions run against the real switch logic. The fake
    cycle provider and the `2026/2027` seeded student are unchanged; the
    no-students note still observes a genuine zero count for the `2025/2026`
    target. No null token/failure accepted, no guard bypassed.

### ViewSmoke STA lifecycle + DailyAbsences disposal

- `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs`
  `Dispose()` is now idempotent and silent: first call sets `_correctionDisposed`,
  unsubscribes `ContextChanged`, increments `_correctionGeneration`,
  cancels/disposes `_correctionCts`, clears `_correctionContext`, clears the
  `_correctionEditor` backing field directly (no `PropertyChanged`), then calls
  `base.Dispose()`. The prior partial removed `InvalidateAbsenceCorrection()`
  without cancelling the CTS or clearing context; this restores the cleanup
  without raising UI notifications from a teardown thread.
- `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.Correction.cs`
  `CanCorrectAbsence` now returns `false` when `_correctionDisposed`, so a
  disposed page cannot start a new correction (`BeginAbsenceCorrectionAsync`
  gates on it; `IsCorrectionCurrent` therefore also fails). `RaiseCorrectionState`
  already early-returns when disposed; no change needed there.
- `dotnet/tests/Pencil2.App.Tests/Theming/ViewSmokeTests.cs`
  `PageViewBindsToItsViewModel`: retains the view, sets `view.DataContext = null`
  on the owning dispatcher before disposing the view-model, so the view's
  buttons stop re-querying `CanExecute` off-STA when `TestHost` disposes the
  container. `AssertImportCenterHeaderUsesViewModelText`: same detach before
  dispose. No page skipped, no `ObjectDisposed`/thread exception hidden,
  production composition smoke preserved.
- `dotnet/tests/Pencil2.App.Tests/TestHost.cs`: **not changed**. With silent,
  idempotent page disposal and dispatcher detach, the off-STA container dispose
  no longer touches bound WPF objects.

## Actual choices / risks

- Spacing `10→8` (not `12`) and `6→8`/`2→4` were the nearest in-scale steps;
  row heights may shift by 2–4px. This is intentional (scale ratchet) and does
  not affect bindings, automation names or keyboard routes.
- `Crimson` → `Pencil.Danger` changes the literal red to the theme danger
  colour in both themes; light `#B33F36` / dark `#E2918A`. Contrast is the
  token's own contract, not re-asserted here.
- The 8-element property sequence enshrines the current double `RaiseCorrectionState`
  (once for `SchoolYear`, once for `CanWriteProfile`). If a future change
  coalesces those raises, this test should be updated with the new contract —
  deliberately not collapsed to a set, to keep ordering meaningful.
- The switch tests rely on the pipeline's default guard using the injected clock
  (`Permissive` snapshot, never closed). A future non-permissive calendar would
  still correctly refuse a closed destination; the fixed clock does not bypass
  that check.
- `StudentProfileViewModel.Correction` (sibling-owned) was **not** edited.
  Its `RaiseCorrectionState` already returns when disposed, since the
  `WpfTestApp` detach, the remaining dispose-time raise is the
  `HasCorrectionEditor` notification from the editor setter on the STA thread
  (safe) and the second container dispose observes a null editor (silent).
  A fully silent `DisposeCorrection` is offered below as an optional parent hook.

## Optional parent hook (not applied — sibling-owned file)

`dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.Correction.cs`:
make `DisposeCorrection` idempotent and clear the editor backing field silently
on the dispose path, mirroring `DailyAbsencesViewModel.Dispose`:

```csharp
private void DisposeCorrection()
{
    if (_correctionDisposed)
    {
        return;
    }

    _correctionDisposed = true;
    if (_correctionSessionEvents is not null)
    {
        _correctionSessionEvents.ContextChanged -= OnCorrectionContextChanged;
    }

    _correctionGeneration++;
    _correctionCancellation?.Cancel();
    _correctionCancellation?.Dispose();
    _correctionCancellation = null;
    _correctionEditor = null; // silent; no PropertyChanged on teardown
}
```

Not applied here: the sibling lane owns the file, and the dispatcher detach
already removes the cross-thread fault. No `AppHostFactory`/`AppComposition`
change was needed, so no shared-registration hook is proposed.

## Tests NOT RUN

No `dotnet`, build, test, or format command was run by this child (per dispatch).
Evidence relied on: `review-fixes-app.log` / `review-fixes-tests/review-fixes-app.trx`
(1073 pass / 17 fail baseline), the inspected `ImportPipeline`/`ImportPreflight`/
`AcademicWriteGuard`/`SchoolYearCalendar` logic, and file reads of every owned
file. Parent must run a fresh Release warn-as-error build plus the full App suite
(and the focused correction UI suite) before any green claim.

Preserved: all real guards/privacy, the 69 correction assertions, the 46-green
absence/teacher fixtures, `PageViewModel` disposal semantics (untouched), and the
central command-factory accounting lane.
