# Ticket 07: correction foundation validation

## Status

**Partial, not ready to close.** The app has a confirmed historical student correction path, but the normal inter-year stage-transition regression remains unresolved and the generic contract has no non-student guard or EF effect adapters. Ticket 01 remains partial. No FET resolver, mapping, or timetable UI files were changed by this task.

## Current integration API

`AppSession` implements `ICorrectionSession`; `CorrectionComposition.AddCorrectionExecution` registers `CorrectionExecution`. A caller captures immutable inputs and its exact operation before the user-facing confirmation. For the implemented student path, the following is the shape used by `StudentEditorViewModel`:

```csharp
// fields is a fresh dictionary of immutable student values captured before the dialog.
var request = new StudentCorrectionRequest(id, year, fields, expectedUpdatedAt, string.Empty);
CorrectionOperation operation = StudentCommandService.CorrectionFor(request, actor.CycleCode);
using PendingCorrection pending = corrections.Prepare(operation);
ConfirmResult answer = await messages.ConfirmAsync(confirmationRequest, ct);
if (!answer.Confirmed || string.IsNullOrWhiteSpace(answer.Input))
    return;
using ConfirmedCorrection confirmed = pending.Confirm(answer.Input);
request = request with { Reason = answer.Input.Trim() };
var outcome = await confirmed.ExecuteAsync(
    token => commands.CorrectHistoricalStudentAsync(request, token), ct);
```

`confirmationRequest` must visibly identify the record/year/cycle, warn about the consequences, and require a reason. `Prepare` checks that the selected year is historical and equals the session destination, checks `YearReopen` plus the operation capability, and captures actor, login and destination generations. Confirmation and execution are one-shot; disposal, failure, cancellation, changed identity, role, cycle, year or generation invalidate use. The student command recomputes the operation and digest from captured inputs and expected timestamp before writing. The app displays the real warning/reason dialog; these objects do not prove a physical human click and are not an in-process security boundary.

The contract currently carries student-specific `RelatedSection` and `SectionSpecified` fields. `AcademicWriteGuard` and `ClosedYearBackstop` deliberately recognize **only** `student.update`/`StudentsWrite`; the latter admits only the target student and its necessary section/level creation or restoration. Other callers must not assume that merely preparing a new operation enables writes. Ticket 05 must add exact operation descriptors, mutation-input capture, corresponding guard checks, EF effect policies and audit tests for each actual caller. Preserve the lifecycle above while evolving the student-specific target shape as needed; it is not a general permission framework.

## Remaining caller inventory

| Area | Entry points to adapt | Required scope work |
|---|---|---|
| Grades | `GradeService.SaveAsync`, `SaveManyWithResultsAsync`, `DeleteAsync`, `ReassignTeacherAsync` | Bind exact grade IDs or reviewed batch and expected values; include actual grade capability and any related assignment effects. |
| Absences | `AbsenceService.SaveOneAsync`, `SaveBulkAsync`, `SaveDailyAbsencesAsync`, `ReplaceByYearAsync`, deletes; `CorrespondenceService.SaveAsync` and `MarkPrintedAsync` | Bind exact student/day/records and batch, including generated related rows, with the appropriate capability. |
| Teachers | `TeacherService` writes; `AffiliationService` manual/import writes; `AssignmentReviewService.ReviewAsync` and `ResolveGradesAsync` | Bind actual teacher, affiliation/assignment and affected grade rows; authorize every source and destination cycle, including deactivated ministry rows. |
| Rules | `StageRulesViewModel.SaveEditAsync` and `IReferenceDataService.UpsertCustomCoefficientAsync`, `UpsertCustomExamCountAsync`, `UpsertCustomWeightAsync` | Bind rule-set and row IDs and old/new owner year. The backstop checks both original and current `RuleSetId` for all three indirect row types, but no historical rule correction adapter exists. |
| Import | `ImportPipeline.CommitAsync`; `StudentsCommitter`, `GradesCommitter`, `AbsencesCommitter`, `StudentStatusValidator`, `PprTeachersCommitter`, `FetTimetableCommitter` | Bind immutable reviewed destination, batch, affected rows, actual capabilities and known dependent effects; audit and transaction boundaries must cover the entire commit. |
| Mapping | `FetSectionMappingService.SaveAsync`, `FetSubjectMappingService.SaveAsync`, `FetTeacherMappingService.SaveAsync` | Coordinate with the concurrent owner; bind the reviewed mapping and every actual historical effect, not a whole-year grant. |
| Timetable | `TimetableSaveService.SaveAsync`, `TimetableWorkspace.SaveAsync`, `GradeReassignmentSaveParticipant.ExecuteAsync` | Bind reviewed timetable and reassignment set, year/cycle, capability and all committed effects. |

