<!-- Child Thread: [Comprehension Reader Brainstormer](t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/thread:delegated-task:command%3Amcp%3A6d113937-d413-4153-9c0d-9d4a971dd6ac%3Adelegate-task%3Aegm-brainstorm-egm-comprehension-1) -->
<!-- Status: completed | Provider: antigravity_chakaoumi | Model: gemini-4-hydrogen -->
## 1. Reading Manifest

**Persona & Repository Guidance:**
- [comprehension.md](C:/Users/cheka/.codex/plugins/cache/egm/egm/0.1.1/agents/comprehension.md)
- [AGENTS.md](D:/Projects/dotnetschool/AGENTS.md)
- [domain.md](D:/Projects/dotnetschool/docs/agents/domain.md)
- [GLOSSARY.md](D:/Projects/dotnetschool/GLOSSARY.md)
- [issue-tracker.md](D:/Projects/dotnetschool/docs/agents/issue-tracker.md)
- [0001-import-boundary-and-raw-row-provenance.md](D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md) *(confirmed import-only; does not govern document preview/PDF export)*
- [0002-import-attempt-lifecycle-and-raw-retention.md](D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md) *(confirmed import-only; does not govern document preview/PDF export)*

**Feature Hypothesis:**
- [hypothesis.md](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md)

**Source & Project Files:**
- [StudentListPrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs)
- [StudentsListViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs)
- [TeacherListPrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs)
- [TeachersViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs) *(discovered via search as the actual caller of `ITeacherListPrintService`)*
- [FlowDocumentTimetablePrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs)
- [TimetablePrintDocumentBuilder.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs)
- [TimetablePrintPaginator.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs)
- [TimetablePrintRequest.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs)
- [TimetableOutputService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs)
- [TimetableViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs)
- [TimetableRedistributionViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs)
- [PrintPreviewService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs)
- [SharedBlocksComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs)
- [ReportCatalog.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs)
- [AppComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs)
- [PageRegistrations.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs)
- [ReportsViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs)
- [Program.cs](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs)
- [PdfSpike.csproj](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj)
- [Directory.Packages.props](D:/Projects/dotnetschool/dotnet/Directory.Packages.props)
- [Pencil2.App.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj)
- [Pencil2.Infrastructure.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj)
- [SessionContracts.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Session/SessionContracts.cs)
- [StudentProfileViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs) *(lines 235–270, read to clarify `student-profile issuance`)*
- [StudentProfilePrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs) *(lines 1–120, read to clarify `student-profile issuance`)*

---

## 2. Terminology & Mental-Model Gaps

### Verified Facts vs. Assumptions vs. Unresolved Ambiguities
- **Verified facts:**
  - `IReportRenderer` is registered with `AddUnavailable<IReportRenderer>(services)` in [AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253) and has zero implementations in `dotnet/src/`. Because [PageRegistrations.cs:65-66](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:65) lists `typeof(IReportRenderer)` in `RequiredPorts` for `"reports-forms"`, the Reports page is hidden at runtime.
  - `PrintPreviewService` ([PrintPreviewService.cs:25-108](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:25)) is an unwired scaffold: `AddStaffSharedBlocks()` ([SharedBlocksComposition.cs:14-19](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:14)) is never called in [AppComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs), `PreviewAsync` calls `_renderer.RenderPreviewAsync(data, 1, ct)` (single-page only), and neither `PreviewAsync` nor `ExportPdfAsync` opens a UI viewer or writes a PDF file (both return raw `byte[]? Pdf`).
  - `QuestPDF` (`2026.9.1`) is pinned in [Directory.Packages.props:22](D:/Projects/dotnetschool/dotnet/Directory.Packages.props:22), but referenced only by [PdfSpike.csproj:9](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj:9), not by [Pencil2.App.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj) or [Pencil2.Infrastructure.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj).
  - Student list printing ([StudentListPrintService.cs:27-41](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:27)) and teacher list printing ([TeacherListPrintService.cs:36-50](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:36)) build WPF `FlowDocument` instances and immediately open `PrintDialog` with no preview window and no PDF export.
  - Timetable printing ([FlowDocumentTimetablePrintService.cs:11-81](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:11)) clones `Document` and `RedistributionRows` into a `snapshot`, builds a `FlowDocument`, wraps it in `TimetablePrintPaginator` (`DrawingVisual` + `VisualBrush` header overlay), and opens a modal WPF `DocumentViewer` window with only a `Print` button (no PDF save).
