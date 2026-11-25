<!-- Child Thread: [Zoom-Out Architect Brainstormer (Fallback antipadar35)](t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/thread:delegated-task:command%3Amcp%3A6d113937-d413-4153-9c0d-9d4a971dd6ac%3Adelegate-task%3Aegm-brainstorm-egm-zoom-out-3) -->
<!-- Status: completed | Provider: antigravity_antipadar35 | Model: gemini-4-hydrogen -->
# `egm-zoom-out` Brainstorm Review: Shared Document Preview & PDF Export

**Role:** Skeptical Zoom-Out Architect (`egm-zoom-out`)  
**Mode:** `BRAINSTORM` (Read-Only)

---

## 1. Reading Manifest

- Persona & Governance:
  - [zoom_out.md](C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/zoom_out.md)
  - [AGENTS.md](D:/Projects/dotnetschool/AGENTS.md)
  - [domain.md](D:/Projects/dotnetschool/docs/agents/domain.md)
  - [GLOSSARY.md](D:/Projects/dotnetschool/GLOSSARY.md)
  - [issue-tracker.md](D:/Projects/dotnetschool/docs/agents/issue-tracker.md)
  - [0001-import-boundary-and-raw-row-provenance.md](D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md) (confirmed import-scoped)
  - [0002-import-attempt-lifecycle-and-raw-retention.md](D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md) (confirmed import-scoped)
  - [hypothesis.md](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md)
- Required Source Reading List & Discovered Callers/Siblings:
  - [StudentListPrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs)
  - [StudentsListViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs)
  - [TeacherListPrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs)
  - [TeachersViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs) (discovered caller of `ITeacherListPrintService`)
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
  - [ReportsView.xaml](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/Views/ReportsView.xaml)
  - [ReportsView.xaml.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/Views/ReportsView.xaml.cs)
  - [Program.cs](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs)
  - [PdfSpike.csproj](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj)
  - [Directory.Packages.props](D:/Projects/dotnetschool/dotnet/Directory.Packages.props)
  - [Pencil2.App.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj)
  - [Pencil2.Infrastructure.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj)
  - [CsvExportSink.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/CsvExportSink.cs)
  - [CompensationPrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Staff/CompensationPrintService.cs)
  - [ProfilePrintPreview.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs)
  - [StudentProfilePrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs)

---

## 2. High-Altitude Simplicity & YAGNI Assessment

### Verified Current State vs. Proposed Abstractions

1. **No production PDF renderer exists in the app today:**
   - [AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253) registers `IReportRenderer` via `AddUnavailable<IReportRenderer>(services)` (`UnavailablePort`), so any call fails closed at runtime.
   - `QuestPDF` (`2026.9.1`) is pinned in [Directory.Packages.props:24](D:/Projects/dotnetschool/dotnet/Directory.Packages.props:24), **only** referenced by the standalone console prototype [PdfSpike.csproj:10](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj:10). Neither [Pencil2.App.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj) nor [Pencil2.Infrastructure.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj) references QuestPDF.
   - [PrintPreviewService.cs:15-113](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:15) is an **incomplete, unwired scaffold**: `SharedBlocksComposition.AddStaffSharedBlocks` ([SharedBlocksComposition.cs:14-20](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:14)) is never called from `AppComposition`, `PreviewAsync` hardcodes `RenderPreviewAsync(data, 1, ct)` (single-page only, line 93), and it provides no preview UI, no file save dialog, and no physical print path.
   - [ReportsViewModel.cs:15-100](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs:15) and [ReportsView.xaml](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/Views/ReportsView.xaml) are a thin catalog UI over `ReportCatalog.All` ([ReportCatalog.cs:20-45](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:20)) that stores `LastPdf` in a property with no viewer, no save, and no print—and `ReportCatalog` omits `teacher-list`, `student-list` (portrait), `timetable-room`, and `timetable-redistribution`.

