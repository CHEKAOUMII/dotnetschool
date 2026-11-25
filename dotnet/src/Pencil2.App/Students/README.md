# Students

## Overview

Core student administration module managing student directories, search filtering, registration and profile editing, student ID card printing, archival file auditing, registration status changes, PDF/FlowDocument roster exports, and transfer movement records (`Pencil2.App.Students`).

## Interface

- `[StudentsListViewModel.cs:StudentsListViewModel]` — `public sealed class StudentsListViewModel : PageViewModel, IPageActivation, IDisposable` managing paginated rosters (`ListPageSize = 25`), debounced search, sort columns, filters, inline student profiles, deletion, and PDF/print actions (`StudentListRow`, `PageNumberItem`, `GenderOption`).
- `[StudentEditorViewModel.cs:StudentEditorViewModel]` — `public sealed class StudentEditorViewModel : PageViewModel, IPageActivation` managing registration form fields, validation (`Validate()`), optimistic concurrency (`HasConflict`, `ConflictMessage`), historical corrections, and `FormChoice`.
- `[StudentFilesViewModel.cs:StudentFilesViewModel]` — `public sealed partial class StudentFilesViewModel : PageViewModel, IPageActivation, IDisposable` managing student archival files (`StudentFileItemViewModel`), bulk/toggle updates, and historical file corrections.
- `[StudentFileCorrectionEditorViewModel.cs:StudentFileCorrectionEditorViewModel]` — `public sealed class StudentFileCorrectionEditorViewModel : PageViewModel` editing historical archival file presence (`ProposedIsPresent`/`ProposedIsAbsent`, `DescribeChanges()`).
- `[StudentMovementsViewModel.cs:StudentMovementsViewModel]` — `public sealed partial class StudentMovementsViewModel : PageViewModel, IPageActivation` managing arrivals, departures, internal transfers, and dropouts, with partial `[StudentMovementsViewModel.Correction.cs:StudentMovementsViewModel]` for historical movement corrections.
- `[StudentMovementCorrectionEditorViewModel.cs:StudentMovementCorrectionEditorViewModel]` — `public sealed class StudentMovementCorrectionEditorViewModel : PageViewModel` editing historical movement records (`MovementTypeOption`, `StudentStatusOption`, `CorrectionProposalDescriptor`, `BuildRequest`).
- `[StudentsStatusViewModel.cs:StudentsStatusViewModel]` — `public sealed class StudentsStatusViewModel : PageViewModel, IPageActivation` managing status filtering, bulk status updates, and Excel export (`DefaultExportFileName`).
- `[StudentCardViewModel.cs:StudentCardViewModel]` — `public sealed class StudentCardViewModel : PageViewModel` loading `StudentCardDto` KPIs and emitting `CloseRequested` / `FullProfileRequested`.
- `[StudentListDocumentSnapshot.cs:StudentListDocumentSelection]` / `StudentListDocumentSnapshot` — Immutable snapshot (`IDocumentOutputSnapshot`) capturing filtered/sorted student rows for PDF export and printing (`Capture`, `FromPrintRequest`, `ToPdfMetadata`, `ToPdfDocument`, `ToPrintRequest`).
- `[StudentListPdfDocument.cs:StudentPdfRow]` / `StudentListPdfDocument` — QuestPDF document (`ISealToggleablePdfDocument`) rendering the student list with seal toggling (`WithSeal`, `Compose`).
- `[StudentListPrintService.cs:StudentListPrintRequest]` / `IStudentListPrintService` / `FlowDocumentStudentListPrintService` — Prepares and prints RTL FlowDocument student rosters.
- `[StudentListFilterStore.cs:StudentListFilterState]` / `IStudentListFilterStore` / `JsonStudentListFilterStore` — Persists filter state (`Query`, `Level`, `Class`, `Gender`) to JSON.
- `[StudentsListConverters.cs:GradeBandBrushConverter]` / `AvatarBrushConverter` / `InitialConverter` / `EmptyOptionConverter` / `LevelNameConverter` / `SortGlyphConverter` — WPF value and multi-value converters for student views.
- Views: [Views](./Views/README.md) — WPF user controls, editor forms, sort headers, card dialogs, and movement lists.

## Invariants

