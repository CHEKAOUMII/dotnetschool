# Pencil2 .NET refactor

## 1. Analysis report

I scanned all 16 projects in the solution with the compiler, .NET code-style diagnostics and targeted searches. I reviewed the affected code paths and their callers. This was a solution-wide scan with focused manual review. There was no line-by-line audit of every file.

The WPF client targets .NET 10 and calls the server over HTTPS. The backend uses EF Core with the Npgsql PostgreSQL provider 10.0.4. The build produced no CS0618 warnings. The source scan found no uses of ArrayList, Hashtable, WebClient or BinaryFormatter. The PostgreSQL SQL fragments reviewed used fixed SQL or identifiers and bound values. No schema, package, connection, layout or deployment changes were made.

### Verification

- Both the solution and canonical desktop builds succeeded with zero warnings and zero errors. Server mode remains enabled.
- The full solution run reported **7,635 passed, 73 skipped, 1 failed**. The only failure, `InfrastructureHasNoUnapprovedRawSqlCalls`, also occurred before the refactor on the unchanged absence repository. The earlier test-delay failure is resolved. I stopped the two remaining pre-refactor test hosts before rebuilding and ran all six test projects to completion on the rebuilt binaries.
- The PostgreSQL 19 acceptance connection was unset. The server suite reported 73 skips, and some infrastructure tests return early without a fixture. No live PostgreSQL performance, lock timing or deployment verification was performed.
- After removing four more unused bindings in tests, all 2,846 application tests and 87 focused desktop tests passed on fresh builds. These reruns are excluded from the solution totals.
- Separate temporary comparison checks matched complete serialized output for 2,400 timetable reports and matched 3,000 in-memory roster assemblies. Cases included missing activities, duplicate IDs, subgroup selection, different casing, missing levels and pupil-only sections. Npgsql SQL generation confirmed that both teacher archive queries selected only ID, PPR and archive timestamp, with parameterized filters and the soft-delete condition.
- The final style scan reported 41 IDE0060 parameter suggestions, down from 47. Four remain in production code and 37 in tests. The selected unused-assignment, unused-member, unused-import and unreachable-code checks returned no further diagnostics. This does not establish that every public or dynamically accessed member is used.


| File | Finding |
| --- | --- |
| [AbsencesCommitterTests.cs](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesCommitterTests.cs) | The captured commit result was never inspected. |
| [ImportPipelineBatchIntegrationTests.cs](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportPipelineBatchIntegrationTests.cs) | The no-op assertion only used the completion in a returned pair. |
| [TimetableValidatorTests.cs](../../dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableValidatorTests.cs) | The purity test stored a validation result that it never inspected. |
| [ImportCenterPilotQueueTests.cs](../../dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterPilotQueueTests.cs) | One queue-close test only used the view model from its fixture. |
| [PdfPreviewView.xaml.cs](../../dotnet/src/Pencil2.App/Common/Documents/PdfPreviewView.xaml.cs) | No code, XAML, event, serializer or reflection reference used the internal retained-document accessor. |
| [TimetableIssuePresentation.cs](../../dotnet/src/Pencil2.App/Timetable/TimetableIssuePresentation.cs) | The report counted each category separately and repeated resource matching for both activities. |
| [AffiliationCorrectionPlan.cs](../../dotnet/src/Pencil2.Infrastructure/Data/AffiliationCorrectionPlan.cs) | The internal creation assertion had no caller. Modification and deletion assertions have callers. |
| [Pencil2DbContext.cs](../../dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs) | The FET-specific view of the correction list had no callers. Other views are used during rule publication. |
| [EfTeacherImportStore.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherImportStore.cs) | Import duplicated archive checks and fetched entire teacher records. |
| [EfTeacherRepository.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRepository.cs) | Manual writes repeated the same archive checks as imports. |
| [EfTeacherRosterQuery.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRosterQuery.cs) | Every section scanned the complete list again to find its level. Counts were copied from an intermediate list. |
| [TeacherArchiveCheck.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/TeacherArchiveCheck.cs) | Both write paths need the same archive identity and timestamp. |
| [TeacherPprConstraint.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/TeacherPprConstraint.cs) | An internal class exposed an unused blocking save wrapper. |
| [ImportCenterEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/ImportCenterEndpoints.cs) | The private Massar page check awaited no work. |
| [StaffAttendanceAndTeachersEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/StaffAttendanceAndTeachersEndpoints.cs) | Two page checks repeated authentication and cycle validation. Two list handlers repeated the same query. |
| [StudentRegisterEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/StudentRegisterEndpoints.cs) | Two GET handlers accepted an unused framework-provided HTTP context. |
| [TimetableAndImportExtrasEndpoints.cs](../../dotnet/src/Pencil2.Server/Endpoints/TimetableAndImportExtrasEndpoints.cs) | The private import permission check had no asynchronous operations. |
| [TimetableReferenceAlignmentTests.cs](../../dotnet/tests/Pencil2.App.Tests/Timetable/TimetableReferenceAlignmentTests.cs) | Resource matching needed coverage across both activities and duplicate IDs. |
| [RosterArchiveAndLetterCorrectionTests.cs](../../dotnet/tests/Pencil2.Infrastructure.Tests/Students/RosterArchiveAndLetterCorrectionTests.cs) | The existing archive test checked manual insertion only for the teacher conflict. |
| [MonitoringInsightsIntegrationTests.cs](../../dotnet/tests/Pencil2.Server.Tests/MonitoringInsightsIntegrationTests.cs) | A literal sleep in the lock probe failed the baseline test-delay rule. |