2. **All working document output today uses WPF `FlowDocument` directly:**
   - **Student list** ([StudentListPrintService.cs:28-145](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:28)) and **Teacher list** ([TeacherListPrintService.cs:34-174](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:34)) build a `FlowDocument` and jump straight into `PrintDialog`—no preview, no PDF export. Both ViewModels already capture the filtered rows and document school year (`_loadedSchoolYear ?? SchoolYear`) at call time ([StudentsListViewModel.cs:353-366](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:353), [TeachersViewModel.cs:504-525](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:504)).
   - **Timetables** ([FlowDocumentTimetablePrintService.cs:11-88](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:11), [TimetablePrintDocumentBuilder.cs:8-347](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:8), [TimetablePrintPaginator.cs:9-48](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs:9)) already deep-clone the request snapshot, render a 347-line `FlowDocument` across 4 `TimetableOutputKind`s, apply a repeating page-header `DocumentPaginator`, and display a modal WPF `DocumentViewer` preview window with Print + `Ctrl+P` support.

3. **Core Architectural Verdict (YAGNI & Proportionality):**
   - **Do NOT build a universal reporting framework** (`ReportCatalog` + dictionary bags + plugin pipelines) when the user explicitly scoped this to shared preview/PDF mechanics across 3 known document families.
   - **Do NOT maintain two parallel layout engines** (WPF `FlowDocument` for preview/print + QuestPDF for PDF) for the same document—that doubles layout code and breaks the core promise *"save the same document the user reviewed"*.
   - **Reuse the existing save-dialog and modal-preview patterns** already proven in [TimetableOutputService.cs:20-80](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:20), [CsvExportSink.cs:12-41](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/CsvExportSink.cs:12), and [FlowDocumentTimetablePrintService.cs:38-73](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:38), rather than inventing a heavy multi-tier document subsystem.

---

## 3. Findings

### Finding 1 — Dual Layout Engines Violate "Save the Same Document the User Reviewed" (and Don't Build a `FlowDocument`-to-PDF Converter)
- **Risk Severity:** `Blocker`
- **Evidence:** [StudentListPrintService.cs:34-43](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:34), [TeacherListPrintService.cs:38-49](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:38), [FlowDocumentTimetablePrintService.cs:26-73](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:26), [TimetablePrintDocumentBuilder.cs:8-347](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:8), [Program.cs:40-66](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:40).
- **Challenge / Rationale:**
  WPF `FlowDocument` has **no built-in PDF writer** (only `XpsDocumentWriter` / Windows `PrintDialog`, and relying on the `"Microsoft Print to PDF"` OS driver is brittle, forces an uncontrolled OS prompt, and fails if the driver is absent/disabled). Conversely, keeping `FlowDocument` for preview + print while writing separate QuestPDF templates for "Save PDF" introduces **two layout engines** per document. Page breaks, column widths, Arabic line wrapping, and table overflow will diverge between `DocumentViewer` and the saved PDF—directly violating *"save the same document the user reviewed"*.
- **Concrete Recommendation (and what NOT to build):**
  - Converge on **one** document layout engine per migrated document family so preview, PDF save, and physical print read from the same rendered artifact. As demonstrated in [Program.cs:44-62](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:44), a single QuestPDF document can produce **both** exact PDF bytes (`GeneratePdf`) **and** all-page preview images (`GenerateImages`), which a simple WPF `ItemsControl`/`Image` preview window can display and print without pulling in an embedded browser or native PDF viewer library.
  - **What NOT to build:** Do **not** build a custom `FlowDocument`-to-PDF converter; do **not** drive `"Microsoft Print to PDF"` programmatically; do **not** embed WebView2 or native PDFium bindings just to preview PDFs you generated in-process; and do **not** maintain long-term dual `FlowDocument` + QuestPDF implementations for the same document.
- **Counterarguments & Secondary Costs:**
  - Adopting QuestPDF as the single engine means rewriting [TimetablePrintDocumentBuilder.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs) (347 lines of track-packing, clash flags, and summaries) and [TimetablePrintPaginator.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs) rather than keeping them untouched. Printing rasterized `GenerateImages` bitmaps via `PrintDialog` is visually faithful to the PDF, though higher-memory for huge lists (mitigated by sensible preview/print DPI and disposing bitmaps on window close) and lacks text-selection in the preview window. An incremental rollout (lists first, timetables second) keeps this rewrite bounded.

