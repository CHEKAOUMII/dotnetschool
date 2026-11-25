<!-- Child Thread: [Implementation Readiness Brainstormer](t3-thread://v2/a7f0d9de-d269-4786-8d43-dc5d033c6c5f/thread:delegated-task:command%3Amcp%3A6d113937-d413-4153-9c0d-9d4a971dd6ac%3Adelegate-task%3Aegm-brainstorm-egm-implementation-readiness-1) -->
<!-- Status: completed | Provider: antigravity_chakaoumi | Model: gemini-4-hydrogen -->
### 1. Reading Manifest

**Persona & Repository Guidance**
* `C:\Users\cheka\.codex\plugins\cache\egm\egm\0.1.1\agents\implementation_readiness.md`
* [AGENTS.md](D:/Projects/dotnetschool/AGENTS.md)
* [domain.md](D:/Projects/dotnetschool/docs/agents/domain.md)
* [GLOSSARY.md](D:/Projects/dotnetschool/GLOSSARY.md)
* [issue-tracker.md](D:/Projects/dotnetschool/docs/agents/issue-tracker.md)
* [0001-import-boundary-and-raw-row-provenance.md](D:/Projects/dotnetschool/docs/adr/0001-import-boundary-and-raw-row-provenance.md) *(confirmed import-only scope)*
* [0002-import-attempt-lifecycle-and-raw-retention.md](D:/Projects/dotnetschool/docs/adr/0002-import-attempt-lifecycle-and-raw-retention.md) *(confirmed import-only scope)*
* [hypothesis.md](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md)

**Source, Wiring, & Spike Files**
* [StudentListPrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs)
* [StudentsListViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs)
* [StudentsListView.xaml](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentsListView.xaml)
* [TeacherListPrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs)
* [TeachersViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs)
* [TeachersView.xaml](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml)
* [FlowDocumentTimetablePrintService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs)
* [TimetablePrintDocumentBuilder.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs)
* [TimetablePrintPaginator.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs)
* [TimetablePrintRequest.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs)
* [TimetableOutputService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs)
* [TimetableViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs)
* [TimetableView.xaml](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml)
* [TimetableRedistributionViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs)
* [TimetableRedistributionView.xaml](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableRedistributionView.xaml) *(via XAML binding search)*
* [PrintPreviewService.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs)
* [SharedBlocksComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs)
* [ReportCatalog.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs)
* [AppComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs)
* [App.xaml.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/App.xaml.cs)
* [PageRegistrations.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs)
* [ModuleAvailability.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/ModuleAvailability.cs)
* [UnavailablePort.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/UnavailablePort.cs)
* [ReportsViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs)
* [ReportsView.xaml](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/Views/ReportsView.xaml)
* [PageViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs)
* [SchoolIdentityViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Settings/SchoolIdentityViewModel.cs)
* [ThemeBrushes.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Theming/ThemeBrushes.cs)
* [ProfilePrintPreview.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs)
* [Program.cs](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs)
* [PdfSpike.csproj](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj)
* [Directory.Packages.props](D:/Projects/dotnetschool/dotnet/Directory.Packages.props)
* [Pencil2.App.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj)
* [Pencil2.Infrastructure.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj)
* [Pencil2.UI.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Pencil2.UI.csproj)

---

### 2. Readiness Blockers & Missing Engineering Decisions

#### B1. Canonical Engine Decision: WPF `FlowDocument`/XPS vs. QuestPDF vs. Hybrid (`Blocker`)
* **Evidence**:
  * Production printing across all three document families uses WPF `FlowDocument` ([StudentListPrintService.cs:28-44](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:28), [TeacherListPrintService.cs:34-51](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:34), [FlowDocumentTimetablePrintService.cs:9-36](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:9)), with complex custom pagination and track layout in [TimetablePrintDocumentBuilder.cs:20-450](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:20) and [TimetablePrintPaginator.cs:9-53](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs:9).
  * `QuestPDF` (`2026.9.1`) is pinned in [Directory.Packages.props:21](D:/Projects/dotnetschool/dotnet/Directory.Packages.props:21) but referenced **only** by the isolated console spike [PdfSpike.csproj:10](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj:10) and [Program.cs:16-52](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:16). Neither [Pencil2.App.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj) nor [Pencil2.Infrastructure.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Pencil2.Infrastructure.csproj) references `QuestPDF`.
* **Technical Hurdles**:
  1. **WPF `Microsoft Print to PDF` is not a clean headless PDF engine**: Official Microsoft Learn documentation (*How to print an XML Paper Specification (XPS) file*) states that `Microsoft Print to PDF` is a print-to-file queue that prompts with a native "Save Output File As" dialog. WPF `PrintDialog` does not expose `PrintToFile`/`PrintFileName`; suppressing the prompt requires WinForms `PrintDocument` (losing WPF `FlowDocument` vector fidelity) or Win32 native XPS spooler interop, plus assuming the Windows "Microsoft Print to PDF" printer feature is installed and healthy on every client PC.
  2. **QuestPDF-only breaks unified physical print parity unless printing also changes**: Official QuestPDF output docs ([generating-output.html](https://www.questpdf.com/concepts/generating-output.html)) expose `GeneratePdf`, `GenerateSvg`, and `GenerateImages`—**not** native Windows printer spooling. If PDF export moves to QuestPDF while physical printing stays on `FlowDocument`, the preview/PDF layout and the physically printed layout can diverge (breaking *"save the same document the user reviewed"* if preview comes from one engine and print comes from another).
  3. **QuestPDF License Eligibility Risk**: Per QuestPDF's official [License Selection Guide](https://www.questpdf.com/license/guide.html), `LicenseType.Community` ([Program.cs:16](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:16)) covers individuals/small businesses under USD 1M revenue and public/non-profit academic institutions using it for their own educational administration, **but explicitly excludes government agencies/public-sector entities (other than qualifying academic institutions)** and assigns license determination to the entity that *"ultimately owns, controls, commercially uses, or receives the primary business benefit"* (e.g., if distributed commercially by a software vendor or deployed centrally by a ministry/directorate). License eligibility for Pencil2's actual distribution model is currently **UNVERIFIED / UNRESOLVED**.
* **Recommendation / Staging Step**:
  * Decide before spec between: **(a) QuestPDF-first PDF + Preview pipeline** (keeping existing `FlowDocument` physical print untouched behind a separate button/fallback until print-from-PDF or unified print is proved), OR **(b) Pure WPF XPS -> PDF** (currently **UNVERIFIED** in .NET 10 for Arabic RTL + font embedding and lacks an in-repo converter).
  * Confirm QuestPDF commercial/public-sector licensing eligibility before adding `QuestPDF` to production `.csproj` files.
* **Counterarguments & Secondary Costs**:
  * Keeping `FlowDocument` for physical printing while building QuestPDF templates for Preview+PDF doubles layout maintenance for 3 document families (especially the 450-line timetable grid/redistribution layouts) and means `"طباعة"` vs `"PDF"` may paginate slightly differently. Conversely, replacing `FlowDocument` printing with PDF-image raster printing degrades print sharpness/spool size or requires shipping an external PDF-printing native component.

---

#### B2. All-Page Preview Surface & Embedded Viewer Architecture (`Blocker`)
* **Evidence**:
  * [PrintPreviewService.cs:84](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:84) calls `_renderer.RenderPreviewAsync(data, 1, ct)` (hardcoded `maxPages: 1`) and returns raw `byte[]? Pdf` with no UI window or viewer control.
  * [FlowDocumentTimetablePrintService.cs:37-67](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:37) creates a modal WPF `Window` hosting `DocumentViewer` over `TimetablePrintPaginator` (`IDocumentPaginatorSource`), which renders XPS/WPF documents—**not** PDF files.
  * No PDF viewer NuGet package exists in [Directory.Packages.props](D:/Projects/dotnetschool/dotnet/Directory.Packages.props).
* **Technical Hurdles**:
  * The hypothesis requires previewing **all pages** and saving **the same document** the user reviewed. Four viewer strategies exist with starkly different deployment and security footprints:
    1. **QuestPDF `GenerateImages()` -> WPF `ScrollViewer`/`ItemsControl` page gallery**: Self-contained (uses QuestPDF's custom Skia layer; no separate Edge runtime or PDFium DLL), works 100% offline, guarantees 1:1 visual parity with `GeneratePdf()`, and avoids writing unencrypted PII temp PDFs to disk. However, rendering all pages eagerly at 300 DPI for a large student roster can spike memory; requires DPI sizing (e.g., 150 DPI preview) or paged/virtualized rendering, and offers no text selection/search.
    2. **`Microsoft.Web.WebView2`**: Renders real PDF via Edge's built-in viewer and supports `CoreWebView2Settings.HiddenPdfToolbarItems` (`Save`, `Print`) and `AreBrowserAcceleratorKeysEnabled` (verified in `learn.microsoft.com` WebView2 docs). However, offline machines require bundling either the Evergreen Standalone Installer or the Fixed Version runtime, and WebView2 typically loads PDFs from a file URI or virtual-host folder—requiring careful temp-file cleanup or stream/custom-scheme interception so student/teacher PII is not leaked to `%TEMP%`.
    3. **PDFium wrappers (`PdfiumViewer` / `Docnet.Core` / `PDFiumCore`)**: Require architecture-specific native `pdfium.dll` (`win-x64`/`win-x86`), and package maintenance/licensing/compatibility with `net10.0-windows` is **UNVERIFIED / UNRESOLVED**.
    4. **WPF `DocumentViewer` (XPS)**: Only works if the PDF engine is WPF XPS; cannot preview QuestPDF output.
* **Recommendation / Staging Step**:
  * Settle the preview control before spec. If QuestPDF is chosen, prototype a **virtualized/bounded-DPI `GenerateImages()` WPF preview window** (zero new dependencies, zero temp PII files) vs. WebView2 runtime check.
* **Counterarguments & Secondary Costs**:
  * Raster-image preview in WPF is simpler and safer for PII/offline deployment, but large multi-page tables at high zoom look softer than vector PDF rendering in WebView2/PDFium, and large rosters require async page-rendering or memory budgeting.

---

#### B3. Dangerous Coupling in `IReportRenderer`, `PageRegistrations`, & `PrintPreviewService` (`Blocker`)
* **Evidence**:
  * [AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253) binds `IReportRenderer` via `AddUnavailable<IReportRenderer>(services)`.
  * [PageRegistrations.cs:65-66](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:65) declares `RequiredPorts = [typeof(IReportRenderer)]` for `"reports-forms"` ([ReportsViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs)), and [ModuleAvailability.cs:16-21](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/ModuleAvailability.cs:16) unhides any page whose required port is no longer an `UnavailablePort`.
  * [ReportsViewModel.cs:56,80-95](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs:56) has no UI editors for `FieldValues`, and `RenderAsync` only assigns `LastPdf` in memory without preview or save.
  * [SharedBlocksComposition.cs:14-20](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:14) registers `PrintPreviewService`, **but `AddStaffSharedBlocks` is never called** in [AppComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs) or `AppHostFactory`.
  * [ReportCatalog.cs:21-46](D:/Projects/dotnetschool/dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs:21) has 10 report definitions, **none** for `students-list`, `teachers-list`, `timetable-room`, or `timetable-redistribution` (and marks `timetable-teacher`/`timetable-class` as `UsesLetterhead: false`).
  * `PrintPreviewService.cs` uses an untyped `Dictionary<string, object?>` (`ReportData`) and single-page `RenderPreviewAsync(data, 1, ct)`.
* **Compatibility & Rollout Hazard**:
  * Registering a real `IReportRenderer` to implement the 3 document families will **silently unlock the incomplete `reports-forms` page in the production sidebar**, exposing a broken UI where 10 unimplemented catalog forms fail `ReportValidation.MissingFields` or render into an unreachable `LastPdf` property!
  * Furthermore, trying to force strongly-typed Timetable/Teacher/Student requests through `PrintPreviewService` (`IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows`) forces lossy string-dictionary boxing (especially awkward for grouped teacher tables and 2D timetable track spans).
* **Recommendation / Staging Step**:
  * **Do not register `IReportRenderer` for `reports-forms` yet** (leave `IReportRenderer` as `UnavailablePort`—or split `IReportRenderer` from the new `ISharedDocumentOutputService` / `IDocumentPreviewSession` contract) until `reports-forms` is actually implemented.
  * Retire or supersede `PrintPreviewService`'s unused `1`-page `ReportData` dictionary scaffold rather than building new features onto dead wiring in [SharedBlocksComposition.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs).
* **Counterarguments & Secondary Costs**:
  * Introducing a new `ISharedDocumentOutputService` (with typed document descriptors/builders) leaves `IReportRenderer` / `PrintPreviewService` as legacy scaffolding until cleaned up; however, it preserves D-RF1 safety (`ModuleAvailability` never advertises unfinished `reports-forms`) and avoids type-unsafe dictionary marshaling.

---

#### B4. Snapshot Isolation & "Save the Same Document Reviewed" Contract (`Blocker`)
* **Evidence**:
  * [StudentsListViewModel.cs:62,373,449](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:62) passes `_filtered`—a mutable `List<StudentDto>` field overwritten on every `ApplyView()`—directly into `StudentListPrintRequest(_filtered, ...)`. Also, changing `SchoolYear` triggers `_loadCommand.Execute(null)` ([StudentsListViewModel.cs:139](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:139)).
  * [TimetableViewModel.cs:376-378](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:376) passes `workspace.DraftDocument` directly into `TimetablePrintRequest`; cloning currently only happens inside [FlowDocumentTimetablePrintService.cs:14-25](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:14).
  * [TeachersViewModel.cs:654-666](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:654) snapshots `List<TeacherPrintRow>`, but its `FilterLabel` collapses active filters into a binary string (`"نتائج التصفية الحالية"` vs `"كل الأساتذة"`), and neither Students, Teachers, nor Timetables snapshot `SchoolIdentity` at request creation (unlike `PrintPreviewService`, which fetches `ISchoolIdentityStore` separately on `PreviewAsync` and again on `ExportPdfAsync`, creating a TOCTOU window between preview and save!).
* **Technical Hurdles**:
  * If filters, `SearchText` debouncers ([StudentsListViewModel.cs:46](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:46), [TeachersViewModel.cs:42](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:42)), `SchoolIdentity`, timetable edits, or `Session` `SchoolYear` change between opening preview and clicking "Save PDF", re-building or re-querying at save time violates the core requirement.
* **Recommendation / Staging Step**:
  * Define a **Frozen Output Artifact** lifecycle: at preview invocation, the caller constructs an immutable request snapshot (`ImmutableArray` / cloned `TimetableDocument` + captured `DocumentSchoolYear` + captured filter metadata + captured `SchoolIdentity` if used), renders the **exact PDF bytes once** (or builds a single immutable compiled document model), previews all pages from that artifact, and **writes those exact already-rendered PDF bytes** on Save.
  * Decide whether the shared preview window is **modal** (`ShowDialog()` owned by `MainWindow`, like [FlowDocumentTimetablePrintService.cs:27-35](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:27)) to block concurrent page/session mutation while previewing.
* **Counterarguments & Secondary Costs**:
  * Pre-generating the PDF `byte[]` before/during preview holds the full PDF buffer in memory while the preview is open (usually small—tens to hundreds of KB for lists/timetables—though large rosters plus preview page bitmaps must be disposed on window close). Modal `ShowDialog()` blocks switching tabs to compare two timetables side-by-side, but dramatically reduces concurrency bugs.

---

#### B5. Incompatible Service Signatures, Missing Busy Guard, & Entry-Point UX (`Major`)
* **Evidence**:
  * [IStudentListPrintService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:22) and [ITeacherListPrintService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:29) return `Task`; [ITimetablePrintService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs:25) returns `Task<bool>`.
  * [StudentsListView.xaml:29-37](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentsListView.xaml:29) already labels the print button `"معاينة الطباعة"` ("Print Preview"), even though `FlowDocumentStudentListPrintService` opens `PrintDialog` directly without preview.
  * [TimetableView.xaml:34-43](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableView.xaml:34) has `"طباعة"` (`PrintCommand`) + `"تصدير ▾"` (XML, CSV, JSON).
  * [TeachersView.xaml:25-33](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/Views/TeachersView.xaml:25) and [TimetableRedistributionView.xaml:18-21](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Views/TimetableRedistributionView.xaml:18) have `"طباعة"`.
  * [TimetableRedistributionViewModel.cs:739-747](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs:739) calls `_output.PrintAsync(...)` **without `BeginBusy()`**, unlike [StudentsListViewModel.cs:370](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:370) and [TimetableViewModel.cs:373](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs:373) (and `TeachersViewModel.PrintAsync` also lacks `BeginBusy()`).
* **Technical Hurdles**:
  * Implementers do not know whether the existing `"طباعة"` / `"معاينة الطباعة"` button opens the unified Preview dialog (with both **Print** and **Save PDF** actions inside the preview toolbar), or whether separate `"تصدير PDF"` buttons/menu items are also expected on the pages.
  * Missing `BeginBusy()` on `TeachersViewModel.PrintAsync` and `TimetableRedistributionViewModel.PrintAsync` allows double-invocation during async rendering if the command isn't `GuardedCommand(..., () => !IsBusy)` or `AsyncRelayCommand` without concurrency protection.
* **Recommendation / Staging Step**:
  * Standardize the UX trigger: clicking Print/Preview on all 3 pages opens the shared Preview window, whose toolbar offers **Save PDF** (`حفظ PDF`) and **Print** (`طباعة`), optionally plus direct `"تصدير PDF"` in `TimetableView`'s `"تصدير ▾"` menu that still routes through the same preview-before-save rule (or clarify if direct save without preview is disallowed by *"preview before saving"*).
  * Wrap all 3+ ViewModel entry points in `BeginBusy()` and a unified result/cancellation contract.

---

#### B6. Threading (STA vs. Background), Cancellation, & Preview Disposal (`Major`)
* **Evidence**:
  * [FlowDocumentStudentListPrintService.cs:28-44](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:28) and [FlowDocumentTeacherListPrintService.cs:34-51](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:34) run synchronously on the UI thread and return `Task.CompletedTask`.
  * [PageViewModel.cs:29-42](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs:29) exposes `PageToken` cancelled on page disposal.
  * QuestPDF's `GeneratePdf` / `GenerateImages` ([generating-output.html](https://www.questpdf.com/concepts/generating-output.html)) have no native `CancellationToken` parameter in the documented API.
* **Technical Hurdles**:
  * WPF `FlowDocument` / `DocumentViewer` / `PrintDialog` require the **STA UI thread**; QuestPDF rendering is CPU-bound and can freeze the UI thread on large rosters unless run via `Task.Run`, yet cannot be preempted mid-Skia call if cancelled.
  * If a user closes the preview window or navigates away (`PageToken` cancels) while async rendering is in flight, unguarded continuations can mutate disposed UI or raise spurious error toasts (cf. [ProfilePrintPreview.cs:35-41](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/StudentProfile/ProfilePrintPreview.cs:35)).
* **Recommendation / Staging Step**:
  * Specify thread boundaries explicitly: immutable snapshot capture on UI thread -> async PDF/image generation on `Task.Run` with pre/post `ct.ThrowIfCancellationRequested()` -> preview window & `SaveFileDialog` on STA UI thread -> `FileStream` write off UI thread -> deterministic disposal of preview `BitmapSource`s/`MemoryStream`s on `Window.Closed` via a window-lifetime `CancellationTokenSource` linked to caller/page `CancellationToken`.

---

#### B7. File-Saving, Atomic Write, Locked-File, Overwrite, & PII-Safe Logging (`Major`)
* **Evidence**:
  * [TimetableOutputService.cs:24-31,67-81](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:24) uses `SaveFileDialog` (`OverwritePrompt = true`, `AddExtension = true`) and calls `File.WriteAllBytesAsync(path, bytes, ct)` directly on the destination path.
  * [Program.cs:48-52](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:48) explicitly demonstrates `IOException` when an output PDF is locked by an external viewer.
  * QuestPDF docs ([generating-output.html](https://www.questpdf.com/concepts/generating-output.html#layout-errors)) explicitly warn that `DocumentLayoutException` messages *"may include data from the document's content, such as fragments of TextBlock text... take care when logging or forwarding these exceptions."*
* **Technical Hurdles**:
  * Direct `File.WriteAllBytesAsync` can leave truncated/corrupt files on cancellation or I/O error and fails ungracefully if the destination PDF is open in Adobe Acrobat/Edge.
  * Logging `ex.ToString()` on `DocumentLayoutException` or path errors can leak student/teacher PII into Serilog files (`AppComposition.cs:204-213`).
  * Existing pages split between `IUserPrompts` ([StudentsListViewModel.cs:38](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:38)) and `IMessageService` ([TeachersViewModel.cs:33](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:33), [TimetableOutputService.cs:34](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:34)).
* **Recommendation / Staging Step**:
  * Mandate atomic save in shared file-save logic: write to a same-directory temporary file, flush, then `File.Move(tmp, target, overwrite: true)` (with `try/finally` temp cleanup), catching `IOException` / `UnauthorizedAccessException` with clear Arabic feedback while keeping the preview open so the user can choose another path.
  * Mandate PII-safe logging: log only `ReportKind`, page count, byte size, and exception type/ErrorId—never `DocumentLayoutException.Message` verbatim or row fields.
* **Counterarguments & Secondary Costs**:
  * Some Windows antivirus/cloud-sync folders (e.g., OneDrive) can briefly lock `.tmp` files before rename; a small retry or clear error message is needed, and `SaveFileDialog` (`OverwritePrompt = true`) already handles user confirmation before writing.

---

#### B8. Arabic RTL, Embedded Fonts, Dark-Theme Leakage, & Layout Fidelity Gaps (`Major`)
* **Evidence**:
  * **Font loading mismatch**: [Pencil2.UI.csproj:8](D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Pencil2.UI.csproj:8) compiles `IBMPlexSansArabic-{Regular,SemiBold,Bold}.ttf` and `NotoKufiArabic-{SemiBold,Bold}.ttf` as WPF `<Resource>`s inside `Pencil2.UI.dll`, whereas [Program.cs:29-32](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:29) loads `.ttf` files from a disk `Fonts/` folder via `FontManager.RegisterFontFromFile`. `Pencil2.App` does **not** copy `.ttf` files to disk!
  * **Missing glyph risk**: QuestPDF enables `ThrowOnMissingTextGlyphs = true` by default (`questpdf.com` font docs). [TimetablePrintDocumentBuilder.cs:204](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:204) injects `"\n⚠ تعارض"` (`U+26A0`). Whether `IBMPlexSansArabic` contains `⚠` (`U+26A0`) or fallback glyphs is **UNVERIFIED**—if missing, QuestPDF will throw `DocumentDrawingException` on clash timetables!
  * **Dark-theme color leakage in current `FlowDocument` lists**: [StudentListPrintService.cs:104,141](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:104) and [TeacherListPrintService.cs:112,179](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:112) call `ThemeBrushes.Get(...)` without setting `Background = Brushes.White` / `Foreground = Brushes.Black` on `FlowDocument` (unlike [TimetablePrintDocumentBuilder.cs:27-28](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:27)).
  * **Table header repetition & bidi isolates**: `FlowDocument` does not repeat table column headers on page 2+ for Student/Teacher lists, and existing services do not wrap mixed codes/dates (`G134567890`, `3APIC-2`, `dd/MM/yyyy`) in Unicode Bidirectional Isolates (`\u2066...\u2069`) as `PdfSpike` does ([Program.cs:126-129](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:126)).
* **Recommendation / Staging Step**:
  * Register fonts from assembly streams (`FontManager.RegisterFontFromStream` / `RegisterFontFromEmbeddedResource`) once in app startup/renderer initialization; explicitly test `⚠` and all Arabic/French/Massar characters against QuestPDF's `ThrowOnMissingTextGlyphs`.
  * Hardcode print/PDF palette (black ink on white paper) independent of app Dark/Light theme, and decide explicitly whether **Letterhead (`SchoolIdentity`)**, **repeating table headers**, **page numbers (`صفحة X من Y`)**, and **bidi isolates** are included in v1 of the 3 document families.

---

#### B9. Unresolved Product/Domain Details Across the 3 Families (`Major`)
* **Evidence & Gaps**:
  1. **Empty results**: [StudentsListViewModel.cs:111,366](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:111) blocks empty print; [TeachersViewModel.cs:652](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:652) silently returns; [TimetableViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs) and [TimetableRedistributionViewModel.cs](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs) allow printing empty grids/lists.
  2. **Orientation**: Students = Portrait, Teachers = Portrait (8 columns), Timetables = Landscape. Is orientation fixed per document type or toggleable inside the preview (requiring re-layout)?
  3. **Dirty timetable confirmation**: [TimetableOutputService.cs:69-76](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:69) prompts confirmation when `workspace.IsDirty` on XML/CSV/JSON export, whereas `FlowDocumentTimetablePrintService` opens preview immediately with `"مسودة غير محفوظة"`. Confirm rule for Timetable PDF.
  4. **Default PDF filename convention**: Not defined (e.g., `students-list-<schoolYear>.pdf`, `timetable-<kind>-<resource>-<schoolYear>.pdf`, sanitizing invalid Windows filename chars from Arabic/class labels).
  5. **Sibling `FlowDocument` services**: [AppComposition.cs:145-156](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:145) also wires `FlowDocumentCompensationPrintService`, `FlowDocumentDailyReportPrintService`, and `FlowDocumentPerformancePrintService`. Confirm they remain untouched in Phase 1 while ensuring the new shared abstraction fits them later.

---

### 3. Proposed Incremental Migration Sequence & Pre-Spec Spikes/Proofs Needed

#### Pre-Spec Proofs / Spikes Required Before Formal Spec
1. **Licensing & Deployment Gate**: Confirm QuestPDF `LicenseType.Community` eligibility against Pencil2's legal ownership/deployment model (academic institution vs. commercial vendor vs. government agency). If not eligible, decide paid license vs. alternative engine before writing production code.
2. **Font & Glyph Proof in `Pencil2.App`**: Prove loading `IBMPlexSansArabic-*.ttf` / `NotoKufiArabic-*.ttf` via stream/resource (not disk `Fonts/` folder) and rendering real Student/Teacher/Timetable strings—specifically including mixed French/Latin (`3APIC-2`), PPR/Massar codes, dates, clashes (`⚠ تعارض` or alternative text/icon), and multi-page Arabic tables without `DocumentDrawingException`.
3. **Preview Viewer & Large-Roster Memory Proof**: Prototype a multi-page preview window over a 500+ row student roster (15–25 pages) measuring peak RAM, UI responsiveness, and zoom readability (QuestPDF `GenerateImages()` at ~150 DPI vs. WebView2 offline availability/PII temp-file tradeoffs).
4. **Physical Print Continuity Proof**: Decide whether "Print" inside the new shared preview calls the existing `FlowDocument` print path (zero physical-print regression, slight layout separation) or prints the generated PDF/images (unified WYSIWYG, requires proving Windows print-spooling without external software).

#### Incremental Rollout & Rollback-Safe Migration Sequence
* **Phase 0 — Shared Contract & Preview/Save Shell (Additive, Zero Behavioral Change)**
  * Introduce a new shared output contract (e.g., `IDocumentOutputCoordinator` / `DocumentPreviewSession`) and generic Preview + Atomic PDF Save dialog, leaving `IReportRenderer` as `UnavailablePort` so `"reports-forms"` stays safely hidden in [PageRegistrations.cs:65-66](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:65).
  * Retire/ignore unreferenced `PrintPreviewService` ([SharedBlocksComposition.cs:18](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:18)) or refactor it cleanly only if needed.
* **Phase 1 — Student List (`students-list`)** *(Simplest single-table layout, high value since it currently has no preview at all and its button already says `"معاينة الطباعة"`)*
  * Fix mutable `_filtered` snapshot capture in `StudentsListViewModel.PrintAsync` ([StudentsListViewModel.cs:373](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:373)).
  * Route through the shared Preview window (Save PDF + Print via existing `FlowDocument` or unified print).
  * **Rollback**: Keep `FlowDocumentStudentListPrintService` intact behind `IStudentListPrintService` (or feature-toggleable DI registration) until verified.
* **Phase 2 — Teacher List (`teachers-list`)** *(Grouped tables by specialty + 8 columns + signature column)*
  * Enrich `TeacherPrintRequest` with structured active-filter summary and `BeginBusy()` guard in `TeachersViewModel.PrintAsync`.
  * Validate portrait column widths and multi-group page breaks in preview/PDF.
  * **Rollback**: Same DI swap back to `FlowDocumentTeacherListPrintService`.
* **Phase 3 — Timetables (`timetable` & `timetable-redistribution`)** *(Highest layout complexity; keep `FlowDocumentTimetablePrintService` + `TimetablePrintPaginator` operational during migration)*
  * Add `BeginBusy()` to `TimetableRedistributionViewModel.PrintAsync` ([TimetableRedistributionViewModel.cs:739](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs:739)) and enforce snapshot cloning at `TimetableViewModel` boundary too.
  * Migrate all 4 `TimetableOutputKind`s (`Teacher`, `Class`, `Room`, `Redistribution`) plus clash styling, contextual summaries, `"مسودة غير محفوظة"` / `"نسخة محفوظة"`, and repeating page headers/numbers.
  * **Rollback**: `TimetableOutputService` delegates to `ITimetablePrintService`; preserve `FlowDocumentTimetablePrintService` as fallback until all 4 kinds pass layout/RTL verification.

---

### 4. Verified Current Behavior vs. Assumptions vs. Unresolved Decisions

| Category | Item | Status / Evidence |
| :--- | :--- | :--- |
| **Verified Current Behavior** | Student list & Teacher list print via WPF `FlowDocument` + `PrintDialog` with **no** preview | [StudentListPrintService.cs:34-41](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:34), [TeacherListPrintService.cs:40-48](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:40) |
| **Verified Current Behavior** | `StudentsListView` button says `"معاينة الطباعة"` despite opening `PrintDialog` directly | [StudentsListView.xaml:29-37](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/Views/StudentsListView.xaml:29) |
| **Verified Current Behavior** | `TeachersViewModel` is the sole caller of `ITeacherListPrintService` | [TeachersViewModel.cs:36,665](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:36) |
| **Verified Current Behavior** | Timetable prints via `FlowDocumentTimetablePrintService` + `TimetablePrintPaginator` inside a modal `DocumentViewer` `Window` (A4 Landscape, 4 kinds, clones request) | [FlowDocumentTimetablePrintService.cs:14-82](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:14), [TimetablePrintPaginator.cs:9-53](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs:9) |
| **Verified Current Behavior** | `IReportRenderer` is registered as `UnavailablePort`, gating `reports-forms` via `ModuleAvailability` | [AppComposition.cs:253](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253), [PageRegistrations.cs:65-66](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:65), [ModuleAvailability.cs:20](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/ModuleAvailability.cs:20) |
| **Verified Current Behavior** | `PrintPreviewService` hardcodes 1-page preview (`maxPages: 1`) and its DI extension `AddStaffSharedBlocks()` is **never called** | [PrintPreviewService.cs:84](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:84), [SharedBlocksComposition.cs:14-20](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/SharedBlocksComposition.cs:14) |
| **Verified Current Behavior** | `PdfSpike` is an isolated `net10.0` console app; `QuestPDF` `2026.9.1` is not referenced by `Pencil2.App` or `Pencil2.Infrastructure` | [PdfSpike.csproj:5-11](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj:5), [Directory.Packages.props:21](D:/Projects/dotnetschool/dotnet/Directory.Packages.props:21) |
| **Verified Current Behavior** | `StudentsListViewModel` passes mutable `_filtered` to print; `TimetableRedistributionViewModel.PrintAsync` lacks `BeginBusy()` | [StudentsListViewModel.cs:373](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:373), [TimetableRedistributionViewModel.cs:739-747](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs:739) |
| **Verified Current Behavior** | `StudentListPrintService` & `TeacherListPrintService` use `ThemeBrushes.Get(...)` without forcing light background/ink | [StudentListPrintService.cs:104,141](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:104), [TeacherListPrintService.cs:112,179](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:112) |
| **Verified External Docs** | QuestPDF uses a custom Skia layer (no SkiaSharp dependency needed), supports RTL/bidi + automatic font subsetting, and `DocumentLayoutException` may contain document text | [QuestPDF Generating Output](https://www.questpdf.com/concepts/generating-output.html) |
| **Verified External Docs** | QuestPDF `Community` license excludes government agencies (except qualifying non-profit/public academic institutions for internal use) and depends on ultimate controlling entity | [QuestPDF License Selection Guide](https://www.questpdf.com/license/guide.html) |
| **Verified External Docs** | `Microsoft Print to PDF` prompts with "Save Output File As" via WPF; WebView2 offline distribution requires Evergreen Standalone Installer or Fixed Version bundle | Microsoft Learn (WPF XPS Printing & WebView2 Distribution) |
| **Rejected Assumptions** | "A WPF-to-PDF converter, embedded PDF viewer, or working `IReportRenderer` already exists in the solution" | **False** — none exist in production projects; `PdfSpike` is isolated and `PrintPreviewService` is unwired |
| **Rejected Assumptions** | "`ReportCatalog` already covers the 3 document families" | **False** — missing `students-list`, `teachers-list`, `timetable-room`, `timetable-redistribution` |
| **Unresolved Decisions** | PDF engine & physical-print unification strategy (QuestPDF for PDF+Preview + keep `FlowDocument` print vs. full unification) | **UNRESOLVED** — must settle before spec |
| **Unresolved Decisions** | Preview host control (QuestPDF rasterized `GenerateImages()` WPF viewer vs. WebView2 vs. PDFium) | **UNRESOLVED** — PDFium packages **UNVERIFIED**; WebView2 runtime/temp-PII tradeoffs unresolved |
| **Unresolved Decisions** | QuestPDF `LicenseType.Community` eligibility for Pencil2's actual commercial/public distribution entity | **UNRESOLVED** — requires owner/legal confirmation |
| **Unresolved Decisions** | Whether v1 PDFs add `SchoolIdentity` letterhead, repeating table headers, bidi isolates, or user-toggleable orientation | **UNRESOLVED** — current `FlowDocument`s omit letterhead & isolates |
| **Unresolved Decisions** | Entry-point UX (unified Preview from Print button vs. separate Export PDF button) & dirty-timetable confirm behavior | **UNRESOLVED** — must settle before spec |
| **Unresolved Decisions** | `IBMPlexSansArabic` glyph coverage for `⚠` (`U+26A0`) under QuestPDF `ThrowOnMissingTextGlyphs` | **UNVERIFIED / UNRESOLVED** — requires spike check |
