# School-year and cycle source-of-truth audit

Date: 2026-11-03. Scope: current working tree, including pre-existing changes.
Status: all three delegated investigations reviewed against source. Findings and
the proposed implementation order incorporate the owner's latest clarification.
Production code and tests have not been changed for this audit. Findings below
come from static source inspection; no tests have been run for this audit.

## Accepted product decisions

The owner confirmed these decisions on 2026-11-03:

1. The current school year is determined automatically by the date: 1 August
   through 31 July, inclusive. Example: 01/08/2026–31/07/2027 is `2026/2027`.
2. A new session starts in the current school year. Manual changes to the session's
   working/browsing year, including returning to a previous year, use the top bar.
   This applies to all roles. Settings must not change the selected session year.
3. Printed/exported documents show the school year of their displayed/exported data.

The latest clarification supersedes the earlier assumption that an institution
default year would be manually maintained through settings. Stored identity and
generic-setting year values below describe existing code/compatibility data,
not a second authority for the target current school year.

Definitions live in [GLOSSARY.md](../../GLOSSARY.md).
These are target semantics; the current implementation differs as recorded below.

## Verified ownership and paths

| Concern | Current implementation | Evidence |
| --- | --- | --- |
| Session year, cycle, and actor | `AppSession` implements `ISchoolYearProvider`, `ICycleProvider`, and `IActorProvider`. DI maps all three to the same singleton. | [Session.cs](../../dotnet/src/Pencil2.App/Services/Session.cs), [AppComposition.cs](../../dotnet/src/Pencil2.App/Services/AppComposition.cs) |
| Top-bar / import destination switch | `ShellViewModel.SwitchDestinationAsync` checks whether navigation can leave, then changes providers, reloads options, and asks to refresh the current page. The same-page navigation shortcut described below can skip activation. | [ShellViewModel.cs](../../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs) |
| Session-year mutation | `ISchoolYearProvider.SetActiveAsync` validates and updates memory, persists to school identity for `admin`, refreshes the calendar, awaits activation handlers, and raises `ActiveYearChanged`. | [Session.cs](../../dotnet/src/Pencil2.App/Services/Session.cs) |
| Session-year read | `ISchoolYearProvider.GetActiveAsync` also reads school identity. A changed valid stored year can replace the in-memory selection during this read; this branch does not raise `ActiveYearChanged`. | [Session.cs](../../dotnet/src/Pencil2.App/Services/Session.cs) |
| Settings save | `SchoolIdentityViewModel.SaveAsync` persists school identity and then calls `ISchoolYearProvider.SetActiveAsync`. | [SchoolIdentityViewModel.cs](../../dotnet/src/Pencil2.App/Settings/SchoolIdentityViewModel.cs) |
| Sign-in year resolution | `InitializeAfterLoginAsync` reads school identity and resolves a session year using the calendar or fallback. For `admin`, a differing resolved year is saved back to school identity. | [Session.cs](../../dotnet/src/Pencil2.App/Services/Session.cs), [SchoolYearStateEvaluator.cs](../../dotnet/src/Pencil2.Domain/Calendar/SchoolYearStateEvaluator.cs) |
| Student-list / student-profile print year | The print builders accept the year in their request and render that year. The end-to-end relationship between the request and its data remains part of the consumer audit. | [StudentListPrintService.cs](../../dotnet/src/Pencil2.App/Students/StudentListPrintService.cs), [StudentProfilePrintService.cs](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs) |

## Confirmed mismatch with the accepted target

An administrator can browse a historical year through the top bar and thereby
overwrite the saved institution year. The path is the shell switch to
`ISchoolYearProvider.SetActiveAsync`, followed by its `admin` persistence branch.
This directly conflicts with the owner's session-only selection decision.

The old behavior is deliberate and tested: `AppSessionTests` includes
`SetActiveSchoolYearValidatesAndPersists` and
`NonAdminSetActiveSchoolYearChangesSessionYearWithoutPersistingToStore`.
Those expectations must be revised when implementation begins; a passing old
test suite alone will not prove compliance with the new decision.