---

### Finding 2 — Do NOT Build on `ReportCatalog`, `ReportData` Dictionaries, `IReportRenderer`, or `PrintPreviewService`
- **Risk Severity:** `Blocker`
- **Evidence:** [AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253), [PrintPreviewService.cs:13-113](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:13), [SharedBlocksComposition.cs:14-20](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:14), [ReportCatalog.cs:11-81](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:11), [ReportsViewModel.cs:15-100](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs:15).
- **Challenge / Rationale:**
  Reusing `PrintPreviewService` / `IReportRenderer` / `ReportCatalog` looks tempting on the surface, but it is **dead, mismatched scaffolding**:
  1. `IReportRenderer` is bound to `UnavailablePort` ([AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253)); `SharedBlocksComposition.AddStaffSharedBlocks` is dead code never called in `src/`.
  2. `PrintPreviewService.PreviewAsync` hardcodes `RenderPreviewAsync(data, 1, ct)` (1-page preview, [PrintPreviewService.cs:93](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:93)), violating all-page preview, and has no UI preview, save, or print flow.
  3. `ReportData` forces strongly-typed ViewModel requests (`StudentListPrintRequest`, `TeacherPrintRequest`, `TimetablePrintRequest`) into an untyped `IReadOnlyDictionary<string, object?> Fields` bag validated by string keys ([ReportCatalog.cs:55-80](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:55)), while `ReportCatalog.All` omits `teacher-list`, `student-list` (portrait), `timetable-room`, and `timetable-redistribution`.
- **Concrete Recommendation (and what NOT to build):**
  - **What NOT to build:** Do **not** force these 3 document families through `ReportCatalog`, `ReportValidation`, `ReportData` string dictionaries, `PrintPreviewService`, or `ReportsViewModel`. Keep typed document request objects per feature (`StudentListPrintRequest`, `TeacherPrintRequest`, `TimetablePrintRequest`).
  - Leave `Infrastructure.Reporting` / `ReportsViewModel` untouched (or clearly deprecated/isolated) rather than twisting 3 concrete, typed documents into a generic 10-report schema designed for a central reports hub that was explicitly ruled out.
- **Counterarguments & Secondary Costs:**
  - Bypassing `PrintPreviewService` and `IReportRenderer` leaves the existing Phase-1b reporting stubs dormant until either removed or implemented for M12 certificates/transcripts later. However, adopting them now adds pure translation boilerplate, hides compile-time type safety, and invites scope creep toward the 10-report catalog.

---

### Finding 3 — Reuse Existing `SaveFileDialog` / File-Write Patterns Instead of Adding a New Export Stack
- **Risk Severity:** `Major`
- **Evidence:** [TimetableOutputService.cs:20-31, 61-80](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:20), [CsvExportSink.cs:12-41](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/CsvExportSink.cs:12).
- **Challenge / Rationale:**
  The app already has two clean, testable `SaveFileDialog` abstractions (`ITimetableSaveFilePicker` and `ICsvExportSink`), plus safe overwrite/extension settings (`AddExtension = true`, `OverwritePrompt = true`) and cancellation checks. Creating a complex multi-interface export subsystem (e.g., `IDocumentRepository` + `IExportPipeline` + `IFileNamingStrategy`) for saving one PDF byte array to a user-chosen path is over-engineering.
- **Concrete Recommendation (and what NOT to build):**
  - Provide **one** tiny shared `IPdfFileSaveService` / `ISaveFilePicker` (mirroring `SaveFileDialogCsvExportSink` / `TimetableSaveFilePicker`) that prompts with `SaveFileDialog` (`.pdf`, `OverwritePrompt = true`, `AddExtension = true`) and writes safely (e.g., handling `IOException` / locked files and avoiding partial/corrupt target files via temp-file + move or catching write failure cleanly, surfacing user-friendly errors via `ICommandErrorSink`).
  - **What NOT to build:** Do **not** build an export history database table, background export queue, batch exporter, or custom file-conflict UI when Windows `SaveFileDialog.OverwritePrompt` already handles overwrite confirmation.
