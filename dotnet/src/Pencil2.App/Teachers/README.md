# Teachers

## Overview

Manages teacher directories, registration profiles, subject and class assignments, institutional affiliations, validation rules, and teacher roster printing (`Pencil2.App.Teachers`).

## Interface

- `[TeachersViewModel.cs:TeachersViewModel]` — `public sealed partial class TeachersViewModel : PageViewModel, IPageActivation, IDisposable` managing the teachers table, search filters, and export actions.
- `[TeachersViewModel.cs:TeacherGridRow]` — `public sealed record TeacherGridRow(int RowNumber, TeacherListItem Teacher)`.
- `[TeacherDetailViewModel.cs:TeacherDetailViewModel]` — `public sealed partial class TeacherDetailViewModel : PageViewModel, IPageActivation` displaying comprehensive teacher assignment and biographical info.
- `[TeacherEditorViewModel.cs:TeacherEditorViewModel]` — `public sealed class TeacherEditorViewModel : PageViewModel` managing teacher create and edit forms.
- `[TeacherEditorViewModel.cs:TeacherSavedEventArgs]` — `public sealed class TeacherSavedEventArgs(int? teacherId, bool isNew) : EventArgs`.
- `[TeacherFormValidation.cs:TeacherFormFields]` — `public sealed record TeacherFormFields(...)`.
- `[TeacherFormValidation.cs:TeacherFieldIssue]` — `public sealed record TeacherFieldIssue(string Field, string Message)`.
- `[TeacherFormValidation.cs:TeacherFormValidation]` — `public static class TeacherFormValidation` exposing `Validate(TeacherFormFields fields)`.
- `[TeacherAffiliationCorrectionEditorViewModel.cs:TeacherAffiliationCorrectionEditorViewModel]` — `public sealed class TeacherAffiliationCorrectionEditorViewModel : PageViewModel`.
- `[TeacherAssignmentCorrectionEditorViewModel.cs:TeacherAssignmentCorrectionEditorViewModel]` — `public sealed class TeacherAssignmentCorrectionEditorViewModel : PageViewModel`.
- `[TeacherListPrintService.cs:ITeacherListPrintService]` — `public interface ITeacherListPrintService`.
- `[TeacherListPrintService.cs:FlowDocumentTeacherListPrintService]` — `public sealed class FlowDocumentTeacherListPrintService : ITeacherListPrintService`.
- `[TeacherStaffDialogs.cs:TeacherStaffDialogs]` — `public static class TeacherStaffDialogs`.
- `[AssignmentConfidenceSelectionConverter.cs:AssignmentConfidenceSelectionConverter]` — `public sealed class AssignmentConfidenceSelectionConverter : IValueConverter`.

## Invariants

- `[TeacherFormValidation.cs:TeacherFormValidation.Validate]` — Enforces required teacher code, trimmed name lengths, and valid identification numbers before permitting save operations.
- `[TeachersViewModel.cs:TeachersViewModel.ActivateAsync]` — Filters teacher listings by the active stage cycle and school year.

## Side Effects

- `[TeacherEditorViewModel.cs:TeacherEditorViewModel.SaveAsync]` — Persists teacher master records and subject linkages to SQLite.
- `[TeacherListPrintService.cs:FlowDocumentTeacherListPrintService.PrintAsync]` — Transmits teacher directory flow documents to Windows print queue.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls for teacher lists, detail cards, editor dialogs, and correction popups.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