Evidence: [Session.cs](../../dotnet/src/Pencil2.App/Services/Session.cs),
[AppSessionTests.cs](../../dotnet/tests/Pencil2.App.Tests/AppSessionTests.cs).

## Persistence inventory reviewed after delegated investigation

### Distinct authorities

| Value | Actual store / accessor | Interpretation |
| --- | --- | --- |
| Selected session year | `AppSession._activeSchoolYear`, exposed through `ISchoolYearProvider` | Mutable session selection; currently coupled to saved identity on reads and administrator switches. |
| Stored institution year | `school_identity`, key `school_year`, through `ISchoolIdentityStore` | Existing coupling/compatibility data. The target current year is date-derived, and this value must not override a manual session selection. |
| Calendar lifecycle | `school_years`, through `ISchoolCalendar.Snapshot` | Preparing/Active/Closed/Reopened state; distinct from the user's selected year. |
| Record year | A record's `SchoolYear` and year-scoped query parameters | Academic data identity; browsing a different year must not relabel existing records. |
| Legacy generic settings | `settings`, keys `currentSchoolYear` and `schoolYear` | Separate compatibility storage; no production callers of the dedicated year getter/setter were found. |

`EfSchoolIdentityStore` reads and writes the school-identity key/value map;
`EfSettingsStore` reads and writes the separate generic-settings table.
`SchoolCalendar.RefreshAsync` may persist natural closure and expiry of reopen
windows. These lifecycle writes are distinct from choosing the current/session
year; the latest clarification does not itself change the existing write-lock or
reopen policy.

Evidence: [EfIdentityStores.cs](../../dotnet/src/Pencil2.Infrastructure/Repositories/EfIdentityStores.cs)
(`EfSettingsStore` at line 19; `EfSchoolIdentityStore` at line 55),
[SchoolCalendar.cs](../../dotnet/src/Pencil2.Infrastructure/Data/SchoolCalendar.cs),
[SettingsMinStores.cs](../../dotnet/src/Pencil2.Application/SettingsMin/SettingsMinStores.cs).

### Read-time session mutation

`Session.cs:203` starts the year getter. At lines 225–243 it detects an identity
store change and can adopt the stored year into `_activeSchoolYear`. That branch
does not invoke the activation handlers or `ActiveYearChanged`.

This is a confirmed side effect of a read. A caller can consequently observe a
different year while consumers waiting for a change notification remain unaware.
It does not establish that a second concurrent user or background sync exists;
the behavior can be examined through a changed store in the existing session tests.
The latest clarification settles the settings question: a settings save must not
change the current session selection.

### Secondary effect on grading-rule provisioning

`StartupCoordinator.ResolveProvisionModeAsync` (`StartupCoordinator.cs:318`)
compares the requested year with `SchoolIdentity.SchoolYear`. A match selects
`RuleProvisionMode.CreateOrSync`; a different year selects `CreateOnly`.
The year activation work calls the provisioning path.

Therefore, persisting a historical selection also changes which year is eligible
for sync mode. Actual changes still depend on the provisioner's seed/version and
other protections; this audit does not claim that historical rules always change.
The implementation must preserve the distinction between browsing a historical
year and maintaining current-year rules. The current date-derived year must
replace the saved-identity comparison as the proposed authority for this policy;
verify rule-set ownership/version protections before changing provisioning.

Evidence: [StartupCoordinator.cs](../../dotnet/src/Pencil2.App/Startup/StartupCoordinator.cs).

### Compatibility declarations and migration paths

- `SettingsMinService.SetSchoolYearAsync` writes `settings.currentSchoolYear`.
  Its only call sites found under `dotnet/src` and `dotnet/tests` are authorization
  tests. `GetCurrentSchoolYearAsync` has no callers in those directories. These
  declarations are not evidence of a second live UI source.