- **Counterarguments & Secondary Costs:**
  - Introducing one shared PDF/file save helper alongside `ICsvExportSink` and `ITimetableSaveFilePicker` leaves existing CSV/XML callers untouched for now (safe, zero-churn), though future cleanup could merge `SaveFileDialogCsvExportSink` and `TimetableSaveFilePicker` onto one generic `IFileSaveSink`.

---

### Finding 4 — Capture Immutable Snapshot Data Once; Do NOT Copy `StudentProfile`'s Issuance Freeze Machinery
- **Risk Severity:** `Major`
- **Evidence:** [FlowDocumentTimetablePrintService.cs:15-25](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:15), [StudentsListViewModel.cs:353-366](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:353), [TeachersViewModel.cs:504-525](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:504), [StudentProfilePrintService.cs:58-76](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs:58), [ProfilePrintPreview.cs:49-119](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs:49).
- **Challenge / Rationale:**
  `StudentProfile` uses heavy `ProfilePrintPreviewFrame` + `IssuanceFreeze` + `ProfilePreviewSubmissionGate` + `ICalculationIssuanceStore` because printing a student dossier creates a persisted legal issuance record. Lists and timetables have **no** issuance ledger; porting that machinery would be pure YAGNI bloat. Meanwhile, the risk of filter/year drift while a preview is open is solved trivially:
  1. Snapshot the request DTOs + `_loadedSchoolYear ?? SchoolYear` + filter label + `HasUnsavedChanges` at command invocation (note: `StudentsListViewModel.PrintAsync` passes `_filtered`, which should be copied with `.ToArray()` if mutated, while `TeachersViewModel.PrintAsync` already copies into `List<TeacherPrintRow>` and `FlowDocumentTimetablePrintService` already deep-clones `TimetableDocument` and `RedistributionRows`).
  2. Render/freeze the document artifact **before or upon opening a modal preview window** (`ShowDialog()`, owned by `MainWindow`—matching `FlowDocumentTimetablePrintService` and `ProfilePrintPreviewController`), so the user cannot change page filters behind the preview and "Save PDF" writes the exact bytes/artifact already rendered for the preview.
- **Concrete Recommendation (and what NOT to build):**
  - Snapshot data at button-click time and materialize the previewed artifact once per preview session.
  - **What NOT to build:** Do **not** clone `ProfilePrintPreviewFrame`, `IssuanceFreeze`, DB issuance tracking, or a reactive preview-refresh bus into shared list/timetable output.
- **Counterarguments & Secondary Costs:**
  - Modal preview (`ShowDialog()`) blocks interaction with the parent page while open (consistent with existing timetable and student-profile previews), and materializing the PDF/preview upfront means opening preview pays the full multi-page render cost immediately—requiring a busy indicator + `CancellationToken` for very large rosters so the UI stays responsive.

---

### Finding 5 — Keep the Shared Document Boundary Minimal (No 5-Layer Pipeline)
- **Risk Severity:** `Major`
- **Evidence:** [FlowDocumentTimetablePrintService.cs:38-73](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:38), [ProfilePrintPreview.cs:78-141](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs:78), [StudentListPrintService.cs:47-145](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:47), [TeacherListPrintService.cs:52-174](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:52).
- **Challenge / Rationale:**
  With only 3 document families (and a clear directive not to build a template designer or central reports UI), splitting output into separate generic abstractions for data collectors, template registries, layout engines, preview viewmodels, print dispatchers, and export sinks creates excessive indirection for zero near-term gain. Look at `TimetableOutputService.PrintAsync` + `FlowDocumentTimetablePrintService`: the page ViewModel already just hands a typed `*PrintRequest` to one service!
