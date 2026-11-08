# Terra 6.1 medium — implementation assignments

Date: 2026-11-03
Parent review: [findings](review-2026-11-03.md)
Approved scope: [spec](spec.md), [ordered tickets](plan.md)

All assignments use the same dirty checkout. Existing partial implementation is
the starting point. Preserve unrelated edits, do not reset/clean/revert, do not
commit/push or create PRs for this handoff, and do not spawn additional agents.
Maintain current-source test evidence; do not weaken tests to satisfy the build.
Do not perform user messaging or T3 top-level thread operations.
The parent runs final integration and arranges ticket 12 after these dependencies.

## A — Foundation, import and saved-data integration

Own tickets 01–04 repairs and 09. Own Application/Timetable core document, codec,
identity/span, validator/policy, save interfaces/service/request/results, workspace/
session, exceptions, operation/history; Domain timetable row; Infrastructure
timetable repository/audit/migrations/configuration; FET importer/validator/mapping
and reader/parser integration and affected tests.

Do not edit Application grade reassignment/candidate/redistribution/export
implementation files; do not edit App/XAML/Composition/navigation files.
If a core change needs a new composition registration, report it for B.

Address R1–R6/R9 and relevant important findings, with real regressions.
Complete importer compilation first. Prevent school-policy escalation, incomplete
availability success, grandfathering new external conflicts, racy repository
updates, random legacy identity and nested metadata loss, unsafe first creation,
and edits racing with save. Keep real stored-reader compatibility.

### Shared grade-save contract (A defines, B implements)

A adds this port in Application/Timetable:
`ITimetableGradeSyncParticipantFactory.Create(string schoolYear, string cycleCode,
IReadOnlyList<TimetableGradeSyncIntent> intents)`, returning
`ITimetableSaveParticipant`.

A adds captured `GradeSyncIntents` to TimetableSaveRequest and forwards them from
workspace on every save path. Save service resolves the trusted factory and runs
its participant in the same transaction. Nonempty reviewed intents with no factory
must fail explicitly and retain the draft. Do not silently drop them, or require
each page to remember a participant. Preserve existing constructor call sites by
a compatible migration. B implements/registers the port. This is a concrete
cross-assignment boundary, not permission to skip validation/authorization.

Update comments in tickets 01–04/09 with fixes, tests, and remaining limitations.
Parent owns review and assignment files.

## B — WPF experience, redistribution and optional grade sync

Own tickets 05–08. Own App/Timetable except the new Output subdirectory, App
navigation/shell/application-close lifecycle as needed, AppComposition/resources,
Application redistribution/candidate-provider/grade-review/grade-participant code,
Application Grades reassignment port, Infrastructure EfGradeStore and tests.

Do not edit A-owned codec/validator/save/workspace/session/migration files or
C-owned exporters/Output files. Consume the shared grade-save contract above.
Implement `GradeReassignmentParticipantFactory` using the existing grade participant
and register it in composition. Grade opt-in UI/review belongs here; common save
handling belongs in A so all page/navigation saves behave identically.

Address R6–R7/R10 and relevant important findings: real editing toolbar and cell
events, full-span moves, drag/drop and keyboard/click alternative, actual Clear,
dirty guards/internal navigation/year-cycle/close-signout safety, role-aware
controls, shared draft refresh, canonical selectors, consistent candidate lookup,
reviewed semester-specific grade sync and failure feedback. Keep class/room read-only.
Remove hardcoded fallback year/cycle assumptions and unsafe stale-load updates.
Use current UI primitives/localization; no disconnected facade-only completion.

Register and bind C's output facade using the contract below. Add native Import
Center entry through the real destination/dirty guard. Add regression tests and
actual native WPF verification when available. Read the computer-use skill before
using UI tools; do not use browser preview to verify this desktop app.

Update comments in tickets 05–08 with implementation/tests/remaining evidence.
Parent owns review and assignment files.

## C — Native printing, export correctness and file adapters

Own tickets 10–11. Own Application TimetableXmlExporter/
TimetableCsvChangeReportExporter/TimetableJsonChangeReportExporter plus their
option/DTO types, new App/Timetable/Output files and output-specific tests.
Do not edit main view models/XAML/AppComposition or A/B-owned files.

Address R8/R10: correct XML byte declaration/encoding and byte/file round-trip,
Arabic/special character preservation, CSV formula safety and complete report
metadata; native save dialogs with draft notices/error/cancel behavior.
Implement dedicated A4 landscape RTL print/preview for selected teacher/class/
room and all filtered redistribution rows, independent of the current UI page.
Use an immutable captured snapshot, selected year/cycle and unsaved labeling.
Do not add a general report-renderer dependency or JSON replay.

### Output integration contract (C defines, B consumes)

Namespace: `Pencil2.App.Timetable.Output`.

- `TimetableOutputKind`: Teacher, Class, Room, Redistribution.
- `TimetableChangeReportFormat`: Csv, Json.
- `TimetablePrintRequest` record, in this parameter order:
  `string SchoolYear, string CycleCode, bool HasUnsavedChanges,
  TimetableOutputKind Kind, string ResourceLabel, TimetableDocument Document,
  IReadOnlyList<TimetableRedistributionRow> RedistributionRows`.
  The selected teacher key/class/room is conveyed by ResourceLabel. Resolve
  the teacher key to its canonical name for the printed heading.
  For redistribution B supplies all filtered rows, copying queued targets
  into row TargetTeacher/AssignedTeacher fields; never only the current page.
- `ITimetableOutputService.PrintAsync(TimetablePrintRequest request,
  CancellationToken ct = default)` returns `Task<bool>`.
- `ITimetableOutputService.ExportTeachersXmlAsync(ITimetableWorkspace workspace,
  CancellationToken ct = default)` returns `Task<bool>`.
- `ITimetableOutputService.ExportChangesAsync(ITimetableWorkspace workspace,
  TimetableChangeReportFormat format, CancellationToken ct = default)`
  returns `Task<bool>`.
- `AddTimetableOutputServices(this IServiceCollection services)` extension:
  C owns the extension implementation; B invokes it in AppComposition.
- Return false for user cancellation, true only for a completed action; surface
  actual failures to the existing guarded command/error sink. Facade snapshots
  workspace state and never mutates it.

Add focused tests for actual byte contracts, selection/all-filtered output
coverage, cancellation and multi-page document content. Native pagination/visual
evidence must be honestly distinguished from headless assertions.

Update comments in tickets 10–11 with implementation/tests/remaining evidence.
Parent owns review and assignment files.

## Final integration queue

Ticket 12 starts only after A/B/C report completion. Parent reviews combined
changes, resolves small integration findings, then arranges a new Terra medium
release-verification task if required. No child may claim the complete plan
finished solely because its isolated lane passes tests.