- `Dashboard.SchoolYearService`, `ISchoolYearService`, and `SchoolYearEntry` have
  no references outside their own file in the source/test search and no DI
  registration was found. Treat them as unused internal code, subject to a
  separate removal/compatibility check rather than part of the first fix.
- `ImportTables.OrderedTables` includes both `school_identity` and `settings`.
  Database migration/import remains a separate data-restoration path. Deriving the
  current year from the date is not a reason to silently discard imported
  identity or compatibility data.

Evidence: [SettingsMinStores.cs](../../dotnet/src/Pencil2.Application/SettingsMin/SettingsMinStores.cs),
[SchoolYearService.cs](../../dotnet/src/Pencil2.App/Dashboard/SchoolYearService.cs),
[ImportTables.cs](../../dotnet/src/Pencil2.Infrastructure/Importer/ImportTables.cs),
[WriteServiceAuthorizationTests.cs](../../dotnet/tests/Pencil2.Application.Tests/Authorization/WriteServiceAuthorizationTests.cs).

### Print payload checked at the shared builder

`PrintPreviewService.BuildReportData` starts with `request.SchoolYear` for both
the `schoolYear` field and `ReportData.SchoolYear`; identity supplies institution
details. `ExtraFields`, however, can overwrite dictionary fields, including
`schoolYear`, so caller inspection is still required. This verifies the builder's
initial choice, not every final rendered report or every caller's data/year pairing.

Evidence: [PrintPreviewService.cs](../../dotnet/src/Pencil2.App/Common/PrintPreviewService.cs).

### Existing assertions to revise or retain

- Revise administrator persistence assertions in `AppSessionTests`, including
  saved-year precedence and sign-in fallback/rollover persistence that conflict
  with the automatic-current-year/session-only-selection decisions.
- Revise `SchoolIdentityViewModelTests.AdminSaveUpdatesIdentityStoreAndSchoolYearProvider`:
  saving identity must no longer select a different session year.
- Retain dirty-switch cancellation, activation-handler ordering, and historical
  rule-provisioning protection. Existing race tests cover an in-flight store read
  versus a session switch; they do not establish the desired new stable-read contract.

Evidence: [AppSessionTests.cs](../../dotnet/tests/Pencil2.App.Tests/AppSessionTests.cs),
[SchoolIdentityViewModelTests.cs](../../dotnet/tests/Pencil2.App.Tests/Settings/SchoolIdentityViewModelTests.cs).

## Cycle, import, and timetable paths reviewed

### Ownership and legitimate snapshots

| Concern | Source / owner | Consumer or mutation path |
| --- | --- | --- |
| Canonical cycle identifiers | `CycleCodes` in Domain | Known-code checks and education-placement inference. |
| Selected session cycle | `AppSession._active`, exposed by `ICycleProvider` and `IActorProvider.Current` | The shell switches it after the leave guard; `SetActiveAsync` rejects cycles outside the session's allowed list. |
| Source-file year/cycle | Reader metadata and placement classifiers | Import preflight compares the file's identity with the selected destination. It does not make the file's metadata the session owner. |
| Preview destination | `ImportContext` retained in an `ImportStage` | Preview binds actor user ID/cycle through `BindContext`; the token retains the reviewed destination and rows. |
| Timetable draft destination | `TimetableWorkspace.SchoolYear` and `CycleCode` | One shared workspace keyed to a year/cycle, retaining baseline, draft, revision, and generation. It is an operation-specific context, not a replacement session owner. |

Evidence: [CycleCodes.cs](../../dotnet/src/Pencil2.Domain/Grading/CycleCodes.cs),
[Session.cs](../../dotnet/src/Pencil2.App/Services/Session.cs),
[EducationCycles.cs](../../dotnet/src/Pencil2.Application/Levels/EducationCycles.cs),
[ImportStageStore.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs),
[TimetableWorkspaceSession.cs](../../dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs).

### Cycle-switch path

