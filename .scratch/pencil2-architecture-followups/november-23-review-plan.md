# Pencil2 implementation plan for the November 23 architecture review

Ship the Grades Results fix first. Take the session destination fix next through the existing session follow-up, then deliver one staff absence-impact change covering preview, reporting, compensation seeding, and reconciliation. The remaining work can land in smaller changes once its behavior is characterized.

The review used commit `04e52747` plus local changes. A synthetic SQLite check through the real EF grade adapter stored 502 grade records, loaded 500 for calculation, omitted one student, and left official export available. A controlled calendar refresh showed that a cancelled year switch left the new session school year published. The review baseline passed 51 Application, 97 App, and 61 Infrastructure tests. Re-run the relevant suites on the working tree used for each change.

## Delivery order

| Order | Candidate | Deliverable | Dependency |
| --- | --- | --- | --- |
| 1 | 01 | Complete scoped grade reads for Grades Results and a SQLite regression | Independent |
| 2 | 05 | Prepare and publish the session destination through `AppSession` | Extend existing session ticket 01 |
| 2a | 06 | Bind profile writes to the scope captured when a save begins | Use the session work's scope and cancellation rules |
| 3 | 04 and 08 | Shared absence-impact calculation and explicit compensation persistence | Establish the shared calculation before changing report orchestration |
| 4 | 02 | Centralize confirmed-correction matching | Verify invalidation against the session behavior delivered in 05 |
| 5 | 03 | Carry canonical assessment codes into commit and close the NotesCC probe-to-preview gap | Coordinate with the existing import plan |
| 6 | 07 | Load the roster and its filter options together | Independent after baseline |
| Deferred | 06 | Move the full Save All workflow into Application | Confirm ownership of risk inputs and preserve live-edit behavior |

Land and verify each row independently where the dependency column permits it. Candidate 03's assessment-code change and candidate 07 can proceed independently of staff work. Keep changes to `ImportPipeline` coordinated with the existing import work.

## 1. Fix Grades Results truncation · Candidate 01

**Implementation**

1. Add a regression that invokes `ComputeGradeGroupedResultsAsync` with the production EF grade store over disposable SQLite. Seed more than 500 grade records and place complete student groups on both sides of the cutoff. Assert the complete student identities and computed marks, along with export status. Add a case where the cutoff would remove marks from a student who still appears in the output.
2. Replace the page-one request with a complete grade read scoped by data school year, education cycle, and optional section. Reuse the existing year-and-cycle read when no section is selected. When a section is selected, filter in the database with the same scope and trimming semantics as the current adapter. Leave pagination to the existing paged callers.
3. Treat a read error or known partial input as blocked or failed output. If any paged fallback is retained, a mismatch between the reported total and the records loaded must block official export and surface the incomplete read. Grade records are the unit of the truncation regression. A roster count can detect omitted students, while coverage of grades for an included student requires checking grade input completeness.
4. Preserve grade-grouped results behavior, reference-date handling, calculation policy, and the existing export gates. Class Council already loads uncapped grades and uses a roster-first calculation. Exercise its current rank and fingerprint tests as a regression check.

**Acceptance**

- Verify 499, 500, and more than 500 grade records with scoped results. A record from another data school year, education cycle, or selected section must stay outside the calculation.
- A complete, eligible input can leave export available. An incomplete read or a failure cannot yield an available status. Keep existing behavior for a genuinely empty input and missing rules covered separately.
- The same fixture fails against the prior capped path. Existing Class Council rank, completeness, and fingerprint tests pass.

