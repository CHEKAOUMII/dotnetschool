# Independent Review Report: Academic Context SSOT Implementation (Pages, Navigation, Print Data-Year)

- **Reviewer Role:** Parallel Review Sub-Agent (Pages, Navigation, Output Data-Year)
- **Review Date:** 2026-11-03
- **Repository:** `D:\Projects\dotnetschool`
- **Baseline Reference:** `.scratch/ssot-academic-context/baseline/files/` and `baseline/manifest.json` (1,124 baseline files)
- **Review Scope:** Page activation, `NavigationService`/`ShellViewModel` explicit destination refresh versus internal timetable navigation; parameter preservation; cancellation and stale async loads; dirty Save/Discard/Stay dialog single-prompt verification; StudentsStatus/Movements/Files, GradesSheets/Results, StudentEditor per-record year vs scope, absence/analytics/correspondence manual scope inputs; inactive Exams/Reports availability; Staff/Teachers/StudentProfile/Timetable loaded data and print/export request construction matching data year; test suite inspection with clean-code-guard and test-guard standards.
- **Review Mode:** Read-only static source inspection. No builds, test executions, or source edits performed.

---

## 1. Executive Summary

The resumed implementation in `D:\Projects\dotnetschool` has comprehensively addressed the page activation, navigation refresh, manual scope input isolation, and print request data-year matching requirements specified in `.scratch/ssot-academic-context/spec.md` and tickets 03–05.

Key architectural achievements verified against baseline:
1. **Explicit Destination Refresh vs Tab Navigation:** `INavigationService.RefreshAsync` and `NavigationService.NavigateCoreAsync(..., forceRecreate: true)` resolve the historical same-page shortcut defect. When the top-bar session year or cycle changes, `RefreshAsync` bypasses the `INavigationTarget` shortcut, instantiates a fresh view-model from its factory, restores the preserved navigation parameter, raises `Navigated`, and cancels preceding in-flight activations via the shell's `_activationCts`. Conversely, ordinary tab navigation within the Timetable module continues to utilize `NavigateAsync` with `forceRecreate: false`, retaining the shared `TimetableWorkspace` and dirty draft without prompting.
2. **Exactly One Dirty-Switch Prompt:** `ShellViewModel.SwitchDestinationAsync` queries `NavigationService.CanLeaveAsync(ct)` exactly once. If the user chooses "Stay" or saving fails, destination switching aborts and ComboBox selections revert without modifying session state. When confirmed or discarded, `_navigation.RefreshAsync` bypasses `CanLeaveAsync`, ensuring exactly one prompt dialog.
3. **Parameter Preservation:** Student profile requests (`StudentProfileRequest`) and timetable tab/resource selections (`TimetableTab` / string names) are preserved across `RefreshAsync` recreations and passed to the new view-model's `SetNavigationParameter`, properly reloading context in `ActivateAsync`.
4. **Scope Isolation and Read-Only Inputs:** All manual year/cycle TextBoxes across `StudentsStatusView.xaml`, `StudentMovementsView.xaml`, `StudentFilesView.xaml`, `GradesSheetsView.xaml`, `GradesResultsView.xaml`, `AbsencesView.xaml`, `AbsenceAnalyticsView.xaml`, `CorrespondenceView.xaml`, and `StudentEditorView.xaml` now feature `IsReadOnly="True"`. View-models implement `IPageActivation` and resolve active session context from injected `ISchoolYearProvider` and `ICycleProvider`.
5. **Qualifiant Default Elimination:** `GradesResultsViewModel.CycleCode` defaults to `string.Empty` rather than `CycleCodes.Qualifiant`.
6. **Per-Record Year vs Scope:** `StudentEditorViewModel.NewCommand` seeds new students with the active session year, while `BeginEditAsync` explicitly retains the existing student's record year (`SchoolYear = student.SchoolYear`).
7. **Document & Print Data-Year Alignment:** Print/export request construction in `StudentsListViewModel`, `StudentProfileViewModel`, `CompensationViewModel`, `PerformanceViewModel`, `TeachersViewModel`, and `TimetableViewModel` now consistently passes `_loadedSchoolYear ?? SchoolYear` (or `workspace.SchoolYear` / `workspace.CycleCode`). `PrintPreviewService.BuildReportData` prohibits `ExtraFields` from overriding `schoolYear`.
8. **Inactive Exams & Reports Protected:** `ExamsScheduleViewModel` and `ReportsViewModel` implement `IPageActivation` with optional session providers, but their service ports remain mapped to `UnavailableExamScheduleService` and `UnavailableReportRenderer` in `AppComposition.cs`, preserving unavailability without fake adapters.

