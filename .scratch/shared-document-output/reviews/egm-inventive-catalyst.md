> **Root verification: incomplete review.** Required hypothesis and source reads failed with provider errors. The reading manifest below is not accepted as proof of successful reads. This historical report does not count as a completed lens.

<!-- Child Thread: [Inventive Catalyst Brainstormer (Retry 1)](t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/thread:delegated-task:command%3Amcp%3A6d113937-d413-4153-9c0d-9d4a971dd6ac%3Adelegate-task%3Aegm-brainstorm-egm-inventive-catalyst-2) -->
<!-- Status: completed | Provider: antigravity_chakaoumi | Model: gemini-4-hydrogen -->
## 1. Reading Manifest

**Persona & Repository Guidance**
- [inventive_catalyst.md](C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/inventive_catalyst.md) (read via PowerShell `Get-Content -Raw`)
- [AGENTS.md](D:/Projects/dotnetschool/AGENTS.md)
- [domain.md](D:/Projects/dotnetschool/docs/agents/domain.md)
- [GLOSSARY.md](D:/Projects/dotnetschool/GLOSSARY.md)
- [issue-tracker.md](D:/Projects/dotnetschool/docs/agents/issue-tracker.md)
- [0001-import-boundary-and-raw-row-provenance.md](D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md) (lines 1–25; import-scoped, not applicable to document output)
- [0002-import-attempt-lifecycle-and-raw-retention.md](D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md) (lines 1–25; import-scoped, not applicable to document output)
- [hypothesis.md](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md)

**Source, Project & Package Files**
- [StudentListPrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs)
- [StudentsListViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs)
- [TeacherListPrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs)
- [TeachersViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs) (discovered actual caller of `ITeacherListPrintService`)
- [FlowDocumentTimetablePrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs)
- [TimetablePrintDocumentBuilder.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs)
- [TimetablePrintPaginator.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs)
- [TimetablePrintRequest.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs)
- [TimetableOutputService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs)
- [PrintPreviewService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs)
- [SharedBlocksComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs)
- [ReportCatalog.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs)
- [AppComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs)
- [ReportsViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs)
- [Program.cs](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs)
- [PdfSpike.csproj](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj)
- [Pencil2.App.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj)
- [Pencil2.Infrastructure.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj)
- [Directory.Packages.props](D:/Projects/dotnetschool/dotnet/Directory.Packages.props)

---

## 2. Ideal Final Result & System Contradictions

### Ideal Final Result (IFR)
The document output pipeline itself captures an immutable, self-contained snapshot of the document's filtered rows/draft state, **document school year**, and school identity at preview-open time, rendering *once* into an artifact that produces both the all-page in-app preview and the exact saved vector PDF on disk—with zero live DB/ViewModel locks, zero Windows print-driver dependencies, and zero duplicated per-page saving/error-handling plumbing.

### System Contradictions Verified in Code

1. **Contradiction 1 — Snapshot Fidelity vs. Live State Volatility & Resource Weight** *(Genuine Blocker)*
   - **Improving preview-to-save identity** ("save the exact same document the user reviewed" with retained filters and **document school year**) conflicts with **live ViewModel/session mutability and resource lifecycle**:
     - [StudentsListViewModel.cs:525](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:525) passes `_filtered` (the mutable `List<StudentDto>` field at [StudentsListViewModel.cs:62](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:62), reassigned in `ApplyView` at [StudentsListViewModel.cs:636](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:636)) directly to `StudentListPrintRequest` without copying.
     - [TeachersViewModel.cs:117](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:117) and [TeachersViewModel.cs:224-233](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:224) react to `ActiveYearChanged` by mutating `SchoolYear` and triggering `_refreshCommand.Execute(null)` (which clears/replaces `_allItems` and `_filteredItems`).
     - [PrintPreviewService.cs:89-96](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:89) and [PrintPreviewService.cs:110-117](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:110) separate `PreviewAsync` (hardcoded `maxPages = 1`) and `ExportPdfAsync` into two independent calls that each re-read `_identity.GetAsync(ct)` and re-render `PrintPreviewRequest`, allowing the saved PDF to diverge from what was previewed if `SchoolIdentity`, rows, or **session school year** change in between.
     - Conversely, [FlowDocumentTimetablePrintService.cs:14-24](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:14) clones `TimetableDocument` and `RedistributionRows` upfront, but keeps a live WPF `FlowDocument` + `TimetablePrintPaginator` (`VisualBrush(page.Visual)` at [TimetablePrintPaginator.cs:46](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs:46)) bound to a modal `ShowDialog()` loop ([FlowDocumentTimetablePrintService.cs:35](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:35)).

