# Shared Document Preview and PDF Export

* **Author:** muse
* **Status:** Draft — Overview & Goals and Technical Plan approved; Alternatives Considered ready for author review. Selected: independent printing, QuestPDF, WebView2, non-modal single-session preview, in-memory PDF serving, Evergreen delivery, per-preview browser-data cleanup, and fixed orientation per document (O1).
* **Date:** 2026-11-12
* **Predecessor:** [Concepts brief](D:/Projects/dotnetschool/.scratch/shared-document-output/concepts_brief.md)

> **UI decision update, 2026-11-14:** After reviewing the implemented floating PDF window with Gemini 4 Argon, the owner accepted the embedded preview flow and the label «إغلاق المعاينة والعودة إلى اللائحة». Preview now fills the main shell content area while the original page remains attached and hidden. Return closes the session and restores the original page; accepted navigation/year/cycle changes also close it after the existing dirty guard. This supersedes T3's separate-window presentation and its cross-navigation visibility behavior below. C1, immutable snapshots, G1/V2/F1, independent printing and safe saving remain. The provided other-app screenshot is inspiration only, not a design-copy request. See `inline-preview-results.md` for implementation and actual verification; release gates are not marked passed by this UI decision.

## Overview

School staff need to check documents before saving them as PDF. The first release covers the student list, teacher list, and timetables. Each feature supplies its document content and layout, while shared application behavior handles preview and PDF saving. Adding another document should not require another implementation of preview, file saving, or common output errors.

Preview must include every page of the document. Saving must preserve the document the user reviewed, including its rows, filters, document school year, and timetable draft state. Changes to the underlying page after the document is prepared must not silently change the saved output.

This design uses the school-year terms from the [domain glossary](D:/Projects/dotnetschool/GLOSSARY.md). The **document school year** comes from the displayed data, including historical data; it is not independently replaced with the current school year.

## The Problem

Output behavior differs across the three features. [Student printing](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:30) and [teacher printing](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:35) build WPF documents and open the print dialog directly. [Timetable printing](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:11) already opens a preview, but does not offer PDF saving.

Adding separate PDF implementations to these features would repeat the same dialogs, file handling, and error behavior. It would also allow one feature's preview and saved document to behave differently from another's. A preview built independently of the exported document could show different page breaks or text wrapping from the saved PDF.

The existing reporting interfaces are an incomplete starting point. The [application composition](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253) registers its PDF renderer as unavailable, and [PrintPreviewService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:95) requests a one-page preview. They do not yet provide the required common, all-page preview-and-save workflow.

The need is shared output behavior with document-specific content. A new reporting destination or a general report designer is outside this release's proposed scope.

## Goals

1. **Share the workflow across all three document families.** Student lists, teacher lists, and timetables use common preview and PDF-saving behavior. Document-specific data collection and layout stay separate from that common behavior.
2. **Review the complete document.** Users can inspect every page before saving. Arabic text, mixed Arabic/Latin identifiers, table contents, and page breaks remain readable without clipped content.
3. **Save the reviewed document.** Saving, retrying a failed save, or saving another copy from the same preview preserves the reviewed document. It does not obtain a different set of rows or a new school year from the page.
4. **Preserve existing document meaning.** Lists contain all filtered records rather than only the current UI page. Teacher documents retain subject grouping and signature fields. Timetables retain teacher, class, room, and redistribution output, with draft markings where applicable.
5. **Handle ordinary desktop failures consistently.** Cancelling a preview or save does not report success or leave a partial destination. A failed save preserves any existing destination and lets the user retry without losing the reviewed document. Preparing long documents must not leave the application window unresponsive.
6. **Preserve independent printing.** Existing physical printing remains available through its own actions. The new shared PDF preview offers PDF saving without an application Print action. Its saved PDF must match its preview; matching the independently printed layout is not a first-release requirement. This resolves the previously open entry-point choice through T1 below.

The author approved these acceptance outcomes and the scope boundaries below on 2026-11-12. The Technical Plan below records the subsequent architecture choices and separates proposed implementation contracts from verification that has not yet run.

## Non-Goals

* A new central Reports screen, report catalog UI, or user-editable template designer.
* Export history, scheduled export, cloud rendering, or batch export across multiple documents.
* Migrating other staff documents or student-profile issuance in this first release.
* Changing academic data, introducing unrelated database migrations, or changing existing timetable XML, CSV, or JSON exports.
* A general visual redesign, optional letterheads, or additional document customization unless required to fit the existing content correctly on paper.

These boundaries come from the concepts brief and were approved with Overview & Goals.

## Open Questions

* **Production eligibility and feasibility:** QuestPDF license eligibility, Arabic layout, WebView2 in-memory PDF loading, and offline runtime deployment still require evidence before production integration. An unsuccessful proof returns to design review; it does not authorize a different engine, an image gallery, or a temporary-preview PDF fallback.
* **Measured operating limits:** establish the supported document sizes, memory budget, runtime baseline, and close/cleanup deadlines through the verification gate below. No performance or cleanup measurement is claimed by this draft.

## Critical User Journeys

### CUJ 1: Review and save a filtered student list

* **Given:** the student list has loaded records for a data school year, and the user has applied filters.
* **When:** the user requests document preview and later chooses Save PDF.
* **Then:** every filtered record is included, across all document pages. The saved PDF contains the reviewed rows, filter context, and document school year, even if the underlying page changes later. A second save from the same preview retains that document.

### CUJ 2: Review teacher and timetable documents

* **Given:** the user has a filtered teacher list or a selected teacher, class, room, or redistribution timetable.
* **When:** the user requests document preview.
* **Then:** teacher grouping and signature fields, or the selected timetable kind and draft state, appear in the reviewed document. PDF saving preserves those contents and page layout.

### CUJ 3: Cancel or retry a save

* **Given:** a document is open in preview and the user starts saving it.
* **When:** the user cancels the file dialog, or writing fails because the chosen destination cannot be written.
* **Then:** no success is reported and no partial destination replaces an existing file. After a write failure, the reviewed document stays available for retry or saving under a different filename.

## Technical Plan (Architecture)

The author approved this Technical Plan on 2026-11-12. It establishes one PDF workflow shared by the three document families. T1 keeps physical printing independent. T2a selects QuestPDF generation, T2b selects WebView2 PDF viewing, T3 selects a non-modal preview window, T3a limits the app to one preview session, T5a retains PDF in memory for viewing and saving, T5b selects Evergreen delivery with an offline installer, and T5c creates and cleans browser data per preview. T4 records O1: a fixed orientation for each document. Approval covers the component, saving, and resource contracts below; feasibility checks remain explicit release gates.

### Existing integration points

| Feature or concern | Existing source | Role in the proposed change |
| --- | --- | --- |
| Student list | [StudentsListViewModel.PrintAsync](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:514) and [StudentListPrintRequest](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:16) | Add a PDF-preview action that supplies all filtered rows and the loaded document school year to shared output behavior. Copy the row collection before asynchronous preparation. Keep the existing print action independent. |
| Teacher list | [TeachersViewModel.PrintAsync](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:645) and [TeacherPrintRequest](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:24) | Preserve the projected teacher rows and subject grouping. Connect the common workflow without repeating preview or save handling in the view model. |
| Timetables | [TimetableOutputService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:32), [TimetablePrintRequest](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs:13), and [FlowDocumentTimetablePrintService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:9) | Add a separate PDF-preview action covering the four output kinds, copied timetable data, landscape content, and draft labels. Retain the existing timetable print preview. XML, CSV, and JSON exports remain outside this integration. |
| File saving | [TimetableSaveFilePicker](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:24) and [SaveFileDialogCsvExportSink](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/CsvExportSink.cs:22) | Reuse the existing file-dialog conventions. These implementations demonstrate dialogs and direct writes; they do not establish the failure-safe PDF replacement policy required by the goals. |
| Composition and navigation | [AppComposition](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253) and [Reports page registration](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:65) | Wire the chosen common output implementation without exposing the unfinished Reports screen merely by making its required renderer available. Exact registrations follow the component decision. |

