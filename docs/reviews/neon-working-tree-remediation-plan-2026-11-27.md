# .NET working-tree remediation plan

Reviewed on November 27, 2026 against `ebbe0599`. Scope covers the 20 modified production files in Dashboard, Teachers, Timetable, and Pencil2.UI, plus their tests and directly affected persistence paths. The [November 26 remediation plan](clean-code-guard-remediation-plan-2026-11-26.md) covers the wider codebase.

The plan incorporates a static recheck of the working tree, five Copilot reviews, and the completed Gemini 4 Neon review. The changes need work before merge. Land the teacher behavior fixes first and keep structural cleanup in separate commits.

## 1. Keep teacher function metadata and PPR consistent

**Priority P1.** The new editor offers catalog titles, but persistence can choose a different title from another roster entry. For example, saving the catalog's surplus function `E002` with a roster title that omits `فائض` can exclude the new teacher from the surplus filter. Changing an imported institution-wide function to a teaching function can leave the old scope in the directory and documents. The new duplicate-PPR check also differs from the historical correction write path. [Ordinary writes](../../dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L178) · [Surplus filter](../../dotnet/src/Pencil2.Application/Teachers/TeacherService.cs#L504) · [Correction store](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherCorrectionStore.cs#L30)

- [x] Resolve known codes from the catalog before looking at stored titles. Share a deterministic custom-title fallback and avoid loading the roster twice per write. Persist the classified scope on create and recompute title and scope when the code changes. Preserve imported metadata on unrelated edits. Keep the academic write guard ahead of business validation.
- [x] Use the same function derivation in historical writes. When a title depends on the roster, capture the exact title and scope in the confirmation request, include them in the digest and prompt, and verify the saved effects against that request. The current verifier rejects changes to both fields. Preserve its exact-effect checks and the existing actor, cycle, year, target, and concurrency checks. [Confirmation digest](../../dotnet/src/Pencil2.Application/Teachers/TeacherCorrection.cs#L30) · [Correction verifier](../../dotnet/src/Pencil2.Infrastructure/Data/TeacherCorrectionEffects.cs#L45) · [Closed-year backstop](../../dotnet/src/Pencil2.Infrastructure/Data/ClosedYearBackstop.cs#L173)
- [x] Match the PPR importer's Latin-digit normalization on write and when comparing stored rows. Reuse the live, same-year duplicate check in correction capture and execution. Exclude the edited teacher and preserve blank, deleted-row, and cross-year behavior. Surface `DUPLICATE_PPR` on the PPR field for both ordinary saves and corrections. [Importer normalization](../../dotnet/src/Pencil2.Application/ImportCenter/Ppr/PprTeachersCommitter.cs#L307)
- [x] Translate the specific teacher PPR unique constraint violation where it can occur. Microsoft.Data.Sqlite 10.0.12 uses `BEGIN IMMEDIATE` for the default transaction opened by `EfUnitOfWork`, acquiring the write reservation before the duplicate check. Focus additional concurrency verification on writes outside that transaction. Establish the PPR matching rule and check existing data before proposing an index migration or deduplication. [Unit of work](../../dotnet/src/Pencil2.Infrastructure/Data/EfUnitOfWork.cs#L32) · [Provider transaction selection](https://github.com/dotnet/efcore/blob/v10.0.12/src/Microsoft.Data.Sqlite.Core/SqliteConnection.cs#L480-L495) · [SQLite transaction implementation](https://github.com/dotnet/efcore/blob/v10.0.12/src/Microsoft.Data.Sqlite.Core/SqliteTransaction.cs#L19-L43)

**Verification.** Extend [TeacherCorrectionTests](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TeacherCorrectionTests.cs) and [TeacherDetailEditTests](../../dotnet/tests/Pencil2.App.Tests/Teachers/TeacherDetailEditTests.cs). Cover `E003` to `E001`, `E002` surplus classification when the roster title differs, custom title resolution, clearing the function, and unrelated edits to imported rows. Use actual SQLite for the constraint path, including case and Arabic-Indic digit variants, and for a PPR conflict introduced between capture and confirmation. Verify that a correction with different derived fields rolls back both the teacher change and its audit entry.

## 2. Make teacher editor dismissal and save safe

**Priority P1.** The overlays handle Escape before the combo boxes, the workspace header remains active behind its overlay, and the save overlay leaves keyboard editing enabled. Opening Add teacher also queries the full roster on the UI thread. [Directory overlay handler](../../dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml.cs#L15) · [Workspace header](../../dotnet/src/Pencil2.App/Teachers/Views/TeacherWorkspaceView.xaml#L63) · [Editor state and save](../../dotnet/src/Pencil2.App/Teachers/TeacherEditorViewModel.cs#L432)

- [x] Use one editor dismissal path for both hosts. Let Escape close an open dropdown first. Route the close button, scrim, and subsequent Escape through the same busy-state check. Cancel the draft once on dismissal and close directly after a successful save.
- [x] Disable all background actions while the editor is open and disable form inputs during a save or correction commit. Guard deferred focus against a closed overlay and restore focus to the opener, with a visible fallback when it is gone. Check that the directory editor participates in the existing unsaved-changes prompt for shell navigation.
- [x] Load create-form options asynchronously. The directory's `TeacherListItem` projection lacks the function code, so use the repository or a complete option projection. Capture the requested data school year and guard against an older request reopening the editor after the destination changes. Keep the option builders independent of repository I/O. Use a consistent blank value for the dropdown and align a saved mixed-case or padded code with its option.

**Verification.** Extend [TeacherEditorModalUiTests](../../dotnet/tests/Pencil2.App.Tests/Teachers/TeacherEditorModalUiTests.cs) for both editor hosts. Exercise real WPF keyboard routing with an open dropdown, tab navigation, mixed-case and blank selection, focus restoration after save and cancel, and Escape during a delayed save. Check navigation with a dirty directory editor and switching data school year while options load.

## 3. Finish the dashboard change

**Priority P2.** The dashboard now presents students per teacher, but the discarded view-mode argument and no-op command remain. The new chart layout also removes the aggregate count of students above the legal age threshold. [Dashboard view model](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L807) · [Chart footer](../../dotnet/src/Pencil2.App/Dashboard/Views/DashboardView.xaml#L553)

- [x] Complete the single-mode change by removing the dead command, mode state, and ignored parameter. Keep ratio and empty-state tests for the rendered mode.
- [x] Confirm whether removal of the aggregate over-age count was intentional. If staff need the count for follow-up, display it in the chart footer using the active level filter.
- [x] Bound the title column when inline filters are present. Its current `Auto` sizing lets a long subtitle consume the space reserved for level filters. Verify the layout immediately above and below the compact threshold, at medium widths, with long RTL labels and the refresh action. [Header template](../../dotnet/src/Pencil2.UI/Themes/Templates.Layout.xaml#L37)

**Verification.** Use [DashboardTests](../../dotnet/tests/Pencil2.App.Tests/DashboardTests.cs) and [ViewSmokeTests](../../dotnet/tests/Pencil2.App.Tests/Theming/ViewSmokeTests.cs). Cover the default dashboard, a selected level, no subject ratios, and a roster with over-age students.

## 4. Align timetable filter selection with matching

**Priority P2.** Exact-case selection restoration predates the patch. The new cascading refresh now applies it when changing a parent filter, so a valid teacher or subject can reset if the rebuilt option differs only in case. [Filter rebuild](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L511)

- [x] Restore the actual option string from the rebuilt collection, using the same case-insensitive comparison as row filtering. Fall back to the relevant “all” option only when no match remains. Reuse the level and subject predicates in row and option filtering.
- [x] Cover workspace refresh, changing parent filters, and incompatible selections with [TimetableRedistributionInteractionTests](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs).

## Follow-up fixes for existing behavior

- [x] **Dashboard counts.** Populate level-scoped active and not-enrolled counts and show the ratio empty state when a selected level has no assignments. Add fixtures with non-active student records and an empty level alongside a populated one. [Enrollment](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L597) · [Ratios](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs#L713)
- [x] **Timetable workspace lifetime.** Reconcile pending assignments against the refreshed rows, including rows removed or already reassigned. Cancel superseded activation and grade review work, and check workspace identity before subscribing or publishing results. Cover these cases with a shared workspace and a delayed provider. [Pending edits](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L461) · [Activation](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L401) · [Grade review](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L1041)
- [x] **Timetable conflict attribution.** Reuse the existing structured blocking violations to match by timetable activity ID and, where appropriate, teacher key. Keep a page-level message for violations that cannot be assigned to one row. Test two similarly named teachers and two rows for the same teacher where only one activity conflicts. [Current name matching](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L768) · [Structured violation](../../dotnet/src/Pencil2.Application/Timetable/TimetableViolation.cs#L20)
- [x] **Shared drawer behavior.** Route dismissals through the consumer’s close logic where cleanup is required, bound drawer width to the host, and contain and restore focus for modal consumers. Preserve the new logical parenting behavior and its binding test. Cover class council revision dismissal and a narrow host. [Drawer control](../../dotnet/src/Pencil2.UI/Controls/DetailDrawer.cs#L87) · [Drawer template](../../dotnet/src/Pencil2.UI/Themes/Templates.Layout.xaml#L698) · [Council cleanup](../../dotnet/src/Pencil2.App/Councils/ClassCouncilViewModel.cs#L712)

## Verification commands for implementation

Run the targeted suites after each relevant batch. Run the full solution suite after integrating the changes. These commands are planned verification for the fixes.

```powershell
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter 'FullyQualifiedName~TeacherCorrectionTests|FullyQualifiedName~PprTeachersCommitTests'
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter 'FullyQualifiedName~TeacherDetailEditTests|FullyQualifiedName~TeacherEditorModalUiTests|FullyQualifiedName~TeacherCorrectionUiTests'
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter 'FullyQualifiedName~DashboardTests|FullyQualifiedName~TimetableRedistributionInteractionTests|FullyQualifiedName~ViewSmokeTests'
dotnet test dotnet/Pencil2.sln
```