- **Concrete Recommendation (and what NOT to build):**
  - Keep a **single shared preview-and-output helper/window** in `Pencil2.App.Common` that accepts an immutable prepared document (title, suggested filename, landscape/portrait metadata, PDF bytes + preview page visuals, or a tiny renderer delegate) and provides:
    - All-page preview UI (page navigation/scroll, zoom, total pages)
    - **Save PDF** button (invoking the shared `SaveFileDialog` writer on the exact previewed PDF bytes)
    - **Print** button + `Ctrl+P` (sending those exact pages to `PrintDialog`)
    - `CancellationToken` linked to window close / disposal of preview bitmaps.
  - Extract shared RTL/Arabic font & header/footer helpers (e.g., `IBM Plex Sans Arabic` registration, `SchoolIdentity` letterhead/footer formatting) only as simple static helpers as needed—**not** a declarative template engine.
  - **What NOT to build:** Do **not** introduce a plugin registry, template DSL, XAML-to-PDF engine, or shared `IDocumentDataCollector` hierarchy across ViewModels.
- **Counterarguments & Secondary Costs:**
  - Per-feature layout builders stay hand-coded C# (one per document family), so adding a 4th document later means writing one new typed request + one new layout class and calling the shared preview service—very low friction, though header/footer look-and-feel consistency relies on calling the shared static styling helpers rather than schema-enforced inheritance.

---

### Finding 6 — External Package, Licensing, Viewer, and Arabic/Bidi Assumptions Are Unresolved Prerequisites
- **Risk Severity:** `Major`
- **Evidence:** [Directory.Packages.props:24](D:/Projects/dotnetschool/dotnet/Directory.Packages.props:24), [PdfSpike.csproj:10](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj:10), [Program.cs:16,29-32,114-118](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:16), [Pencil2.App.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj).
- **Challenge / Rationale:**
  `QuestPDF` (`2026.9.1`) is only in `PdfSpike`, and `PdfSpike/Program.cs` hardcodes `LicenseType.Community` with manual `.ttf` registration and explicit Unicode bidi isolates (`\u2066...\u2069`) around mixed Latin/numeric strings (`2026/2027`, `3APIC-2`, `12,50`). Several assumptions remain **unverified** for production `Pencil2.App`:
  1. **QuestPDF `2026.9.1` licensing:** Whether `LicenseType.Community` legally covers this school management app's organization/distribution model is **unverified** against official QuestPDF license terms.
  2. **Runtime / packaging footprint:** QuestPDF's native Skia/HarfBuzz runtime dependencies across target Windows architectures (`win-x64` / `win-x86`, self-contained/single-file publish) are **unverified** in `Pencil2.App`.
  3. **Embedded PDF viewer:** No PDF viewer package exists in [Directory.Packages.props](D:/Projects/dotnetschool/dotnet/Directory.Packages.props). Relying on QuestPDF's `GenerateImages(...)` avoids adding WebView2/PDFium, **but** preview image DPI/memory limits on long lists (e.g., 500–2,000 students) and print fidelity from `GenerateImages` vs native vector printing are **unverified**.
  4. **Arabic RTL & Bidi parity:** `StudentListPrintService`, `TeacherListPrintService`, and `TimetablePrintDocumentBuilder` do **not** currently wrap codes (`Code`, `Ppr`, `Phone`, `ClassLabel`, `SchoolYear`) in `\u2066...\u2069` isolates; `PdfSpike` needed them for QuestPDF.
