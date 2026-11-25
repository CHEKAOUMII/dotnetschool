# Reuse One Frozen Timetable Snapshot for Print and PDF

- **Slug**: `timetable-frozen-output-snapshot`
- **Source finding**: [codebase-design-review-2026-11-22.md](../../docs/reviews/codebase-design-review-2026-11-22.md#6-reuse-one-frozen-timetable-snapshot-for-print-and-pdf) (Priority 2, Finding 6)
- **Status**: Build-ready specification
- **Domain vocabulary**: `document school year`, `education cycle`, `section`, `timetable activity` ([GLOSSARY.md](../../GLOSSARY.md))

---

## 1. Problem Statement

Timetable printing and PDF preview currently diverge in snapshot timing, data models, input validation, busy-state guarding, summary rendering, and preview-admission feedback:

1. **Async tearing race on both print and PDF paths**:
   - [`TimetableViewModel.PrintActiveTabAsync`](../../dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs#L475-L498) awaits `CaptureBrandingAsync(...)` *before* constructing `TimetablePrintRequest` and passes live `workspace.DraftDocument` (cloned only later in `FlowDocumentTimetablePrintService`).
   - [`TimetableViewModel.PreviewPdfAsync`](../../dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs#L509-L537) omits `BeginBusy()`, awaits `CaptureBrandingAsync(...)` *before* calling `TimetablePdfSnapshot.Capture(...)`, and reads live `TeacherSearchText`, `TeacherSubjectFilter`, and `StudentLevelFilter` *after* the `await`.
   - [`TimetableRedistributionViewModel.PrintAsync`](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L822-L839) omits `BeginBusy()`, awaits `CaptureBrandingAsync(...)` *before* cloning `workspace.DraftDocument` and reading `workspace.IsDirty`, and passes empty `ResourceLabel = ""`.
   - [`TimetableRedistributionViewModel.PreviewPdfAsync`](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L857-L879) omits `BeginBusy()`, awaits `CaptureBrandingAsync(...)` *before* calling `TimetablePdfSnapshot.Capture(...)`, and reads live `SelectedLevel`, `SelectedSubject`, `SelectedTeacher`, and `SearchText` *after* the `await`.
2. **Two divergent document models and summary outputs**:
   - Print ([`TimetablePrintDocumentBuilder.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs), [`TimetablePrintPaginator.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs)) consumes mutable `TimetablePrintRequest` (carrying live `TimetableDocument` + `IReadOnlyList<TimetableRedistributionRow>`), whereas PDF ([`TimetablePdfDocument.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfDocument.cs)) consumes immutable [`TimetablePdfSnapshot`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfSnapshot.cs).
   - Print and PDF compute different summary tables and labels: Teacher assigned classes are sorted and joined with `" + "` in Print (`TimetableAssignmentRoster.AssignedClasses`) vs. unsorted and joined with `"، "` in PDF; Class rosters deduplicate by `(SubjectCode, TeacherKey)` and sort in Print vs. unsorted `(Subject, Teacher)` in PDF; Room bookings are sorted in Print vs. unsorted in PDF; Redistribution Print passes an empty `ResourceLabel` (leaving blank headings in `TimetablePrintPaginator`).
   - Neither view-model reuses the codebase's existing [`DocumentSnapshotFactory.PrepareAsync`](../../dotnet/src/Pencil2.App/Common/Documents/DocumentSnapshotFactory.cs#L31-L72) (`IDocumentOutputSnapshot`), which already captures selection synchronously before awaiting branding, checks PDF input size limits before reading identity, and stamps `DocumentSchoolYear`.
3. **Inconsistent `PreviewAdmission.Closing` handling across PDF callers**:
   - [`TimetableViewModel.cs`](../../dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs#L533-L536) writes `StatusMessage`, [`TimetableRedistributionViewModel.cs`](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L875-L878) writes `ValidationSummary`, [`TeacherWorkspaceViewModel.Documents.cs`](../../dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.Documents.cs#L272-L275) emits an `Error` toast, [`StudentsListViewModel.cs`](../../dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs#L600-L611), [`ExamPaperTrackingViewModel.cs`](../../dotnet/src/Pencil2.App/Grades/ExamPaperTrackingViewModel.cs#L851-L854), and [`PeriodicGradeSheetsViewModel.cs`](../../dotnet/src/Pencil2.App/Grades/PeriodicGradeSheetsViewModel.cs#L598-L601) emit `Warning` toasts, and [`OrientationViewModel.cs`](../../dotnet/src/Pencil2.App/Orientation/OrientationViewModel.cs#L978) and [`ClassCouncilPrintService.cs`](../../dotnet/src/Pencil2.App/Councils/Documents/ClassCouncilPrintService.cs#L74) ignore `PreviewAdmission.Closing` completely.

---

## 2. Goals & Non-Goals

### Goals

1. Implement `IDocumentOutputSnapshot` directly on `TimetablePdfSnapshot`, freezing all activities, redistribution rows, `DocumentSchoolYear`, `ResourceHeading`, filter `Context`, and precomputed Teacher/Class/Room summary data once synchronously before any `await`.
2. Route all four timetable selections (`Teacher`, `Class`, `Room`, and `Redistribution`) for both Print and PDF through `DocumentSnapshotFactory.PrepareAsync` via `TimetableOutputService`, ensuring `Print` and `PDF` receive identical rows, `DocumentSchoolYear`, and reconciled summary labels.
3. Wrap all four view-model print and PDF entry points (`TimetableViewModel.PrintActiveTabAsync`, `TimetableViewModel.PreviewPdfAsync`, `TimetableRedistributionViewModel.PrintAsync`, `TimetableRedistributionViewModel.PreviewPdfAsync`) in `BeginBusy()`.
4. Keep modal WPF printing (`FlowDocumentTimetablePrintService` `Window.ShowDialog()`) decoupled from WebView2 `DocumentOutputService` admission.
5. Normalize `PreviewAdmission.Closing` feedback consistently across PDF callers via one app-wide `DocumentPreviewFeedback` helper in `Pencil2.App.Common.Documents` (coordinated with Finding 1's single `DocumentPreview.BeginClose()` call on navigation).

### Non-Goals

- Do **not** route modal WPF `Window.ShowDialog()` printing through WebView2 `DocumentOutputService.TryOpenPreviewAsync`.
- Do **not** change timetable XML/CSV/JSON export formats or file-writing semantics in `TimetableOutputService`.
- Do **not** modify `DocumentOutputService.TryOpenPreviewAsync` WebView2 admission states or Finding 1's navigation `BeginClose()` lifecycle.
- Do **not** remove backwards-compatible `TimetablePrintRequest` convenience overloads on `TimetablePrintDocumentBuilder`, `TimetablePrintPaginator`, or `ITimetablePrintService` that keep existing unit tests source-compatible while delegating directly to `TimetablePdfSnapshot`.

---

## 3. Proposed Architecture

### Single Frozen Snapshot Pipeline

```mermaid
flowchart LR
    VM["TimetableViewModel /<br/>TimetableRedistributionViewModel<br/>(BeginBusy + synchronous CaptureSelection)"]
    F["DocumentSnapshotFactory.PrepareAsync<br/>(1. CaptureSelection synchronously<br/>2. CheckInputSize for PDF only<br/>3. await IdentityStore.GetAsync<br/>4. AttachBranding with frozen DocumentSchoolYear)"]
    S["Frozen TimetablePdfSnapshot<br/>(: IDocumentOutputSnapshot)<br/>Activities, RedistributionRows, Context,<br/>TotalHours, Teacher/Class/Room Summaries"]
    P["FlowDocumentTimetablePrintService<br/>(Modal WPF Window.ShowDialog()<br/>decoupled from WebView2)"]
    D["TimetablePdfDocument -> IDocumentOutputService<br/>+ DocumentPreviewFeedback.NotifyIfClosing"]

    VM --> F --> S
    S -->|DocumentOutputTarget.Print| P
    S -->|DocumentOutputTarget.Pdf| D
```

### Key Design Decisions

1. **Empty timetable grids remain valid (`DocumentSnapshotPreparation.AllowEmpty`)**:
   - `DocumentSnapshotFactory.PrepareAsync` currently returns `null` when `snapshot.RowCount == 0` (verified for list reports by [`DocumentSnapshotFactoryTests.cs`](../../dotnet/tests/Pencil2.App.Tests/Common/Documents/DocumentSnapshotFactoryTests.cs#L45-L64)).
   - An empty room or teacher timetable (0 scheduled activities) is a valid printable/PDFable 6-day grid showing `0 / 48 (0.0%)` utilization (asserted by [`TimetablePdfSnapshotTests.cs`](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetablePdfSnapshotTests.cs#L44-L50)).
   - Adding `public bool AllowEmpty { get; init; }` (default `false`) to `DocumentSnapshotPreparation<TSnapshot>` keeps all existing list-report callers unchanged while letting `TimetablePdfSnapshot` report truthful `RowCount` and prepare empty timetable selections cleanly.
2. **Input-size check location matches `DocumentSnapshotFactory`**:
   - Remove the unconditional `DocumentOutputService.CheckInputSize(new(items, 0))` call from `TimetablePdfSnapshot.Capture` and from `TimetableRedistributionViewModel.PrintAsync`.
   - `DocumentSnapshotFactory.PrepareAsync` enforces `DocumentOutputService.CheckInputSize(snapshot.InputSize)` (both item count and character count) before awaiting `IdentityStore.GetAsync` for `DocumentOutputTarget.Pdf`, without imposing WebView2 PDF limits on modal WPF printing—matching `StudentList`, `TeacherList`, `ExamPaperTracking`, and `Orientation` (`DocumentSnapshotFactoryTests.cs#L67-L118`).
3. **Reconciled summary and heading data computed once in `TimetablePdfSnapshot.Capture`**:
   - `ResourceHeading`: for `Teacher`, resolved teacher safe display name; for `Redistribution`, defaults to `"إعادة توزيع أقسام المادة"` when `ResourceLabel` is blank (preserving explicit custom labels); for `Class`/`Room`, `ResourceLabel`.
   - `Context`: filter context string frozen synchronously before any `await`, included in `InputSize.TextCharacters`.
   - `TotalHours`, `RoomBookingsCount`, `RoomUtilizationPercentage`: computed once via `TimetableGridModel.CalculateRoomUtilization` (Class/Room) or sum of durations (Teacher).
   - `TeacherAssignedClasses`: distinct whole classes sorted `OrdinalIgnoreCase`, rendered by both Print and PDF as `string.Join(" + ", snapshot.TeacherAssignedClasses)` under `TimetableAssignmentRoster.TeacherHeading` (`"لائحة الأقسام المسندة للأستاذ(ة)"`).
   - `ClassAssignments`: deduplicated by `(SubjectCode ?? SubjectName, TeacherKey)` and sorted by `(Subject, Teacher)` via `TimetableAssignmentRoster.ClassAssignments`, rendered by both Print (3-column layout via `ArrangeColumns`) and PDF under `TimetableAssignmentRoster.ClassHeading` (`"لائحة الأساتذة المسندين حسب المواد"`).
   - `RoomBookings`: grouped by `(FormattedGroups, Subject, TeacherKey)`, sorted by `(ClassGroup, Subject, Teacher)`, rendered by both Print and PDF under the unified room utilization summary line `$"بيانات استغلال القاعة: نسبة الاستغلال {snapshot.TotalHours} / 48 ({snapshot.RoomUtilizationPercentage:F1}%) — الساعات المشغولة: {snapshot.TotalHours} ساعة — الحجوزات: {snapshot.RoomBookingsCount} حجز"`.
4. **App-wide `PreviewAdmission.Closing` normalization**:
   - Add `DocumentPreviewFeedback` (`ClosingMessage` + `NotifyIfClosing(PreviewAdmission, IMessageService?, Action<string>?, IUserPrompts?)`) in `DocumentOutputContracts.cs`.
   - Emits a single `MessageSeverity.Warning` toast (falling back to `IUserPrompts.Toast` when no `IMessageService` is wired) and updates an optional page-local status property (`StatusMessage` / `ValidationSummary`), eliminating all 7 duplicated string literals and closing the 2 silent-drop callers (`OrientationViewModel`, `FlowDocumentClassCouncilPrintService`).

---

## 4. Alternatives Considered

| Option | Approach | Trade-offs | Decision |
| --- | --- | --- | --- |
| **A (Selected)** | Extend existing `TimetablePdfSnapshot` to implement `IDocumentOutputSnapshot` and hold reconciled summaries/context; route both Print and PDF through `DocumentSnapshotFactory.PrepareAsync` via `TimetableOutputService`; add `DocumentPreviewFeedback.NotifyIfClosing`. | Zero new snapshot types to maintain; keeps `TimetablePdfSnapshot` and `TimetablePrintRequest` test call sites source-compatible; guarantees byte-level data parity between Print and PDF; works cleanly with stubbed `IDocumentOutputService` in tests without double-toasting. | **Selected** |
| **B** | Create a brand-new `TimetableDocumentSnapshot` type and delete `TimetablePdfSnapshot` + `TimetablePrintRequest`. | Forces sweeping signature churn across 6 existing test files with zero functional gain over evolving `TimetablePdfSnapshot` in place. | Rejected (avoidable churn) |
| **C** | Emit the `PreviewAdmission.Closing` toast directly inside `DocumentOutputService.TryOpenPreviewAsync`. | Does not run when unit tests stub `IDocumentOutputService`, cannot update page-local `StatusMessage`/`ValidationSummary`, and risks duplicate toasts if any caller also notifies. | Rejected (breaks testability & risks double toasts) |
| **D** | Route modal WPF `FlowDocumentTimetablePrintService` printing through `DocumentOutputService` admission. | Couples synchronous modal `Window.ShowDialog()` printing to WebView2 browser lifecycle/closing state unnecessarily. | Rejected (explicitly excluded by design review) |

---

## 5. Risks & Limits

- **Sequencing with Findings 1 and 3**:
  - Finding 1 (`checked-page-navigation`) edits `TimetableViewModel.OpenImportAsync` (`#L559`) plus navigation commands in `StudentsListViewModel`, `TeachersViewModel`, `OrientationViewModel`, and `ExamPaperTrackingViewModel`.
  - Finding 3 (`timetable-grade-reassignment-affiliation`) edits `TimetableRedistributionViewModel.RefreshFromWorkspace` (`#L426`) and `TimetableRedistributionInteractionTests.cs` (`CandidateProvider`/`PreviewGrades`).
  - Finding 6 edits distinct methods (`Print*`/`PreviewPdfAsync` and `PreviewAdmission.Closing` blocks) in those files. Sequence Finding 6 after Findings 1 and 3 land, or merge per-method cleanly.
- **PDF summary text changes**: Reconciling PDF summaries to match Print changes the Teacher summary separator (`"، "` -> `" + "`, sorted), Class summary heading (`"المواد والأساتذة"` -> `"لائحة الأساتذة المسندين حسب المواد"`), and Room summary prefix (`"استغلال القاعة:"` -> `"بيانات استغلال القاعة: نسبة الاستغلال"`). Verified via codebase search that no existing test asserts the old divergent PDF summary labels.
- **Empty timetable grids with `AllowEmpty = true`**: Printing or previewing a selected resource with 0 lessons continues producing a valid 6-day empty timetable grid (preserving `TimetablePdfSnapshotTests.EmptySelectionIsValid`). `DocumentSnapshotPreparation.AllowEmpty` defaults to `false`, so all other document types preserve their empty-guard behavior.

---

## Detailed Implementation Plan

### Target Scope & File Boundary

**Create (1 file)**

1. `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableFrozenOutputSnapshotTests.cs`

**Modify (25 files)**

*Shared Document Infrastructure (2 files)*
1. `dotnet/src/Pencil2.App/Common/Documents/DocumentSnapshotFactory.cs`
2. `dotnet/src/Pencil2.App/Common/Documents/DocumentOutputContracts.cs`

*Timetable Output & ViewModels (10 files)*
3. `dotnet/src/Pencil2.App/Timetable/TimetableAssignmentRoster.cs`
4. `dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfSnapshot.cs`
5. `dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs`
6. `dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs`
7. `dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs`
8. `dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfDocument.cs`
9. `dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs`
10. `dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs`
11. `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs`
12. `dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs`

*App-Wide `PreviewAdmission.Closing` Normalization (7 files)*
13. `dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs`
14. `dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs`
15. `dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.Documents.cs`
16. `dotnet/src/Pencil2.App/Grades/ExamPaperTrackingViewModel.cs`
17. `dotnet/src/Pencil2.App/Grades/PeriodicGradeSheetsViewModel.cs`
18. `dotnet/src/Pencil2.App/Orientation/OrientationViewModel.cs`
19. `dotnet/src/Pencil2.App/Councils/Documents/ClassCouncilPrintService.cs`

*Existing Tests & Documentation Sync (6 files)*
20. `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs`
21. `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableOutputServiceTests.cs`
22. `dotnet/tests/Pencil2.App.Tests/Common/Documents/DocumentSnapshotFactoryTests.cs`
23. `dotnet/src/Pencil2.App/Common/Documents/README.md`
24. `dotnet/src/Pencil2.App/Timetable/Output/README.md`
25. `dotnet/src/Pencil2.App/Timetable/README.md`

**Delete**: None (0 files).

**Overlap note**: Zero overlap with Findings 2, 4, or 5. Shares non-overlapping methods in `TimetableViewModel.cs`, `StudentsListViewModel.cs`, `TeachersViewModel.cs`, `OrientationViewModel.cs`, and `ExamPaperTrackingViewModel.cs` with Finding 1, and shares non-overlapping methods in `TimetableRedistributionViewModel.cs` and `TimetableRedistributionInteractionTests.cs` with Finding 3 (apply after Findings 1 and 3 land or merge cleanly).

---

### Phase 1: Shared Document Infrastructure (`AllowEmpty` + `DocumentPreviewFeedback`)

#### Step 1.1 — Add `AllowEmpty` to `DocumentSnapshotPreparation<TSnapshot>`

In [`dotnet/src/Pencil2.App/Common/Documents/DocumentSnapshotFactory.cs`](../../dotnet/src/Pencil2.App/Common/Documents/DocumentSnapshotFactory.cs#L20-L53):

1. Add `public bool AllowEmpty { get; init; }` to `DocumentSnapshotPreparation<TSnapshot>`.
2. Update line 48:
   ```csharp
   if (snapshot.RowCount == 0 && !preparation.AllowEmpty)
   {
       preparation.OnEmpty?.Invoke();
       return null;
   }
   ```

#### Step 1.2 — Add `DocumentPreviewFeedback` in `DocumentOutputContracts.cs`

In [`dotnet/src/Pencil2.App/Common/Documents/DocumentOutputContracts.cs`](../../dotnet/src/Pencil2.App/Common/Documents/DocumentOutputContracts.cs), add `using Pencil2.App.Services;` and:

```csharp
public static class DocumentPreviewFeedback
{
    public const string ClosingMessage = "انتظر اكتمال إغلاق المعاينة السابقة قبل فتح وثيقة أخرى.";

    public static bool NotifyIfClosing(
        PreviewAdmission admission,
        IMessageService? messages = null,
        Action<string>? setInlineStatus = null,
        IUserPrompts? prompts = null)
    {
        if (admission != PreviewAdmission.Closing)
        {
            return false;
        }

        setInlineStatus?.Invoke(ClosingMessage);
        if (messages is not null)
        {
            messages.Toast(ClosingMessage, MessageSeverity.Warning);
        }
        else
        {
            prompts?.Toast(ClosingMessage);
        }

        return true;
    }
}
```

---

### Phase 2: Unified Frozen `TimetablePdfSnapshot` & Reconciled Print/PDF Adapters

#### Step 2.1 — Expose `ClassAssignments` and `ArrangeColumns` on `TimetableAssignmentRoster`

In [`dotnet/src/Pencil2.App/Timetable/TimetableAssignmentRoster.cs`](../../dotnet/src/Pencil2.App/Timetable/TimetableAssignmentRoster.cs#L18-L50):

- Extract `public static IReadOnlyList<SubjectTeacherAssignment> ClassAssignments(IEnumerable<TimetableActivity> lessons, TimetableDocument document)` returning the deduplicated, sorted list (`DistinctBy((SubjectCode ?? SubjectName, TeacherKey))`, `OrderBy(Subject).ThenBy(Teacher)`).
- Make `ArrangeColumns(IReadOnlyList<SubjectTeacherAssignment> assignments)` `public static`.
- Have `ClassRows(lessons, document)` call `ArrangeColumns(ClassAssignments(lessons, document))`.

#### Step 2.2 — Implement `IDocumentOutputSnapshot` and reconciled summaries on `TimetablePdfSnapshot`

In [`dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfSnapshot.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfSnapshot.cs#L15-L57):

1. Have `TimetablePdfSnapshot` implement `IDocumentOutputSnapshot`:
   ```csharp
   public sealed record TimetablePdfSnapshot(
       string SchoolYear,
       string CycleCode,
       TimetableOutputKind Kind,
       string ResourceHeading,
       bool HasUnsavedChanges,
       DateTimeOffset CapturedAt,
       ImmutableArray<TimetablePdfActivity> Activities,
       ImmutableArray<TimetablePdfRedistributionRow> RedistributionRows,
       PdfInputSize InputSize,
       DocumentBrandingSnapshot? Branding = null,
       bool ShowSeal = false) : IDocumentOutputSnapshot
   {
       public string DocumentSchoolYear => SchoolYear;
       public int RowCount => Kind == TimetableOutputKind.Redistribution
           ? RedistributionRows.Length
           : Activities.Length;

       public string Context { get; init; } = string.Empty;
       public int TotalHours { get; init; }
       public int RoomBookingsCount { get; init; }
       public double RoomUtilizationPercentage { get; init; }
       public ImmutableArray<string> TeacherAssignedClasses { get; init; } = ImmutableArray<string>.Empty;
       public ImmutableArray<SubjectTeacherAssignment> ClassAssignments { get; init; } = ImmutableArray<SubjectTeacherAssignment>.Empty;
       public ImmutableArray<RoomBookingSummaryItem> RoomBookings { get; init; } = ImmutableArray<RoomBookingSummaryItem>.Empty;
   ```
2. Update `Capture(TimetablePrintRequest request, DateTimeOffset capturedAt, string? context = null)`:
   - Remove the unconditional `DocumentOutputService.CheckInputSize(new(items, 0))` call (`DocumentSnapshotFactory.PrepareAsync` checks `snapshot.InputSize` for `DocumentOutputTarget.Pdf`).
   - Resolve `heading`:
     ```csharp
     string heading = request.Kind switch
     {
         TimetableOutputKind.Teacher => request.Document.ResolveTeacher(request.ResourceLabel).GetSafeDisplayName(),
         TimetableOutputKind.Redistribution when string.IsNullOrWhiteSpace(request.ResourceLabel) => "إعادة توزيع أقسام المادة",
         _ => request.ResourceLabel,
     };
     ```
   - Filter `List<TimetableActivity> matched = request.Document.Activities.Where(a => Matches(a, request)).ToList();` once.
   - Build immutable `activities` and `rows` (same projection as today).
   - Compute summary properties once from `matched` and `request.Document`:
     - `var utilization = TimetableGridModel.CalculateRoomUtilization(matched);`
     - `int totalHours = request.Kind == TimetableOutputKind.Teacher ? matched.Sum(a => a.Span.Duration) : utilization.UniqueOccupiedPeriods;`
     - `ImmutableArray<string> teacherAssignedClasses = request.Kind == TimetableOutputKind.Teacher ? matched.SelectMany(a => a.Classes).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToImmutableArray() : ImmutableArray<string>.Empty;`
     - `ImmutableArray<SubjectTeacherAssignment> classAssignments = request.Kind == TimetableOutputKind.Class ? TimetableAssignmentRoster.ClassAssignments(matched, request.Document).ToImmutableArray() : ImmutableArray<SubjectTeacherAssignment>.Empty;`
     - `ImmutableArray<RoomBookingSummaryItem> roomBookings = request.Kind == TimetableOutputKind.Room ? matched.GroupBy(a => (Class: FormatGroups(a), Subject: a.Subject.SubjectName, TeacherKey: a.TeacherKey)).OrderBy(g => g.Key.Class, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key.Subject, StringComparer.OrdinalIgnoreCase).Select(g => new RoomBookingSummaryItem(g.Key.Class, g.Key.Subject, request.Document.ResolveTeacher(g.Key.TeacherKey).GetSafeDisplayName(), g.Sum(a => a.Span.Duration))).ToImmutableArray() : ImmutableArray<RoomBookingSummaryItem>.Empty;`
   - Include `normalizedContext.Length` in `chars` (`PdfInputSize(activities.Length + rows.Length, chars)`).
   - Return the populated immutable `TimetablePdfSnapshot`.

#### Step 2.3 — Migrate Print Builder, Paginator, Print Service, and PDF Document onto `TimetablePdfSnapshot`

1. [`dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs#L29-L32):
   - Add `Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct = default);` to `ITimetablePrintService`, with default interface method forwarding `PrintAsync(TimetablePrintRequest request, CancellationToken ct = default)` via synchronous `TimetablePdfSnapshot.Capture(request, request.CapturedAt ?? TimeProvider.System.GetLocalNow())`.
2. [`dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs):
   - Make `public static FlowDocument BuildDocument(TimetablePdfSnapshot snapshot, DocumentBrandingSnapshot? branding = null)` the primary builder reading **only** `TimetablePdfSnapshot` fields (`snapshot.Activities`, `snapshot.RedistributionRows`, `snapshot.DocumentSchoolYear`, `snapshot.CycleCode`, `snapshot.ResourceHeading`, `snapshot.HasUnsavedChanges`, `snapshot.Context`, `snapshot.TotalHours`, `snapshot.TeacherAssignedClasses`, `snapshot.ClassAssignments` via `TimetableAssignmentRoster.ArrangeColumns`, `snapshot.RoomBookings`, `snapshot.RoomBookingsCount`, `snapshot.RoomUtilizationPercentage`, `snapshot.Branding`, `snapshot.ShowSeal`, `snapshot.CapturedAt`).
   - Reuse `TimetablePdfDocument.AssignTracks(...)` instead of maintaining a duplicate `AssignActivitiesToTracks`.
   - Format Redistribution heading as `string.Equals(snapshot.ResourceHeading, "إعادة توزيع أقسام المادة", StringComparison.Ordinal) ? snapshot.ResourceHeading : $"{snapshot.ResourceHeading} — إعادة توزيع أقسام المادة"` (no blank `" — استعمال الزمن الأسبوعي"` prefix!).
   - Keep `public static FlowDocument BuildDocument(TimetablePrintRequest request, DocumentBrandingSnapshot? branding = null)` as a thin wrapper calling `TimetablePdfSnapshot.Capture(request, request.CapturedAt ?? TimeProvider.System.GetLocalNow())` then `BuildDocument(snapshot, branding)`.
3. [`dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs):
   - Make `public TimetablePrintPaginator(FlowDocument document, TimetablePdfSnapshot snapshot)` the primary constructor using `snapshot.DocumentSchoolYear`, `snapshot.CycleCode`, `snapshot.ResourceHeading`, `snapshot.HasUnsavedChanges`, and `snapshot.Kind == TimetableOutputKind.Redistribution`.
   - Keep `public TimetablePrintPaginator(FlowDocument document, TimetablePrintRequest request)` chaining to `this(document, TimetablePdfSnapshot.Capture(request, request.CapturedAt ?? TimeProvider.System.GetLocalNow()))`.
4. [`dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs):
   - Implement `public async Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct = default)` directly on the already-frozen `TimetablePdfSnapshot` (resolving branding via `identityStore` only when `snapshot.Branding is null`, without ever cloning a live `TimetableDocument` after `await`).
   - Update `CreatePreview(TimetablePdfSnapshot snapshot, FontFamily fontFamily, Action<Window, TimetablePrintPaginator>? printOverride = null)` (keeping an `internal` `TimetablePrintRequest` overload delegating via `TimetablePdfSnapshot.Capture` for `FlowDocumentTimetablePrintServiceTests`).
   - Keep modal WPF `preview.ShowDialog() == true` decoupled from `DocumentOutputService`.
5. [`dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfDocument.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePdfDocument.cs):
   - Resolve `string? effectiveContext = !string.IsNullOrWhiteSpace(context) ? context : (string.IsNullOrWhiteSpace(snapshot.Context) ? null : snapshot.Context);` (avoiding double-counting `snapshot.Context.Length` in `InputSize.TextCharacters` when `context` is null).
   - Update `AddSummary(ColumnDescriptor column)` to render the exact frozen summaries from `snapshot`:
     - Teacher: `$"إجمالي الحصص: {snapshot.TotalHours} ساعة"` and `$"{TimetableAssignmentRoster.TeacherHeading}: {string.Join(" + ", snapshot.TeacherAssignedClasses)}"`
     - Class: `TimetableAssignmentRoster.ClassHeading` and each `assignment` in `snapshot.ClassAssignments` (`$"{assignment.Subject} — {assignment.Teacher}"`)
     - Room: `$"بيانات استغلال القاعة: نسبة الاستغلال {snapshot.TotalHours} / 48 ({snapshot.RoomUtilizationPercentage:F1}%) — الساعات المشغولة: {snapshot.TotalHours} ساعة — الحجوزات: {snapshot.RoomBookingsCount} حجز"` and each `booking` in `snapshot.RoomBookings` (`$"{booking.ClassGroup} — {booking.Subject} — {booking.Teacher} — {booking.WeeklyHours} ساعة"`).

#### Step 2.4 — Route Snapshot Preparation Through `TimetableOutputService`

In [`dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs`](../../dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs):

1. Extend `ITimetableOutputService`:
   ```csharp
   public interface ITimetableOutputService
   {
       Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct = default);
       Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default) =>
           PrintAsync(TimetablePdfSnapshot.Capture(request, request.CapturedAt ?? TimeProvider.System.GetLocalNow()), ct);
       Task<bool> PrintPreparedAsync(
           Func<TimetablePdfSnapshot> captureSelection,
           ISchoolIdentityStore? identityStore = null,
           CancellationToken ct = default);
       Task<PreviewAdmission> PreviewPdfAsync(
           Func<TimetablePdfSnapshot> captureSelection,
           IDocumentOutputService documents,
           ISchoolIdentityStore? identityStore = null,
           CancellationToken ct = default);
       Task<bool> ExportTeachersXmlAsync(ITimetableWorkspace workspace, CancellationToken ct = default);
       Task<bool> ExportChangesAsync(ITimetableWorkspace workspace, TimetableChangeReportFormat format, CancellationToken ct = default);
   }
   ```
2. Add optional `ISchoolIdentityStore? identityStore = null` parameter to `TimetableOutputService` constructor (default `null`, resolved automatically by DI).
3. Add `public static Task<TimetablePdfSnapshot?> PrepareSnapshotAsync(DocumentOutputTarget target, Func<TimetablePdfSnapshot> captureSelection, ISchoolIdentityStore? identityStore, CancellationToken ct = default)`:
   ```csharp
   public static Task<TimetablePdfSnapshot?> PrepareSnapshotAsync(
       DocumentOutputTarget target,
       Func<TimetablePdfSnapshot> captureSelection,
       ISchoolIdentityStore? identityStore,
       CancellationToken ct = default) =>
       DocumentSnapshotFactory.PrepareAsync(target, new DocumentSnapshotPreparation<TimetablePdfSnapshot>
       {
           CaptureSelection = captureSelection,
           IdentityStore = identityStore,
           AttachBranding = static (snapshot, branding) => snapshot with { Branding = branding },
           AllowEmpty = true,
       }, ct);
   ```
4. Implement `PrintPreparedAsync` and `PreviewPdfAsync`:
   - `PrintPreparedAsync`: calls `PrepareSnapshotAsync(DocumentOutputTarget.Print, captureSelection, identityStore ?? _identityStore, ct)` -> if non-null, calls `await _printer.PrintAsync(snapshot, ct)`.
   - `PreviewPdfAsync`: calls `PrepareSnapshotAsync(DocumentOutputTarget.Pdf, captureSelection, identityStore ?? _identityStore, ct)` -> if null returns `PreviewAdmission.Cancelled`; constructs `var document = new TimetablePdfDocument(snapshot)` and returns `await documents.TryOpenPreviewAsync(new(document.Metadata, document, document.InputSize), ct)`.
   - Also expose `public static async Task<PreviewAdmission> OpenPreparedPdfAsync(Func<TimetablePdfSnapshot> captureSelection, IDocumentOutputService documents, ISchoolIdentityStore? identityStore, CancellationToken ct = default)` so view-models when `_output is null` (unit tests injecting only `_documents`) still execute the exact same `DocumentSnapshotFactory.PrepareAsync` path!

---

### Phase 3: ViewModel Wiring & App-Wide `PreviewAdmission.Closing` Normalization

#### Step 3.1 — Update `TimetableViewModel` and `TimetableRedistributionViewModel`

1. In [`dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs`](../../dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs#L475-L549):
   - Add synchronous `private TimetablePdfSnapshot CaptureActiveTabSnapshot(ITimetableWorkspace workspace)`:
     ```csharp
     private TimetablePdfSnapshot CaptureActiveTabSnapshot(ITimetableWorkspace workspace)
     {
         TimetableOutputKind kind = ActiveTab switch
         {
             TimetableTab.Students => TimetableOutputKind.Class,
             TimetableTab.Rooms => TimetableOutputKind.Room,
             _ => TimetableOutputKind.Teacher,
         };
         string context = $"بحث الأساتذة: {TeacherSearchText} — المادة: {TeacherSubjectFilter} — المستوى: {StudentLevelFilter}";
         return TimetablePdfSnapshot.Capture(
             new TimetablePrintRequest(
                 workspace.SchoolYear,
                 workspace.CycleCode,
                 workspace.IsDirty,
                 kind,
                 ActiveResource,
                 workspace.DraftDocument,
                 [])
             {
                 Validation = workspace.ValidationResult,
                 ShowSeal = false,
             },
             TimeProvider.System.GetLocalNow(),
             context);
     }
     ```
   - Update `PrintActiveTabAsync`: keep `using IDisposable busy = BeginBusy();`, call `await _output.PrintPreparedAsync(() => CaptureActiveTabSnapshot(workspace), _identityStore, ct).ConfigureAwait(true);`.
   - Update `PreviewPdfAsync`: add `using IDisposable busy = BeginBusy();`, create linked token `(ct, PageToken)`, call `_output is not null ? await _output.PreviewPdfAsync(() => CaptureActiveTabSnapshot(workspace), _documents, _identityStore, admission.Token).ConfigureAwait(true) : await TimetableOutputService.OpenPreparedPdfAsync(() => CaptureActiveTabSnapshot(workspace), _documents, _identityStore, admission.Token).ConfigureAwait(true)`, then call `DocumentPreviewFeedback.NotifyIfClosing(result, _messages, message => StatusMessage = message);`.
   - Delete `CaptureBrandingAsync` (`#L539-L548`).
2. In [`dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs`](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs#L822-L890):
   - Add synchronous `private TimetablePdfSnapshot CaptureRedistributionSnapshot(ITimetableWorkspace workspace)`:
     ```csharp
     private TimetablePdfSnapshot CaptureRedistributionSnapshot(ITimetableWorkspace workspace)
     {
         var rows = _filteredRowItems
             .Select(row => row.DomainRow with { TargetTeacher = row.SelectedTargetTeacher })
             .ToArray();
         string context = $"المستوى: {SelectedLevel} — المادة: {SelectedSubject} — الأستاذ: {SelectedTeacher} — البحث: {SearchText}";
         return TimetablePdfSnapshot.Capture(
             new TimetablePrintRequest(
                 workspace.SchoolYear,
                 workspace.CycleCode,
                 workspace.IsDirty,
                 TimetableOutputKind.Redistribution,
                 "إعادة توزيع أقسام المادة",
                 workspace.DraftDocument,
                 rows)
             {
                 ShowSeal = false,
             },
             TimeProvider.System.GetLocalNow(),
             context);
     }
     ```
   - Update `PrintAsync`: add `using IDisposable busy = BeginBusy();`, remove manual `CheckInputSize`, call `await _output.PrintPreparedAsync(() => CaptureRedistributionSnapshot(workspace), _identityStore, ct).ConfigureAwait(true);`.
   - Update `PreviewPdfAsync`: add `using IDisposable busy = BeginBusy();`, create linked token `(ct, PageToken)`, call `_output is not null ? await _output.PreviewPdfAsync(() => CaptureRedistributionSnapshot(workspace), _documents, _identityStore, admission.Token).ConfigureAwait(true) : await TimetableOutputService.OpenPreparedPdfAsync(() => CaptureRedistributionSnapshot(workspace), _documents, _identityStore, admission.Token).ConfigureAwait(true)`, then call `DocumentPreviewFeedback.NotifyIfClosing(result, _messages, message => ValidationSummary = message);`.
   - Delete `CaptureBrandingAsync` (`#L881-L890`).

#### Step 3.2 — Normalize `PreviewAdmission.Closing` across remaining 7 PDF callers

Replace duplicated `if (result == PreviewAdmission.Closing)` blocks (and handle ignored return values) using `DocumentPreviewFeedback.NotifyIfClosing`:

1. [`dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs`](../../dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs#L600-L611): `DocumentPreviewFeedback.NotifyIfClosing(result, _messages, prompts: _prompts);`
2. [`dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs`](../../dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs#L729-L732): `DocumentPreviewFeedback.NotifyIfClosing(result, _messages, message => StatusMessage = message);`
3. [`dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.Documents.cs`](../../dotnet/src/Pencil2.App/Teachers/TeacherWorkspaceViewModel.Documents.cs#L272-L275): `DocumentPreviewFeedback.NotifyIfClosing(admission, _messages, message => { StatusMessage = message; StatusIsError = false; });`
4. [`dotnet/src/Pencil2.App/Grades/ExamPaperTrackingViewModel.cs`](../../dotnet/src/Pencil2.App/Grades/ExamPaperTrackingViewModel.cs#L851-L854): `DocumentPreviewFeedback.NotifyIfClosing(result, _messages, prompts: _prompts);`
5. [`dotnet/src/Pencil2.App/Grades/PeriodicGradeSheetsViewModel.cs`](../../dotnet/src/Pencil2.App/Grades/PeriodicGradeSheetsViewModel.cs#L598-L601): `DocumentPreviewFeedback.NotifyIfClosing(result, _messages, prompts: _prompts);`
6. [`dotnet/src/Pencil2.App/Orientation/OrientationViewModel.cs`](../../dotnet/src/Pencil2.App/Orientation/OrientationViewModel.cs#L978-L980): capture `PreviewAdmission admission = await _documentOutput.TryOpenPreviewAsync(...); DocumentPreviewFeedback.NotifyIfClosing(admission, prompts: _prompts);`
7. [`dotnet/src/Pencil2.App/Councils/Documents/ClassCouncilPrintService.cs`](../../dotnet/src/Pencil2.App/Councils/Documents/ClassCouncilPrintService.cs#L41-L100): add optional `IMessageService? messages = null` constructor parameter, capture `PreviewAdmission` on both `PreviewCollectivePdfAsync` (`#L74`) and `PreviewIndividualPdfAsync` (`#L99`), and call `DocumentPreviewFeedback.NotifyIfClosing(admission, _messages);`.

---

### Phase 4: Regression Tests & Documentation Sync

#### Step 4.1 — Create `dotnet/tests/Pencil2.App.Tests/Timetable/TimetableFrozenOutputSnapshotTests.cs`

Add tests covering every regression scenario from the design review:

1. `PrintAndPdfReceiveIdenticalRowsDocumentSchoolYearAndSummariesAcrossAllFourSelections` (`[Theory]` for `TimetableOutputKind.Teacher`, `Class`, `Room`, and separate `[Fact]` for `Redistribution`):
   - Drives real `TimetableViewModel` (Teacher/Class/Room tabs) and `TimetableRedistributionViewModel` (Redistribution) through a real `TimetableOutputService` wired with capturing `ITimetablePrintService` and capturing `IDocumentOutputService` + `ISchoolIdentityStore`.
   - Asserts Print snapshot and PDF `PdfPreviewRequest` / `TimetablePdfDocument` carry identical `Activities` (or `RedistributionRows`), identical `DocumentSchoolYear` (stamped on `Branding.DocumentSchoolYear` even when `SchoolIdentity.SchoolYear` differs!), identical `ResourceHeading`, identical `Context`, and identical summary data (`TeacherAssignedClasses`, `ClassAssignments`, `RoomBookings`, `TotalHours`).
2. `MutatingDraftDocumentActiveSelectionAndFiltersDuringBrandingAwaitDoesNotTearPrintOrPdf`:
   - Uses a `TaskCompletionSource<SchoolIdentity>`-backed `ISchoolIdentityStore` for both `TimetableViewModel` and `TimetableRedistributionViewModel`, on **both** `PrintCommand` and `PdfPreviewCommand`.
   - Starts command (verifying `vm.IsBusy == true` while branding awaits!), then mutates `Workspace.DraftDocument` (edits/removes lesson), switches `ActiveTab` / `SelectedTeacher` / `SelectedClass` / `SelectedRoom` / `SearchText` / `SelectedLevel`, then completes the `TaskCompletionSource`.
   - Asserts both print and PDF received the **pre-await** activities/rows, `ResourceHeading`, `DocumentSchoolYear`, `HasUnsavedChanges`, and filter `Context`, and `vm.IsBusy == false` after completion.
3. `PreviewAdmissionClosingEmitsNormalizedWarningToastAndInlineStatus`:
   - Configures stub `IDocumentOutputService` returning `PreviewAdmission.Closing` and `RecordingMessages` (`IMessageService`).
   - Runs `PdfPreviewCommand` on both `TimetableViewModel` and `TimetableRedistributionViewModel`.
   - Asserts `StatusMessage` / `ValidationSummary` equals `DocumentPreviewFeedback.ClosingMessage` AND `RecordingMessages` received exactly one `(DocumentPreviewFeedback.ClosingMessage, MessageSeverity.Warning)` toast.
4. `PrintPathRemainsDecoupledFromDocumentOutputServiceAdmission`:
   - Configures `IDocumentOutputService` returning `PreviewAdmission.Closing` (or throwing if called).
   - Runs `PrintCommand` on both `TimetableViewModel` and `TimetableRedistributionViewModel`.
   - Asserts `ITimetablePrintService.PrintAsync` succeeds without touching `IDocumentOutputService`.

#### Step 4.2 — Update existing tests & READMEs

1. [`dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs`](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs#L107-L114), [`#L252-L258`](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableRedistributionInteractionTests.cs#L252-L258): Update `CapturingOutput` to implement `PrintAsync(TimetablePdfSnapshot, CancellationToken)`, `PrintPreparedAsync`, and `PreviewPdfAsync`, and assert `Assert.Equal(21, fixture.Output.Snapshot!.RedistributionRows.Length)`.
2. [`dotnet/tests/Pencil2.App.Tests/Timetable/TimetableOutputServiceTests.cs`](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableOutputServiceTests.cs#L220-L223): Update `Printer` stub to implement `PrintAsync(TimetablePdfSnapshot, CancellationToken)`.
3. [`dotnet/tests/Pencil2.App.Tests/Common/Documents/DocumentSnapshotFactoryTests.cs`](../../dotnet/tests/Pencil2.App.Tests/Common/Documents/DocumentSnapshotFactoryTests.cs): Add `PrepareAsyncAllowsEmptySnapshotWhenAllowEmptyIsTrue` and `DocumentPreviewFeedbackNotifyIfClosingEmitsWarningAndInlineStatusOnlyWhenClosing`.
4. Sync READMEs:
   - [`dotnet/src/Pencil2.App/Common/Documents/README.md`](../../dotnet/src/Pencil2.App/Common/Documents/README.md) — Document `DocumentSnapshotPreparation.AllowEmpty` and `DocumentPreviewFeedback`.
   - [`dotnet/src/Pencil2.App/Timetable/Output/README.md`](../../dotnet/src/Pencil2.App/Timetable/Output/README.md) — Document `TimetablePdfSnapshot : IDocumentOutputSnapshot` as the single frozen print/PDF snapshot prepared through `TimetableOutputService` + `DocumentSnapshotFactory.PrepareAsync`.
   - [`dotnet/src/Pencil2.App/Timetable/README.md`](../../dotnet/src/Pencil2.App/Timetable/README.md) — Update `TimetableViewModel` and `TimetableRedistributionViewModel` output invariants (`BeginBusy` on print/PDF, pre-await snapshot capture, normalized `PreviewAdmission.Closing` feedback).

---

### Final Verification Commands

```powershell
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter "FullyQualifiedName~Timetable|FullyQualifiedName~DocumentSnapshotFactoryTests|FullyQualifiedName~DocumentBrandingTests"
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj
```