- **Assumptions in `hypothesis.md`:**
  - Assumes "existing code" (`PrintPreviewService`, `ReportCatalog`, `IReportRenderer`) might fit with minor extension, whereas `ReportCatalog.All` ([ReportCatalog.cs:22-42](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:22)) does not even contain `student-list`, `teacher-list`, `timetable-room`, or `timetable-redistribution`.
  - Assumes one shared preview/export workflow naturally pairs with "preserving the existing WPF layouts" *or* "adopting the existing QuestPDF experiment" ([hypothesis.md:47](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:47)) without stating how preview fidelity and saved PDF fidelity are guaranteed to match under either path.
- **Unresolved ambiguities:**
  - What artifact is actually previewed (WPF `FlowDocument`/`FixedDocument` vs. rendered PDF bytes/rasterized page PNGs)?
  - What constitutes the "captured document" ([hypothesis.md:46](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:46))—frozen input data, frozen layout/XPS, or frozen PDF bytes?
  - Whether physical printing moves inside the shared preview window for all three families or remains a separate action on list pages.
  - How `Document school year` is isolated from `Session school year` across pages (`StudentsListViewModel` vs. `TeachersViewModel` vs. `TimetableViewModel`).

### Key Terminology & Misleading Codebase Gaps
1. **School-year term collision (`Session school year` vs. `Current school year` vs. `Data school year` vs. `Document school year`):**
   - [GLOSSARY.md:7-21](D:/Projects/dotnetschool/GLOSSARY.md:7) defines four distinct school-year terms and explicitly forbids *"active year without qualification"* for `Session school year`.
   - Yet [SessionContracts.cs:25-33](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Session/SessionContracts.cs:25) names the provider `ISchoolYearProvider` with `GetActiveAsync` / `ActiveYearChanged` and comment *"Active school-year source"*. ViewModels bind this to `SchoolYear` ([StudentsListViewModel.cs:279](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:279), [TeachersViewModel.cs:402](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:402)) and track `_loadedSchoolYear` (`Data school year`), passing `_loadedSchoolYear ?? SchoolYear` to print requests ([StudentsListViewModel.cs:367](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:367), [TeachersViewModel.cs:665](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:665)). Meanwhile, `TeachersViewModel` subscribes to `ActiveYearChanged` ([TeachersViewModel.cs:111](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:111)) and reloads on change, whereas `StudentsListViewModel` does not.
2. **Overloaded `"centralized"` / `"shared document preview"`:**
   - [hypothesis.md:9,15](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:9) rejects a "new central reports screen" and defines centralized as "reusable shared logic", but [PrintPreviewService.cs:1-5](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:1), [ReportCatalog.cs:1-5](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:1), and [ReportsViewModel.cs:1-3](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs:1) already occupy the "Reporting / PrintPreview" namespace with incompatible contracts (`PrintPreviewRequest` dictionary payloads vs. typed `*PrintRequest` records).