The full Create/Modify/Delete file list and proposed interfaces will be added after the architecture choices, in the Detailed Implementation Plan. The table above records existing seams, not a complete file-change list.

### Required data flow

The common workflow must preserve this order regardless of the selected engine:

```text
Feature page and loaded data
          |
          v
Captured rows or timetable + document school year + filters + draft state
          |
          v
Feature-specific QuestPDF layout
          |
          v
Generate PDF once and retain that output
          |
          v
Shared WebView2 preview session: displays that generated PDF
          |
          +----> Save PDF using that reviewed document
          |
          +----> Close and release owned output resources
```

Save retries may not silently fetch a new data set from the feature page or rerun QuestPDF generation. The new preview reviews the retained PDF output and has no application Print action. Existing printing follows its separate path. F1 and the lifetime contracts below specify retained memory and resource ownership.

### Decision T1: Where preview and physical printing meet

**Selected: B — PDF preview alongside existing printing.** The author proposed keeping printing independent. This separates the first-release PDF work from a physical-printing migration. The retained trade-off is that legacy printed output and PDF output may have different pagination or styling. The application's PDF preview and the PDF it saves must still match.

| Option | Mechanism | Trade-off | When it fails the intended workflow |
| --- | --- | --- | --- |
| **A. One preview for Print and Save PDF** | Each feature's existing Print/Preview action opens the shared preview. That preview offers Print and Save PDF for the reviewed output. Replace legacy printing per family only after its replacement is verified. | One destination for both actions. The implementation must deliver and verify physical printing from the same output used for PDF, so printer integration becomes part of each family's migration. | The family cannot complete migration if its new printing path changes pagination or cannot print the reviewed document reliably. Falling back silently to a separately built legacy layout inside that preview would violate the approved goals. |
| **B. PDF preview alongside existing printing** | Add a shared PDF-preview action with Save PDF. Keep current Print actions and timetable print preview working as they do today. The new PDF preview has no Print action. | Existing physical printing stays separate while PDF support is introduced. Users have two entry points, and the legacy print layout and PDF layout can differ; that difference must be explicit. | Does not fit a requirement that printing and PDF saving use one reviewed document or one user action. It also leaves two output paths to maintain until a later printing migration. |

Use separate labels for the existing Print action and the new Preview PDF action. The new PDF preview offers Save PDF and Close, with no application Print action. No shared physical-print adapter or replacement printer integration is part of this release. T3 separately selects non-modal preview. The options table is retained as the decision record, not as a pending question.

### Decision T2a: How to generate the PDF

**Selected by the author: G1 — QuestPDF layouts written in C#.** Each family supplies its PDF layout to the common generation workflow. Existing WPF layouts remain responsible for independent physical printing. Use the repository's currently pinned QuestPDF version, 2026.9.1, as the integration baseline; this decision does not request a package upgrade.

This is an engine choice, not confirmation of production license eligibility or measured layout fidelity. Those checks remain required. G2 below is retained as the unselected alternative for the later Alternatives Considered section.

| Option | Mechanism | Trade-off | When it fails the intended workflow |
| --- | --- | --- | --- |
| **G1. QuestPDF layouts written in C#** | Each document family composes a PDF layout in C# using QuestPDF. The common generator obtains PDF bytes from that layout. Existing WPF layouts stay in use for physical printing. | Builds on the repository's Arabic PDF experiment and keeps document layout in .NET code. It requires new PDF layouts for all three families, verification of the actual organisation's license eligibility, and a separate choice of PDF preview component. The generator itself does not require WebView2; the later viewer decision could still introduce it. | Cannot proceed to production if acceptable license terms are unavailable or the multi-page Arabic/timetable proof fails. Generating separate images from the layout is not, by itself, proof that the user is previewing the generated PDF bytes. |
| **G2. Local HTML/CSS rendered by WebView2** | Each family supplies local HTML/CSS. A shared WebView2 renderer waits for its page and fonts, then calls PrintToPdfStreamAsync to obtain PDF data. The preview must display that resulting PDF, rather than using the HTML view as its evidence of PDF page layout. | Adds browser-style templates and a WebView2 Runtime deployment requirement. Pagination, font readiness, HTML escaping, and browser lifecycle become shared responsibilities. It still requires new document templates; it does not reuse WPF FlowDocument layout automatically. | Cannot generate PDF where the required runtime/API is unavailable. Uncontrolled font loading or page changes can produce the wrong output. Fails the approved preview contract if the app shows only the HTML instead of reviewing the produced PDF. |

**Verified evidence:**