## 2. Refactored code

[Full final contents of every changed file](Full-source.md) · [Patch for this pass only](Refactor.patch)

## 3. Change log

Physical line counts use the files immediately before this pass, including pre-existing edits. Production code went from 4,985 to 4,873 lines. Including tests, the total went from 9,014 to 8,950 lines.

- **AbsencesCommitterTests.cs** (751 → 751) — Kept the awaited commit and all assertions on recorded writes.
- **ImportPipelineBatchIntegrationTests.cs** (908 → 908) — Discarded the unused batch ID and kept the single-item assertion.
- **TimetableValidatorTests.cs** (516 → 516) — Kept validation and every mutation assertion without storing an unused result.
- **ImportCenterPilotQueueTests.cs** (1015 → 1015) — Discarded the unused gateway binding and retained fixture creation and disposal.
- **PdfPreviewView.xaml.cs** (547 → 546) — Removed the accessor. The backing PDF, its lifetime and all preview events stay intact.
- **TimetableIssuePresentation.cs** (416 → 361) — Counted each list in one pass, shared activity matching and normalized the selected resource once. Preserved display text and order.
- **AffiliationCorrectionPlan.cs** (867 → 859) — Removed only the unused creation assertion. Kept the plan validation and audit pipeline.
- **Pencil2DbContext.cs** (528 → 504) — Removed the unused view and simplified the internal typed list wrapper. EF mappings and the shared plan list are unchanged.
- **EfTeacherImportStore.cs** (224 → 210) — Reused the archive projections with asynchronous queries and the existing cancellation token.
- **EfTeacherRepository.cs** (145 → 123) — Reused the projections. Preserved the synchronous interface and the asynchronous year-lock save pipeline.
- **EfTeacherRosterQuery.cs** (62 → 80) — Indexed the first level per section with ordinal case-insensitive matching. Materialized grouped counts directly into a dictionary and kept pupil-only sections, empty sections and final sort order.
- **TeacherArchiveCheck.cs** (0 → 36) — Added one internal EF projection for ID, PPR and archive time. Preserved blank-PPR handling, trimming, self-exclusion and the existing exception.
- **TeacherPprConstraint.cs** (72 → 65) — Removed that wrapper and retained the called async save method and concurrency translation.
- **ImportCenterEndpoints.cs** (443 → 440) — Made the check synchronous and retained the fallback page permission.
- **StaffAttendanceAndTeachersEndpoints.cs** (795 → 767) — Reused the existing active-context check and shared one list implementation while retaining both route handlers and their permission checks.
- **StudentRegisterEndpoints.cs** (366 → 364) — Removed those parameters. Request fields, cancellation and route registrations are unchanged.
- **TimetableAndImportExtrasEndpoints.cs** (520 → 518) — Removed its task wrapper and unused token. Repository and transaction calls still receive cancellation.
- **TimetableReferenceAlignmentTests.cs** (344 → 378) — Added seven cases covering teacher, room, section, subgroup and blank selection, with count and order assertions.
- **RosterArchiveAndLetterCorrectionTests.cs** (385 → 398) — Compared manual and import rejection details, including padded PPR values, and exercised both update paths with a blank PPR.
- **MonitoringInsightsIntegrationTests.cs** (110 → 111) — Used the existing periodic polling pattern with a 50 ms interval, 40 attempts and the existing cancellation deadline. No assertion or allowlist was relaxed.

## 4. Needs confirmation

- The [absence repository](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfAbsenceRepository.cs#L1170) issues a parameterized advisory-lock SELECT. The raw-SQL policy test reports it. Confirm how to document or approve this read-only lock operation. Changing the order or transaction can break concurrent attendance imports. Moving the command outside EF would also change request metrics.
- The teacher repository and its desktop adapter implement a synchronous interface. Converting these calls requires a coordinated contract and caller change. Desktop exit also waits for logout and host shutdown in a defined order. A change to that sequence needs explicit timing and failure requirements.
- The [release guide](../../dotnet/release/README.md#L29) documents a backup restore switch. The [startup recovery helper](../../dotnet/src/Pencil2.App/Startup/StartupRecovery.cs) has no application entry point in this checkout. Confirm whether to retire it or restore the workflow separately.
- Runtime searches cannot rule out external callers for public APIs. Retained public parameters, test-used services, generated observable properties, WPF handlers and schema mappings. Several test doubles also accept parameters for interface compatibility. The rule-package catalog parameter preserves the exception parameter name via nameof.

## 5. Suggestions

- The [student roster index](../../dotnet/src/Pencil2.Infrastructure/Data/LookupIndexConfigurations.cs#L24) already covers school year, cycle and section. The [partial teacher index](../../dotnet/src/Pencil2.Infrastructure/Data/TeacherEntityConfiguration.cs#L57) covers PPR and school year for live rows. Check representative PostgreSQL execution plans on synthetic staging data before adding indexes. No missing index was established.
- Measure repeated teacher reads during scope checks before combining them. A second read may observe a concurrent change, so reusing the first entity needs a consistency decision.
- Run the PostgreSQL 19 acceptance suite with a disposable synthetic database before rollout. Rebuild and redeploy Pencil2.Server at https://nibras.flashhub.net/ to activate the backend changes. The local canonical desktop build has been refreshed.