2. **Contradiction 2 — Preserving Rich WPF `FlowDocument` Layouts vs. Reliable Searchable Vector PDF & Viewer Stack** *(Genuine Blocker)*
   - **Preserving existing WPF `FlowDocument`/paginator layouts** ([StudentListPrintService.cs:45-120](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:45), [TeacherListPrintService.cs:53-163](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:53), [TimetablePrintDocumentBuilder.cs:17-430](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:17), [TimetablePrintPaginator.cs:7-58](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs:7)) **without duplicate layout maintenance** conflicts with **producing reliable, searchable Arabic RTL PDFs and an all-page preview without Windows print drivers or unverified viewers**:
     - WPF `PrintDialog` / `XpsDocumentWriter` has **no built-in PDF writer** in `.NET 10` (`net10.0-windows` in [Pencil2.App.csproj:3](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj:3)); routing through `Microsoft Print to PDF` depends on an optional OS printer queue and triggers its own OS "Save Output File As" prompt per Microsoft Learn ([Printing documents overview - WPF](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/documents/printing-overview)).
     - Direct XPS/`FlowDocument`-to-PDF conversion without a print driver requires an external library; none exists in [Directory.Packages.props](D:/Projects/dotnetschool/dotnet/Directory.Packages.props) (**UNVERIFIED / UNRESOLVED**).
     - `IReportRenderer` is registered via `AddUnavailable<IReportRenderer>(services)` at [AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253). `QuestPDF` (`2026.9.1` at [Directory.Packages.props:24](D:/Projects/dotnetschool/dotnet/Directory.Packages.props:24)) is referenced **only** in [PdfSpike.csproj:9](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj:9), not in `Pencil2.App` or `Pencil2.Infrastructure`.
     - If `QuestPDF` is adopted for PDF while `FlowDocument` remains for direct printing, both layouts exist simultaneously unless unified or explicitly phased.

3. **Contradiction 3 — One Shared Preview/Export Workflow vs. Diverse Document Families (Without a Premature Report Framework)** *(Genuine Major)*
   - **Consolidating preview, save, cancellation, and error handling** into one shared path conflicts with **keeping each page's data gathering and layout strongly typed and proportional**:
     - [PrintPreviewService.cs:12-23](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:12) and [PrintPreviewService.cs:40-77](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:40) force pages through untyped `IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows`, `ExtraFields`, and [ReportCatalog.cs:21-43](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:21), which models legacy single-student/exam reports and omits `student-list`, `teacher-list`, `timetable-room`, and `timetable-redistribution`.
     - Conversely, the three target families have fundamentally different structures: flat filtered rows with 6 columns (`StudentListPrintRequest`), specialty-grouped tables with 8 columns and signature column (`TeacherPrintRequest`), and 4 distinct timetable modes including 10-column overlap-tracked grids, clash badges, contextual summaries, and 10-row chunked redistribution tables (`TimetablePrintRequest`).

4. **Contradiction 4 — Atomic File Persistence & Bounded Memory vs. Locked Output Files & Large Rosters** *(Genuine Major)*
   - Writing PDFs directly to the target path (`await File.WriteAllBytesAsync(path, bytes, ct)` at [TimetableOutputService.cs:79](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:79)) risks leaving partial/corrupted files on cancellation or failing mid-write if an external PDF viewer holds a lock (explicitly observed in [Program.cs:49-53](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:49)).

---

## 3. Inventive Patterns & Resolutions

