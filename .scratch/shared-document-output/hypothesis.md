# Shared Document Preview and PDF Export

* **Author:** muse
* **Date:** 2026-11-12
* **Status:** Anchored hypothesis approved for brainstorming review; no implementation approval implied.

## Problem and User Intent

The school management desktop app needs PDF export with a preview before saving. The user clarified that centralized means reusable shared logic, so each page does not duplicate PDF export code. It does not mean a new central reports screen.

The first document examples named by the user are the student list, teacher list, and timetables. Additional document types should be possible later, without adding them to this first rollout by assumption.

## Approved Working Hypothesis

Build one shared document preview and PDF export workflow, starting with those three document families. Each page supplies its document data and document-specific layout; common code handles preview and saving. Preview all pages and save the same document the user reviewed, retaining the current filters and the document school year.

Keep document-specific layout separate from common output behavior. Reuse existing code where it fits. The engine, viewer, public interfaces, and migration plan are recommendations to investigate, not settled implementation choices.

## Current Source Reading List

Read AGENTS.md, docs/agents/domain.md, and GLOSSARY.md before exploring. Read docs/agents/issue-tracker.md before accessing issues or specs. No issue triage or tickets are requested. ADRs in docs/adr concern imports; inspect any newly discovered relevant decisions before contradicting them.

Inspect these source files rather than relying on their comments or README descriptions:

* dotnet/src/Pencil2.App/Students/StudentListPrintService.cs
* dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs
* dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs and its actual caller (discover by search)
* dotnet/src/Pencil2.App/Timetable/Output/FlowDocumentTimetablePrintService.cs
* dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs
* dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintPaginator.cs
* dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintRequest.cs
* dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs
* dotnet/src/Pencil2.App/Common/PrintPreviewService.cs
* dotnet/src/Pencil2.Infrastructure/Reporting/ReportCatalog.cs
* dotnet/src/Pencil2.App/Services/AppComposition.cs
* dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs
* dotnet/tools/PdfSpike/Program.cs
* dotnet/Directory.Packages.props

Current observations to verify independently: the list print services construct WPF FlowDocument objects and open PrintDialog. The timetable has its own preview window and paginator. IReportRenderer is an interface, and AppComposition registers it with AddUnavailable, not a working production PDF renderer. PrintPreviewService asks RenderPreviewAsync for one page, whereas this hypothesis calls for all pages. A separate QuestPDF spike exists; it does not establish production integration.

## Review Questions and Boundaries

* What is the smallest useful common boundary between data collection, document layout, rendering, preview, file saving, and existing physical printing?
* Which existing components can be reused, and which names or comments overstate implementation status?
* How can all-page preview and export remain faithful to the same captured document if filters, data, or school year change while the preview is open?
* Compare preserving the existing WPF layouts with adopting the existing QuestPDF experiment. Do not assume a WPF-to-PDF converter or a working embedded PDF viewer exists. Any external package recommendation must cite official documentation for relevant capabilities, runtime/deployment constraints, and licensing; otherwise mark it unverified.
* Preserve Arabic right-to-left text, mixed identifiers and numbers, document school year, portrait/landscape choices, table overflow, existing timetable output kinds, and unsaved-draft indications. Identify the actual current behavior and separately label proposed improvements.
* What failures and resource limits matter for a local desktop app: empty results, long lists, cancellation, locked files, overwrite prompts, render failures, preview disposal, UI responsiveness, and partially written output?
* How can the first three document families migrate incrementally while preserving existing printing behavior and avoiding unrelated database/schema changes?
* Keep diagnostic recommendations proportionate to a local desktop app and avoid logging student or teacher personal data.

This is brainstorming, not a full implementation specification. Do not invent throughput targets, promise exact fidelity before proof, require distributed infrastructure, or expand into a template designer, cloud service, export history, batch export, or migration of student-profile issuance.

## Review Delivery

Use the seven installed Goldfish personas in BRAINSTORM mode, each with a fresh conversation context and no parent transcript. Each reviewer reads its persona, this hypothesis, and the relevant source reading list before returning findings. No additional document standard is selected for this concept brainstorm. Reviewers are read-only and must not edit files or run builds.

Separate verified existing behavior, review recommendations, and unanswered decisions. Include file and line evidence for source claims, plus a reading manifest. The synthesizer saves raw reports and compiles concepts_brief.md in this feature directory, recording any failed or incomplete lenses honestly.