`ShellViewModel.SwitchDestinationAsync` reads the selected year/cycle, calls
`NavigationService.CanLeaveAsync`, then changes the providers and refreshes the
current page. `ICycleProvider` has no change event; current-page refresh is the
existing notification mechanism for that switch. An event should not be added
merely for symmetry. The reviewed consumer paths primarily use page activation;
require evidence of a long-lived consumer that cannot rely on that mechanism
before expanding the notification contract.

Evidence: [ShellViewModel.cs](../../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs),
[SessionContracts.cs](../../dotnet/src/Pencil2.App/Common/Session/SessionContracts.cs),
[Navigation.cs](../../dotnet/src/Pencil2.App/Navigation/Navigation.cs).

### Import destination and one-click correction

1. Preview calls `ImportPipeline.BindContext` (`ImportPipeline.cs:607`), which
   rejects an explicitly different actor cycle or user ID and fills those values
   from the authenticated actor. The destination year remains an explicit input.
2. Preflight compares source metadata with that destination. NotesCC has its own
   identity checks and can suggest a year/cycle switch. PPR/FET year mismatches
   are advisory under the existing policy; they are not reasons to automatically
   overwrite the selected session year.
3. `ImportCenterViewModel.SwitchDestinationAsync` puts the selected files in the
   resume slot and asks the shell to switch. It clears that hand-off when the
   switch fails/cancels; the replacement page resumes preview under its context.

Evidence: [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs),
[ImportPreflight.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPreflight.cs),
[ImportCenterViewModel.cs](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs).

### Commit-time contract to clarify and verify

`CommitAsync(ImportStageToken, ...)` checks the current actor's import capability,
claims the stage, checks closure of the staged year, checks source integrity, and
reruns the validator with the staged context. Unlike preview, this token overload
does not call `BindContext` again to compare the staged actor/cycle with the live
actor/cycle. The other overload that accepts rows/context does bind context.

This is a confirmed contract asymmetry, not a demonstrated ordinary-UI
cross-destination write. Shell switches normally replace the page and no normal
UI route for recovering its previous token has been established by this audit.
Stages themselves remain registered until used/discarded/expired. Some downstream
services, such as `AbsenceService`, resolve the current actor cycle while their
validator receives the staged context, so a retained-token call deserves a focused
check. Decide explicitly whether a context switch invalidates a pending preview
or whether an authorized commit may finish against its original destination.
In either case, avoid silently retargeting the preview's rows to a new destination.

Evidence: [ImportPipeline.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportPipeline.cs),
[ImportStageStore.cs](../../dotnet/src/Pencil2.Application/ImportCenter/ImportStageStore.cs),
[AbsencesCommitter.cs](../../dotnet/src/Pencil2.Application/ImportCenter/Absences/AbsencesCommitter.cs),
[AbsenceService.cs](../../dotnet/src/Pencil2.Application/Absences/AbsenceService.cs).

### Timetable draft protection and outputs

`TimetableWorkspaceSession.EnsureDestinationCanChange` refuses a different
year/cycle while the current draft is dirty. The navigation leave guard offers
Save/Discard/Stay; failed saves and Stay block the switch, while Discard restores
the baseline. Internal timetable navigation shares the current workspace.

`TimetableSaveService` keeps the request's destination, checks capability and
cycle rules, checks the year guard, and reloads rows inside the transaction to
check revision/generation and other-cycle occupancy. FET commit notifies the
workspace of external modification: a clean matching workspace is reset; a dirty
matching draft is retained for stale-save protection; another cycle of the same
year triggers an occupancy refresh.

Timetable print builders display the request year. CSV/JSON change-report exports
take the year/cycle directly from the workspace. This is the desired separation
  of document context from the current automatic year. The UI print-request
construction uses the workspace year/cycle; the navigation activation defect
below can still leave that workspace on the previous destination.