Two minor observations and four unit test coverage gaps were identified and are detailed below.

---

## 2. Concrete Prioritized Findings

### Finding 1: `DailyAbsencesViewModel.ActivateAsync` retains guard against in-place reactivation
- **Priority:** Low / Minor Inconsistency
- **Source Location:** [DailyAbsencesViewModel.cs](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs#L627-L635)
  ```csharp
  public async Task ActivateAsync(CancellationToken ct = default)
  {
      if (_schoolYears is not null && string.IsNullOrWhiteSpace(SchoolYear))
      {
          string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
          if (!string.IsNullOrWhiteSpace(year))
          {
              SchoolYear = year;
          }
      }
  ...
  ```
- **Trigger / Source Chain:** If a `DailyAbsencesViewModel` instance is reactivated in-place (for example, in a test or if navigation reuses the view-model instance), the `string.IsNullOrWhiteSpace(SchoolYear)` check prevents updating `SchoolYear` to the new active year from `_schoolYears`.
- **Expected Behavior:** In alignment with `AbsencesViewModel.cs:43`, `AbsenceAnalyticsViewModel.cs:34`, and `CorrespondenceViewModel.cs:41`, `ActivateAsync` should unconditionally update `SchoolYear` from `_schoolYears.GetActiveAsync(ct)` on each activation.
- **Actual Behavior:** Retains the existing `SchoolYear` if it was previously set.
- **Risk Assessment:** Low in production UI because `ShellViewModel.RefreshCurrentPageAsync` calls `NavigationService.RefreshAsync`, which creates a brand new view-model from factory (`forceRecreate: true`), where `SchoolYear` begins as `string.Empty`. However, if programmatic reactivation occurs on the same instance, stale year values will persist.
- **Minimal Fix:**
  ```csharp
  if (_schoolYears is not null)
  {
      string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
      if (!string.IsNullOrWhiteSpace(year))
      {
          SchoolYear = year;
      }
  }
  ```
- **Confidence:** High (95%).

---

### Finding 2: `ExamsScheduleView.xaml` and `ReportsView.xaml` filter TextBoxes lack `IsReadOnly="True"`
- **Priority:** Informational / Latent Dormant Gap
- **Source Location:**
  - [ExamsScheduleView.xaml](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Exams/Views/ExamsScheduleView.xaml#L22-L33)
  - [ReportsView.xaml](file:///D:/Projects/dotnetschool/dotnet/src/Pencil2.App/Reports/Views/ReportsView.xaml#L36-L47)
- **Trigger / Source Chain:** If `exams-schedule` or `reports` pages are activated in the future when backend reporting ports are implemented.
- **Expected Behavior:** Input fields for `SchoolYear` and `CycleCode` should be read-only in the view, reflecting the top-bar SSOT context.
- **Actual Behavior:** TextBoxes in these two views do not specify `IsReadOnly="True"`, leaving them editable if navigated to.
- **Risk Assessment:** Negligible currently. Both pages are mapped to `UnavailablePort` in `AppComposition.cs` and blocked by `ShellViewModel.NavigateAsync` / `IsPageAvailable`. It is a latent defect that would surface only if the pages are enabled without updating their XAML filters.
- **Minimal Fix:** Add `IsReadOnly="True"` to the `SchoolYear` and `CycleCode` TextBoxes in `ExamsScheduleView.xaml` and `ReportsView.xaml`.
- **Confidence:** High (95%).

---

## 3. Test Coverage Gaps & Test-Guard Analysis

All new and modified tests adhere to clean-code-guard principles (no cosmetic fakes, no skip attributes, clear assertions on real components). However, the following coverage gaps were observed:

1. **`StudentMovementsViewModel` and `StudentFilesViewModel` Activation Tests Missing:**
   While `StudentsStatusViewModelTests` has `ActivateAsyncSeedsSchoolYearFromProvider`, no test fixtures exist for `StudentMovementsViewModel` or `StudentFilesViewModel` asserting that `ActivateAsync` queries `ISchoolYearProvider` and populates `SchoolYear`.
2. **`GradesSheetsViewModel.ActivateAsync` Coverage Gap:**
   `GradesResultsViewModelTests.cs` includes `ActivateAsyncSeedsSchoolYearAndCycleCodeFromProviders`, but `GradesSheetsViewModelTests.cs` contains no test asserting that `ActivateAsync` seeds `Filter.SchoolYear` and `Filter.CycleCode` from providers and triggers `LoadAsync`.
3. **Data-Year Fallback Assertion on Desynced UI Year:**
   `CompensationViewModelTests`, `PerformanceViewModelTests`, and `TeachersViewModelListTests` assert that `PrintRequest` receives the loaded year, but do not explicitly test the desynchronization scenario where a consumer mutates `vm.SchoolYear` after `LoadAsync` without refreshing, verifying that `_loadedSchoolYear` is used rather than the desynced `SchoolYear`.
4. **Reactivation Test for `DailyAbsencesViewModel`:**
   `AbsenceViewModelTests.cs` has tests verifying reactivation for `AbsencesViewModel`, `AbsenceAnalyticsViewModel`, and `CorrespondenceViewModel`, but lacks a corresponding test for `DailyAbsencesViewModel`.

---

## 4. Verification of Specification Items Met

| Requirement / Spec Item | Status | Verified Implementation Details |
| :--- | :--- | :--- |
| **Real Navigation Destination Refresh** | **Met** | `NavigationService.RefreshAsync(ct)` executes `NavigateCoreAsync(CurrentPageId, parameter, forceRecreate: true, ct)`. Tested in `NavigationContextRefreshTests.cs`. |
| **Internal Timetable Tab Navigation Shared Workspace** | **Met** | `NavigateAsync` uses `forceRecreate: false`. Aliases (`timetable-teachers`, etc.) match `CurrentPageId == "timetable"`, updating `SetNavigationParameter` without destroying workspace. |
| **Single Leave Guard Prompt on Context Switch** | **Met** | `ShellViewModel.SwitchDestinationAsync` awaits `_navigation.CanLeaveAsync(ct)` once. Subsequent `RefreshAsync` calls `NavigateCoreAsync` directly without second prompt. |
| **Student / Tab Parameter Preservation** | **Met** | `RefreshAsync` extracts `(CurrentViewModel as INavigationTarget)?.NavigationParameter`, applies it to fresh instance via `SetNavigationParameter`, preserving student code in profile and active tab in timetable. |
| **Cancelled Switch Restores UI State** | **Met** | `ShellViewModel.SwitchSchoolYearAsync` and `SwitchCycleAsync` restore `SelectedSchoolYear = current` / `SelectedCycle = current` when `SwitchDestinationAsync` returns `false`. |
| **Stale Async Load Protection** | **Met** | `ShellViewModel.OnNavigated` cancels preceding `_activationCts` token; `StudentProfileViewModel.LoadAsync` and `StudentsListViewModel.LoadRosterAsync` check for context mismatch and abort stale writes. |
| **Manual Scope Input Read-Only** | **Met** | All target pages (`StudentsStatus`, `Movements`, `Files`, `GradesSheets`, `GradesResults`, `Absences`, `Analytics`, `Correspondence`, `StudentEditor`) set `IsReadOnly="True"` on scope TextBoxes. |
| **Qualifiant Default Removal** | **Met** | `GradesResultsViewModel.CycleCode` initialized to `string.Empty`. Verified in `GradesResultsViewModelTests.CycleCodeDefaultsToEmptyNotQualifiant`. |
| **StudentEditor Record vs Scope Year** | **Met** | `NewCommand` and `ActivateAsync` use `_schoolYears.GetActiveAsync`, while `BeginEditAsync` preserves `student.SchoolYear`. Verified in `StudentEditorValidationTests`. |
| **Inactive Exams & Reports Unavailable** | **Met** | Ports remain bound to `UnavailableExamScheduleService` and `UnavailableReportRenderer` in `AppComposition.cs`; `NavigateAsync` rejects with warning toast. |
| **Print / Export Request Matching Data Year** | **Met** | All relevant page view-models pass `_loadedSchoolYear ?? SchoolYear` or `workspace.SchoolYear`. `PrintPreviewService.BuildReportData` suppresses `ExtraFields["schoolYear"]`. |

---

## 5. Reviewed File Inventory (Hashes & UTC Timestamps)

The following 36 files within the review scope were statically inspected. SHA-256 hashes and modification timestamps are recorded below for parent-agent drift verification:

| File Path | SHA-256 Hash | UTC Timestamp |
| :--- | :--- | :--- |
| `dotnet/src/Pencil2.App/Navigation/Navigation.cs` | `2B856A1DC0B1095052686EE56CD6802271F1492447AD9D1C022DC9D31A7B190B` | 2026-11-03T19:50:16Z |
| `dotnet/src/Pencil2.App/Shell/ShellViewModel.cs` | `B3C550D4997E9EEA93E97FE0162FA075AAB2A9F01EF14E67DE6F6516F1BC8D70` | 2026-11-03T19:50:28Z |
| `dotnet/src/Pencil2.App/StudentProfile/StudentProfileViewModel.cs` | `DE9A8453260D8A1E6AE8CB5F9A7119391B103D894D00A3D4D2E947E837509EA8` | 2026-11-03T20:19:58Z |
| `dotnet/src/Pencil2.App/Timetable/TimetableViewModel.cs` | `C10BE16A1F5E9BE52E1BBAE2E921E689B23260EC0AB00F1BCFAD54F4BE571322` | 2026-11-03T09:36:32Z |
| `dotnet/src/Pencil2.App/Students/StudentsListViewModel.cs` | `BA9B5DE361516661F53FC279D5359ACE25ED0DCE67D51023B832CFDFC9D8434F` | 2026-11-03T20:19:06Z |
| `dotnet/src/Pencil2.App/Students/StudentsStatusViewModel.cs` | `A3941EAC7B1FE776EE7205E2507845702B8B3B3E591BAA40751DFE4D9F1D96F7` | 2026-11-03T19:57:50Z |
| `dotnet/src/Pencil2.App/Students/Views/StudentsStatusView.xaml` | `DFDACD70AC7B4C3B42B5C9645DA8E5BE3A58971AAC8852608CF8BD5AAE11122F` | 2026-11-03T19:57:59Z |
| `dotnet/src/Pencil2.App/Students/StudentMovementsViewModel.cs` | `27504C63EA7B7A44D612E0ABE99A609EF3D11932B76BAF2786C4D7FD0C70AEF6` | 2026-11-03T19:58:15Z |
| `dotnet/src/Pencil2.App/Students/Views/StudentMovementsView.xaml` | `DF2349E988E287F8FA58658553A9A63FB7AE3F3B5A9DAB1FF544502430B75F74` | 2026-11-03T19:58:23Z |
| `dotnet/src/Pencil2.App/Students/StudentFilesViewModel.cs` | `A31B148B1CD3E61C1E0D08423A4E0487208F1575DC245A87F322E89DC1E891BB` | 2026-11-03T19:58:34Z |
| `dotnet/src/Pencil2.App/Students/Views/StudentFilesView.xaml` | `ABF99E787EF063A3AECCA2844C1B0F242B4BC48FD98BCF17312FAD636875E117` | 2026-11-03T19:58:46Z |
| `dotnet/src/Pencil2.App/Students/StudentEditorViewModel.cs` | `5B0D14585FD8EAF75F2696D837460CE76FBF7F8C3D56C727210159BEBDA06FD0` | 2026-11-03T20:01:44Z |
| `dotnet/src/Pencil2.App/Students/Views/StudentEditorView.xaml` | `C6B80D0F4CA209EFE1C0FD29865F4E1A196142F9418948275F280110D71E889E` | 2026-11-03T20:02:09Z |
| `dotnet/src/Pencil2.App/Grades/GradesViewModels.cs` | `5E2F0FBB10932331FCF72B48ECF41A71B92C066B34BFEFB7D9373E725CB84FC8` | 2026-11-03T19:59:32Z |
| `dotnet/src/Pencil2.App/Grades/Views/GradesSheetsView.xaml` | `153ED190753DEED4BEAFFA826C8E45D8396DB4B752334A534C401097EAF498AF` | 2026-11-03T19:59:47Z |
| `dotnet/src/Pencil2.App/Grades/Views/GradesResultsView.xaml` | `AC921CDB72C3C63811CED9D38D56D4EA3C71792DC4A7DFD73C7EF35D2BFD91F1` | 2026-11-03T19:59:58Z |
| `dotnet/src/Pencil2.App/Absences/AbsencesViewModel.cs` | `368FDEA7EC359F5291045484341DDC89CD7625ECC7AA2628851C0488FBB97C75` | 2026-11-03T20:00:08Z |
| `dotnet/src/Pencil2.App/Absences/Views/AbsencesView.xaml` | `CB1947E056C3AE38F72DF0E58B537FD33AF42F9BE6BF4AE39A6D15D47358BE1F` | 2026-11-03T20:00:27Z |
| `dotnet/src/Pencil2.App/Absences/AbsenceAnalyticsViewModel.cs` | `18892A31006395F01507F96AB5D3F7A7F41DBB386CA51BCD06EAEB9F2C422DAC` | 2026-11-03T20:00:38Z |
| `dotnet/src/Pencil2.App/Absences/Views/AbsenceAnalyticsView.xaml` | `734034D7B1A3825DD4F19DD36448E0A41FBB32B5CA0D69F877565A6FBC803D93` | 2026-11-03T20:00:48Z |
| `dotnet/src/Pencil2.App/Correspondence/CorrespondenceViewModel.cs` | `C3AAFEE1BB0B6AB7A2574DD9E66145ABC981810D2F80A1EF4FFC4293FDB5927B` | 2026-11-03T20:00:59Z |
| `dotnet/src/Pencil2.App/Correspondence/Views/CorrespondenceView.xaml` | `4EAE9C482B1553E624AFA4B977B6D42A131D9891D3F4697098F186367E0D961A` | 2026-11-03T20:01:08Z |
| `dotnet/src/Pencil2.App/Exams/ExamsScheduleViewModel.cs` | `812830C07B6F49811BF96032D1CF59D3595CED9616052D59A47C07EF6D1506A6` | 2026-11-03T20:02:20Z |
| `dotnet/src/Pencil2.App/Reports/ReportsViewModel.cs` | `B6187F068BB02BEE72DF1A6DE5647FED1AC4D24F422356266963D5CDF92C4542` | 2026-11-03T20:02:34Z |
| `dotnet/src/Pencil2.App/Staff/CompensationViewModel.cs` | `C713F94454A6242998E197109938A1B1CA1AA6218422FFF06B9498DA87637147` | 2026-11-03T20:22:53Z |
| `dotnet/src/Pencil2.App/Staff/PerformanceViewModel.cs` | `31559D10D1E96B307A71ECACF823D1E108819253EC537BF2BDC4F2685DDCECDA` | 2026-11-03T20:22:15Z |
| `dotnet/src/Pencil2.App/Teachers/TeachersViewModel.cs` | `8DA81ACD2118380E68CD90904BD94EDEDB4A156F64AE1E25621E9E0C80E605B2` | 2026-11-03T20:20:52Z |
| `dotnet/src/Pencil2.App/Common/PrintPreviewService.cs` | `54D723480F31F8E27A5B5556B065F8112F5BA2C932F9A2AC30358C39B3CE9A16` | 2026-11-03T20:18:14Z |
| `dotnet/src/Pencil2.App/Resources/Strings.resx` | `E7E5E928CFA0D235A719C884BC4934BAADBB6C91ACC246877BCC59E18A53F776` | 2026-11-03T20:32:38Z |
| `dotnet/src/Pencil2.App/Resources/Strings.fr.resx` | `A881C0F63B0677CE1B380EF5FFCB130F50DB06F298F512F0205FE325AA529309` | 2026-11-03T20:32:43Z |
| `dotnet/tests/Pencil2.App.Tests/Navigation/NavigationContextRefreshTests.cs` | `37E46420906D3D8F824B94AA5F4D6D8AD94F8542A1B208D3230DCD23CCE02BE4` | 2026-11-03T19:51:45Z |
| `dotnet/tests/Pencil2.App.Tests/Students/StudentsStatusViewModelTests.cs` | `5B5595780909234B6BAC3A92CF6C10C0BABF9E05669F97BDD27191E93F9742F1` | 2026-11-03T20:10:16Z |
| `dotnet/tests/Pencil2.App.Tests/Students/StudentEditorValidationTests.cs` | `A84B2182573C2548CFBC299CBCDCCF60522A21B6CE9D808B47F63FC8F9EB91C6` | 2026-11-03T20:13:36Z |
| `dotnet/tests/Pencil2.App.Tests/Grades/GradesResultsViewModelTests.cs` | `988EAB27B868893DF4C1F60A17E2D4B30E5145A2FBB2E0C2938BA51400080CE1` | 2026-11-03T20:10:23Z |
| `dotnet/tests/Pencil2.App.Tests/Absences/AbsenceViewModelTests.cs` | `76EEAE08D497040C405B27A12D8DCA4171933C22F2BED47C96C50160E3838FDD` | 2026-11-03T20:10:32Z |
| `dotnet/tests/Pencil2.App.Tests/Common/PrintPreviewServiceTests.cs` | `836B7CD0FB12836DFDD62B3A80B230DB8BC554AD7498932BD226E31CE84083C6` | 2026-11-03T20:23:12Z |