3. **Undefined `"timetable output kinds"` and `"unsaved-draft indications"`:**
   - [TimetablePrintRequest.cs:5-11](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs:5) defines four `TimetableOutputKind` values (`Teacher`, `Class`, `Room`, `Redistribution`), while [TimetableOutputService.cs:12-17](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:12) also exposes XML, CSV, and JSON exports.
   - `HasUnsavedChanges` currently means *two different things* in Timetable output: an inline header/page-header badge `"مسودة غير محفوظة"` / `"نسخة محفوظة"` in [TimetablePrintDocumentBuilder.cs:57](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:57) and [TimetablePrintPaginator.cs:20](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs:20), versus an interactive warning prompt (`"تصدير المسودة"`) in [TimetableOutputService.cs:57-65](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:57).
4. **Undefined `"student-profile issuance"`:**
   - Mentioned without definition at [hypothesis.md:52](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:52). In the codebase, this refers to [StudentProfilePrintService.cs:34-66](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs:34) and [AppComposition.cs:113-116](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:113) (`ICalculationIssuanceStore` + `ProfilePrintPreviewController`), which freezes `ProfilePrintPreviewFrame` and records official issuances—a pattern directly relevant to "captured document" semantics even though profile migration itself is out of scope.
5. **Misleading comments in existing print/reporting files:**
   - [StudentListPrintService.cs:2-3](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:2) cites a non-existent `IPrintService` interface.
   - [ReportCatalog.cs:57](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:57) documents `IReportRenderer` as `"QuestPDF-backed renderer (H1: Arabic shaping/RTL/bidi numbers verified)"`, implying an implemented adapter when `AppComposition.cs:253` binds `UnavailablePort<IReportRenderer>`.
   - [ReportsViewModel.cs:1](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs:1) claims `"catalog -> preview -> PDF/print"` when `RenderAsync` ([L88-98](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs:88)) calls `RenderPdfAsync` and only assigns `LastPdf`.

---

## 3. Findings (BRAINSTORM Mode: UX, Ergonomics & Comprehension)

