# Shared Document Preview and PDF Export

* **Author:** muse
* **Date:** 2026-11-12
* **Status:** Draft for human review, not an implementation specification.

## Overview

The app needs a reusable way to preview documents and save them as PDF. The user clarified that "centralized" means shared logic that pages call, so PDF export code is not copied into every page. The first document families are the student list, teacher list, and timetables.

The [approved working hypothesis](D:/Projects/dotnetschool/.scratch/shared-document-output/hypothesis.md) calls for all-page preview and saving the same document the user reviewed. Filters and the **document school year** stay tied to the captured data, following the [project glossary](D:/Projects/dotnetschool/GLOSSARY.md).

**Recommendation:** use one small shared output service and one preview window. Each feature prepares its data and layout. Common code creates the output, opens the preview, and saves the retained PDF bytes. Start with students, then teachers, then timetables. The PDF library and preview component need a feasibility check; the existing code is not a finished PDF export system.

## Analysis

### Verified starting point

| Area | Current behavior | Consequence |
| --- | --- | --- |
| Student and teacher lists | Both build WPF FlowDocument tables and immediately open the Windows print dialog. Their callers pass all filtered rows, including rows outside the current UI page. See [student printing](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentListPrintService.cs:30), [student caller](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs:514), [teacher printing](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs:35), and [teacher caller](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs:645). | Preserve the document content and filtering behavior; add in-app PDF preview and saving. |
| Timetables | The [print service](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs:11) copies timetable data and opens a modal preview. The [request](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs:5) supports teacher, class, room, and redistribution output. The [builder](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs:20) uses landscape pages and draft labels. | Use this as a migration reference. Its layout is the most involved part to move. |
| Common reporting code | [PrintPreviewService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Common/PrintPreviewService.cs:83) requests one preview page and separately renders PDF on export. [AppComposition](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/AppComposition.cs:253) registers IReportRenderer as unavailable. | Connecting pages to this incomplete service alone will not deliver the feature. |
| Report navigation | The [Reports registration](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs:65) requires IReportRenderer. [ModuleAvailability](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Services/ModuleAvailability.cs:20) treats its unavailable proxy as unavailable. | Registering a real renderer would also affect the unfinished Reports screen. Keep that navigation decision separate. |
| PDF experiment | [PdfSpike](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/Program.cs:17) configures QuestPDF, registers Arabic fonts, and generates PDF and page images. Its [project](D:/Projects/dotnetschool/dotnet/tools/PdfSpike/PdfSpike.csproj) references QuestPDF, pinned to 2026.9.1 in [package versions](D:/Projects/dotnetschool/dotnet/Directory.Packages.props:24). Production projects do not currently reference that package. | Investigate this experiment; do not treat it as production integration or proof of timetable fidelity. |

### Main objections and proposed responses

**Preview and PDF can drift.** A WPF preview and a separately composed PDF can wrap Arabic text or split tables differently. Prefer generating the PDF first and previewing pages from that PDF. Saving writes the retained bytes without another render. The cost is a PDF preview component or platform integration whose offline deployment must be checked.