Evidence: [TimetableWorkspaceSession.cs](../../dotnet/src/Pencil2.Application/Timetable/TimetableWorkspaceSession.cs),
[TimetableSaveService.cs](../../dotnet/src/Pencil2.Application/Timetable/TimetableSaveService.cs),
[FetTimetableCommitter.cs](../../dotnet/src/Pencil2.Application/ImportCenter/Fet/FetTimetableCommitter.cs),
[TimetableOutputService.cs](../../dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs),
[TimetablePrintDocumentBuilder.cs](../../dotnet/src/Pencil2.App/Timetable/Output/TimetablePrintDocumentBuilder.cs).

Existing coverage includes
`CrossCycleCompetingSavesRevalidateOccupancyInTransactionAndRejectDoubleBooking`
in [TimetableSaveServiceIntegrationTests.cs](../../dotnet/tests/Pencil2.Infrastructure.Tests/Data/TimetableSaveServiceIntegrationTests.cs), line 29.
It covers rejection against another cycle's stored booking; this is not proof of
every simultaneous multi-connection race. The inspected
[ImportStageTokenTests.cs](../../dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportStageTokenTests.cs)
cover expiry, repeat commit, source changes, cancellation, and fresh validation;
a search of that file found no actor/cycle-switch scenario.

## UI consumer and output inventory reviewed

The normal shell refresh creates and activates a replacement page, except for
the same-page `INavigationTarget` branch described below. A page-local year is
not automatically a second authority: it can describe its loaded data or draft.
Editable scope controls and missing context activation are the relevant defects.