* G1 uses an API documented to generate PDF as bytes or a stream. QuestPDF also documents right-to-left layout. This establishes available mechanisms, not fidelity for this app's long documents. See [QuestPDF output](https://www.questpdf.com/concepts/generating-output.html) and [content direction](https://www.questpdf.com/api-reference/content-direction.html).
* The existing [PDF experiment](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:17) configures the Community license and later composes an Arabic document. It does not settle production [license eligibility](https://www.questpdf.com/license/guide.html).
* Microsoft documents PrintToPdfStreamAsync as producing PDF from the current web page and permits one printing operation at a time per WebView2 instance. See the [API reference](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.printtopdfstreamasync).
* Production WebView2 applications need the WebView2 Runtime. Microsoft documents both offline installation and packaged fixed-version deployment; an installed Edge browser alone is not the production dependency. See [runtime distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution).
* The app currently targets [net10.0-windows](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj:3) and has a [self-contained win-x64 publish profile](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Properties/PublishProfiles/win-x64.pubxml). That profile does not supply WebView2 Runtime by itself. Dependency integration and offline operation have not been tested for either option.

Keeping the existing WPF layouts and converting them to PDF remains a separately weighed alternative from the concepts brief. No converter has yet been verified for this app; its feasibility and license costs would need investigation before it could be selected as an implementation-ready option.

### Decision T2b: How to preview the generated PDF

**Selected by the author: V2 — Embedded WebView2 PDF viewer.** The author rejected an application-built image-page viewer and chose the integrated PDF viewer. This decision affects preview only: QuestPDF still generates the PDF, and the common save action persists the retained output. Physical printing remains independent under T1.

The application will not implement V1 page-image rendering for this release. The selected PDF viewer may rasterize content internally as part of screen rendering; the user's choice concerns using an integrated PDF viewer rather than reducing the application preview to a gallery of page images. V1 is retained below as the rejected alternative and its trade-offs remain a record of the comparison.

| Option | Mechanism | Trade-off | When it fails the intended workflow |
| --- | --- | --- | --- |
| **V1. Windows PDF rendering with a native WPF page viewer** | Load the generated PDF through Windows.Data.Pdf.PdfDocument, render requested pages with PdfPage.RenderToStreamAsync, and display their images in shared WPF controls. Provide page navigation, fit-to-width, and zoom in the application. | Uses Windows PDF APIs instead of introducing a browser runtime. Requires Windows SDK targeting changes in the consuming project and compatible tests/publish configuration. Page navigation, zoom, bounded image retention, and disposal are application responsibilities. A page-image viewer does not provide text selection or text search by itself. | Cannot be accepted if the supported Windows deployment cannot call these APIs from this unpackaged WPF app, or if rendering the actual Arabic PDFs fails the fidelity/performance proof. Keeping all high-resolution page images would also fail the memory requirement. |
| **V2. Embedded WebView2 PDF viewer** | Make the generated PDF available through an application-owned local resource or session file, then load it in WebView2's PDF viewer. The application Save PDF action writes the retained output, not a newly generated document. | Offers built-in PDF toolbar controls such as zoom, page selection, and search. Requires WebView2 Runtime distribution, browser/profile lifetime handling, and an explicit serving/cache/temporary-file policy for document data. | Cannot open preview if the required runtime is missing or incompatible. Fails T1 if built-in print actions remain exposed as part of the new PDF workflow. Hiding toolbar buttons alone does not prove that shortcuts/context menus are handled; those routes need verification. |

**Verified mechanisms and limits:**

* Microsoft documents loading a PDF from a stream with [PdfDocument.LoadFromStreamAsync](https://learn.microsoft.com/en-us/uwp/api/windows.data.pdf.pdfdocument.loadfromstreamasync?view=winrt-26100), page count and retrieval on [PdfDocument](https://learn.microsoft.com/en-us/uwp/api/windows.data.pdf.pdfdocument?view=winrt-26100), and rendering a page into an image stream with [PdfPage.RenderToStreamAsync](https://learn.microsoft.com/en-us/uwp/api/windows.data.pdf.pdfpage.rendertostreamasync?view=winrt-26100). These mechanisms support the V1 proposal; they do not establish tested compatibility or fidelity in this app.
* Modern .NET desktop consumers of WinRT APIs use a Windows-version-specific target framework. The SDK target and runtime minimum OS support are separate settings. See [Windows Runtime APIs in desktop apps](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/winrt-apis-desktop-apps). The app, [App tests](D:/Projects/dotnetschool/dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj), and [publish profile](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Properties/PublishProfiles/win-x64.pubxml) currently use net10.0-windows. Their exact coordinated changes and supported OS minimum would be specified if V1 is chosen.
* WebView2 documents toolbar items for zoom, page selection, search, Print, Save, and SaveAs, and a setting to hide items. See [PDF toolbar items](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2pdftoolbaritems?view=webview2-dotnet-1.0.3912.50) and [HiddenPdfToolbarItems](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2settings.hiddenpdftoolbaritems). Deployment requires the [WebView2 Runtime](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution).

T5a selects in-memory resource serving for V2 instead of an application-created temporary PDF. Browser/profile persistence remains a separate concern; the design must establish what WebView2 writes and when those resources are removed.

For either candidate, a generated PDF is the source for preview pages. QuestPDF.GenerateImages is not selected as the viewer shortcut: it generates another output from the layout and does not load the retained PDF. In-app search and text selection are viewer capabilities to weigh, not new acceptance requirements.

The implementation proof must use at least one multi-page Arabic roster and a landscape timetable. It must compare the generated PDF and displayed pages, verify page count and zoom, exercise repeated opening/closing, and establish bounded page-image or browser-resource ownership. No runtime proof has yet been run.

### Selected preview contract

QuestPDF creates the document once. WebView2 then displays that PDF, and the shared Save PDF action saves the retained PDF without regenerating it. Search, zoom, and page navigation belong to the integrated viewer; their Arabic behavior must be verified with the actual output.

Keep Print separate. Hide the PDF viewer's Print, Save, and SaveAs toolbar actions so the application owns the PDF-save interaction, and verify keyboard and context-menu behavior before claiming those routes are covered. This is a workflow requirement, not a claim that hiding buttons creates a security boundary.

Provide Evergreen WebView2 Runtime with offline installation support under T5b, and handle its absence with an actionable preview error. F1 supplies the PDF from memory. T5c gives each preview a fresh browser-data folder and requests cleanup after closure. A self-contained .NET publish does not establish that browser dependencies are present or that preview leaves no disk data.

### Decision T3: How preview interacts with the main window

**Selected by the author: M2 — Non-modal preview.** Open an owned independent window so the user can continue working in the main application. The captured PDF does not follow subsequent page, filter, cycle, or school-year changes. M1 below remains the unselected alternative.

| Option | Mechanism | Trade-off | When it fails the intended workflow |
| --- | --- | --- | --- |
| **M1. Modal preview** | Open an owned preview dialog. The user reviews or saves the PDF, then closes preview before returning to the main application window. | Blocks interaction with the owner while preview is open. Keeps one focused review/save interaction and follows the existing timetable print-preview pattern. Rendering and browser initialization still need asynchronous progress and cancellation. | Does not fit a need to edit or browse the main page while keeping the PDF open for comparison. Modality also does not excuse re-reading data during save or blocking the UI during preparation. |
| **M2. Non-modal preview** | Open an owned independent window. The user can continue working in the main application while the captured PDF stays open. | Allows side-by-side work. Requires explicit preview ownership, stale-context labeling, and closure behavior when the app or source page changes. The PDF remains the captured version, without live refresh. | Does not fit an expectation that the open PDF automatically follows later filter/year edits. Incorrect lifecycle handling could retain sensitive documents or browser resources after the owning work has ended. |

T3a below limits concurrency to one preview session. T5a separately selects in-memory PDF retention, T5b selects Evergreen runtime delivery, and T5c selects per-preview browser-data cleanup.

### Non-modal ownership and navigation contract

* Capture the feature data and document context before handing work to the common service. The preview must display its document title, document school year, filter/resource description, generation time, and timetable draft state independently of the main page's later state.
* Once the common service accepts the captured request and creates its owned preview session, that service owns the session until it closes. The page command must not stay busy for the lifetime of the non-modal window. Transfer failures are still reported through the page's existing error path; preparation and save failures after handoff belong to the preview session.
* A published preview session must not depend on the source page object or its cancellation token. [PageViewModel.Dispose](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Mvvm/PageViewModel.cs:34) cancels the page-owned token. Discarding a page must not cancel or invalidate an independently owned preview that already holds its data snapshot.
* Navigating to another page, changing the session school year, or reloading source data does not refresh an open PDF. The preview's own labels continue to describe the captured document. A new preview request creates a new captured document only if the selected concurrency policy admits it.
* Each preview owns its preparation cancellation, retained output, viewer handlers, and ongoing save state. Closing it cancels session work, suppresses late callbacks to closed controls, disposes its WebView2 control, and releases its document resources once outstanding operations finish. This is not a promise that synchronous QuestPDF generation can be interrupted immediately.
* Attach preview windows to the main shell's lifetime rather than to a feature page. During application shutdown, stop admitting new previews, close the sessions, and perform browser/document cleanup. Coordinate with [ShellWindow.OnClosing](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Shell/ShellWindow.xaml.cs:49) and the [application main-window lifetime](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/App.xaml.cs:114); do not bypass the existing dirty-page and backup shutdown path.

Closing a WebView2 control does not establish that every browser process or user-data-folder file has disappeared immediately. The final cleanup plan must follow actual process/profile ownership. Microsoft documents process groups and user-data-folder sharing in the [WebView2 process model](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/process-model). No per-window browser-process count or memory estimate is assumed here.

### Decision T3a: How many previews can stay open

**Selected by the author: C1 — One preview session for the whole app.** A second preview request must not regenerate or replace the document already open. Bring the existing window forward when it is available, and explain that it must be closed before another document can be previewed. If the session is still closing and its window is unavailable, show closing feedback rather than attempting to activate a disposed window. C2 is retained below as the unselected alternative.

| Option | Mechanism | Trade-off | When it fails the intended workflow |
| --- | --- | --- | --- |
| **C1. One preview session for the whole app** | Reserve one slot, including a preview still preparing or closing. If another request arrives while occupied, bring the existing preview forward and explain that it must be closed before creating another document. Do not silently replace its captured output. | Limits simultaneous documents and viewer instances to one. The main app remains usable, but the user must close the current preview to inspect a different document. | Does not support comparing two PDFs side by side. Reusing the window by silently replacing its output would also risk saving a different document from the one the user reviewed. |
| **C2. Up to two independent preview sessions** | Admit at most two captured documents, including sessions still preparing or closing. Each has its own document labels, output, save state, and cancellation. Refuse a third request with guidance to close a preview first. | Supports side-by-side comparison between any two supported document kinds. Requires two-session ownership and higher simultaneous document/viewer resource use; long-document behavior must be measured for that limit. | Does not support three or more previews. Cannot ship with the proposed limit if two representative large documents exceed acceptable responsiveness/resource limits in the integration proof. |

Reserve slots before starting generation so repeated clicks cannot bypass the limit. Do not release a slot merely because its window disappears if its document/browser session is still closing. Resource cleanup failures need bounded handling in T5; neither option implies waiting forever for a browser process.

### Shared workflow and session states

The shared service owns admission, output, preview, and saving for the single active session. Feature pages own data capture and their QuestPDF document layouts. These are proposed internal responsibilities for the Technical Plan review; exact files and interfaces follow in the Detailed Implementation Plan.

1. **Idle:** no session owns the slot. The feature supplies captured data/context. Admit that request on the UI thread and reserve the slot before generation can begin; the common service does not query the source page for fresh data.
2. **Preparing:** show the non-modal preview's progress state while generating from the captured input. Release the source page's command/busy scope after the shared service accepts ownership; the preview now owns cancellation and errors. Do not keep the source page busy merely because the preview window is open.
3. **Loading PDF:** retain the generated output and load it in WebView2. The chosen serving method must support the actual PDF viewer's requests. The application must not equate receiving PDF bytes with the viewer having successfully displayed them. Establish the usable-preview check during integration proof.
4. **Ready:** allow PDF navigation and the shared Save PDF action. Later page/year/filter changes do not alter the retained document. Another preview request activates this window and explains the occupied slot; it does not create a second document.
5. **Saving:** admit one save at a time. Use a standard file picker and stage a complete destination before committing replacement. On cancellation or write failure, restore the ready preview with the same output. A successful save also returns to Ready, allowing another copy without regeneration.
6. **Error:** generation or viewer failure leaves actionable feedback and Close available. Saving is unavailable until output is valid and preview is usable. If PDF generation already succeeded, retrying viewer initialization reuses that output. A save failure does not erase a ready document or force another render.
7. **Closing:** reject new admission while releasing the active session's work and resources. Cancel session work and ignore late UI completions. A synchronous generation operation may finish after cancellation; discard that result instead of publishing it. After document/control resources are released and remaining cleanup is transferred to the bounded cleanup policy, release the slot and return to Idle.

The common save policy must not fall back to deleting an existing user-selected destination before a replacement is ready. Cancellation before commit removes staging output. If the complete file was already committed before closure/cancellation arrived, do not delete that completed user file or report that no export occurred. The save-commit contract below defines the commit boundary.

### Decision T5a: How the generated PDF reaches WebView2

**Selected by the author: F1 — Retain PDF in memory and serve an application-owned resource.** Keep the generated PDF under the preview session's ownership, serve it to WebView2, and use the same retained data for saving. Do not create a separate temporary PDF as a fallback if resource serving fails. F2 remains the unselected alternative. Browser/profile persistence is not eliminated by F1 and still needs a cleanup policy.

| Option | Mechanism | Trade-off | When it fails the intended workflow |
| --- | --- | --- | --- |
| **F1. Retain PDF in memory and serve an application-owned resource** | Hold the generated PDF bytes for the preview session. Intercept a narrowly scoped session resource request with WebResourceRequested and return application/pdf using CreateWebResourceResponse. Save PDF writes those retained bytes. | The app does not create a separate temporary PDF file solely for preview. Requires correct response-stream ownership, repeat/range-request handling where requested by the viewer, and a memory limit for generated documents. WebView2 may still write browser/profile data; this is not a promise of disk-free preview. | Cannot be accepted if the supported runtime's PDF viewer does not load/search/navigate the intercepted resource reliably, if streams are disposed before asynchronous reads finish, or if the supported document exceeds the memory budget. No such PDF-specific integration proof has yet been run. |
| **F2. Retain an application-owned temporary PDF file** | Write the complete generated PDF once to an application-managed session file, open that file in WebView2, and copy that same immutable document through the common save policy. Keep the file under session ownership until the viewer and save operations release it. | Provides an explicit on-disk artifact for the viewer and may reduce long-lived managed PDF-byte retention after generation. Adds file permissions, locking, crash leftovers, integrity checks before saving, and cleanup responsibilities. It does not eliminate the generator's temporary memory use. | Cannot be accepted where writing a temporary document is disallowed, where the managed location is not writable, or where locks/cleanup cannot be handled reliably. A changed or incomplete session file must never silently replace the reviewed PDF during saving. |

**Evidence and verification boundaries:**

* Microsoft documents intercepting local content with WebResourceRequested and constructing responses from streams. Resource reads are asynchronous and stream disposal needs explicit handling. See [local-content loading](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/working-with-local-content#loading-local-content-by-handling-the-webresourcerequested-event) and [CreateWebResourceResponse](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2environment.createwebresourceresponse). This confirms the response mechanism, not that this app's PDF-specific routing has been proven.
* WebView2 stores browser data such as cached resources in its user data folder. WPF applications do not get automatic folder removal, and folder deletion requires ending the relevant browser session and handling still-open process files. See [user data folders](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/user-data-folder). Both F1 and F2 need an explicit profile/cleanup lifecycle.

Runtime delivery, browser-data cleanup, and paper/empty-data rules have their own contracts below. Selecting F1 does not introduce cloud rendering or change independent printing.

### In-memory output and save contract

* The active session owns one retained PDF result and its captured document metadata. The generated bytes must not be exposed to feature pages for modification. Viewer requests and saving read from that result; neither operation rebuilds the QuestPDF layout.
* The viewer bridge serves only the active session's application-owned resource. Associate that resource with an opaque session identifier rather than student or teacher identifiers. Return PDF content headers. Repeated reads must use independent read positions so navigation, search, and saving cannot corrupt each other's stream state.
* Keep response streams alive until asynchronous consumption ends, and release them on completion or session disposal. Do not dispose a response stream at the end of the request event merely because its response has been assigned. Verify the actual viewer's repeat/range-request behavior in the integration proof.
* An invalid/closed session resource returns an error, not an older or newly regenerated document. Do not use a network server, external URL fallback, or temporary PDF fallback to hide a failed F1 integration. An external-content link or navigation must not replace the document being reviewed.
* The common save operation reads the retained PDF, shows the application's file picker, writes a complete sibling staging file, then commits replacement. A staging file used to create the user-selected destination is part of saving; it is not the temporary-preview PDF rejected by F1. A failed save retains the memory result and cleans up owned staging output.
* The source page may release its captured input after generation and handoff no longer need it. The PDF and any active response/save streams remain owned until their operations finish. C1 remains occupied while active generation/document cleanup still belongs to the session.
* Browser restart or viewer retry reuses the retained bytes. Regenerating a different PDF is a new document request and requires closing the current preview under C1.

The verification gate must measure both generated PDF storage and browser/generator working memory on representative long documents. One retained byte array does not bound all native/runtime allocation. The final supported-document limits and output-size guard must be explicit before production integration proceeds.

### Common error handling and logging

Use one localized preview error path for generation, missing runtime, viewer loading, saving, and cleanup outcomes. Cancellation is not an export failure. Save failures keep the reviewed output available for retry. A viewer failure cannot silently report the PDF as successfully previewed.

Do not forward raw layout exceptions or browser resource bodies into global error logging. The existing [ErrorPresenter](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/Errors/ErrorPresenter.cs:39) logs exception objects for known and unexpected errors, so the new output boundary must translate content-bearing failures into safe operation codes before using the existing user-facing error path. Keep log fields to document kind, operation/error identifier, exception type or error code, and timings; document text, student/teacher identifiers, filenames, and raw exception messages do not belong there. This is a proposed local output policy, not a claim that the current global logger already sanitizes those errors.

### Decision T5b: How WebView2 Runtime is delivered

**Selected by the author: D1 — Evergreen Runtime with offline installation support.** Detect and use the installed shared Runtime. Supply Microsoft's offline standalone installer with the release for devices where it is missing. Do not bundle a Fixed Version browser as an automatic fallback. D2 remains the unselected alternative.

This dependency choice still requires verifying the SDK/runtime combination used for PDF preview on the supported Windows deployment. A self-contained .NET application does not by itself supply the browser runtime.

| Option | Mechanism | Trade-off | When it fails the intended deployment |
| --- | --- | --- | --- |
| **D1. Evergreen Runtime with offline installation support** | Detect the shared Evergreen Runtime. Supply its offline standalone installer and install when needed; normal runtime servicing follows the device's update policy. | Reuses a shared runtime. Requires dependency installation/detection and compatibility checks as the runtime changes. | Preview is unavailable if installation is blocked or required APIs are missing on an offline/outdated device. |
| **D2. App-bundled Fixed Version Runtime** | Bundle a pinned x64 runtime beside the app and configure WebView2 to use it. Ship runtime updates with application releases. | Larger application package and explicit maintenance of browser updates. | Must handle Windows 10 unpackaged-app permission requirements; Fixed Version cannot run from a network/UNC location. |

Microsoft documents these delivery models, offline installation, update responsibilities, and Fixed Version deployment restrictions in [WebView2 distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution). Actual package size, supported minimum runtime version, and the app's installation workflow have not been measured or implemented here.

D1 does not select browser-data persistence. The separate policy below must use a writable local location and define ownership, process-exit handling, and retry cleanup. Do not assume a configurable database path is an appropriate browser cache directory: [Pencil2Options.DataDir](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppHostFactory.cs:36) is derived from DbPath, while browser storage has its own local-storage requirements.

### Evergreen preflight and release contract

* Before expensive PDF generation, check that the production Evergreen Runtime can be discovered and initialized with the capabilities required by the selected viewer integration. The .NET discovery API is [CoreWebView2Environment.GetAvailableBrowserVersionString](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2environment.getavailablebrowserversionstring). Discovery alone does not establish PDF-resource compatibility, successful browser initialization, or correct rendering.
* Distinguish missing Runtime, unsupported/outdated Runtime, and viewer initialization failure. Do not treat a development browser channel as the production Evergreen dependency. Show an actionable localized preview message; existing application features and independent physical printing stay available.
* Include the offline standalone installer in the release's dependency materials. Document how the installer is run when required and how preview can be retried after it succeeds. Do not rely on internet access at first preview, and do not silently download or elevate from the PDF save action.
* The existing [win-x64 publish profile](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Properties/PublishProfiles/win-x64.pubxml) produces the app payload; it does not implement dependency installation. The Detailed Implementation Plan must include the actual release-packaging and installation-instruction additions, plus verification that the managed WebView2 assemblies and x64 loader reach the published output.
* Keep one explicit compatibility baseline for the WebView2 SDK and tested Evergreen Runtime. The implementation proof must record those versions and cover the runtime absent, the offline dependency-install path, and reopening preview after installation. Numeric minimum versions and package pins will be established from that evidence, not guessed from the presence of Microsoft Edge.
* Evergreen servicing follows the machine's update policy. Re-test PDF loading, search/zoom, hidden print/save routes, and memory-resource serving against the supported runtime baseline and a current compatible runtime before release. A browser update must not silently cause export to use a different retained PDF.

### Decision T5c: Lifetime of WebView2 browser data

**Selected by the author: P1 — A fresh browser-data folder for each preview.** Give every admitted preview its own dedicated local viewer folder and environment. After closure, request cleanup when the browser processes release that folder. Do not reuse its browser data for the next document. P2 remains the unselected alternative.

F1 still retains the generated PDF in application memory; P1 controls the separate files WebView2 creates. P1 promises a cleanup policy, not immediate deletion of files still in use or recovery-proof erasure.

| Option | Mechanism | Trade-off | When it fails the intended workflow |
| --- | --- | --- | --- |
| **P1. A fresh browser-data folder for each preview** | Create a uniquely owned viewer folder per admitted preview. On close, dispose the viewer and request folder cleanup once its browser processes release it. Retry owned crash/lock leftovers later. | Starts each document with a separate browser-data lifetime. Repeated previews require fresh environment/profile initialization and cleanup work; its cost needs measurement. | Does not fit a need to reuse browser state between previews. Fails if the implementation deletes an active folder or blocks C1 indefinitely waiting for browser locks. |
| **P2. Reuse one browser-data folder during an application run** | Successive C1 previews use the same dedicated environment/folder for that application run. Release each document on preview close, and request folder cleanup when the application run ends. Use a new run-owned folder after a restart. | Allows environment/profile reuse between documents. Browser data from an earlier preview may remain until app exit, and document state must stay isolated between sequential previews. | Does not fit a requirement to attempt browser-data cleanup after every preview. A crash can leave the run folder; reuse must not expose an earlier document or cross an authenticated-user change. |

Microsoft documents folder ownership, caching, writable local locations, and ending browser sessions before deletion in [WebView2 user data folders](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/user-data-folder). This establishes cleanup constraints, not automatic cleanup by WPF or an immediate deletion guarantee.

Under either policy, cleanup is restricted to app-owned viewer folders. Preserve ownership markers, never delete the normal Edge profile, and validate that a resolved cleanup target belongs to the viewer's local root. Dispose active controls and handle browser process/file release before deletion. Log cleanup failures without document data, retry within a bounded policy, and exclude any folder still owned by the active session. A change of authenticated user must not carry an open preview into the new user's session.

### Per-preview environment and cleanup contract

* Allocate a fresh, opaque preview-session identifier. The resource URL, active-session registration, and owned browser-data directory use this identity; their names do not contain document data or person identifiers.
* Put browser data under a dedicated local per-Windows-user preview root, separate from the install directory, database files, user exports, and normal Edge profile. Do not move browser caches to a configured database directory that might be on a network share.
* Record ownership outside the browser-data subtree before initialization: application/run identity, preview identity, owning process identity, and lifecycle state. Keep an ownership lease while the session is active. Record browser-process ownership when it becomes available. A cleanup pass must distinguish an abandoned session from another live application instance; do not assume the app's single-instance guard covers every configured database path.
* On closure, cancel session work, stop serving the session URL, detach viewer callbacks, dispose the WebView2 control, and release retained document data after outstanding work/streams finish. End the session before trying to remove its browser-data directory.
* Request cleanup after browser-process release. If closure or file locks prevent removal, retain only the ownership/cleanup record needed for a later attempt, without retaining the PDF bytes or page view model. Do not kill unrelated browser processes or delete a live browser-data folder to make an attempt succeed.
* Retry abandoned owned folders in a bounded pass on the next preview admission or application startup. Skip active leases, active browser ownership, unrecognised markers, and paths outside the owned preview root. A retry failure is recorded without document text; it must not crash startup or remove an exported user PDF.
* A stuck owned browser group is a lifecycle error, not permission to launch unlimited fresh environments. Bound its close attempt and prevent repeated requests from accumulating live orphan groups. The resource contract below defines admission behavior; measured grace/retry values are a required output of the integration proof.
* A new preview always gets a new browser-data directory even if cleanup of a closed directory has been deferred. Reuse the installed Evergreen Runtime binaries; do not reuse the closed preview's profile. Clean shutdown and crash-restart scenarios must both be covered by verification.

Microsoft requires the WebView2 session to end before user-data-folder deletion and warns that files can remain in use until browser processes exit. The application must implement P1 cleanup rather than rely on WPF to do it automatically. See [browser-data deletion constraints](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/user-data-folder#deleting-user-data-folders).

### Existing content and empty-document behavior

These content rules preserve the existing document meaning approved in Goals. The new PDF workflow does not change the independent print implementations.

| Document | First-release PDF behavior | Existing behavior used as evidence |
| --- | --- | --- |
| Student list | Include all filtered rows, the six existing columns, class/filter context, count, and document school year. Reject an empty filtered result before PDF generation; do not fabricate a blank list. | [Student fields](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:98) and [empty-list guard](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:514). |
| Teacher list | Include all filtered rows, subject groups, the eight existing columns including the blank signature column, filter context, count, and document school year. Reject an empty filtered result before generation. | [Teacher document](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs) and [teacher print caller](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:645). |
| Teacher/class/room timetable | For an existing selected resource in a valid captured workspace, preserve its weekly grid, time/day labels, summaries, and draft state. Zero matching activities produces the blank weekly grid; a missing/invalid resource or workspace is an input error, not a substitute blank report. | [Weekly grid builder](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:82) builds day rows even without activities. |
| Timetable redistribution | Preserve selected/filtered redistribution rows and target-teacher selections. Zero rows still permits the titled report with table headings. Do not introduce a new empty-data prohibition for this document. | [Redistribution builder](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:392) explicitly creates a header-only chunk when there are no rows. |

Use existing titles and content rather than introducing a new SchoolIdentity letterhead in this release. Capture the document school year and generation time once. Render fixed paper-safe colors with Arabic fonts and mixed-direction identifiers, independently of the application's current light/dark theme. Verify full text and table overflow rather than removing columns to force a fit.

### Decision T4: Fixed first-release paper orientations

**Selected by the author: O1 — A fixed orientation for each document.** Adopt the proposed L1 mapping below. The first release has no orientation selector in either the feature page's PDF action or the shared preview. The feature layout owns paper geometry; the viewer's zoom or rotation does not redefine the saved document's paper orientation.

| PDF document | Paper | Orientation |
| --- | --- | --- |
| Student list | A4 | Portrait |
| Teacher list | A4 | Landscape |
| Teacher timetable | A4 | Landscape |
| Class timetable | A4 | Landscape |
| Room timetable | A4 | Landscape |
| Timetable redistribution | A4 | Landscape |

Landscape gives the teacher list's eight columns more room but reduces vertical space per page. The layouts must still prove that long names, repeated headings, Arabic wrapping, and signature fields remain readable. Do not remove columns or silently shrink text to force a fit. Any later orientation customization is a separate change that regenerates and re-reviews a document; it is outside this release.

The current student print service describes portrait intent in its comments, but both list services take printable dimensions from the printer dialog; they do not establish fixed PDF geometry. O1 defines the new PDFs without changing those independent print settings. The earlier L2 mapping (portrait teachers) and O2 (user orientation override) are unselected alternatives, not pending questions.

### Shared module and feature boundaries

Keep the new workflow within the WPF application. Use a small application-owned `Common/Documents` module rather than extending the incomplete dictionary-based report scaffold. The names below are proposed APIs and responsibilities; they do not claim that these types exist today.

| Proposed component | Responsibility |
| --- | --- |
| `IDocumentOutputService` / `DocumentOutputService` | One singleton entry point for preview admission, session ownership, progress, errors, and shutdown. Enforces C1 across every feature. |
| `PdfPreviewRequest` | Holds captured document metadata and a feature-specific QuestPDF `IDocument` backed only by copied values. It contains no source view model, live database query, UI control, or callback that reads changing page state. |
| Feature PDF documents | Student, teacher, and timetable layouts own their typed immutable inputs, content rules, and O1 geometry. Shared helpers may provide fonts, paper colors, header/footer styling, and page numbering. Do not introduce a general report DSL or feature switch inside the preview window. |
| Preview session and WPF window | Own the non-modal window, state machine, retained PDF, cancellation, and application Save PDF/Close actions. The window has a shell owner and does not retain a feature page. |
| WebView2 resource bridge and environment owner | Initialize the P1 environment, expose the session PDF from memory, configure viewer routes, and dispose browser/resource handlers. |
| PDF save writer | Present the common file picker and save the retained output using the commit contract below. Feature pages do not write PDF files. |

Proposed admission API: `Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken)`. `PreviewAdmission` distinguishes `Accepted`, `AlreadyOpen`, `Closing`, and `Cancelled`. `Accepted` means the shared service has taken ownership and shown its preparing window; it does not mean rendering or saving succeeded. Admission failures before handoff use the page's safe error path. Failures after handoff appear in the preview. The caller's cancellation token governs admission only; session cancellation takes over after acceptance.

Capture metadata once: document kind, localized title, document school year, cycle where relevant, complete filter/resource description, generation time, optional row count, draft state, and a sanitized suggested filename. Use the loaded data's year and scope. For lists, copy individual row values rather than merely copying a collection of mutable objects. For timetables, copy the workspace, resource, validation/summary inputs, and redistribution selections before generation. A selected but not yet loaded data context must not be relabelled as though loading succeeded.

The new PDF commands belong alongside the existing Print actions in the student, teacher, and timetable views. They call the same facade. Add production package references and registrations in [Pencil2.App.csproj](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Pencil2.App.csproj), [Directory.Packages.props](D:/Projects/dotnetschool/dotnet/Directory.Packages.props), and [AppComposition](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs). Coordinate closure with the existing shell shutdown path. The Detailed Implementation section will enumerate the new files, each affected view/view model, tests, and release materials.

Do not register a working `IReportRenderer`, connect `PrintPreviewService`, or make the Reports navigation entry available as a side effect. This workflow does not require changing the report catalog or academic persistence. Production printing and timetable XML/CSV/JSON exporters keep their existing responsibilities.

### Generation and WebView2 integration contract

* Register the bundled Arabic fonts once before generation and use the existing QuestPDF `2026.9.1` baseline. The [UI project](D:/Projects/dotnetschool/dotnet/src/Pencil2.UI/Pencil2.UI.csproj) currently embeds its font files as WPF resources; production registration must read those resources or explicitly package fonts. Do not assume the experiment's font directory exists after publish. Use a white page background and fixed paper colors rather than live theme brushes.
* Generate on background work from the captured input, with at most one generation job in the process. Keep WebView2 creation and WPF state changes on the dispatcher. Closing cancels publication and subsequent work; it cannot forcibly interrupt a synchronous QuestPDF call. Do not start a replacement generation while that call still owns the session.
* Start from the stable WebView2 SDK `1.0.4314.35`, listed in [Microsoft's NuGet package](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4314.35) on 2026-11-12. This is a proposed integration pin, not a tested runtime minimum. Record the actual Evergreen Runtime version and offline installer used in the proof. SDK version and Runtime version are separate dependencies.
* Serve a narrowly matched HTTPS resource such as `https://preview.pencil2.invalid/<opaque-session-id>/document.pdf` through interception only. Never resolve that URL over the network. Return `application/pdf`, the correct content length, inline disposition without a person's filename, and cache-control requesting no storage. Cache headers do not eliminate browser-profile persistence.
* Each request receives a read-only stream over the retained output with an independent position. Support full responses and the PDF viewer's valid byte-range reads; reject invalid ranges without leaking a different document. Establish handling of repeated requests, cancellation, response disposal, and any multi-range requests from actual viewer traces during the proof. There is no local HTTP server or temporary PDF fallback.
* Allow only the admitted document's navigation and required viewer behavior. Cancel unrelated navigation, new-window requests, and unsolicited downloads. Keep built-in search, page selection, and zoom controls. Hide Print, Save, and SaveAs via `HiddenPdfToolbarItems`; disable default context menus and browser accelerator keys. Microsoft's [accelerator setting](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2settings.arebrowseracceleratorkeysenabled?view=webview2-dotnet-1.0.4314.35) also disables browser Find/zoom shortcuts, so access remains through the viewer toolbar. Verify PDF-specific Ctrl+P/Ctrl+S, context menus, links, and downloads on the tested Runtime rather than assuming the settings cover every route. See also [context-menu settings](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2settings.aredefaultcontextmenusenabled?view=webview2-dotnet-1.0.4314.35).
* Define the normal transition to Ready from successful PDF-resource delivery and successful navigation, with navigation/resource/process failures returning to Error. Do not scrape the viewer's undocumented internal DOM or describe `NavigationCompleted` as proof that every page has rendered. The integration proof must verify that the chosen readiness signal enables Save only after a usable PDF viewer opens. User review remains the acceptance check for document content.
* Viewer retry reuses the same bytes. A retry must first release the failed control/environment before initializing a fresh P1 environment. If release cannot be established, show the lifecycle error and prevent another live browser group from being accumulated.

### Save-commit contract

1. Enable the common Save PDF action only in Ready, with one save in flight. Show a `.pdf` file picker with extension handling and overwrite confirmation, using the captured suggested filename. Cancelling the picker leaves the document Ready and reports no export success.
2. Create a uniquely named sibling staging file in the selected destination directory using create-new semantics. Write the retained PDF bytes, flush and close that stream, then check cancellation before commit. Do not write directly over the destination.
3. For a new destination, use a non-overwriting `File.Move`. If another file appears meanwhile, report the conflict and ask the user to retry through the picker; do not change to an unconfirmed overwrite.
4. For an overwrite that the picker confirmed, use `File.Replace` after staging is complete. If the destination disappears, is locked, or its filesystem does not support replacement, return a save error and retain the preview. Never fall back to deleting the existing destination or copying over it in place.
5. After a successful commit, record success and return to Ready with the same document. Closure/cancellation arriving after commit must not delete the completed PDF. Before commit, cancellation/failure removes owned staging output; if a staging file cannot be removed, preserve a safe cleanup record and report that cleanup limitation without claiming the destination was exported.

The .NET mechanisms are documented under [File.Move](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.move?view=net-10.0) and [File.Replace](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.replace?view=net-10.0). This policy avoids exposing a partially written destination. It is not a promise of transactional durability across power loss or all network filesystems. Test new files, confirmed replacement, locked destinations, denied access, low disk space, and close/cancel around commit. Verify byte equality between retained output and successful saves.

### Resource bounds and verification gate

Enforce structural bounds independently of document size: one admitted session, one generator, one retained PDF, and one active viewer environment. Read-only response streams share the retained output rather than copying the full PDF for each read. Release the captured layout input after generation no longer needs it. Save operations do not regenerate or allocate another complete PDF buffer.

On close, stop resource admission, cancel pending work, and dispose the control. Transfer only inactive owned-folder cleanup records to the next bounded cleanup pass. If an owned browser process remains alive, keep admission in Closing with actionable feedback until it exits; do not repeatedly launch new environments. Once the browser group has ended, leftover locked files may be deferred without retaining the document or blocking normal startup. Authentication/session-owner changes must close the old preview rather than carry its document into another user's session.

Before production feature wiring, run one focused feasibility task with synthetic data, recording results in the feature directory. This is planned work, not work executed during drafting. It must establish:

| Verification area | Required evidence / exit condition |
| --- | --- |
| License and deployment | Confirm the distributing entity's QuestPDF license basis. Publish win-x64 and verify font resources, native dependencies, WebView2 assemblies/loader, and the offline Evergreen installation/retry path on supported Windows deployments. |
| F1/V2 viability | Actual generated multi-page PDFs open from intercepted memory resources. Inspect all pages; exercise Arabic search, selection, zoom, repeated/range reads, viewer retry, and hidden print/save routes. Verify navigation/process errors do not enable a falsely successful preview. |
| Content and O1 | Student portrait; teacher and four timetable kinds landscape. Cover long Arabic names, Latin/Massar/PPR identifiers, missing optional fields, warning-symbol glyphs, group/page breaks, multi-track/clashing timetable cells, draft labels, valid empty grids, and header-only redistribution. No clipped or removed required content. |
| Snapshot and lifecycle | Change filters, year, cycle, data, and source page while preview stays open. Saved output remains byte-identical. Test a second request during preparing/ready/saving/closing, page disposal, shutdown, and cancellation with a late generator result. |
| Size and responsiveness | Measure generation time, retained-byte length, total process/native/browser peak memory, and input responsiveness with small, multi-page, and the largest supported realistic roster/timetable cases. Record test machine and data sizes. Set numeric admission/output limits from these results; exceeding a limit produces an error, never a truncated document. An after-generation byte guard alone does not protect generator peak memory. |
| Cleanup | Measure process-release and cleanup times over repeated open/close, failed initialization, viewer crash, app crash/restart, locked folders, and another live app instance. Record bounded close deadlines, retry counts, and per-pass cleanup limits. Validate paths/ownership before deletion; no active or unrecognized folder may be removed. |
| Saving | Successful copies equal retained bytes. Picker cancellation, staging failures, overwrite failure, destination races, and closure around commit preserve the reviewed result and do not report false success. |

The proof must fill in numerical resource limits and the tested SDK/runtime/OS matrix before the Detailed Implementation Plan is treated as ready for production work. No reliable numeric limits are known yet, so this draft does not invent them. Failure of F1/V2, required Arabic layout, or license/deployment constraints blocks production integration and returns that decision to the author. It does not silently enable a rejected alternative.

Technical Plan approval accepts the selected architecture and contracts above, including the verification gate. It does not assert that the planned runtime proof has passed or authorize an automatic fallback. The complete file-by-file implementation plan follows approval of Alternatives Considered. This remains a design document; no production implementation has been made by this workflow.

## Alternatives Considered

This section records the alternatives from the [concepts brief](D:/Projects/dotnetschool/.scratch/shared-document-output/concepts_brief.md) and the later author decisions. The brief's modal, combined-printing recommendation was provisional; the author subsequently selected independent printing and a non-modal PDF window. The decisions below govern this design. Rejected approaches are not runtime fallbacks if the chosen integration fails.

### Separate PDF export in each page

Each feature could create its own preview, file picker, and PDF writer. This would allow small local implementations, but repeat resource handling, save-retry behavior, and failure reporting for every document. Fixes could then reach one page without reaching the others.

**Rejected by author:** the stated requirement is reusable shared logic. Features keep their data capture and layouts, while one service owns preview and saving. A reusable layout helper alone would not satisfy that requirement if every page still implemented the workflow.

### Preserve WPF layouts through a converter, or use WPF as the PDF preview

A verified FlowDocument-to-PDF converter could reduce layout migration, especially for timetables. No converter has been validated here for Arabic, page breaks, deployment, or licensing. The [WPF printing overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/documents/printing-overview) describes the printing pipeline; it does not establish a suitable PDF converter for this application.

**Rejected by author for this release through G1:** use QuestPDF for the PDF layouts. The retained cost is maintaining separate WPF print layouts and PDF layouts. This is an accepted consequence of independent printing, not a claim that converting FlowDocument is impossible.

Showing a WPF document while independently generating a QuestPDF document would avoid embedding a PDF viewer. However, the two layouts could have different page breaks and Arabic wrapping. **Rejected by author through the approved preview contract:** the new preview displays the generated PDF itself. Existing WPF previews remain valid for their independent physical-printing workflows.

### Local HTML/CSS generation instead of QuestPDF (G2)

Local browser templates could generate PDF and use the WebView2 dependency already selected for viewing. They would introduce HTML/CSS pagination, escaping, and font-readiness work alongside the WPF application. They would still require new layouts; selecting WebView2 as a viewer does not automatically select it as the generator.

**Rejected by author for this release through G1:** retain C# QuestPDF layouts and investigate the repository's Arabic PDF experiment as the starting point. This choice still depends on a successful fidelity proof and a suitable production license. G2 could be reconsidered if those checks fail, but would require a new design decision.

### Application-built page-image preview instead of WebView2 (V1)

Generating images directly from a QuestPDF layout builds on the experiment, but produces a second output rather than loading the retained PDF. Its fidelity and memory behavior would need separate proof. Rendering the actual PDF through Windows PDF APIs avoids that particular mismatch, but the application would still need to build page navigation, zoom, image retention, and disposal. A basic image gallery does not itself provide PDF text search or selection.

**Rejected by author:** the author explicitly rejected a page-image preview and selected V2, WebView2's integrated PDF viewer. Neither QuestPDF image generation nor a native WPF page gallery is included as a fallback. The accepted costs are the WebView2 Runtime dependency, resource bridge, and browser-data lifecycle; these remain verification work.

### Broader report infrastructure before the shared workflow

A report catalog, template designer, or central Reports screen could offer broader document authoring later. It adds navigation and configuration beyond the requested shared behavior. Directly wiring the existing report scaffold also carries the one-page preview and Reports-availability concerns described in the Technical Plan.

**Rejected by author through the approved scope and architecture:** implement the small application-owned output module with feature-specific typed inputs. Do not make students, teachers, and timetables wait for a generic report system. Reusable preview and saving do not require a new destination in navigation.

### Workflow, storage, and deployment alternatives

The following options were presented during technical drafting and were excluded by the author's selections. Benefits describe what each alternative could offer; they are not measured performance claims.

| Alternative | Benefit | Reason for rejection / accepted consequence of the selected option |
| --- | --- | --- |
| Combined Print and Save PDF preview (T1 A) | One entry point could serve both actions using the same output. | **Rejected by author:** printing stays independent (T1 B). A combined path would make new physical-print integration part of this release. The chosen design accepts separate entry points and potentially different print/PDF pagination. |
| Modal PDF dialog (M1) | Keeps the user in one document workflow and follows the existing timetable print-preview pattern. | **Rejected by author:** M2 allows work in the main application while preview remains open. The selected design must therefore own a stable snapshot and survive page navigation. |
| Two concurrent previews (C2) | Permits side-by-side comparison of different documents. | **Rejected by author:** C1 allows one session across the app, including preparation and closure. Comparing two PDFs inside the app is deferred; a second request must not silently replace the reviewed output. |
| Temporary PDF file for preview (F2) | Provides an explicit file for the viewer and can allow managed PDF storage to be released after generation. | **Rejected by author:** F1 retains and serves the PDF in memory. The selected design accepts memory and stream-management costs. It does not promise that WebView2 writes no browser data. |
| Bundled Fixed Version Runtime (D2) | Gives the release control over a shipped browser version and avoids requiring the shared Runtime to be installed separately. | **Rejected by author:** D1 uses Evergreen with an offline standalone installer. Fixed Version would add a bundled browser payload and app-managed browser update responsibility. The selected deployment must handle a missing or incompatible Runtime explicitly. |
| Reuse browser data across previews during an app run (P2) | Allows successive previews to reuse an environment/profile instead of creating a fresh one every time. | **Rejected by author:** P1 assigns fresh browser data to each preview and requests cleanup after closure. The selected design accepts repeated initialization and deferred cleanup when files remain locked; immediate deletion is not guaranteed. |
| User-selectable paper orientation (O2) | Lets a user adapt a document to a particular filing or presentation need. | **Rejected by author for this release:** O1 assigns fixed A4 geometry per document. Adding a selector would require validating additional layouts and regenerating/reviewing changed output. Students are portrait; teachers and all timetable kinds are landscape. |
| Portrait teacher PDF (earlier L2 mapping) | Keeps student and teacher lists in the same orientation. | **Rejected by author through the adopted O1/L1 mapping:** landscape reserves more width for the teacher list's eight columns. It still requires long-value and pagination verification; orientation alone does not prove readability. |
| Regenerate PDF when saving | Could avoid retaining generated output throughout review. | **Rejected by author through the approved snapshot/save contract:** Save must write the reviewed output, including retries and second copies. Retaining that output avoids another render and another opportunity to read changed data. |

No rejected option is declared technically impossible. If the required proof cannot support the selected engine, viewer, memory serving, or deployment, stop production integration and return the affected decision to the author with evidence. Do not change the accepted behavior silently.

*Drafted with EGM*
