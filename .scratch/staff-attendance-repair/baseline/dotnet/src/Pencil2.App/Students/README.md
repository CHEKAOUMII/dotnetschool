# Students

## Overview

Core student administration module managing student directories, search filtering, registration and profile editing, student ID card printing, archival file auditing, and transfer movement records (`Pencil2.App.Students`).

## Interface

- `[StudentsListViewModel.cs:StudentsListViewModel]` — `public sealed class StudentsListViewModel : PageViewModel, IPageActivation, IDisposable` managing paginated rosters, filters, and batch print actions.
- `[StudentsListViewModel.cs:StudentListRow]` — `public sealed record StudentListRow(int Index, StudentDto Student, string Level = "")`.
- `[StudentsListViewModel.cs:PageNumberItem]` — `public sealed record PageNumberItem(int Number, bool IsCurrent)`.
- `[StudentEditorViewModel.cs:StudentEditorViewModel]` — `public sealed class StudentEditorViewModel : PageViewModel` managing registration form fields and validation.
- `[StudentFilesViewModel.cs:StudentFilesViewModel]` — `public sealed partial class StudentFilesViewModel : PageViewModel, IPageActivation` managing student archival files and folder states.
- `[StudentMovementsViewModel.cs:StudentMovementsViewModel]` — `public sealed partial class StudentMovementsViewModel : PageViewModel, IPageActivation` managing transfers, departures, and admission movements.
- `[StudentsStatusViewModel.cs:StudentsStatusViewModel]` — `public sealed class StudentsStatusViewModel : PageViewModel, IPageActivation` managing active/departed status transitions.
- `[StudentCardViewModel.cs:StudentCardViewModel]` — `public sealed class StudentCardViewModel : PageViewModel` managing student identity, absence hours, and KPI card views.
- `[StudentListPrintService.cs:StudentListPrintRequest]` — `public sealed record StudentListPrintRequest(...)`.
- `[StudentListPrintService.cs:IStudentListPrintService]` — `public interface IStudentListPrintService`.
- `[StudentListPrintService.cs:FlowDocumentStudentListPrintService]` — `public sealed class FlowDocumentStudentListPrintService : IStudentListPrintService`.
- `[StudentListFilterStore.cs:IStudentListFilterStore]` — `public interface IStudentListFilterStore`.
- `[StudentListFilterStore.cs:JsonStudentListFilterStore]` — `public sealed class JsonStudentListFilterStore : IStudentListFilterStore`.
- `[StudentsListConverters.cs:GradeBandBrushConverter]` — `public sealed class GradeBandBrushConverter : IValueConverter`.
- `[StudentsListConverters.cs:AvatarBrushConverter]` — `public sealed class AvatarBrushConverter : IValueConverter`.
- `[StudentsListConverters.cs:InitialConverter]` — `public sealed class InitialConverter : IValueConverter`.

## Invariants

- `[StudentsListViewModel.cs:StudentsListViewModel.ActivateAsync]` — Restores user filter preferences via `IStudentListFilterStore` and computes page slices from the active school session.
- `[StudentEditorViewModel.cs:StudentEditorViewModel.SaveAsync]` — Validates student code uniqueness and required personal identification fields before persisting.
- `[StudentMovementsViewModel.cs:StudentMovementsViewModel.ActivateAsync]` — Enforces valid transfer movement types and chronological consistency.

## Side Effects

- `[StudentEditorViewModel.cs:StudentEditorViewModel.SaveAsync]` — Persists student demographic records in the database.
- `[StudentListPrintService.cs:FlowDocumentStudentListPrintService.PrintAsync]` — Dispatches student directory list documents to the Windows printer spooler.
- `[StudentListFilterStore.cs:JsonStudentListFilterStore]` — Writes filter configuration to local disk JSON file.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls, editor forms, card dialogs, and movement lists.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