| Feature group | Source and local scope | Refresh / output finding |
| --- | --- | --- |
| Dashboard | Both session providers; local display values. | Activation reads year/cycle and queries the selected context. [Source](../../dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs). |
| Students list and card | List resolves `ISchoolYearProvider` when its local year is empty; query service resolves actor cycle. A card is built for the selected student/year. | List print passes its local data year in `StudentListPrintRequest`. [List](../../dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs), [card](../../dotnet/src/Pencil2.App/Students/StudentCardViewModel.cs). |
| Student status / movements / files | Local `SchoolYear` starts empty, with no session-year provider or page activation contract. | Each has a manual year TextBox; queries/actions use that value. These pages need context binding. [Status](../../dotnet/src/Pencil2.App/Students/StudentsStatusViewModel.cs), [movements](../../dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs), [files](../../dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs). |
| Student editor | `BeginNew(year)` and the editable record's year are local to the editor; the page has no session-year provider. | Its own year TextBox needs review under the top-bar-only rule. Preserve existing-record identity/correction semantics rather than automatically relabeling an enrollment. [Source](../../dotnet/src/Pencil2.App/Students/StudentEditorViewModel.cs), [view](../../dotnet/src/Pencil2.App/Students/Views/StudentEditorView.xaml). |
| Student profile | Activation reads session year; queries bind actor cycle. A navigation parameter identifies the student. | Same-page navigation can skip activation. Printing passes `Profile` and local `SchoolYear`; reactivation must keep them consistent. [Source](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs). |
| Grade sheets / results | Local filters, no session-year provider or page activation contract. Results initializes cycle to `CycleCodes.Qualifiant`. | Editable year/cycle TextBoxes can diverge from the header. These are registered pages and need session binding; services' own cycle guards must remain. [Source](../../dotnet/src/Pencil2.App/Grades/GradesViewModels.cs), [sheets view](../../dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml), [results view](../../dotnet/src/Pencil2.App/Grades/Views/GradesResultsView.xaml). |
| Absence list / analytics / correspondence | Providers seed local year on activation; application services resolve actor cycle. | Their views still expose manual year TextBoxes. Provider injection therefore does not by itself enforce top-bar-only scope selection. [List](../../dotnet/src/Pencil2.App/Absences/AbsencesViewModel.cs), [analytics](../../dotnet/src/Pencil2.App/Absences/AbsenceAnalyticsViewModel.cs), [correspondence](../../dotnet/src/Pencil2.App/Correspondence/CorrespondenceViewModel.cs). |
| Daily / weekly absence | Session-year provider; cycle supplied through the page factory's cycle argument. | Activation resolves context; daily writes carry the selected year. [Daily](../../dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs), [weekly](../../dotnet/src/Pencil2.App/Absences/AbsenceWeeklyViewModel.cs). |
| Compensation / inspectors / staff attendance / performance | View models resolve the year provider; Application services share `AppSession` through `StaffSchoolYearAdapter`. | Page activation/load resolves local year. Compensation/performance print requests use that local year. [Compensation](../../dotnet/src/Pencil2.App/Staff/CompensationViewModel.cs), [inspectors](../../dotnet/src/Pencil2.App/Staff/InspectorsViewModel.cs), [attendance](../../dotnet/src/Pencil2.App/Staff/StaffAttendanceViewModel.cs), [performance](../../dotnet/src/Pencil2.App/Staff/PerformanceViewModel.cs). |
| Teachers | Session-year provider plus `ActiveYearChanged` subscription. | Both the change handler and shell page replacement can request a reload. Disposal/cancellation limits old work; inspect before changing this mechanism. Print request uses the page's year. [Source](../../dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs). |
| Staff daily report | Application service resolves year through the shared provider adapter. | Print builder reads `request.Report.SchoolYear`, keeping year with report data. [View model](../../dotnet/src/Pencil2.App/Staff/DailyReportViewModel.cs), [print builder](../../dotnet/src/Pencil2.App/Staff/DailyReportPrintService.cs). |
| Stage rules | Both session providers. | Activation resolves the year/cycle for rule reads and editing. [Source](../../dotnet/src/Pencil2.App/StageRules/StageRulesViewModel.cs). |
| Timetable / redistribution | Shared workspace retains its own destination; timetable activation loads from the session providers. | Main timetable has the same-page navigation defect. Print/CSV/JSON output context comes from the workspace. [Main page](../../dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs), [redistribution](../../dotnet/src/Pencil2.App/Timetable/TimetableRedistributionViewModel.cs). |
| Import center | Builds context from session year, actor cycle/user, and institution identity. | Shell destination-switch/resume flow reviewed above. [Source](../../dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs). |
| School identity settings | Loads editable identity fields from the store and calls the session setter on save. | Both the editable year and session-changing save conflict with the latest rule. [Source](../../dotnet/src/Pencil2.App/Settings/SchoolIdentityViewModel.cs), [view](../../dotnet/src/Pencil2.App/Settings/Views/SchoolIdentityView.xaml). |
| Exams schedule / general report forms | Local manual year/cycle fields without session providers. | Their required ports currently resolve to `UnavailablePort`, so these are disabled page paths to account for before enabling, not demonstrated live-page failures. [Exams](../../dotnet/src/Pencil2.App/Exams/ExamsScheduleViewModel.cs), [reports](../../dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs). |

Production registration and availability evidence:
[PageRegistrations.cs](../../dotnet/src/Pencil2.App/Navigation/PageRegistrations.cs),
[PageViewModelFactory.cs](../../dotnet/src/Pencil2.App/Navigation/PageViewModelFactory.cs),
[AppComposition.cs](../../dotnet/src/Pencil2.App/Services/AppComposition.cs).
The student-status Excel export port is also unavailable; its button's
availability is separate from that page's year-context defect.

### Confirmed same-page context-refresh defect

`ShellViewModel.RefreshCurrentPageAsync` passes the current page ID and preserved
navigation parameter to `NavigateAsync`. In `NavigationService.NavigateAsync`
(`Navigation.cs:318–324`), a matching page implementing `INavigationTarget`
receives only `SetNavigationParameter`; the method returns before calling its
factory or raising `Navigated`. The shell's activation handler is therefore
not invoked through that path.

Both `StudentProfileViewModel` and `TimetableViewModel` implement that contract.
The profile setter only stores a student request. The timetable setter chooses
a tab/resource; it does not load the new year/cycle. Their actual context reads
are in `ActivateAsync`. A header switch can consequently change the session while
the page retains previously loaded data/workspace. This is verified by following
the source path, not by a live UI reproduction in this audit.