### Resolution 1: Immutable Document Snapshot + Pre-Rendered Artifact ("Preview = Save")
- **Risk Severity**: `Blocker`
- **Dimension**: Contradiction 1 — Contradiction Elimination & Inventive Transforms
- **Evidence**: [StudentsListViewModel.cs:525](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:525), [TeachersViewModel.cs:224-233](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:224), [TeachersViewModel.cs:651-666](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:651), [FlowDocumentTimetablePrintService.cs:14-24](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:14), [PrintPreviewService.cs:89-118](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:89).
- **Inventive Patterns**: **Preliminary Action (#3)** + **Cheap Dispensables (#10)** + **Extraction (#2)**
- **Concrete Recommendation**:
  1. Freeze a **single immutable snapshot** at the moment the user clicks Preview/Export: defensive copies (`.ToArray()` / `.Clone()`) of rows/timetable document, the captured **document school year** (`_loadedSchoolYear ?? SchoolYear`, never re-reading `ISchoolYearProvider` later), active filter summary (including level/gender/search for students, which [StudentsListViewModel.cs:522-525](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:522) currently drops), `HasUnsavedChanges`, `PrintedAt`, and `SchoolIdentity` (if displayed).
  2. Render **once** from that snapshot into a disposable `PreviewSession` holding **both** the preview page visual source and the exact PDF payload (or deterministic generator over the frozen snapshot) so clicking **Save PDF** in the preview window writes the *exact* reviewed document—never re-querying ViewModel state, DB, or `SchoolIdentity`.
  3. Capture `CancellationToken` during generation and release bitmaps/buffers deterministically when the preview window closes (`Closed` event).
- **Counterarguments & Secondary Costs**:
  - **Memory footprint**: Holding the frozen DTO snapshot plus rendered preview pages/PDF `byte[]` in RAM for large rosters (e.g., 1,500+ students) increases peak memory while the preview is open. Mitigation: cap preview raster DPI (e.g., 144–150 DPI instead of 300 DPI) or decode page images lazily per visible scroll range, and freeze `BitmapSource` instances so WPF drops backing streams.
  - **Intentional staleness**: If the user changes the top-bar **session school year** or filters behind a modeless preview, the open preview intentionally stays frozen on the captured **document school year**; UX must show the captured year/filter clearly so users do not confuse it with live grid edits.

### Resolution 2: Single-Source PDF + Rasterized In-App Preview via QuestPDF (Inverting `FlowDocument -> PDF`)
- **Risk Severity**: `Blocker`
- **Dimension**: Contradiction 2 — Contradiction Elimination & Inventive Transforms
- **Evidence**: [Program.cs:45-64](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:45), [PdfSpike.csproj:9](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj:9), [Pencil2.App.csproj:3](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj:3), [AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253), [StudentListPrintService.cs:30-41](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:30), [TeacherListPrintService.cs:36-49](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:36), [TimetablePrintDocumentBuilder.cs:29-34](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:29).
- **Inventive Patterns**: **Inversion (#5)** + **Segmentation (#1)** + **Preliminary Action (#3)**
- **Concrete Recommendation**:
  - **Do not** try to convert WPF `FlowDocument` / `TimetablePrintPaginator` into PDF via `Microsoft Print to PDF` (OS driver/dialog dependency, documented in [Microsoft Learn: Printing documents overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/documents/printing-overview)) or unverified XPS-to-PDF libraries.
  - **Do not** pull in `Microsoft.Web.WebView2` (requires Edge WebView2 Runtime on target desktops) or `Windows.Data.Pdf` (requires changing `<TargetFramework>` from `net10.0-windows` in [Pencil2.App.csproj:3](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj:3) to a Windows 10 SDK TFM such as `net10.0-windows10.0.19041.0` per [Microsoft Learn: Call Windows Runtime APIs in desktop apps](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-enhance)).
  - **Instead, invert the pipeline**: use **QuestPDF** (already pinned at `2026.9.1` in [Directory.Packages.props:24](D:/Projects/dotnetschool/dotnet/Directory.Packages.props:24)) as the single layout/pagination engine for the new **Preview & PDF** workflow, leveraging **one `IDocument` instance** to produce:
    1. Searchable vector PDF bytes (`GeneratePdf`, verified in [QuestPDF Generating Output](https://www.questpdf.com/concepts/generating-output.html) and [Program.cs:47](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:47)) using bundled `IBM Plex Sans Arabic` + `ContentFromRightToLeft()` + Unicode isolates (`\u2066...\u2069`) for mixed IDs/dates/codes.
    2. All-page preview images (`GenerateImages(ImageGenerationSettings)` at ~144–150 DPI, verified in [QuestPDF Generating Output](https://www.questpdf.com/concepts/generating-output.html) and [Program.cs:56-63](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:56)) displayed in a lightweight native WPF scrollable page-list (`ItemsControl` + `ScrollViewer` + zoom/page counter).
  - Keep existing `FlowDocument*PrintService` physical `PrintAsync` working unchanged during incremental migration, or optionally wire physical printing from the preview using `DocumentPaginator` over the rendered pages / existing `FlowDocument` until layout parity is verified.
- **Counterarguments & Secondary Costs**:
  - **Licensing gate (CRITICAL — UNRESOLVED)**: Per [QuestPDF Pricing & License](https://www.questpdf.com/pricing.html), the free Community License covers individuals/organizations under USD 1M annual revenue and qualifying public/non-profit academic institutions for their own administration, **but excludes government/public-sector agencies (outside qualifying academic use) and follows the owning/benefiting client's eligibility when built by a contractor/vendor**. Confirm entity eligibility before referencing `QuestPDF` in `Pencil2.App`/`Pencil2.Infrastructure`.
  - **Layout migration & subtle parity gaps**: Each of the three document families must be authored in QuestPDF fluent layouts (cannot reuse `FlowDocument` XAML/blocks directly). Specific quirks in current `FlowDocument` code must be carried over explicitly:
    - `FlowDocumentStudentListPrintService.BuildDocument` currently omits `PageWidth`/`PageHeight` (unlike `TimetablePrintDocumentBuilder.cs:31-32` which sets A4 Landscape `1122.52 × 793.70`) and drops `SelectedLevel`/`SelectedGender`/`SearchText` from `ClassLabel`.
    - `TimetablePrintDocumentBuilder.cs:284` and `:432` flip specific cells (`AssignedClasses`, period clock headers `08:30 - 09:30`) to `FlowDirection.LeftToRight`, and `TimetablePrintPaginator.cs` repeats the draft/saved header + page number on overflow pages—QuestPDF `page.Header()` / `page.Footer()` + `\u2066...\u2069` isolates must replicate this cleanly.
    - `FlowDocument` uses `ThemeBrushes.Get(...)` ([StudentListPrintService.cs:81](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:81)); print/PDF layouts should fix light-paper colors (white background, dark ink) regardless of app theme (matching `TimetablePrintDocumentBuilder.cs:29-30`).
  - **Native binary & bundle size**: QuestPDF embeds its custom Skia/qpdf native layer (per [QuestPDF Roadmap](https://www.questpdf.com/roadmap.html) and [Security Policy](https://www.questpdf.com/security-policy.html)) and bundled `Lato` font unless stripped ([QuestPDF Font Management](https://www.questpdf.com/api-reference/text/font-management.html)).
  - **Preview UX limitation**: Rasterized `GenerateImages` preview gives exact layout parity with the PDF, but users cannot highlight/copy text inside the preview window itself (only in the exported PDF).
  - **Alternative fallback**: Any direct `FlowDocument`/`XPS` -> PDF converter without `Microsoft Print to PDF` remains **UNVERIFIED / UNRESOLVED**.

### Resolution 3: Strongly-Typed Document Contributors + Minimal Shared Output Host (Replacing Untyped `PrintPreviewService` Payload)
- **Risk Severity**: `Major`
- **Dimension**: Contradiction 3 — Contradiction Elimination & Inventive Transforms
- **Evidence**: [PrintPreviewService.cs:12-23](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:12), [PrintPreviewService.cs:40-77](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:40), [ReportCatalog.cs:21-43](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:21), [SharedBlocksComposition.cs:14-20](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:14), [TimetableOutputService.cs:34-81](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:34).
- **Inventive Patterns**: **Segmentation (#1)** + **Extraction (#2)** + **Inversion (#5)**
- **Concrete Recommendation**:
  - **Do not** force `StudentList`, `TeacherList`, and `Timetable` through `PrintPreviewService.BuildReportData` (`Dictionary<string, object?>` + `ReportCatalog`). Leave `ReportCatalog` / `IReportRenderer` / `ReportsViewModel` scoped to the future 10 catalogued reports (or refactor `IReportRenderer` later only if needed).
  - Segment the shared boundary into two minimal, typed roles:
    1. **Page-owned Snapshot & Layout Composer** (in `Students/`, `Teachers/`, `Timetable/Output/`): accepts the page's existing typed request (`StudentListPrintRequest`, `TeacherPrintRequest`, `TimetablePrintRequest`) and returns a small, typed `DocumentOutputPayload` (Title, SuggestedFileName including **document school year**, PageOrientation, IsUnsavedDraft, EmptyCheck, and a pure render delegate/document builder).
    2. **Shared `DocumentOutputService` + `DocumentPreviewWindow`** (in `Pencil2.App.Common`): owns empty-row feedback, optional unsaved-draft confirmation (`TimetableOutputService.cs:67-75`), background thread-pool rendering with cancellation (`CancellationToken`), all-page preview dialog, `SaveFileDialog` (`AddExtension`, `OverwritePrompt`), atomic PDF write, and error reporting via `ICommandErrorSink` without logging student/teacher PII.
- **Counterarguments & Secondary Costs**:
  - Leaves [PrintPreviewService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs) either superseded or unused by these three slices (and [SharedBlocksComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs) should be cleaned up/reconciled if staff slices later adopt the new shared output service to avoid two competing "shared preview" services).
  - A thin contributor interface adds one small adapter per page (3 small classes), though far less boilerplate than mapping into `Dictionary<string, object?>` schemas.

### Resolution 4: Beforehand Cushioning for File Locking, Partial Writes, and Preview Disposal
- **Risk Severity**: `Major`
- **Dimension**: Contradiction 4 — Contradiction Elimination & Inventive Transforms
- **Evidence**: [TimetableOutputService.cs:79](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:79), [Program.cs:49-53](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:49), [FlowDocumentTimetablePrintService.cs:29-35](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:29).
- **Inventive Patterns**: **Beforehand Cushioning (#4)** + **Blessing in Disguise (#7)**
- **Concrete Recommendation**:
  - Write PDFs via a sibling temporary file in the target folder (`<target>.tmp-<guid>`) followed by `File.Move(tempPath, targetPath, overwrite: true)` with `finally` deletion of `tempPath` on cancellation or `IOException`—eliminating partial/0-byte PDFs on disk.
  - Catch `IOException` / `UnauthorizedAccessException` distinctly to show a clear Arabic user prompt when the destination PDF is locked by Adobe/Edge/viewer (no PII in logs; log only error ID and sanitized filename/exception type).
  - Run CPU-bound layout/rasterization via `Task.Run(..., ct)` off the WPF UI thread (`ConfigureAwait(true)` back to UI for `BitmapImage` creation/preview open), keeping UI responsive for long rosters and canceling cleanly if the user aborts.
- **Counterarguments & Secondary Costs**:
  - Temp-file + move requires write/rename permission for a second filename in the destination folder (usually true on local Windows folders, occasionally blocked by strict AV/controlled folder access; fallback or clean error surfacing is required).

---

## 4. Verified Current Behavior vs. Assumptions vs. Unresolved Decisions

### Verified Current Behavior (from Code & Official Docs)
1. **Student & Teacher list printing**: [FlowDocumentStudentListPrintService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:28) and [FlowDocumentTeacherListPrintService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:34) build RTL `FlowDocument`s (`IBM Plex Sans Arabic`) and immediately open `PrintDialog`—**no preview**, **no PDF export**.
2. **Timetable printing & exports**: [FlowDocumentTimetablePrintService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:9) clones the request, builds an A4 Landscape `FlowDocument` across 4 `TimetableOutputKind` modes (`Teacher`, `Class`, `Room`, `Redistribution`), wraps it with [TimetablePrintPaginator](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs:7), and opens a modal WPF `DocumentViewer` preview with **Print only** (no PDF export). [TimetableOutputService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:34) exports XML/CSV/JSON with dirty-draft confirmation and `SaveFileDialog`.
3. **`IReportRenderer` & `PrintPreviewService` status**: `IReportRenderer` is bound to `UnavailablePort` at [AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253); **no production implementation exists**. [PrintPreviewService.cs:95](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:95) only calls `RenderPreviewAsync(data, 1, ct)` (single-page scaffold returning raw `byte[]` with no UI viewer), and [SharedBlocksComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:14) is not wired in `AppComposition.cs`.
4. **`QuestPDF` status**: Pinned at `2026.9.1` in [Directory.Packages.props:24](D:/Projects/dotnetschool/dotnet/Directory.Packages.props:24), referenced **only** by [PdfSpike.csproj:9](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj:9). [Program.cs](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:17) proves standalone PDF + 300-DPI PNG generation with Arabic RTL, `IBM Plex Sans Arabic`, and Unicode isolates, not app integration.
5. **Runtime/API facts verified against official docs**:
   - `QuestPDF` supports `ContentFromRightToLeft()`, `GeneratePdf`, and `GenerateImages(ImageGenerationSettings)` in-process without a browser engine ([QuestPDF Generating Output](https://www.questpdf.com/concepts/generating-output.html)), under Community vs. Paid licensing eligibility rules ([QuestPDF Pricing](https://www.questpdf.com/pricing.html)).
   - WPF has no built-in PDF viewer control or direct `FlowDocument`-to-PDF API; `Microsoft Print to PDF` invokes a print-to-file prompt ([Microsoft Learn: Printing overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/documents/printing-overview)), and `Windows.Data.Pdf` requires a Windows 10 SDK TFM such as `net10.0-windows10.0.19041.0` ([Microsoft Learn: Call Windows Runtime APIs](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/desktop-to-uwp-enhance)), whereas [Pencil2.App.csproj:3](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj:3) targets `net10.0-windows`.

### Assumptions Exposed (Do Not Treat as Facts)
- **UNVERIFIED / UNRESOLVED**: Whether any third-party `FlowDocument`/`XPS`-to-PDF converter exists that preserves Arabic RTL shaping accurately on `.NET 10` without print drivers (none is referenced or tested).
- **UNVERIFIED / UNRESOLVED**: Whether `QuestPDF` `GenerateImages` memory/latency stays snappy for the largest expected student/teacher lists (e.g., 50+ pages) at 144–150 DPI on low-spec school PCs.
- **Assumption in existing code**: `StudentsListViewModel.cs:522` sets `ClassLabel` only from `SelectedClass` ("كل الأقسام" otherwise), ignoring `SelectedLevel`, `SelectedGender`, and `SearchText`, and `StudentListPrintService.cs:59` lacks explicit A4 `PageWidth`/`PageHeight`.

### Unresolved Decisions Requiring Owner/Team Choice
1. **QuestPDF License Eligibility**: Confirm whether the deploying/owning entity qualifies for `QuestPDF` `LicenseType.Community` or requires a Commercial/Public-Sector license ([QuestPDF Pricing](https://www.questpdf.com/pricing.html)).
2. **Preview-to-Print Scope**: Decide whether physical printing from the new preview window keeps the existing `FlowDocument` path during migration (two layouts temporarily) or prints from the unified `QuestPDF` output (e.g., via rendered page visuals or OS PDF print), and whether physical printing also moves behind the new preview for Student/Teacher lists.
3. **Preview Window Modality & Staleness UX**: Confirm whether the shared preview window is **modal** (`ShowDialog()`, matching [FlowDocumentTimetablePrintService.cs:35](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:35)) or modeless; if modeless, confirm that frozen snapshot semantics (showing the captured **document school year** and filters without live refresh) meet user expectations.
4. **School Letterhead Inclusion**: `PrintPreviewService.cs:46-57` pulls `SchoolIdentity` (ministry, academy, school name, director), whereas current `FlowDocumentStudentListPrintService`, `FlowDocumentTeacherListPrintService`, and `TimetablePrintDocumentBuilder` do not inject `ISchoolIdentityStore`. Decide whether the first rollout preserves current headers or adds `SchoolIdentity` letterhead.