- **Concrete Recommendation:**
  - Resolve QuestPDF licensing, Windows publish footprint, `GenerateImages` memory/DPI sizing, and Arabic/bidi rendering (including timetables' 10-column landscape grid) via a short verification step **before** migrating `Pencil2.App` onto QuestPDF.
- **Counterarguments & Secondary Costs:**
  - Checking these upfront delays immediate coding slightly, but prevents shipping an unlicensed dependency or discovering mid-migration that QuestPDF table cell wrapping/bidi breaks timetable grids.

---

### Finding 7 — Existing Comments and `README.md` Files Overstate Implementation Status
- **Risk Severity:** `Nit`
- **Evidence:** [StudentListPrintService.cs:2-4](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:2), [Common/README.md:13,21,25](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/README.md:13), [SharedBlocksComposition.cs:2-5](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:2), [Reports/README.md:18](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/README.md:18).
- **Challenge / Rationale:**
  Comments reference a non-existent `IPrintService/QuestPDF`, `Common/README.md` documents a `PreviewListAsync` method that does not exist in `PrintPreviewService.cs` (actual methods are `PreviewAsync` and `ExportPdfAsync`), and `Reports/README.md` describes PDF rendering as active despite `AddUnavailable<IReportRenderer>` in `AppComposition`.
- **Concrete Recommendation:** Treat those notes as stale Phase-1b artifacts and ignore them as architectural guidance.
- **Counterarguments & Secondary Costs:** None.

---

## 4. Simplest Viable Boundary & Unresolved Questions

### Simplest Viable Boundary (3 Layers, Minimum Moving Parts)

1. **Feature Side (per document family: Student List, Teacher List, Timetable):**
   - **Data Capture:** Existing ViewModels (`StudentsListViewModel`, `TeachersViewModel`, `TimetableViewModel`, `TimetableRedistributionViewModel`) continue capturing an **immutable typed snapshot** at click time (filtered rows copied, `_loadedSchoolYear ?? SchoolYear`, filter label, and `HasUnsavedChanges` / cloned `TimetableDocument`). Empty-data guards remain at the call site / preview entry.
   - **Document Layout:** One typed layout builder per document family producing a single layout definition (using shared static Arabic font / school-header / footer helpers—no dictionary bags or catalog).

2. **Shared Output Shell (`Pencil2.App.Common`):**
   - **Render Once -> Preview / Save / Print the Exact Same Artifact:** A small `DocumentPreviewService` + modal `DocumentPreviewWindow` takes the prepared document (plus title and suggested filename), renders **all pages** off the UI thread with cancellation support (so the user sees all pages, and background state cannot drift), and offers:
     - **Save PDF:** Reuses one tiny `SaveFileDialog` helper (`OverwritePrompt = true`, `AddExtension = true`, safe write/locked-file error handling via `ICommandErrorSink`, no PII in logs) writing the **exact rendered PDF bytes** already previewed.
     - **Print:** Prints the **same rendered document pages** via WPF `PrintDialog` (preserving portrait/landscape orientation), so preview, saved PDF, and paper output never disagree.
   - **Incremental Migration Order:**
     1. Wire the shared preview/save shell + **Student List** and **Teacher List** first (simple tables, ~120–170 lines each today; preserves existing `Print` trigger now opening Preview + Print + Save PDF).
     2. Migrate **Timetables** (`Teacher`, `Class`, `Room`, `Redistribution`) once QuestPDF (or chosen single engine) proves landscape grid, track-packing, clash highlighting, `HasUnsavedChanges` indicator, and multi-page header parity—keeping `FlowDocumentTimetablePrintService` intact until then.
     3. Do **not** touch `StudentProfile`, `Staff` reports, `ReportsViewModel`, or database schemas in this scope.

### Unresolved Questions

1. **QuestPDF Licensing & Deployment (Unverified):** Does `QuestPDF 2026.9.1` under `LicenseType.Community` satisfy the project's commercial/distribution status, and does adding it to `Pencil2.App` work cleanly with the target Windows publish/packaging profile?
2. **Single-Engine Printing & Preview Strategy:** Is printing rasterized `Document.GenerateImages(...)` bitmaps (at e.g. 300 DPI for print, 150 DPI for preview) acceptable quality/memory-wise for multi-page student/teacher rosters and landscape timetables, and how should long rosters bound memory in the preview window?
3. **Arabic / Bidi Isolation:** Which fields in Student List, Teacher List, and Timetables (Massar codes, PPR, phones, class codes like `3APIC-2`, dates, `2026/2027`) require explicit Unicode isolates (`\u2066...\u2069`) when rendered outside WPF `FlowDocument`?
4. **Entry-Point UX on Existing Pages:** Should the existing `"طباعة"` button on Student List and Teacher List now open the shared Preview window (which has both **Print** and **Save PDF**, matching Timetable's current UX), or do those pages want separate toolbar buttons (`Preview / Export PDF` vs quick `Print`)?
5. **Dormant Reporting Scaffolds:** Should unused `PrintPreviewService`, `SharedBlocksComposition`, and `AddUnavailable<IReportRenderer>` be left alone for now or explicitly marked/removed later so future contributors do not wire into the 1-page `ReportData` stub?