[Results calculation](../../dotnet/src/Pencil2.Application/Grades/ClassResultsCalculationService.cs) · [EF grade store](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfGradeStore.cs) · [Council specification](../results-management-pages/spec.md#3-قرار-مجلس-القسم)

## 2. Publish the session destination after preparation · Candidate 05

Use the existing session ticket for implementation. Its draft calls for a shared top-bar and Import Center switch. The academic-context specification and current UI use the top bar, with guidance inside Import Center. Apply the session fix through the reachable top-bar entry points and reconcile the ticket's Import Center acceptance criteria with that product decision before adding UI behavior.

1. Put destination validation and ownership in `AppSession`. Capture the originating session and target year-and-cycle pair. Check access and validity before asking the shell to leave the page, then recheck after the prompt. Keep dirty-page prompts, preview closure, and route refresh in the shell.
2. Enter a preparation state only after the prompt succeeds. Keep the old destination published during calendar refresh and activation preparation. Invalidate pending import previews and block new outgoing-context actions at admission. Work already admitted must complete in its captured scope or cancel under its existing transaction rules. Preserve best-effort stage rule provisioning.
3. Recheck the originating session and cancellation before publishing. Publish the complete pair and advance the context generation once. Close the old document preview at publication, then refresh the current route once with its existing parameters. Serialize switches through reconciliation so a late completion cannot restore older UI state.
4. Return an outcome that distinguishes unchanged, rejected, cancelled, preparation failure, and applied. A failure after publication reconciles selectors to the applied destination and offers a route-refresh retry. A failure before publication leaves the original destination and page active. Pending import previews invalidated when preparation started require a fresh preview.

**Acceptance**

- With a real `AppSession` and controlled calendar, pause a year change and assert that observers still see the old selection. Cancel before publication and assert that the active year, selectors, page and document preview remain in the original context.
- Cover year-only and cycle-only changes, unchanged requests, a disallowed cycle, a declined dirty-page prompt, calendar failure, overlapping requests, sign-out, and cancellation on both sides of publication. Check one committed-context notification and one successful page refresh.
- Verify that an old import preview cannot be claimed after preparation begins, that already-admitted writes keep their original scope, and that Import Center still directs users to the top bar.

[Existing session ticket](issues/01-prepare-session-destination.md) · [Session preparation plan](spec.md#1-prepare-the-session-destination-before-publishing-it) · [Academic context specification](../ssot-academic-context/spec.md)

## 2a. Bind profile writes to the captured scope · Candidate 06

Capture the student record, data school year, education cycle, and authenticated session when the save starts. Pass the expected scope through the existing application write calls for tabs and the risk snapshot. Check the expected scope at admission and use the resulting validated scope for persistence. Recheck scope before admitting each additional write. Preserve expected update timestamps, successful earlier tab writes, and tab-specific conflict outcomes.

Use a controlled first-tab save to change context before the second tab begins. Assert that the second write and snapshot cannot go to the new context, the first committed tab remains saved, and a late result cannot overwrite dirty or conflict state on a newly loaded profile. Keep the existing tests for edits during Save All, closed-year restrictions, and visible snapshot failures. Revisit moving the full workflow once Application can own the risk inputs and represent the live-edit checks without WPF callbacks controlling persistence. [Profile writes](../../dotnet/src/Pencil2.Application/Profile/ProfileService.cs) · [Save All](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs) · [D-SP3](../../docs/dotnet-migration/decisions.md)

## 3. Share absence impact and expose compensation persistence · Candidates 04 and 08

1. Define the lost-session calculation in Application using teacher identity, date, timetable slot and section, with data school year and education cycle carried by the operation. Use stable teacher IDs when present and preserve the existing safeguards for ambiguous legacy names. Reuse the batch timetable read for all teachers in a scope. Characterize same-name teachers and existing compensation rows against the name-based persistence key before altering deduplication.
2. Route staff attendance preview, compensation seeding, daily reporting, and compensation reconciliation through that calculation. Follow the staff repair specification for morning, afternoon, full day, both half-day records, duplicates, and late arrivals. Make the blank-subject policy explicit and apply it consistently. Use the absence subject when present as a fallback and retain a scheduled, identified session when subject text is absent. Keep the explicit legacy period and deduplication options covered where callers rely on them.
3. Give the daily report a visible persistence contract. Keep auto-seeding where the current-school-year report permits it. Evaluate the academic write guard against the same captured scope used for the calculation, then seed from those calculated candidates instead of recomputing them. Read stored compensation after seeding and expose the outcome to the caller as seeded, skipped, or failed. Preserve cancellation, viewer and administrative modes, and the ability to render the report after ordinary seed failures. Keep read-only classification on paths that perform reads only.
4. Preserve insert idempotence, compensation state, audit behavior, and reconciliation of existing rows. If the existing key cannot represent distinct teacher identities required by the acceptance cases, document the collision and scope the compatibility change around the affected records and index.

**Acceptance**

- One fixture across the four callers produces 2 morning sessions, 2 afternoon sessions, and 4 for a full day or both half-day records. Cover duplicate rows, blank lesson subject, same-name teachers, and a late arrival that seeds zero sessions.
- A writable report creates compensation rows and marks them persisted from the actual read-back through EF. A second run creates no duplicate rows. An already completed session retains its state.
- Viewer, administrative, historical-year, and closed-year report paths render with their existing visibility rules and perform zero compensation writes. An expected guard refusal counts as skipped. Exercise a genuine seed failure and cancellation separately.

[Staff attendance repair spec](../staff-attendance-repair/spec.md#2-توحيد-حساب-أثر-الغياب) · [Daily report orchestration](../../dotnet/src/Pencil2.Application/Staff/DailyReportService.cs) · [Compensation service](../../dotnet/src/Pencil2.Application/Staff/CompensationService.cs) · [EF compensation adapter](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfCompensationRepository.cs)

## 4. Centralize confirmed-correction matching · Candidate 02

Start with grade value and grade teacher corrections. Reuse the same canonical operation construction and exact-match routine for actor, cycle, historical data school year, capability, target, digest, and reason. Keep `AcademicWriteGuard` as the application gate. The stores and persistence plans should use the shared matching logic and continue checking confirmation validity where they do today, along with authorization, persisted effects, transaction completion, and audit integrity. Keep additional capabilities required by grade teacher corrections explicit.

Test a valid correction and refusal for a mismatched target, payload, reason, actor, year, cycle, or capability. Include a reused confirmation, a switch or sign-out after confirmation, and a direct adapter call with an absent or invalid confirmation. Assert the exact saved diff and audit record on success and that refused calls leave the original records intact. Extend the pattern to other correction types only after characterization establishes the same semantics. [Confirmation execution](../../dotnet/src/Pencil2.Application/Auth/CorrectionExecution.cs) · [Academic write guard](../../dotnet/src/Pencil2.Application/Auth/AcademicWriteGuard.cs) · [Persistence verification](../../dotnet/src/Pencil2.Infrastructure/Data/GradeTeacherCorrectionPlan.cs)

## 5. Carry assessment identity through NotesCC import · Candidate 03

1. Have validation carry canonical assessment code alongside the localized label in the grade diff. After commit-time revalidation, have the committer use the accepted code for the write and retain existing legacy suffix and undo identity behavior. If fresh validation changes the assessment targeted by a reviewed write, require a fresh preview before applying it. If compatibility requires a transitional label mapping, restrict it to known legacy producers and reject ambiguous or missing assessment identities.
2. Bind batching and preview to the same verified source. Prefer one parsed input that yields both workbook identity and staged content where the current batch limits permit. When a probe is needed for inactive groups, bind its result to a source fingerprint and recheck it before accepting the preview. On mismatch, invalidate the provisional routing and duplicate decisions and require a new review. A commit-time source check alone misses changes that occurred before the preview was staged.
3. Continue the broader typed per-kind input and UI decoupling work through the existing ADR delivery plan. Preserve the distinction between an import preview and an import attempt, and preserve token expiry, destination checks, commit-time validation, and undo. The focused change requires no durable storage of raw workbook contents.

**Acceptance**

- A display-label change cannot redirect or invalidate a write when the canonical assessment code is the same. Test unknown codes and an assessment change between the reviewed output and fresh validation.
- Change a workbook between probe and preview, then leave it stable until commit. Verify that the earlier destination and duplicate decisions cannot be reused. Separately verify the existing source-changed result when the workbook changes after preview.
- Cover mixed valid and invalid assessment cells, fresh database conflicts, stage expiry, and grade import undo. Keep the existing partial-cell behavior and audit identities.

[Import delivery plan](../import-boundary/plan.md) · [ADR-0001](../../docs/adr/0001-import-boundary-and-raw-row-provenance.md) · [Grades validator](../../dotnet/src/Pencil2.Application/ImportCenter/GradesValidator.cs) · [Grades committer](../../dotnet/src/Pencil2.Application/ImportCenter/GradesCommitter.cs)

## 6. Load roster rows and filter options together · Candidate 07

Return roster rows, derived levels, and initial filter options from one scoped application load. Keep the current shared filtering, sorting, and paging helpers for local interaction. Preserve 25 rows per page, stable order, cascading filter options, selection, and the full filtered list used for print and PDF. Make one roster read and one derived-level read per refresh. A filter, sort, or page change should use the loaded data. Preserve stale-load cancellation and explicit refresh after data or destination changes.

Test read counts on initial load and refresh, a page turn, text search, and a year or cycle change while a previous load is in flight. Print from a later page and assert that the document contains the full filtered set with the captured document school year. Confirm any other callers of `QueryAsync` before changing its behavior. [Application roster query](../../dotnet/src/Pencil2.Application/Students/StudentListQuery.cs) · [WPF roster behavior](../../dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs)

## Verification before handoff

Run the relevant filters before and after each change. Use disposable SQLite for persistence cases and synthetic workbooks for imports. Record the baseline revision, test outcomes, and any differences from the review baseline. Run the full solution suite once the selected changes are integrated.

```powershell
dotnet test dotnet/tests/Pencil2.Application.Tests/Pencil2.Application.Tests.csproj --filter 'FullyQualifiedName~ClassResultsCalculationServiceTests|FullyQualifiedName~ClassCouncilServiceTests|FullyQualifiedName~DailyReportServiceTests|FullyQualifiedName~CompensationServiceTests|FullyQualifiedName~StaffAttendanceServiceTests|FullyQualifiedName~ApplicationAuthorizationArchitectureTests|FullyQualifiedName~GradesCommitterTests|FullyQualifiedName~NotesCcGradeValidatorTests|FullyQualifiedName~ImportPipeline|FullyQualifiedName~GradeTeacherCorrectionTests|FullyQualifiedName~StudentListQueryTests'
dotnet test dotnet/tests/Pencil2.App.Tests/Pencil2.App.Tests.csproj --filter 'FullyQualifiedName~AppSessionTests|FullyQualifiedName~ShellViewModelTests|FullyQualifiedName~RuleYearActivationTests|FullyQualifiedName~ImportCenterViewModelTests|FullyQualifiedName~ProfileSnapshotPolicyTests|FullyQualifiedName~StudentsListViewModelTests'
dotnet test dotnet/tests/Pencil2.Infrastructure.Tests/Pencil2.Infrastructure.Tests.csproj --filter 'FullyQualifiedName~EfGradeStoreTests|FullyQualifiedName~GradeCorrectionIntegrationTests|FullyQualifiedName~GradeTeacherCorrectionIntegrationTests|FullyQualifiedName~StaffAttendanceAndCompensationIntegrationTests|FullyQualifiedName~StaffAttendanceMutationIntegrationTests|FullyQualifiedName~NotesCcReaderTests|FullyQualifiedName~NotesCcIdentityProbeTests'
dotnet test dotnet/Pencil2.sln
```

On a disposable desktop dataset, verify the Grades Results status at the old cutoff, cancel a delayed year switch with a page open, open the daily report in writable and read-only contexts, and print a roster spanning several pages. Record the deferred Save All decision alongside the completed profile scope work.