- `[StudentsListViewModel.cs:StudentsListViewModel]` — Enforces `ListPageSize = 25`, ignores unsortable columns via `StudentListSortColumns.IsSortable`, flushes pending 300ms debounced searches via `EnsureSelectionFreshAsync` before snapshotting for print/PDF, and gates pagination/print/PDF/delete commands on page bounds, `Total > 0`, and non-null `Selected`.
- `[StudentListDocumentSnapshot.cs:StudentListDocumentSnapshot]` — `Capture` clones each `StudentDto`, defaults empty `SelectedClass` to `"كل الأقسام"`, and deduplicates cycle codes ordinally; `FromPrintRequest` keeps `ShowSeal` monotonically `true`; `[StudentListPdfDocument.cs:StudentListPdfDocument]` requires non-empty `rows` and sets `CanToggleSeal` iff `Metadata.Branding?.HasSeal == true`.
- `[StudentListFilterStore.cs:JsonStudentListFilterStore]` — Returns default `StudentListFilterState` on missing/corrupt JSON in `Load()` and swallows I/O errors in `Save()`.
- `[StudentEditorViewModel.cs:StudentEditorViewModel]` — `Validate()` checks required `code`, `full_name`, `school_year`, optional `BirthDate`, known `Gender`, and valid `Status`; `[StudentEditorViewModel.cs:ConfirmAndCorrectAsync]` verifies active school year and actor/editing context remain unchanged across confirmation.
- `[StudentFilesViewModel.cs:StudentFilesViewModel.CanCorrectHistoricalFile]` — Requires historical school year, matching actor cycle and `_correctionSession.CorrectionStamp`, `YearReopen`/`StudentFilesWrite` capabilities, and unchanged context/snapshot across confirmation; `[StudentFilesViewModel.cs:EffectiveDocKey]` prefers `NewDocKeyInput` over `SelectedDocKey`.
- `[StudentMovementsViewModel.cs:CanAddMovement]` — Permits adding movements only when `!IsHistoricalYear && !IsBusy`; `[StudentMovementsViewModel.Correction.cs:BeginHistoricalCorrectionAsync]` restricts historical movement corrections to `snapshot.IsLatestMovement == true`; `[StudentMovementCorrectionEditorViewModel.cs:UpdateValidation]` enforces date-in-school-year, movement-type/status consistency, and non-empty `ToSection == StudentSection` for `MovementType.Internal`.
- `[StudentsStatusViewModel.cs:StudentsStatusViewModel]` — `ApplyStatusAsync` requires `SelectedIds.Count > 0` and confirmation; `ExportAsync` requires `CanExport`, non-empty `Rows`, non-null `Summary`, and non-whitespace `ExportPath`.

## Side Effects

- `[StudentsListViewModel.cs:StudentsListViewModel]` — Loads the roster through `IStudentListQueryService` and restores filters through `IStudentListFilterStore`. `OpenProfileCommand` loads the clicked student's full profile using the roster's data school year. Closing the profile returns to the same roster state and checks for unsaved edits. The view model also provides student deletion, PDF preview, printing, and navigation to the import center.
- `[StudentListFilterStore.cs:JsonStudentListFilterStore.Save]` — Creates parent directory and writes `%LocalAppData%/Pencil2/students-list-filters.json`.
- `[StudentListPrintService.cs:FlowDocumentStudentListPrintService.PrintAsync]` — Queries `ISchoolIdentityStore` branding and prints via `FlowDocumentPrintHelper.PrintWithDialog`.
- `[StudentEditorViewModel.cs:StudentEditorViewModel]` — Creates, updates, or historically corrects student records in SQLite via `StudentCommandService`.
- `[StudentFilesViewModel.cs:StudentFilesViewModel]` — Queries/mutates archival document rows and historical file corrections in SQLite, subscribing to `_correctionSessionEvents.ContextChanged`.
- `[StudentMovementsViewModel.cs:StudentMovementsViewModel]` — Queries/persists movements and audited historical movement corrections (`StudentMovementCorrectionService`) in SQLite.
- `[StudentsStatusViewModel.cs:StudentsStatusViewModel]` — Updates student statuses in bulk (`UpdateStatusBulkAsync`), opens `SaveFileDialog`, and exports Excel reports via `IStudentStatusExcelExporter`.
- `[StudentCardViewModel.cs:StudentCardViewModel]` — Queries student card data and triggers `CloseRequested`/`FullProfileRequested` or navigation.

## Subdirectories & Boundaries

- Views: [Views](./Views/README.md) — WPF user controls, editor forms, card dialogs, sort headers, and movement lists.

## Verification

- Run: `dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj`