QuestPDF supports PDF and page-image generation with configurable resolution. However, separate GeneratePdf and GenerateImages calls do not rasterize the same PDF bytes. A shared layout and frozen inputs may make them consistent, but that needs proof; automatic pixel equality is not established. [QuestPDF output documentation](https://www.questpdf.com/concepts/generating-output.html).

**Live page state can change.** Copy filtered rows or the timetable when opening the workflow, with the document school year, timestamp, filters, draft state, and any school identity used. Preview and save must not re-read the page. The student caller currently passes its mutable filtered list, so asynchronous rendering needs an explicit snapshot.

**Sharing can become over-engineering.** Keep data preparation and document layout in each feature. Share preview ownership, output lifetime, saving, error handling, and small formatting helpers where useful. Do not force complex timetable structures into a list-shaped dictionary request or build a template language for future reports.

The strongest counterargument to replacing the existing builders is migration cost. A proven converter could preserve those layouts. Microsoft documents WPF printing around XPS and printer paths; that documentation does not establish a ready-made PDF converter for this app. [WPF printing overview](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/documents/printing-overview).

**Long documents and failed saves need practical handling.** Keep rendering from blocking window updates. Handle cancellation and window closure, limit retained page images, and measure a long roster before choosing image resolution or cache limits. UI virtualization alone does not bound memory if all images are already generated and retained.

Reuse file-picker conventions from [TimetableOutputService](D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs:24). Add one save policy that preserves an existing destination on failure, cleans up temporary output, and keeps preview available for retry. Logs should contain operation details rather than names, identifiers, or document text. QuestPDF warns that layout-error messages can contain document content. [QuestPDF error documentation](https://www.questpdf.com/concepts/generating-output.html#layout-errors).

### Ideal result and secondary costs

A new document needs data capture, a layout, and a call to the shared service. Its page does not add another preview window or PDF writer. Stable output consumes memory, layout migration costs development time, and a PDF viewer may add runtime dependencies. Verify these costs before selecting packages.

## Goals vs. Non-Goals

**Confirmed scope:** reusable output logic; student list, teacher list, and timetables as the initial families; all-page preview; retaining the reviewed document, filters, and document school year through export.

**Supporting recommendations:** preserve all filtered rows, teacher grouping and signature fields, Arabic and mixed identifiers, the four existing timetable output kinds, landscape timetable content, and draft markings. Use fixed paper colors and explicit page sizes. Keep existing physical printing available during migration.

**Proposed scope boundaries:** no new report hub, template designer, cloud renderer, document history, batch export, unrelated database changes, or migration of other staff documents and student-profile issuance. These are review boundaries, not explicit user rejections.

**Not yet decided:** whether existing Print actions become the shared preview entry point; whether that preview also owns printing; orientation and letterhead defaults; empty-timetable policy; final PDF and preview packages.

## Alternatives Weighed

| Alternative | Benefit | Objection or unresolved cost |
| --- | --- | --- |
| Export separately in every page | Small local changes initially | Conflicts with the user's reuse requirement and duplicates preview, saving, and errors. |
| Preserve WPF layouts with a converter | Could avoid rewriting timetable layout | No suitable converter has been verified here. Arabic text, page breaks, deployment, and license terms need proof. |
| QuestPDF layouts with a WPF image preview from GenerateImages | Builds on the experiment without a separate PDF viewer | Rewrites layouts; images are generated separately from PDF. Equality, memory use, and licensing remain unresolved. |
| Generate PDF once and preview pages from that PDF | Most directly supports saving the reviewed document | Requires a PDF rendering/viewer component with verified offline deployment. This is the preferred behavior, not a selected package. |
| Build a generic report catalog or designer first | Could support broader authoring later | Adds scope this workflow does not need; the existing catalog also relates to an unfinished screen. |

QuestPDF is the first engine candidate to investigate because an experiment exists. License eligibility depends on actual use and organisation; this brief makes no eligibility determination. Check applicable terms before selecting a production dependency. [Official license guide](https://www.questpdf.com/license/guide.html).

The user has not rejected the technical alternatives. Separate per-page export logic conflicts with their stated requirement.

## Key Decisions & Staging for Next Steps

### Settled direction

* Share preview and saving across the initial three document families.
* Keep feature-specific data and layout separate from common output behavior.
* Capture document school year and data together; save the reviewed output without querying the page again.
* Keep the unfinished Reports screen outside this feature's navigation changes.

### Recommended defaults for owner review

Use a modal preview with all-page navigation and Save PDF. The proposed user-facing direction is for existing Print/Preview actions to open that window, eventually offering Print and Save PDF together. A Print action inside it must use the reviewed output. Preserve the legacy print path separately until this has been verified.

Preserve current document content first. Defer optional orientation controls, new letterheads, and visual redesign unless necessary to fit the existing fields on paper.

### Staging if the concept proceeds

1. Prove a complete preview/save path with a multi-page Arabic roster and a representative timetable. Compare preview and saved PDF, check fonts and page breaks, verify deployment and licensing, and measure long-document memory use. Select packages from that evidence.
2. Implement the common preview session and saving behavior with students as its first caller. Verify filtering, document school year, empty results, cancellation, locked destinations, and saving twice from the same preview.
3. Connect teachers, preserving subject grouping and signature fields.
4. Connect timetable kinds, preserving landscape content, multi-page headings, clashes, and draft markings. Existing XML/CSV/JSON exports remain outside this change.
5. Verify printing before replacing each legacy print path. No database migration is currently indicated.

This staging is a recommendation for the later design, not implementation approval. The next owner decision is whether shared preview becomes the common entry point for printing and PDF saving.

### Review coverage and verification limits

Seven lenses were dispatched in parallel. Root checked actual tool activity: six completed with successful persona, hypothesis, and relevant source reads. The inventive-catalyst retry returned a report, but its hypothesis and required reads failed with provider errors. It is **not run (incomplete)** for coverage; its claimed reading manifest is not accepted. The raw report remains for traceability.

See the [review index](D:/Projects/dotnetschool/.scratch/shared-document-output/reviews/index.md) for child links, providers, raw reports, and corrected statuses. The recommendation draws on six completed reviews and root's source checks. Root removed unsupported claims of guaranteed image/PDF equality and claims about silent PDF conversion that the cited Microsoft page did not establish.

Only brainstorm artifacts were edited for this task. No build, runtime preview, package integration test, or output-fidelity benchmark was run. The brief remains open for owner review.
