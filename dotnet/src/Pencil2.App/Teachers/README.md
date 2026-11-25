# Teachers

## Overview

Manages teacher directories, profiles displayed within the teacher page, annual personal-form data, weekly workload review, subject and class assignments, institutional affiliations, historical corrections, validation rules, QuestPDF/FlowDocument roster exports, teacher cards, and teacher personal forms (`Pencil2.App.Teachers`).

## Interface

- `[TeachersViewModel.cs:TeacherGridRow]` / `TeacherFilterOption` — Public projection records (`RowNumber`, `Teacher`; `Value`, `Label`).
- `[TeachersViewModel.cs:TeachersViewModel]` — `public sealed partial class TeachersViewModel : PageViewModel, IPageActivation, IDisposable` managing the paginated teacher directory (`SearchDebounceMs = 150`), filters, surplus toggle, unresolved grade queue, detail/editor drawers, PDF preview, and printing.
- `[TeachersViewModel.Correction.cs:TeachersViewModel]` — Partial class extension exposing `AffiliationCorrectionEditor`, `HasAffiliationCorrectionEditor`, `BeginAffiliationCorrectionCommand`, `BeginToolbarAffiliationCorrectionCommand`, `CanCorrectAffiliations`, `BeginAffiliationCorrectionAsync`, and `CancelAffiliationCorrection`.
- `[TeacherDetailViewModel.cs:TeacherAffiliationRow]` / `TeacherAssignmentRow` / `TeacherInfoRow` — Public detail projection records.
- `[TeacherDetailViewModel.cs:TeacherDetailViewModel]` — `public sealed partial class TeacherDetailViewModel : PageViewModel` displaying biographical/professional/administrative info, affiliations, assignment review actions (`ConfirmAssignmentCommand`, `RejectAssignmentCommand`, `MoveAssignmentCommand`), and partial `[TeacherDetailViewModel.Correction.cs:TeacherDetailViewModel]` for affiliation and assignment historical corrections.
- `[TeacherEditorViewModel.cs:TeacherSavedEventArgs]` — `public sealed class : EventArgs` (`TeacherId`, `IsNew`).
- `[TeacherEditorViewModel.cs:TeacherEditorViewModel]` — `public sealed class : PageViewModel` managing teacher create, edit, optimistic concurrency (`ConflictMessage`), validation, and historical teacher correction (`CorrectAsync`).
- `[TeacherFormValidation.cs:TeacherFormFields]` / `TeacherFieldIssue` / `TeacherFormValidation` — `Validate(TeacherFormFields)` and `ToUpsert(TeacherFormFields, string)`.
- `[TeacherAffiliationCorrectionEditorViewModel.cs:TeacherAffiliationCorrectionEditorViewModel]` — `public sealed class : PageViewModel` editing historical manual affiliation existence/active/note proposals.
- `[TeacherAssignmentCorrectionEditorViewModel.cs:TeacherAssignmentCorrectionEditorViewModel]` — `public sealed class : PageViewModel` editing historical assignment confidence and cycle moves (`ConfidenceToLabel`).
- `[TeacherListDocumentSnapshot.cs:TeacherListDocumentSelection]` / `TeacherListDocumentSnapshot` — Immutable snapshot (`IDocumentOutputSnapshot`) for teacher roster PDF/print (`Capture`, `FromPrintRequest`, `ToPdfMetadata`, `ToPdfDocument`, `ToPrintRequest`).
- `[TeacherListPdfDocument.cs:TeacherPdfRow]` / `TeacherListPdfDocument` — QuestPDF document (`ISealToggleablePdfDocument`) rendering grouped teacher lists (`WithSeal`, `Compose`).
- `[TeacherListPrintService.cs:TeacherPrintRow]` / `TeacherPrintRequest` / `ITeacherListPrintService` / `FlowDocumentTeacherListPrintService` — Prepares and prints grouped RTL FlowDocument teacher rosters.
- `[TeacherStaffDialogs.cs:TeacherStaffDialogs]` — `public static class` building confirmation prompts (`ConfirmDeleteTeacherAsync`, `ConfirmRemoveAffiliationAsync`, `MinistryAffiliationNotice`).
- `[AssignmentConfidenceSelectionConverter.cs:AssignmentConfidenceSelectionConverter]` — `public sealed class : IValueConverter` matching assignment confidence radio buttons.
- `[TeachersViewModel.cs:Workspace]` / `IsWorkspaceOpen` — Owns the profile displayed in place of the directory, and refreshes the directory while restoring its selection on return.
- `[TeacherWorkspaceViewModel.cs:TeacherWorkspaceViewModel]` — Profile state: captured teacher/year/cycle, profile editing, workload/timetable review, assignment-difference gating, and document actions.
- `[TeacherWorkspaceViewModel.Rows.cs]` — Profile projection records, editable qualification/service rows, and the saved-timetable grid builder.
- `[TeacherWorkspaceViewModel.PendingChanges.cs]` — Compares the displayed annual form and child rows with their loaded state; requires saving pending edits before document output, refresh, or core editing.
- `[Documents/TeacherDocumentSnapshot.cs:TeacherDocumentSnapshot]` — Immutable capture of teacher, profile, teaching rows, lessons, workload, branding, and card options.
- `[Documents/TeacherDocumentPdf.cs:TeacherDocumentPdf]` — QuestPDF card/personal-form composition; normal personal form is exactly two A4 pages.
- `[Documents/TeacherDocumentPrintService.cs:ITeacherDocumentPrintService]` / `FlowDocumentTeacherDocumentPrintService` — FlowDocument print path for both documents.
- `[Documents/TeacherDocumentLabels.cs:TeacherDocumentLabels]` — Translates stored cycle/source/scope/gender codes for output.
- Views: [Views](./Views/README.md) — WPF user controls for teacher lists, embedded profiles, editor dialogs, and correction editors.