An explicit destination refresh needs an activation/recreation path while ordinary
navigation between timetable tabs should continue sharing its workspace. Preserve
student identity and tab parameters and run the dirty guard once.

Evidence: [Navigation.cs](../../dotnet/src/Pencil2.App/Navigation/Navigation.cs),
[ShellViewModel.cs](../../dotnet/src/Pencil2.App/Shell/ShellViewModel.cs),
[StudentProfileViewModel.cs](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs),
[TimetableViewModel.cs](../../dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs).

The existing `SwitchingCyclePreservesStudentNavigationParameter` test uses
`TrackingNavigationService`, which raises navigation independently of this real
shortcut. Retain that parameter assertion and add a focused real-navigation
context-refresh check when implementing the fix. Do not count the fake-navigation
test alone as coverage of page reactivation.

Evidence: [ShellViewModelTests.cs](../../dotnet/tests/Pencil2.App.Tests/ShellViewModelTests.cs).

### Staff provider interfaces share one value

The App and Application/Staff interfaces have the same short name, but
`StaffSchoolYearAdapter` delegates to the App provider, which resolves to the same
`AppSession` singleton. These are two access contracts, not two state stores.
Moving/renaming an interface may simplify dependencies later; it is not required
to remove a duplicate source of truth in the first fix.

### Print findings and verification limits

- Student-list, teacher-list, profile, compensation, and performance builders
  render their request year. The daily report builder renders the report's year.
  Timetable requests are constructed with the workspace's year/cycle.
- Institution details in a builder do not prove that it uses the stored identity
  year. No blanket report-header defect is established just because
  `ISchoolIdentityStore` is injected.
- Request fields can still describe a different context from cached rows if a
  caller changes its local year without reloading. Bind requests to the loaded
  data context and verify the switch/late-load case in the implementation slice.
- General report forms are currently unavailable; do not claim a rendered PDF
  outcome from that path. No documents were rendered during this static audit.

Builder evidence:
[StudentListPrintService.cs](../../dotnet/src/Pencil2.App/Students/StudentListPrintService.cs),
[TeacherListPrintService.cs](../../dotnet/src/Pencil2.App/Teachers/TeacherListPrintService.cs),
[StudentProfilePrintService.cs](../../dotnet/src/Pencil2.App/StudentProfile/StudentProfilePrintService.cs),
[CompensationPrintService.cs](../../dotnet/src/Pencil2.App/Staff/CompensationPrintService.cs),
[PerformancePrintService.cs](../../dotnet/src/Pencil2.App/Staff/PerformancePrintService.cs),
[DailyReportPrintService.cs](../../dotnet/src/Pencil2.App/Staff/DailyReportPrintService.cs),
[TimetableOutputService.cs](../../dotnet/src/Pencil2.App/Timetable/Output/TimetableOutputService.cs).

## Automatic current-year boundary mismatch

The target year changes on 1 August, but current code still uses September:

- `AppSession.ComputeCurrentAcademicYear` (`Session.cs:139–144`) uses
  `now.Month >= 9`. On 01/08/2026 this fallback returns `2025/2026`, while the
  accepted rule requires `2026/2027`.
- The year-options list repeats the September calculation (`Session.cs:328`),
  creating a second place for this rule to drift.
- `SchoolYearCalendar.CreateDefault` (`SchoolYearCalendar.cs:101–105`) creates
  1 September through 31 July. Existing domain tests explicitly assert September.
- Sign-in currently resolves saved-identity/calendar preferences rather than
  unconditionally deriving the current year from the accepted date rule.

Use one date-based school-year calculation, consumed by initial session
selection, current-year displays, option generation, and relevant provisioning.
Align calendar defaults with 1 August. Existing persisted/custom calendar dates
and imported data need compatibility review; this report does not prescribe
silently rewriting them or equate past years with a new write-lock policy.