## Rollover blocker

`StageTransitionService.Apply` currently guards both `FromYear` and `ToYear`, so a prior-year source is refused even when the current-year destination is legitimate. `AppComposition` registers `IStageTransitionRepository` as an unavailable port; there is no real implementation here to inspect for actual writes, idempotency, cross-cycle checks or atomic audit. The interface comment describes a new destination row, but is not evidence that a specific implementation is read-only on the source. No blanket guard exemption, fake audit, or purported rollover implementation was added. Implement the real repository and its exact transactional effects first, then authorize the narrow transition and prove it with a migrated database and audit/rollback tests.

## Evidence and limits

- Fixed-clock migrated SQLite tests cover student correction, current-year ordinary update, wrong operation/target/capability, one-shot/disposal, session generation changes, cancellation, unrelated effects, related section/level creation, audit content and rollback. Twelve cases cover original/current and tracked/untracked owners for coefficient, exam-count and weight rule rows. Affiliation persistence tests cover full-access and restricted cross-cycle behavior including omitted ministry rows.
- Fixed-clock application tests cover guard, student refusal, assignment review, stage transition refusal and current-year intra-year call through a fake repository, and service authorization. That fake does **not** prove a real transition or rollover.
- App tests use production DI, a fixed clock, a migrated temporary database, the real editor command and session, and a dialog test double: confirmation saves captured rather than later edits; cancellation and logout/relogin do not save.
- The final targeted runs used `--no-restore -m:1` and `-p:CustomAfterMicrosoftCommonTargets=C:\Users\cheka\.copilot\session-state\b2b6a038-c8fc-4bf0-8346-946800e5158e\files\isolated-fet.targets`. This session-only override excludes the concurrent FET section resolver/mapping and substitutes the read-only baseline FET committer; these are **not** full integration evidence:
  - `dotnet test dotnet\tests\Pencil2.Infrastructure.Tests\Pencil2.Infrastructure.Tests.csproj` with filter `FullyQualifiedName~HistoricalCorrectionTests|FullyQualifiedName~TeacherPersistenceTests`: **36 passed**.
  - `dotnet test dotnet\tests\Pencil2.Application.Tests\Pencil2.Application.Tests.csproj` with filter `FullyQualifiedName~AcademicWriteGuardTests|FullyQualifiedName~StudentCommandServiceClosedYearTests|FullyQualifiedName~AssignmentReviewServiceTests|FullyQualifiedName~StageTransitionServiceClosedYearTests|FullyQualifiedName~WriteServiceAuthorizationTests`: **50 passed**.
  - `dotnet test dotnet\tests\Pencil2.App.Tests\Pencil2.App.Tests.csproj` with filter `FullyQualifiedName~StudentCorrectionUiTests`: **3 passed**.
- A normal incremental App build returned success, but a clean `-t:Rebuild` failed in concurrent `FetSectionMappingService.cs` at lines 50 and 61: missing `ISchoolYearProvider`. The concurrent owner/parent must integrate and rerun clean builds without the override.
- Session validity is checked before execution, at guard/backstop/audit, and immediately before owned or unit-of-work transaction commits. These checks are not a lock shared with session changes; a concurrent change racing after the final check and during commit is not proven impossible. This and other non-student module adapters remain integration work.
- No packages were installed, no actual user database was accessed, and baseline copies were not edited.