### Finding 1 — Preview Engine vs. PDF Export Engine Split Threatens "Save the Same Document Reviewed"
- **Severity:** `Blocker`
- **Dimension:** UX & Developer Ergonomics
- **Evidence:** [hypothesis.md:15,47](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:15), [StudentListPrintService.cs:27-41](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:27), [TeacherListPrintService.cs:36-50](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:36), [FlowDocumentTimetablePrintService.cs:27-41](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:27), [TimetablePrintPaginator.cs:8-53](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs:8), [Program.cs:54-60](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:54)
- **Usability Friction:** `hypothesis.md` asks to preview all pages and "save the same document the user reviewed" while simultaneously keeping open both "preserving the existing WPF layouts" and "adopting the existing QuestPDF experiment". A naive reader/implementer faces two fundamentally incompatible mental models:
  1. *WPF `FlowDocument` preview + QuestPDF export:* Two different layout engines would paginate, wrap Arabic text, and size columns differently—meaning the saved PDF would **not** match the reviewed preview.
  2. *QuestPDF as single source of truth:* Renders both `byte[]` PDF and per-page preview images (as demonstrated via `GenerateImages` in [Program.cs:60](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:60)) or embeds a PDF viewer, requiring all three `FlowDocument` layouts (including `TimetablePrintPaginator`'s repeating `VisualBrush` header) to be rewritten in QuestPDF.
  3. *WPF `FlowDocument` as single source of truth:* Requires a verified WPF/XPS-to-PDF pipeline (which does not exist in `Directory.Packages.props` and risks rasterized/non-selectable Arabic text if printed via `VisualBrush` or image export).
- **Ergonomic Requirement / Recommendation:** Explicitly settle the **single-artifact invariant** in the concept brief before API design: either the preview renders from the *same* QuestPDF document/bytes that `Save PDF` writes (WYSIWYG PDF preview), or a verified vector WPF-to-PDF exporter produces the PDF from the *same* `FixedDocument`/paginator that `DocumentViewer` displays. State which existing code is retired vs. wrapped.
- **Counterarguments & Secondary Costs:** Standardizing on QuestPDF for both preview and PDF export eliminates preview-vs-PDF layout drift, but forces rewriting three working RTL `FlowDocument` builders (`StudentListPrintService`, `TeacherListPrintService`, `TimetablePrintDocumentBuilder` + `TimetablePrintPaginator`) and building/hosting a multi-page preview UI (since WPF `DocumentViewer` does not natively display PDFs or PNG lists without custom controls or a viewer package). Conversely, keeping `FlowDocument` avoids layout rewrites now, but locks PDF export to Windows/WPF dependencies and risks font-embedding or RTL text-selection defects.

---

### Finding 2 — Ambiguous "Captured Document" Boundary Under Concurrent School-Year / Filter / Workspace Edits
- **Severity:** `Blocker`
- **Dimension:** UX & Developer Ergonomics
- **Evidence:** [hypothesis.md:15,46](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:15), [GLOSSARY.md:7-21](D:/Projects/dotnetschool/GLOSSARY.md:7), [StudentsListViewModel.cs:279,297,367](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:367), [TeachersViewModel.cs:225-232,367,665](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:665), [TimetableViewModel.cs:397-399](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:397), [FlowDocumentTimetablePrintService.cs:14-25](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:14)
- **Usability Friction:** It is unclear whether the shared preview is **modal** (blocking the underlying page, like `FlowDocumentTimetablePrintService.cs:38` `preview.ShowDialog()`) or **non-modal** (allowing the user to change the top-bar `Session school year`, edit filters, or edit timetable slots while preview is open). Furthermore, `StudentsListViewModel` does not subscribe to `ISchoolYearProvider.ActiveYearChanged` while `TeachersViewModel` does (`OnSchoolYearChanged` triggers `_refreshCommand.Execute(null)`), and `TimetableViewModel.PrintActiveTabAsync` passes `workspace.DraftDocument` *without* cloning it in the ViewModel (only `FlowDocumentTimetablePrintService` clones it inside `PrintAsync`). Without defining *what* is captured (immutable input request vs. rendered PDF bytes) and *when* (synchronously on command invocation before any `await`, like `ProfilePrintPreviewFrame.Capture` in [StudentProfilePrintService.cs:54](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs:54)), developers cannot prevent stale or mixed-year exports.
- **Ergonomic Requirement / Recommendation:** Define the capture contract explicitly:
  1. Synchronously freeze an immutable **Document Snapshot** (rows/timetable clone, active filter description, `Document school year`, `CycleCode`, `HasUnsavedChanges`, `SchoolIdentity` version/timestamp) before any async rendering or file dialog.
  2. Specify whether preview is modal (preventing underlying filter/year changes while open) or non-modal (displaying a frozen snapshot banner/header with `Document school year` and filters, unaffected by subsequent `Session school year` switches).
  3. Standardize all ViewModels to pass the `Data school year` (`_loadedSchoolYear` / `workspace.SchoolYear`) as `Document school year`, never re-reading `ISchoolYearProvider.GetActiveAsync()` during save.
- **Counterarguments & Secondary Costs:** A modal preview (matching `FlowDocumentTimetablePrintService`) makes snapshot consistency trivial and prevents users from accidentally comparing a stale preview against edited filters, at the cost of blocking users from checking another page while inspecting a preview. Cloning large rosters or rendering full PDFs upfront on preview-open adds memory and latency for large lists, whereas lazy rendering from a frozen DTO snapshot delays render-failure discovery until Save.

---

### Finding 3 — `PrintPreviewService` and `ReportCatalog` Create False Reuse Expectations
- **Severity:** `Major`
- **Dimension:** UX & Developer Ergonomics
- **Evidence:** [PrintPreviewService.cs:12-108](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:12), [ReportCatalog.cs:22-79](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:22), [SharedBlocksComposition.cs:14-19](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:14), [AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253)
- **Usability Friction:** A newcomer reading `hypothesis.md`'s directive to *"Reuse existing code where it fits"* ([L17](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:17)) sees `PrintPreviewService` and `ReportCatalog` and assumes they form the shared backbone. In reality:
  - `PrintPreviewService` hardcodes `RenderPreviewAsync(data, 1, ct)` (violating all-page preview), has no UI/Save/Print workflow, flattens typed rows into `IReadOnlyDictionary<string, object?>`, and lacks `FilterLabel`, `ClassLabel`, specialty grouping (`TeacherListPrintService`), and timetable grid/redistribution structures.
  - `ReportCatalog.All` has **no entries** for `student-list` (portrait), `teacher-list`, `timetable-room`, or `timetable-redistribution` (only `class-list` landscape, `timetable-teacher`, `timetable-class`), and `ReportValidation.MissingFields` rejects any unknown `ReportId`.
  - `SharedBlocksComposition.AddStaffSharedBlocks()` is dead/unwired in `AppComposition.cs`, and `IReportRenderer` is `AddUnavailable`.
- **Ergonomic Requirement / Recommendation:** Clarify in the concept brief that `PrintPreviewService` is a partial, unwired draft whose useful ideas (`EmptyRowsError` guard, `SchoolIdentity` enrichment, `schoolYear` precedence in `PrintPreviewService.cs:67`) may be extracted, while its string-dictionary `PrintPreviewRequest` and 1-page `RenderPreviewAsync` signature should be replaced or superseded rather than forced onto typed document families. Similarly, state whether `ReportCatalog` is extended/adapted or left scoped to `ReportsViewModel` (`reports-forms`).
- **Counterarguments & Secondary Costs:** Bypassing `PrintPreviewRequest` and `ReportCatalog` avoids awkward dictionary serialization of nested timetable grids (`TimetableDocument`, `TimetableValidationResult`, `TimetableRedistributionRow`) and avoids breaking `ReportsViewModel`'s `RequiredFields` contract, but leaves two parallel reporting abstractions (`PrintPreviewService`/`ReportCatalog` vs. the new shared document output service) unless a follow-up cleanup reconciles or deprecates the unused scaffold.

---

### Finding 4 — Physical Print vs. Preview & Export Flow Is Divergent Across the Three Families
- **Severity:** `Major`
- **Dimension:** UX & Developer Ergonomics
- **Evidence:** [hypothesis.md:15,44,48](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:15), [StudentListPrintService.cs:31-39](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:31), [TeacherListPrintService.cs:39-48](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:39), [FlowDocumentTimetablePrintService.cs:38-80](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:38), [TimetableOutputService.cs:36-78](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:36)
- **Usability Friction:** The three existing callers behave inconsistently:
  - `StudentsListViewModel.PrintAsync` and `TeachersViewModel.PrintAsync` open the OS `PrintDialog` immediately (no preview, no `SchoolIdentity` letterhead, no PDF save).
  - `TimetableViewModel.PrintActiveTabAsync` and `TimetableRedistributionViewModel.PrintAsync` open a custom preview window (`DocumentViewer` + `طباعة` button) that forces `A4 Landscape` and returns `bool` (`true` only if printed). Meanwhile, `TimetableOutputService` handles `SaveFileDialog` + dirty-draft `ConfirmAsync` only for XML/CSV/JSON.
  - `hypothesis.md` does not specify whether list pages get a new `"Preview / Export PDF"` button alongside existing `"Print"` (keeping `PrintDialog` direct), or whether `"Print"` itself now opens the unified preview window containing both `"Print"` and `"Save as PDF"` actions—nor how `HasUnsavedChanges` should behave on PDF save (inline `"مسودة غير محفوظة"` label, confirmation dialog, or both).
- **Ergonomic Requirement / Recommendation:** Define the user-facing entry point and action model for all three pages:
  - Specify whether clicking Print/Export opens one unified preview dialog with `Print` + `Save PDF` + `Close` (preserving existing physical print parity), or separate `Print` and `Export PDF` commands.
  - Clarify `HasUnsavedChanges` semantics for timetables: keep the `"مسودة غير محفوظة"` / `"نسخة محفوظة"` document header indicator on both preview and PDF, and decide explicitly whether saving a draft PDF also triggers `TimetableOutputService`'s `ConfirmAsync` warning.
- **Counterarguments & Secondary Costs:** Putting `Print` and `Save PDF` inside one unified preview dialog gives users consistent ergonomics across Students, Teachers, and Timetables and lets them verify pagination before wasting paper or saving a PDF; however, it adds one extra modal click for users accustomed to direct `PrintDialog` on Student/Teacher lists, and changing `ITimetablePrintService.PrintAsync`'s `Task<bool>` return semantics (if "saved PDF" vs. "printed" matters to callers) requires checking callers/tests.

---

### Finding 5 — Missing Edge-Case UX & Scope Boundaries for First-Rollout Document Families
- **Severity:** `Major`
- **Dimension:** UX & Developer Ergonomics
- **Evidence:** [hypothesis.md:11,48-49](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:11), [StudentsListViewModel.cs:364-370](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:364), [TeachersViewModel.cs:646-666](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:646), [TimetableViewModel.cs:387-401](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:387), [TimetablePrintDocumentBuilder.cs:215-218,341-348](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:215)
- **Usability Friction:** Several concrete layout/data details differ across the three families and are left implicit in `hypothesis.md`:
  1. **Empty-state behavior:** `StudentsListViewModel` disables `PrintCommand` when `Total == 0` and shows a toast `"لا توجد بيانات للطباعة"` ([L117,364-369](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:364)); `TeachersViewModel` disables `PrintCommand` when `_filteredItems.Count == 0` ([L150](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:150)); `TimetableRedistributionViewModel` prints an empty page chunk if `_filteredRowItems` is empty ([TimetablePrintDocumentBuilder.cs:310-313](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:310)) rather than rejecting empty rows.
  2. **Scope of "timetables":** `TimetableViewModel` prints only the *single active resource* (`ActiveResource`) on the active tab (`Teacher`, `Class`, or `Room`), while `TimetableRedistributionViewModel` prints filtered `Redistribution` rows. Does the first rollout cover all 4 `TimetableOutputKind` values (including `Redistribution` and `Room`), and still single-resource-at-a-time (not batch all-teachers)?
  3. **Orientation & Letterhead differences:** `StudentListPrintService` (A4 portrait, no `SchoolIdentity` letterhead) and `TeacherListPrintService` (A4 portrait/implicit printer page, grouped by specialty, signature column, no `SchoolIdentity` letterhead) differ from `TimetablePrintDocumentBuilder` (A4 landscape, repeated page header via `TimetablePrintPaginator`) and `PrintPreviewService` (includes `SchoolIdentity` letterhead). Requiring "preserving existing WPF layouts" conflicts with adding `SchoolIdentity` letterhead or changing orientation unless explicitly labeled as a proposed improvement.
  4. **Mixed-directionality runs:** `TimetablePrintDocumentBuilder` explicitly switches `FlowDirection.LeftToRight` for time ranges (`08:30 - 09:30`, [L342](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:342)) and teacher assigned-class strings ([L217](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:217)), whereas `PdfSpike` uses Unicode directional isolates (`\u2066...\u2069`, [Program.cs:148-151](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:148)).
- **Ergonomic Requirement / Recommendation:** Explicitly document per-family baselines vs. proposed improvements in the brief: confirm all 4 `TimetableOutputKind`s are in scope as single-target previews (no batch export), keep `EmptyRowsError` fail-fast semantics consistent, and mark `SchoolIdentity` letterhead additions on Student/Teacher lists as a deliberate enhancement rather than "existing behavior".
- **Counterarguments & Secondary Costs:** Adding `SchoolIdentity` letterhead and RTL/bidi isolates to Student/Teacher lists improves institutional consistency, but alters existing row-per-page density and introduces a new `ISchoolIdentityStore` dependency to those print paths; keeping them minimal preserves current density at the cost of inconsistent document branding.

---

### Finding 6 — Undefined Error & File-Save Semantics (Cancellation, Overwrite, Locked File, Partial Write)
- **Severity:** `Major`
- **Dimension:** UX & Developer Ergonomics
- **Evidence:** [hypothesis.md:49](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md:49), [TimetableOutputService.cs:27-30,68-78](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:68), [Program.cs:40-49](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:40)
- **Usability Friction:** [TimetableOutputService.cs:76](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:76) writes directly to the chosen path (`File.WriteAllBytesAsync(path, bytes, ct)`) without atomic temp-file replacement or `IOException` handling for locked PDFs (a common desktop scenario when the user still has the previous PDF open in Edge/Acrobat). Also, `StudentListPrintService` and `TeacherListPrintService` ignore `CancellationToken` after `BuildDocument` (`PrintDialog.ShowDialog()` is synchronous/blocking), and `hypothesis.md` asks about render failures and partially written output without defining the user-visible recovery contract (e.g., keep preview open on locked-file save failure so the user can pick another filename without losing the captured document).
- **Ergonomic Requirement / Recommendation:** Specify desktop save ergonomics:
  1. Write PDFs atomically (temp file in target directory or memory buffer + atomic move/replace, cleaning up temp files on failure/cancellation) so a failed/cancelled save never leaves a corrupted partial `.pdf`.
  2. Keep the preview window open and show an actionable localized error message on `IOException` / sharing violation so the user can retry or choose a different path.
  3. Suggest deterministic default filenames incorporating document kind, filter/resource, and `Document school year` (sanitized for Windows paths).
- **Counterarguments & Secondary Costs:** Writing via a temporary file in the destination folder and replacing the target prevents partial files, but requires write/delete permissions for two filenames in that folder and can still fail if an external PDF reader holds an exclusive lock on the target path (in which case temp cleanup + actionable retry prompt is still needed).

---

### Finding 7 — Misleading `ISchoolYearProvider` Naming Obscures `GLOSSARY.md` Vocabulary
- **Severity:** `Nit`
- **Dimension:** UX & Developer Ergonomics
- **Evidence:** [GLOSSARY.md:7-21](D:/Projects/dotnetschool/GLOSSARY.md:7), [domain.md:14-18](D:/Projects/dotnetschool/docs/agents/domain.md:14), [SessionContracts.cs:25-33](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Session/SessionContracts.cs:25)
- **Usability Friction:** `domain.md` instructs engineers to use `GLOSSARY.md` terms in proposals, hypotheses, and test names, and `GLOSSARY.md` explicitly tells readers to avoid *"active year without qualification"*. However, `ISchoolYearProvider` exposes `GetActiveAsync` and `ActiveYearChanged`, which invites newcomers to confuse `Session school year` with `Current school year` or `Document school year`.
- **Ergonomic Requirement / Recommendation:** Do not rename `ISchoolYearProvider` as part of this feature's scope, but explicitly map `ISchoolYearProvider.GetActiveAsync()` → `Session school year` and `_loadedSchoolYear` / `workspace.SchoolYear` → `Data school year` / `Document school year` in the feature's glossary/concept brief so new code and tests use the canonical terms.
- **Counterarguments & Secondary Costs:** Documenting the mapping avoids touching unrelated session/navigation contracts across the entire app, though the underlying `GetActiveAsync` name remains mildly confusing to future readers until a separate session-naming cleanup is prioritized.

---

## 4. Glossary & Clarification Checklist

### A. Alignment with `GLOSSARY.md`
| Term | Status in `GLOSSARY.md` | Current Code Mapping / Gap | Action Needed in Concept Brief / Glossary |
| --- | --- | --- | --- |
| **Session school year** | Defined (`GLOSSARY.md:7-9`); avoid *"active year"* | Provided by `ISchoolYearProvider.GetActiveAsync()` (`SessionContracts.cs:28`) | Explicitly map `ISchoolYearProvider` to **Session school year** in spec/tests; do not read it at PDF save time. |
| **Current school year** | Defined (`GLOSSARY.md:11-13`); date-derived (1 Aug–31 Jul) | Calendar-computed default | Confirm PDFs never substitute `Current school year` for `Document school year`. |
| **Data school year** | Defined (`GLOSSARY.md:15-17`) | `_loadedSchoolYear` in `StudentsListViewModel` / `TeachersViewModel`; `workspace.SchoolYear` in Timetable | Confirm list/timetable documents always capture the **Data school year** of the loaded/snapshot rows. |
| **Document school year** | Defined (`GLOSSARY.md:19-21`) | Passed as `SchoolYear` string on `*PrintRequest` | Make **Document school year** an explicit non-nullable field on the captured document snapshot and visible in preview/PDF headers. |

### B. Candidate New Terms (Check if Project Terminology Already Exists Before Adding to `GLOSSARY.md`)
1. **Captured document (or Document snapshot):** Needs precise definition distinguishing frozen input data + filter/year/unsaved metadata vs. rendered fixed-page artifact, so "save the same document the user reviewed" is testable.
2. **Draft indicator / Unsaved-draft indication:** Needs clarification on whether `"مسودة غير محفوظة"` applies to preview headers, exported PDF headers, and/or a pre-save confirmation prompt (currently only `Timetable` has `HasUnsavedChanges`).
3. **Document family vs. Timetable output kind:** Clarify that "three document families" means *Student list*, *Teacher list*, and *Timetables* (where Timetables encompasses the four `TimetableOutputKind`s: `Teacher`, `Class`, `Room`, `Redistribution`), distinct from XML/CSV/JSON change exports.
4. **Student-profile issuance:** Briefly cross-reference `StudentProfilePrintService` / `ICalculationIssuanceStore` when excluding it from first-rollout scope so fresh readers understand why it is mentioned in `hypothesis.md:52`.

### C. Open Clarification Questions for Concept Brief / Owner Decision
1. **Single rendering truth:** Should preview and PDF export share **QuestPDF** (previewing rendered PDF pages or embedded PDF viewer, requiring migration of the 3 `FlowDocument` layouts) or **WPF `FlowDocument`/`FixedDocument`** (requiring a verified vector WPF-to-PDF converter)?
2. **Preview modality & snapshot invalidation:** Is the shared preview window **modal** (like `FlowDocumentTimetablePrintService`) or **non-modal** (and if non-modal, how is a stale preview labeled if `Session school year` or filters change)?
3. **Physical printing entry point:** Do Student List and Teacher List replace direct `PrintDialog` with the shared preview window (offering both `Print` and `Save PDF`), or add a separate `Export PDF` trigger alongside existing direct printing?
4. **Timetable scope & draft warning:** Are all four `TimetableOutputKind`s (`Teacher`, `Class`, `Room`, `Redistribution`) in scope for the first rollout, single-resource-at-a-time, and should saving a draft timetable PDF require `ConfirmAsync` in addition to the `"مسودة غير محفوظة"` header text?
5. **Existing scaffolding disposition:** Should `PrintPreviewService` (`AddStaffSharedBlocks`), `ReportCatalog`, and `IReportRenderer` (`AddUnavailable`) be evolved into this shared workflow, or left separate for `ReportsViewModel` (`reports-forms`) with misleading comments cleaned up?
6. **Letterhead & empty-row parity:** Should Student List and Teacher List adopt `SchoolIdentity` letterhead during this migration (changing existing layout) or preserve their current minimal header (`FlowDocumentStudentListPrintService` / `FlowDocumentTeacherListPrintService`)? Should `TimetableRedistributionViewModel` block empty-row preview/export like Students and Teachers do?