Evidence: [Session.cs](../../dotnet/src/Pencil2.App/Services/Session.cs),
[SchoolYearCalendar.cs](../../dotnet/src/Pencil2.Domain/Calendar/SchoolYearCalendar.cs),
[SchoolYearStateEvaluatorTests.cs](../../dotnet/tests/Pencil2.Domain.Tests/Calendar/SchoolYearStateEvaluatorTests.cs).

## Related design decisions to revisit

- [Import destination context plan, section 3.1](../dotnet-migration/import-destination-context-plan.md)
  explicitly proposed persisting the active year in `school_identity.school_year`.
  The new owner decisions supersede persistence of top-bar selection and saved-year
  precedence. The historical plan has not been rewritten.
- [School architecture plan, D-SA1](../dotnet-migration/school-architecture-plan.md)
  describes calendar-based sign-in rollover and administrator persistence.
  [Recorded D-SA1](../dotnet-migration/decisions.md) also specifies calendar-based
  session-year resolution. The new rule requires date-derived current-year
  selection and an August start; older September calendar defaults and
  saved-year precedence must be revisited explicitly. Calendar closure/reopen
  permissions remain a separate concern.

## Remaining behavior details for implementation

The earlier saved-default/settings questions are resolved by the latest
clarification. These narrower details can be settled with their relevant slice:

1. If the app stays open across 31 July/1 August, distinguish automatic current-year
   rollover from a deliberately selected historical session. Preserve drafts;
   choose the refresh policy without silently retargeting an in-flight operation.
2. Import currently offers a one-click destination switch outside the top-bar
   control. Clarify whether to retain this user-confirmed shortcut to the same
   shell context switch, or require selecting the destination in the top bar.
3. Define pending-preview behavior after an explicit context change, as described
   in the retained-token contract check. Existing archival write-lock/reopen
   policy is not settled by defining the current-year dates.

## First implementation slice to prepare after the inventories

1. Establish one August-to-July current-year rule and use it at sign-in and in
   option generation. Align calendar defaults and check existing saved-date
   compatibility. Verify July/August boundaries, August/September consistency,
   and that stale identity settings cannot choose a different initial year.
2. Make `AppSession` the stable owner of the selected session year/cycle. Remove
   administrator switch persistence and read-time adoption from identity; stop
   settings saves from switching the session. Retain dirty guards, awaited
   activation work, and current-year/historical-rule protection.
3. Fix explicit destination refresh through the real navigation path, preserving
   student identity and timetable-tab parameters while activating the new context.
4. Bind the disconnected feature pages to session providers and replace manual
   year/cycle scope changes with the agreed top-bar selection flow.
5. Verify print/export requests against the loaded data context, including after
   a switch and while an old asynchronous query is completing.

This is a proposed implementation sequence. Production code remains unchanged.

### Acceptance scenarios for the first changes

| Scenario | Required observable result |
| --- | --- |
| Local date is 31/07/2026, then 01/08/2026 | Current year changes from `2025/2026` to `2026/2027`. |
| Local date is 31/08/2026, then 01/09/2026 | Both dates remain in `2026/2027`; no September-only rollover. |
| New session with an old or missing `school_identity.school_year` | Initial year follows the date rule, independent of the legacy stored value. |
| Admin or another allowed role selects `2024/2025` from the header | Only that session selection changes; no identity/default-year persistence. |
| A session selection is read, or school identity is saved | The selected context stays stable; settings do not switch it. |
| User cancels a dirty year/cycle switch | Context, draft, and displayed data remain unchanged. |
| Header switch while profile or timetable is open | Real navigation activates the new context while preserving valid student/tab parameters. |
| Historical data is printed/exported after a context switch | Header year matches that data, even if the current automatic year differs. |

These scenarios are a verification plan, not tests executed during this audit.

## Remaining investigation

- The initial-session rule is now date-derived even when identity settings have
  no year. All three investigation areas have been reviewed; see the consumer
  inventory below for page coverage and availability limits.
- Cycle/import/workspace investigation is reviewed above. A focused retained-token
  contract check is recorded separately from the first current-year/session fix.