## Invariants

- `[TeachersViewModel.cs:OpenTeacherAsync]` — Opens the profile in the existing teacher page using the loaded list's data year and cycle. Returning refreshes list data and restores the selected teacher when still on the page; search, filters, and paging are retained. The parent owns and disposes the workspace; its navigation dirty guard includes pending profile/core edits.
- `[TeacherWorkspaceViewModel.cs:TeacherWorkspaceViewModel]` — Captures the teacher and data school year at load. Teaching sections and hours come from the saved timetable. The personal form requires at least one saved lesson matched to the teacher.
- `[Documents/TeacherDocumentSnapshot.cs:TeacherDocumentSnapshot]` — Clones the teacher and profile lists at capture; document renderers never read live window/query state. Concise cards retain address/phone/email; source/scope/cycle are translated, not printed as storage codes.
- `[Documents/TeacherDocumentPdf.cs:TeacherDocumentPdf]` — Personal form page 1 covers identity/personal/professional/qualifications/family/contact; page 2 repeats identity and adds services, teaching rows, workload, structure, timetable, and employee/head/inspector signatures. Paper remains white with black text regardless of theme.

- `[TeacherFormValidation.cs:Validate]` — Requires non-whitespace `FullName`, trimmed `Ppr` length `<= 32`, plausible `Email` when non-blank, and plausible `Phone` (`>= 6` digits) when non-blank; `[TeacherFormValidation.cs:ToUpsert]` trims `FullName`/`schoolYear` and normalizes blank optional fields to `null`.
- `[TeachersViewModel.cs:TeachersViewModel]` — Clamps `PageSize >= 1` and `_page` via `TeacherListPaging.ClampPage`, resets `SurplusOnly` and `_page = 1` on filter changes, flushes pending 150ms search debounce via `EnsureSelectionFreshAsync` before print/PDF capture, and `[TeachersViewModel.Correction.cs:CanCorrectAffiliations]` requires historical `SchoolYear`, `Capability.TeachersWrite`, and `SupportsHistoricalCorrection` while rejecting `AffiliationSource.Ministry` records.
- `[TeacherDetailViewModel.cs:TeacherDetailViewModel]` — Keeps `IsOpen` setter public for `DetailDrawer` two-way binding; sorts `AffiliationRows` by `CycleCode` (`StringComparer.Ordinal`) with `CanRemove` true only for `AffiliationSource.Manual`; `[TeacherDetailViewModel.Correction.cs]` cancels both editors before opening either so at most one correction editor is active, rejects `AffiliationSource.Ministry` corrections, and verifies actor/roles/year/stamp/editor values across confirmation.
- `[TeacherEditorViewModel.cs:TeacherEditorViewModel]` — Distinguishes `IsCurrentYear` vs `IsCorrectionMode && CanCorrect` (`CanEditFields`); `[TeacherEditorViewModel.cs:SaveAsync]` refuses cross-year edits and validates via `TeacherFormValidation.Validate`; `[TeacherEditorViewModel.cs:ConfirmCorrectionAsync]` verifies active year and context across confirmation.
- `[TeacherAffiliationCorrectionEditorViewModel.cs:CanModify]` — Equals `!IsMinistry`; `[TeacherAssignmentCorrectionEditorViewModel.cs:ProposedIsActive]` is true iff `ProposedConfidence != AssignmentConfidence.Rejected`.
- `[TeacherListDocumentSnapshot.cs:Capture]` — Maps null optional fields to `"—"` and null `SubjectLabel` to `"غير محدد"`; `[TeacherListPdfDocument.cs:TeacherListPdfDocument]` requires non-empty `rows`, sets `CanToggleSeal` iff `Metadata.Branding?.HasSeal == true`, and groups/sorts by `Subject` and `FullName` (`ar-MA`).

## Side Effects

- `[TeachersViewModel.cs:TeachersViewModel]` — Subscribes to detail/editor/school-year events, queries `TeacherService` and `AssignmentReviewService` on background tasks, runs 150ms search and 50ms detail debouncers, executes CRUD/affiliations/unresolved grade resolutions, reads `ISchoolIdentityStore` branding, opens PDF previews via `IDocumentOutputService`, prints via `ITeacherListPrintService`, and navigates to `"settings-imports"`.
- `[TeacherDetailViewModel.cs:TeacherDetailViewModel]` — Loads teacher/affiliations/assignments, prompts confirmations via `TeacherStaffDialogs`, mutates teacher/affiliation/assignment records, and executes historical corrections via `CorrectionExecution` (`DisposeCorrection` unsubscribes events).
- `[TeacherEditorViewModel.cs:TeacherEditorViewModel]` — Creates/updates/corrects teacher records via `TeacherService`, emits `Saved` event, and updates `ConflictMessage` on `CONCURRENT_CHANGE`.
- `[TeacherListPrintService.cs:FlowDocumentTeacherListPrintService.PrintAsync]` — Resolves school branding via `ISchoolIdentityStore` and prints via `FlowDocumentPrintHelper.PrintWithDialog`.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for teacher lists, detail cards, editor dialogs, and correction popups.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
