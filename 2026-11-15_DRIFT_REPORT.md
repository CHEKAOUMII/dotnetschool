# EGM Drift Report (2026-11-15)

Drift evaluation across all EGM-compliant contract files, blueprints, and local implementation source code after the 2026-11-15 bootstrap update.

## dotnetschool Blueprint (README.md)
- `README.md:13` claims the wrapping hierarchy uses a `DPAPI machine-bound slot`, whereas `dotnet/src/Pencil2.Infrastructure/Encryption/DatabaseKeyManager.cs:978,981` calls `ProtectedData.Protect` / `ProtectedData.Unprotect` with `DataProtectionScope.CurrentUser` (current-user scope, not machine-bound).

## Pencil2 .NET Solution (dotnet/README.md)
- `dotnet/README.md:4` summarizes `src/`, `tools/`, and `fixtures/`, omitting `release/` and `docs/`.
- `dotnet/README.md:6-10` (`Subdirectories & Boundaries`) lists `src`, `tools`, `fixtures`, and `release`, omitting `tests/`, `docs/`, and root files (`Pencil2.sln`, `build.ps1`, `Directory.Build.props`, `Directory.Packages.props`, `global.json`, `migrations-preview.sql`).

## Windows x64 Release Materials (dotnet/release/README.md)
No drift detected.

## Pencil2.App Blueprint (dotnet/src/Pencil2.App/README.md)
No drift detected.

## Pencil2.App.Absences (dotnet/src/Pencil2.App/Absences/README.md)
- `dotnet/src/Pencil2.App/Absences/README.md:28` claims both `BeginAbsenceCorrectionAsync` and `ConfirmAbsenceCorrectionAsync` re-verify `IsCorrectionCurrent` and require a non-empty `Reason` plus user confirmation; in `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.Correction.cs:218-245`, `BeginAbsenceCorrectionAsync` only checks `IsCorrectionCurrent` and opens `CorrectionEditor`, while only `ConfirmAbsenceCorrectionAsync` (`DailyAbsencesViewModel.Correction.cs:285-309`) prompts for input (`RequireInput: true`) and enforces a non-whitespace `Reason`.
- `dotnet/src/Pencil2.App/Absences/README.md:25` claims holiday validation checks `IHolidayQuery` raising `UnavailablePort`; `dotnet/src/Pencil2.App/Absences/DailyAbsencesViewModel.cs:831-848` calls `_service.ValidateDailyDate(Date)` and catches `AbsenceValidationException` or any non-cancellation `Exception`.
- `dotnet/src/Pencil2.App/Absences/README.md:30` attributes `AbsenceAnalytics.BucketRatios` bucketing to `AbsenceAnalyticsViewModel.ActivateAsync`, whereas `ActivateAsync` (`dotnet/src/Pencil2.App/Absences/AbsenceAnalyticsViewModel.cs:35-52`) populates `SchoolYear`, aborts if empty, and delegates to `RefreshAsync`, which calls `AbsenceAnalytics.BucketRatios` (`AbsenceAnalyticsViewModel.cs:89-99`).

## Pencil2.App.Absences.Views (dotnet/src/Pencil2.App/Absences/Views/README.md)
No drift detected.

## Pencil2.App.Common (dotnet/src/Pencil2.App/Common/README.md)
No drift detected.

## Pencil2.App.Common.Documents (dotnet/src/Pencil2.App/Common/Documents/README.md)
- `dotnet/src/Pencil2.App/Common/Documents/README.md:46` attributes `LocalRoot` ownership checks and a 20-entry per-pass deletion limit to `BrowserProfileLease`, `StagingCleanupJournal`, and `PendingStageCleanup` together; in `dotnet/src/Pencil2.App/Common/Documents/PdfSaveWriter.cs:18-49`, `PendingStageCleanup.TryCleanup` validates `.pdf-stage-<guid>` and reparse points at an arbitrary save destination without checking `LocalRoot` ownership or a 20-entry cap (the 20-entry limit is in `BrowserProfileLease.cs:93`, `StagingCleanupJournal.cs:42`, and `DocumentOutputService.cs:145`).
- `dotnet/src/Pencil2.App/Common/Documents/README.md:39` omits that when `preparation.IdentityStore` is `null`, `DocumentSnapshotFactory.PrepareAsync` (`dotnet/src/Pencil2.App/Common/Documents/DocumentSnapshotFactory.cs:59-62`) returns `snapshot` directly without attaching `DocumentBrandingSnapshot`.
- `dotnet/src/Pencil2.App/Common/Documents/README.md:42` attributes disabling browser print/save/download shortcuts to `PdfPreviewView`, whereas that logic is implemented in `PdfViewerHost.ConfigureViewer` (`dotnet/src/Pencil2.App/Common/Documents/PdfViewerHost.cs:55-71,128-138`).

## Pencil2.App.Common.Errors (dotnet/src/Pencil2.App/Common/Errors/README.md)
No drift detected.

## Pencil2.App.Common.Mvvm (dotnet/src/Pencil2.App/Common/Mvvm/README.md)
- `dotnet/src/Pencil2.App/Common/Mvvm/README.md:17` states cancelled runs are suppressed while non-cancellation exceptions are forwarded to `onError`; in `dotnet/src/Pencil2.App/Common/Mvvm/Debouncer.cs:54-61`, `catch (OperationCanceledException) when (cts.IsCancellationRequested)` only suppresses `OperationCanceledException` when `cts` itself was cancelled (otherwise it is forwarded to `_onError`).

## Pencil2.App.Common.Session (dotnet/src/Pencil2.App/Common/Session/README.md)
No drift detected.

## Pencil2.App.Correspondence (dotnet/src/Pencil2.App/Correspondence/README.md)
No drift detected.

## Pencil2.App.Correspondence.Views (dotnet/src/Pencil2.App/Correspondence/Views/README.md)
No drift detected.

## Pencil2.App.Dashboard (dotnet/src/Pencil2.App/Dashboard/README.md)
- `dotnet/src/Pencil2.App/Dashboard/README.md:25` states `RefreshAsync` throws `BusinessRuleException` when `SchoolYear` or `CycleCode` is empty; in `dotnet/src/Pencil2.App/Dashboard/DashboardViewModel.cs:501-519`, `RefreshAsync` throws `BusinessRuleException` inside its `try` block and catches it in `catch (Exception ex) when (ex is not OperationCanceledException)` to set `ErrorMessage` rather than propagating out.
- `dotnet/src/Pencil2.App/Dashboard/README.md:27` states `StudentDashboardQuery` returns empty `SubjectRatios` when timetable data or subject aliases are unavailable; in `dotnet/src/Pencil2.App/Dashboard/StudentDashboardQuery.cs:64-74,319-325`, when `_subjectAliases` is `null` or throws, `aliases` falls back to `null` and `BuildSubjectRatios` still computes non-empty results via `FetSubjectResolver.Resolve` + `SubjectCatalog.CodeToLabel` (`SubjectRatios` is only empty when timetable data is missing/invalid or no sections/teachers match).

## Pencil2.App.Dashboard.Views (dotnet/src/Pencil2.App/Dashboard/Views/README.md)
No drift detected.

## Pencil2.App.Exams (dotnet/src/Pencil2.App/Exams/README.md)
No drift detected.

## Pencil2.App.Exams.Views (dotnet/src/Pencil2.App/Exams/Views/README.md)
No drift detected.

## Pencil2.App.Grades (dotnet/src/Pencil2.App/Grades/README.md)
No drift detected.

## Pencil2.App.Grades.Views (dotnet/src/Pencil2.App/Grades/Views/README.md)
No drift detected.

## Pencil2.App.ImportCenter (dotnet/src/Pencil2.App/ImportCenter/README.md)
- `dotnet/src/Pencil2.App/ImportCenter/README.md:31` groups `CanCommitCore` and `CanCommitBatchCore` together as enforcing `Review?.CanCommit` and `RequiresChangeConfirmation` (`Changed > 0`, `ReplacesExisting`, or `InstitutionCodeMismatch`); in `dotnet/src/Pencil2.App/ImportCenter/ImportCenterViewModel.Batch.cs:138-140,184-188`, `RequiresChangeConfirmation` only checks `ReplacesExisting`/`InstitutionCodeMismatch` warnings when `!HasBatch` (batch mode only checks `BatchChangedCount > 0`), and `CanCommitBatchCore` checks `BatchFiles.Any(file => file.CanCommit)` instead of `Review?.CanCommit == true` (`ImportCenterViewModel.cs:576`).
- `dotnet/src/Pencil2.App/ImportCenter/README.md:39` describes `IDestinationSwitcher` group switching without noting that `_switchToGroupCommand` (`ImportCenterViewModel.Batch.cs:283-287`) hardcodes `canExecute: parameter => false`, and `_switchDestinationCommand` (`ImportCenterViewModel.cs:198-200`) hardcodes `canExecute: () => false` with `IsSwitchButtonVisible => false` (`ImportCenterViewModel.cs:546-547`).
- `dotnet/src/Pencil2.App/ImportCenter/README.md:34` specifies `IsFutureYear` is prevented when saving FET teacher mappings, omitting that `SaveFetSectionMappingsAsync` (`ImportCenterViewModel.Fet.cs:326,1078-1081`) also blocks `IsFutureYear`, whereas `SaveFetSubjectMappingsAsync` (`ImportCenterViewModel.Fet.cs:307-311,917-951`) checks neither `IsFutureYear` nor `IsHistoricalYear`/`CanCorrectMappings`.

## Pencil2.App.ImportCenter.Views (dotnet/src/Pencil2.App/ImportCenter/Views/README.md)
No drift detected.

## Pencil2.App.Navigation (dotnet/src/Pencil2.App/Navigation/README.md)
- `dotnet/src/Pencil2.App/Navigation/README.md:10` omits `PageDescriptor.IsCarveOut` (`dotnet/src/Pencil2.App/Navigation/Navigation.cs:32`) and the default `CycleScope = PageCycleScope.ActiveCycle` (`Navigation.cs:29`).
- `dotnet/src/Pencil2.App/Navigation/README.md:12` omits public constants `DeveloperRole` and `AdminRole` (`dotnet/src/Pencil2.App/Navigation/Navigation.cs:56-57`) on `PageRegistry`.
- `dotnet/src/Pencil2.App/Navigation/README.md:30` states `NavigationService.NavigateCoreAsync` reuses `CurrentViewModel` in-place when targeting the current page without `forceRecreate`; in `dotnet/src/Pencil2.App/Navigation/Navigation.cs:336-343,355`, in-place reuse also requires `CurrentViewModel is INavigationTarget` (otherwise it constructs a new view-model and disposes the previous one, without updating `_previous`).

## Pencil2.App.Reports (dotnet/src/Pencil2.App/Reports/README.md)
No drift detected.

## Pencil2.App.Reports.Views (dotnet/src/Pencil2.App/Reports/Views/README.md)
No drift detected.

## Pencil2.App.Services (dotnet/src/Pencil2.App/Services/README.md)
- `dotnet/src/Pencil2.App/Services/README.md:56` states `AppHostFactory.AttachGlobalHandlers` treats `ErrorKind.Unexpected` UI exceptions as fatal; in `dotnet/src/Pencil2.App/Services/AppHostFactory.cs:175-190`, any UI-thread exception for which `ExceptionTriage.IsRecoverable(e.Exception)` returns `false` triggers the fatal dialog and `app.Shutdown(1)` without inspecting `ErrorKind.Unexpected`.
- `dotnet/src/Pencil2.App/Services/README.md:69` states `WpfMessageService` marshals toast/dialog work onto the WPF UI dispatcher and invokes `ToastRaised`/`ValidationReported`; `Toast`, `ConfirmAsync`, and `ActionAsync` marshal via `RunOnUi` (`dotnet/src/Pencil2.App/Services/Messaging.cs:90-93,154,226`), whereas `ReportValidation` (`Messaging.cs:143-144`) and `LoadingHandle.Update`/`Dispose` (`Messaging.cs:341-356`) invoke `ValidationReported` / `ToastRaised` on the caller's thread without `RunOnUi`.

## Pencil2.App.Settings (dotnet/src/Pencil2.App/Settings/README.md)
- `Settings/README.md:13,23`: Lists `SetupViewModel` commands (`CreateAdminCommand`, `GenerateKeyCommand`, `ConfirmKeySavedCommand`) but omits `CheckRequiredCommand` / `CheckRequiredAsync` (`SetupViewModel.cs:57-60,104`).
- `Settings/README.md:26`: Describes `WpfSchoolIdentityImageNormalizer.ValidateAndNormalizeToPng` downscaling to `MaxFileBytes` but omits the `decoder.Frames.Count == 0` guard and dimension limits (`width <= 0 || height <= 0 || width > SchoolIdentityImageInspector.MaxDimensionPx || height > SchoolIdentityImageInspector.MaxDimensionPx`) (`WpfSchoolIdentityImageService.cs:80,88-91`).
- `Settings/README.md:30`: Claims `LoadAsync` / `SaveAsync` both emit toasts; only `SaveAsync` emits a toast (`SchoolIdentityViewModel.cs:436`), while `LoadAsync` (`SchoolIdentityViewModel.cs:345-392`) does not. Also omits public `ShowSealInPreview` (`SchoolIdentityViewModel.cs:317`).
- `Settings/README.md:33`: Omits that `UsersAdminViewModel.ResetPasswordAsync` also emits an error toast on `result.KeySlotOwnerMismatch` (`UsersAdminViewModel.cs:148-154`).

## Pencil2.App.Settings.Views (dotnet/src/Pencil2.App/Settings/Views/README.md)
No drift detected.

## Pencil2.App.Shell (dotnet/src/Pencil2.App/Shell/README.md)
- `Shell/README.md:22`: Claims `ShutdownCoordinator.RequestCloseAsync` defaults to a 30-second timeout; `RequestCloseAsync(Action)` defaults to `Timeout.InfiniteTimeSpan` (`ShutdownCoordinator.cs:48-49`), while `ExitBackupTimeout` (`TimeSpan.FromSeconds(30)`) at `ShutdownCoordinator.cs:26` is only passed explicitly by callers.
- `Shell/README.md:17,28`: Omits public `ShellViewModel` members `IsSidebarCollapsed`, `SidebarWidth`, `IsShutdownBusy`, `ToggleSidebarLabel`, `ToggleSidebarCommand`, `GroupCommand`, `SelectedCycle`, `SelectedSchoolYear`, `SwitcherLabel`, and `SchoolYearLabel` (`ShellViewModel.cs:191-236`), plus `"DONE:"`-prefixed toast dismissal handling in `OnToastRaised` (`ShellViewModel.cs:602-612`).

## Pencil2.App.Staff (dotnet/src/Pencil2.App/Staff/README.md)
- `Staff/README.md:15`: Names `InspectorRowView` and `DebounceMs = 250`, whereas `InspectorsViewModel.cs:24-27,71` defines `DefaultPageSize = 20`, `SearchDebounceMs = 150`, `StatusActive = "نشط"`, `StatusInactive = "غير نشط"`, and `InspectorRow` (`InspectorRowView` does not exist).
- `Staff/README.md:26`: Claims `InspectorsViewModel.CanWrite` uses `Capability.StaffWrite`, gates on `LastName`/`FirstName`, and validates `LastVisitDate` in `SaveAsync`; actual `InspectorsViewModel.cs:151,617-623,644,660` checks `Capability.InspectorsWrite`, requires `LastName`, `FirstName`, and `Specialty` non-whitespace, and does not validate `LastVisitDate` in the VM.
- `Staff/README.md:27`: Claims `PerformanceViewModel` clamps chart/bar points to `0..20` and gates `PrintCommand`/`ExportCsvCommand` on `Rows.Count > 0` (plus non-null `Analysis` for print); actual `PerformanceViewModel.cs:106-109,477-504,554` rounds `SectionPoints` and `SupportPoints` via `Math.Round(..., 2)` without clamping (`MaxValue="20"` is only in `PerformanceView.xaml:195,204`), and both commands gate `CanExecute` on `!IsBusy && HasRows` while `PrintAsync` returns early when `analysis is null || !HasRows`.
- `Staff/README.md:36`: Names `IPerformanceService` and `SaveFileDialog / File.WriteAllTextAsync`, whereas `PerformanceViewModel.cs:34-35,526-529` uses `ITeacherPerformanceService` and `ICsvExportSink.SaveAsync`.
- `Staff/README.md:18-19`: Names `TypeOption`, `SubjectFilterOption`, `ImpactRowView`, `AttendanceRowView`, and `DebounceMs = 250`, whereas `StaffAttendanceViewModel.cs:26-64,69` defines `PeriodOption`, `AttendanceTypeOption`, `ReasonOption`, `StaffAttendanceGridRow`, `AbsenceImpactRow`, and `DebounceMs = 150`.
- `Staff/README.md:28`: Claims `StaffAttendanceViewModel.SaveAsync` validates `FromDate <= ToDate` and valid `ArrivalTime` / non-negative `LateMinutes`; actual `StaffAttendanceViewModel.cs:544,1075,1193-1247` only parses `FromDate`, `ToDate` (when `IsAbsence`), and `LateMinutesText` via `int.TryParse` (`to < from` is only guarded in `DaysCountText` and `TriggerImpactReload`).
- `Staff/README.md:37`: Names `ImpactAsync`, whereas `StaffAttendanceViewModel.cs:1095` calls `PreviewAbsenceImpactAsync`.

## Pencil2.App.Staff.Views (dotnet/src/Pencil2.App/Staff/Views/README.md)
No drift detected.

## Pencil2.App.StageRules (dotnet/src/Pencil2.App/StageRules/README.md)
- `StageRules/README.md:18,37`: Describes `./Views/README.md` / `StageRulesView` as managing "passing thresholds", whereas `StageRulesView` has no passing-threshold editor tab (`passMark` appears only in `RulePackagePanelViewModel.FormatKey` diff labels at `RulePackagePanelViewModel.cs:471`).

## Pencil2.App.StageRules.Views (dotnet/src/Pencil2.App/StageRules/Views/README.md)
- `StageRules/Views/README.md:5`: Describes the views as managing "passing thresholds", whereas `StageRulesView.xaml` contains no passing-threshold editor or tab.

## Pencil2.App.Startup (dotnet/src/Pencil2.App/Startup/README.md)
- `Startup/README.md:25`: Omits that `StartupCoordinator.UnlockAsync` returns `true` immediately when `!EncryptionEnabled || KeyFileMissing || _keySource.IsProvisioned` (`StartupCoordinator.cs:86`) and catches `KeyUnlockException or ArgumentException` (`StartupCoordinator.cs:117`).
- `Startup/README.md:28`: Omits that `FirstRunSetupService.GenerateRecoveryKeyAsync` returns `"التشفير معطل (وضع التطوير): لا يوجد مفتاح استرداد"` when `!_startup.EncryptionEnabled` (`StartupCoordinator.cs:418-420`), and `ConfirmRecoveryKeySavedAsync` drops `_recoveryKey` without backup/rekey when `!_recoveryKeyStaged` (`StartupCoordinator.cs:449-455`).
- `Startup/README.md:32`: Omits that `UnlockWindow.Ok_Click` uses `string.IsNullOrWhiteSpace(secret)` (`UnlockWindow.xaml.cs:31`) and `RecoveryKeyWindow.Accept` trims and checks `key.Length == 0` (`RecoveryKeyWindow.cs:67-68`).
- `Startup/README.md:40`: Omits that `LoginWindow.OnPasswordChangeFailed` clears only `CurrentPasswordBox` (`LoginWindow.xaml.cs:97`) and `SetupWindow` binds `Loaded` to `CheckRequiredCommand.Execute(null)` and sets `DialogResult = true` when `Step == SetupStep.Done` (`SetupWindow.xaml.cs:15-24`).

## Pencil2.App.StudentProfile (dotnet/src/Pencil2.App/StudentProfile/README.md)
- `StudentProfile/README.md:11,40`: Omits public `ReferenceDate` (`DateOnly?`) and `ReferenceDateText` (`string?`) passed to `_profileQuery.BuildAsync` (`StudentProfileViewModel.cs:214-242,456`), plus `ComputeRisk(RiskInputs)` and `ComputeBmScores()` (`StudentProfileViewModel.cs:808-829`).
- `StudentProfile/README.md:30`: Omits that `CanCorrectHistoricalTab` also requires `_invalidTabs.Count == 0`, `HasProfile`, and `Profile?.Student is { Id: > 0 and <= int.MaxValue }` (`StudentProfileViewModel.Correction.cs:61-65`).
- `StudentProfile/README.md:31`: Omits that `StudentProfileIssuanceHistoryViewModel.LoadAsync` checks actor presence, `Capability.PageView("student-profile-prototype")`, matching `_cycleCode`, and unchanged actor identity/roles across `await` before populating `Records` (`StudentProfileIssuanceHistoryViewModel.cs:85-97,121-156`).

## Pencil2.App.StudentProfile.Tabs (dotnet/src/Pencil2.App/StudentProfile/Tabs/README.md)
- `StudentProfile/Tabs/README.md:26`: Lists the `SetNumber` invariant only for `FamilySize`, `SchoolingChildren`, `DistanceKm`, `CallsCount`, and `MeetingsCount`, omitting `GuidanceTabViewModel` (`LitArabic`, `LitFrench`, `LitEnglish`, `LitPhilosophy`, `LitHistory`, `SciMath`, `SciPhysics`, `SciSvt`, `LitAvg`, `SciAvg`, `AlignmentScore`, `LinkedFromGrades`, `GuidanceTabViewModel.cs:38-108`) and its public `SourceSubjects` property (`GuidanceTabViewModel.cs:110`).

## Pencil2.App.StudentProfile.Views (dotnet/src/Pencil2.App/StudentProfile/Views/README.md)
No drift detected.

## Pencil2.App.Students (dotnet/src/Pencil2.App/Students/README.md)
- `Students/README.md:36`: Names `IStudentListQuery/StudentCardQuery`, whereas `StudentsListViewModel.cs:35,39-40` uses `StudentQueryService`, `IStudentListQueryService`, and `IStudentCardQuery`.
- `Students/README.md:12,26`: Omits public `StudentsListViewModel` properties `PageSize`, `ShowSeal`, and `HasActiveSearch` (`StudentsListViewModel.cs:134,272,527`), `StudentEditorViewModel.CorrectAsync` / `CanCorrect` gating (`_editingId is not null`, `CorrectionEligibility.CanCorrectHistoricalYear`, and `Validate()`) (`StudentEditorViewModel.cs:317`), and `StudentMovementCorrectionEditorViewModel.UpdateValidation()` enforcing `HasChanges` and `EnrollmentExplicitlyReviewed` (`StudentMovementCorrectionEditorViewModel.cs:395-405`).

## Pencil2.App.Students.Views (dotnet/src/Pencil2.App/Students/Views/README.md)
No drift detected.

## Pencil2.App.Teachers (dotnet/src/Pencil2.App/Teachers/README.md)
- `Teachers/README.md:22`: Omits `TeacherStaffDialogs.DeleteTeacherRequest` and `TeacherStaffDialogs.RemoveAffiliationRequest` (`TeacherStaffDialogs.cs:13,20`).
- `Teachers/README.md:29`: Attributes rejecting `AffiliationSource.Ministry` records to `[TeachersViewModel.Correction.cs:CanCorrectAffiliations]`; `CanCorrectAffiliations` (`TeachersViewModel.Correction.cs:39-54`) only checks `_correctionDisposed`, `_correctionExecution`, `_correctionActorProvider`, `_messages`, `_affiliations.SupportsHistoricalCorrection`, `SelectedTeacher`, non-whitespace `SchoolYear`, and `CorrectionEligibility.CanCorrectHistoricalYear(..., Capability.TeachersWrite, SchoolYear)` — `AffiliationSource.Ministry` is rejected inside `BeginAffiliationCorrectionAsync` (`TeachersViewModel.Correction.cs:238-245`).

## Pencil2.App.Teachers.Views (dotnet/src/Pencil2.App/Teachers/Views/README.md)
- `Teachers/Views/README.md:17`: Claims `TeacherAffiliationCorrectionEditorView.xaml` overrides `FlowDirection="LeftToRight"` on `ProposedHoursCount`, `ProposedStartDate`, and `ProposedEndDate`; none of those bindings or `LeftToRight` overrides exist in `TeacherAffiliationCorrectionEditorView.xaml:1-109` (it binds `ProposedShouldExist`, `ProposedIsActive`, and `ProposedNote`).
- `Teachers/Views/README.md:18`: Claims `TeacherAssignmentCorrectionEditorView.xaml` overrides `FlowDirection="LeftToRight"` on `ProposedWeeklyHours`, `ProposedEffectiveFrom`, and `ProposedEffectiveTo`; none of those bindings or `LeftToRight` overrides exist in `TeacherAssignmentCorrectionEditorView.xaml:1-114` (it binds `ProposedConfidence`, `ProposedTargetCycleCode`, and `ProposedIsActiveText`).
- `Teachers/Views/README.md:19`: Claims `TeacherDetailView.xaml` overrides `LeftToRight` on `Teacher.Code`, `Teacher.Phone`, `Teacher.Email`, and `Teacher.HireDate`, enforces `SelectionMode="Single"` on `Assignments`, `Affiliations`, `Absences`, `Replacements`, and `InspectionVisits` grids, and gates actions on `CanWrite/CanAssign`; in `TeacherDetailView.xaml:228-378`, only `MoveCycleCode` (`line 228`) sets `FlowDirection="LeftToRight"`, only `AssignmentRows` (`line 238`) and `AffiliationRows` (`line 314`) `DataGrid`s exist (neither sets `SelectionMode="Single"` explicitly, and `Absences`/`Replacements`/`InspectionVisits` grids do not exist), and gating binds `CanReviewAssignments`, `CanCorrectAssignments`, and `CanCorrectAffiliations` (not `CanWrite` or `CanAssign`).
- `Teachers/Views/README.md:20`: Claims `TeacherEditorView.xaml` overrides `FlowDirection="LeftToRight"` on `Code`, `Phone`, `Email`, and `HireDate`; `TeacherEditorView.xaml:78-122` sets `FlowDirection="LeftToRight"` on `Ppr` (`line 84`), `FunctionCode` (`line 100`), `Phone` (`line 110`), and `Email` (`line 120`) (neither `Code` nor `HireDate` exists).
- `Teachers/Views/README.md:21`: Claims `SearchText` in `TeachersView.xaml` uses `DelayMs="250"` and controls gate on `CanWrite` and `CanAssign`; `TeachersView.xaml:61,205,376` uses `DelayMs="0"` (`line 61`), the unresolved grades `DataGrid` (`line 205`) omits `SelectionMode="Single"`, and only `CanCorrectAffiliations` (`lines 112, 122, 376`) gates controls (neither `CanWrite` nor `CanAssign` appears in XAML).

## Pencil2.App.Timetable (dotnet/src/Pencil2.App/Timetable/README.md)
- `Timetable/README.md:35`: Describes `CanSyncGrades` as `(GradeEntry/GradesWrite + TimetableWrite)`, whereas `TimetableRedistributionViewModel.CanSyncGrades` (`TimetableRedistributionViewModel.cs:149-151`) requires `_gradeReviewService is not null && _actorProvider is not null` and `Capability.GradesWrite` + `Capability.TimetableWrite` (`Capability.GradeEntry` is not referenced). Also `ReviewGradesCommand` requires `CanMutate && SyncGrades && _pendingAssignments.Count > 0 && (SemesterOne || SemesterTwo)` (`TimetableRedistributionViewModel.cs:203-204`).
- `Timetable/README.md:30`: Omits that `TimetableViewModel.ImportCommand` (`TimetableViewModel.cs:151-152`) requires `Capability.ImportWrite` and `TimetableViewModel.StrictRooms` (`TimetableViewModel.cs:217-227`) gates on `CanMutate` rather than `CanEditSchoolRules`.

## Pencil2.App.Timetable.Output (dotnet/src/Pencil2.App/Timetable/Output/README.md)
- `Timetable/Output/README.md:16-17`: Documents `ITimetablePrintDialog` (`ShowDialog()`, `PrintDocument(DocumentPaginator, string)`) and `WpfTimetablePrintDialog` in `FlowDocumentTimetablePrintService.cs`, neither of which exists in `FlowDocumentTimetablePrintService.cs:1-153` (`Print` directly instantiates `PrintDialog` at `FlowDocumentTimetablePrintService.cs:138`).

## Pencil2.App.Timetable.Views (dotnet/src/Pencil2.App/Timetable/Views/README.md)
- `Timetable/Views/README.md:18`: Claims `TimetableRedistributionView.xaml:IsEnabled` gates toolbar/pagination/sync actions on capability properties; `SaveCommand` button binds `IsEnabled="{Binding IsDirty}"` (`TimetableRedistributionView.xaml:65`, with capability gating inside `SaveCommand.CanExecute`), and `ResetSelectionsCommand` / pagination buttons bind non-capability state (`CanResetSelections`, `CanGoFirst`, `CanGoPrevious`, `CanGoNext`, `CanGoLast`).

## Pencil2.App.UnresolvedWorklist (dotnet/src/Pencil2.App/UnresolvedWorklist/README.md)
No drift detected.

## Pencil2.Application Blueprint (dotnet/src/Pencil2.Application/README.md)
No drift detected.

## Pencil2.Application.Absences (dotnet/src/Pencil2.Application/Absences/README.md)
No drift detected.

## Pencil2.Application.Aliases (dotnet/src/Pencil2.Application/Aliases/README.md)
No drift detected.

## Pencil2.Application.Auth (dotnet/src/Pencil2.Application/Auth/README.md)
No drift detected.

## Pencil2.Application.Calendar (dotnet/src/Pencil2.Application/Calendar/README.md)
No drift detected.

## Pencil2.Application.Common (dotnet/src/Pencil2.Application/Common/README.md)
No drift detected.

## Pencil2.Application.Data (dotnet/src/Pencil2.Application/Data/README.md)
No drift detected.

## Pencil2.Application.Exams (dotnet/src/Pencil2.Application/Exams/README.md)
No drift detected.

## Pencil2.Application.Grades (dotnet/src/Pencil2.Application/Grades/README.md)
No drift detected.

## Pencil2.Application.Grading (dotnet/src/Pencil2.Application/Grading/README.md)
No drift detected.

## Pencil2.Application.ImportCenter (dotnet/src/Pencil2.Application/ImportCenter/README.md)
No drift detected.

## Pencil2.Application.ImportCenter.Absences (dotnet/src/Pencil2.Application/ImportCenter/Absences/README.md)
No drift detected.

## Pencil2.Application.ImportCenter.Fet (dotnet/src/Pencil2.Application/ImportCenter/Fet/README.md)
No drift detected.

## Pencil2.Application.ImportCenter.Ministry (dotnet/src/Pencil2.Application/ImportCenter/Ministry/README.md)
No drift detected.

## Pencil2.Application.ImportCenter.NotesCc (dotnet/src/Pencil2.Application/ImportCenter/NotesCc/README.md)
No drift detected.

## Pencil2.Application.ImportCenter.Ppr (dotnet/src/Pencil2.Application/ImportCenter/Ppr/README.md)
No drift detected.

## Pencil2.Application.Issuance (dotnet/src/Pencil2.Application/Issuance/README.md)
No drift detected.

## Pencil2.Application.Levels (dotnet/src/Pencil2.Application/Levels/README.md)
No drift detected.

## Pencil2.Application.Profile (dotnet/src/Pencil2.Application/Profile/README.md)
No drift detected.

## Pencil2.Application.SettingsMin (dotnet/src/Pencil2.Application/SettingsMin/README.md)
No drift detected.

## Pencil2.Application.Staff (dotnet/src/Pencil2.Application/Staff/README.md)
No drift detected.

## Pencil2.Application.StageRules (dotnet/src/Pencil2.Application/StageRules/README.md)
No drift detected.

## Pencil2.Application.StageRules.Packages (dotnet/src/Pencil2.Application/StageRules/Packages/README.md)
No drift detected.

## Pencil2.Application.Students (dotnet/src/Pencil2.Application/Students/README.md)
No drift detected.

## Pencil2.Application.Teachers (dotnet/src/Pencil2.Application/Teachers/README.md)
No drift detected.

## Pencil2.Application.Timetable (dotnet/src/Pencil2.Application/Timetable/README.md)
No drift detected.

## Pencil2.Domain.Calendar (dotnet/src/Pencil2.Domain/Calendar/README.md)
No drift detected.

## Pencil2.Infrastructure Blueprint (dotnet/src/Pencil2.Infrastructure/README.md)
No drift detected.

## Pencil2.Infrastructure.AttadbirImport (dotnet/src/Pencil2.Infrastructure/AttadbirImport/README.md)
No drift detected.

## Pencil2.Infrastructure.Auth (dotnet/src/Pencil2.Infrastructure/Auth/README.md)
- `README.md:16` states `PasswordHasher.NeedsRehash` returns `true` "for all legacy `scrypt` hashes and any PBKDF2 iteration count differing from 600,000"; in `PasswordHasher.cs:51-57`, `NeedsRehash` also returns `true` for any malformed or non-4-part `storedHash` string (`parts.Length != 4 || parts[0] != "pbkdf2" || ...`).

## Pencil2.Infrastructure.Data (dotnet/src/Pencil2.Infrastructure/Data/README.md)
- `README.md:11` describes `Pencil2DbContext` as `public partial class Pencil2DbContext : DbContext`, omitting the `sealed` modifier declared in `Pencil2DbContext.Modules.cs:18` (`public sealed partial class Pencil2DbContext`).
- `README.md:21` summarizes `IdentityEntityConfigurations.cs`, `LookupChildEntityConfigurations.cs`, and `LookupIndexConfigurations.cs` with parenthetical `(and ...)` descriptions rather than enumerating 21 public entity configuration classes (`UserCycleAccessConfiguration`, `SettingRowConfiguration`, `SchoolIdentityRowConfiguration`, `PageRoleAccessConfiguration`, `LoginAttemptConfiguration`, `GradeLookupConfiguration`, `GradeImportBatchConfiguration`, `GradeImportChangeConfiguration`, `TeacherAssignmentLookupConfiguration`, `TeacherAffiliationLookupConfiguration`, `TeacherAliasLookupConfiguration`, `CoefficientRuleLookupConfiguration`, `ExamCountRuleLookupConfiguration`, `SubjectWeightRuleLookupConfiguration`, `SectionLookupConfiguration`, `LevelAliasLookupConfiguration`, `SubjectAliasLookupConfiguration`, `UserCycleAccessLookupConfiguration`, `CycleProfileAssignmentLookupConfiguration`, `AbsenceLookupIndexConfiguration`, `CorrespondenceLookupIndexConfiguration`).
- `README.md:44` states `Pencil2ServiceCollectionExtensions.AddPencil2Data` registers `Pencil2DbContextFactory`, whereas `ServiceCollectionExtensions.cs:44-54` registers `IDbContextFactory<Pencil2DbContext>` (implemented by `Pencil2DbContextFactory`), not `Pencil2DbContextFactory` directly.

## Pencil2.Infrastructure.Data.Grades (dotnet/src/Pencil2.Infrastructure/Data/Grades/README.md)
No drift detected.

## Pencil2.Infrastructure.Data.Lookups (dotnet/src/Pencil2.Infrastructure/Data/Lookups/README.md)
- `README.md:34` states `LookupSeeder.SeedAsync` updates existing official rows whenever incoming `seed_version` strictly exceeds stored `seed_version`, omitting that `LookupSeeder.cs:189` also skips inactive rows (`!isActive`) even when `seedVersion` increases; additionally, `ApplySeed(StreamMaster, ...)` (`LookupSeeder.cs:226-232`) does not update `LabelFr` or `SortOrder` unlike the other entity overloads.
- `README.md:29` documents `ReferenceDataSnapshot` without noting its `ProvenanceDocuments` member (`ReferenceDataLoader.cs:372-381`).
- `README.md` Invariants omit database constraints and indexes enforced in this directory: the partial unique index on `(teacher_id, school_year, alias_normalized) WHERE deleted_at IS NULL` (`LookupEntityConfigurations.cs:211-212`), `CK_level_aliases_level_no_wildcard` (`level_code <> '*'`, `LookupEntityConfigurations.cs:156-157`), the `Cycle` FK and partial unique index on `(SchoolYear, CycleCode, SourceName) WHERE deleted_at IS NULL` (`FetSectionMappingEntityConfiguration.cs:13-29`), and `CK_rule_change_log_action` (`RuleChangeLogEntityConfiguration.cs:16-17`).

## Pencil2.Infrastructure.Data.StageRules (dotnet/src/Pencil2.Infrastructure/Data/StageRules/README.md)
- `README.md:9` documents `EfReferenceDataService` as implementing `: IReferenceDataService`, omitting `IRuleCorrectionService` (`EfReferenceDataService.cs:21`: `public sealed partial class EfReferenceDataService : IReferenceDataService, IRuleCorrectionService`).
- `README.md:26` states `RulePolicyWriteGuard.RequireYear` requires the current open school year or an active confirmed correction plan (`RuleCorrectionPlan` or `RulePackageCorrectionPlan`), throwing on closed historical years. In `RulePolicyWriteGuard.cs:41-60`, confirmed correction plans are checked only in the `else if` branch (`year != currentYear`), so a closed current year does not accept a correction plan, and all rejections throw `BusinessRuleException` with `AcademicWriteGuardErrorCodes.NonCurrentYear` rather than `YearClosed`.

## Pencil2.Infrastructure.Encryption (dotnet/src/Pencil2.Infrastructure/Encryption/README.md)
- `README.md:27` states `DatabaseKeyManager` writes and updates `keys.json`, `.tmp`, and `.bak` files. In `DatabaseKeyManager.cs:1131-1142`, `DatabaseKeyManager` never creates `.bak` files: it calls `File.Replace(tempPath, _keyFilePath, destinationBackupFileName: null)` and explicitly deletes any existing `.bak` (`TryDeleteFile(_keyFilePath + ".bak")`).
- `README.md:15` documents `ScryptKdf` as exposing only `DeriveKey(byte[], byte[], int, int, int, int)`, omitting public constants `ElectronN`, `ElectronR`, `ElectronP`, `ElectronKeyLength`, `ElectronSaltLength` (`ScryptKdf.cs:18-22`) and the two `string`-accepting `DeriveKey` overloads (`ScryptKdf.cs:28, 90, 101`).
- `README.md:22` cites PBKDF2-SHA256 (600,000 iterations) for `DatabaseKeyManager.Initialize` without noting that the recovery key slot uses `const int recoveryIterations = 100_000` (`DatabaseKeyManager.cs:878`).
- `README.md:21` cites `[SqliteConnectionFactory.cs:SqliteConnectionFactory.ApplyKey]`, which is a `private static` helper (`SqliteConnectionFactory.cs:114`).

## Pencil2.Infrastructure.ImportCenter.Readers (dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/README.md)
- `README.md:33` claims `XlsReader.CanRead` and `XlsxReader.CanRead` guard against temporary Excel lock files (`~$*`). Neither `XlsReader.CanRead` (`XlsReader.cs:16-20`) nor `XlsxReader.CanRead` (`XlsxReader.cs:11-15`) checks for `~$` prefixes; only `MassarAbsenceLayout.CanRead` (`MassarAbsenceLayout.cs:80`), `NotesCcLayout.CanRead` (`NotesCcLayout.cs:67`), and `PprXmlReader.IsXmlFileName` (`PprXmlReader.cs:69`) reject `~$*` lock files.
- `README.md:29` states `FetReader.ReadDocumentAsync` / `LoadStableDocumentAsync` accepts `<Activities_Timetable>` without noting it is restricted to `.xml` files (`FetReader.cs:104-105`), and refers to throwing `CompanionMismatch`, whereas `FetReader` throws `ImportReadException` with code `ImportErrorCodes.FetCompanionMismatch` (`FetReader.cs:358-361`) while `CompanionMismatch` is a private helper (`FetReader.cs:575-576`).
- `README.md:31` attributes the missing `NotesCC` worksheet check to `NotesCcLayout.EnsureFingerprint`, whereas missing worksheet validation is performed by `OpenVerifiedSheet` (`NotesCcLayout.cs:82-89`) and `EnsureFingerprint` (`NotesCcLayout.cs:95-110`) checks tag count and assessment markers.
- `README.md:15` omits `RowKeys` (`MassarAbsenceLayout.cs:58-70`) and `EmptyCodeLookaheadRows` (`MassarAbsenceLayout.cs:30`) on `MassarAbsenceLayout`.
- `README.md:7-8, 24` duplicates the `./Fet/README.md` subdirectory link.

## Pencil2.Infrastructure.ImportCenter.Readers.Fet (dotnet/src/Pencil2.Infrastructure/ImportCenter/Readers/Fet/README.md)
No drift detected.

## Pencil2.Infrastructure.Importer (dotnet/src/Pencil2.Infrastructure/Importer/README.md)
- `README.md:19` states `ElectronDbImporter.ImportCoreAsync` "rejects source tables absent from both `OrderedTables` and `DropTables`"; `ElectronDbImporter.cs:126-131` checks `!ImportTables.IsDropped(unknown)`, which also permits tables matching `sync_`, `owner_sync_`, or `license` prefixes.
- `README.md:27` states `ElectronDbImporter.ImportCoreAsync` "runs `GradeAssessmentBackfill.RunAsync` and `AbsenceDayBackfill.RunAsync` post-commit when `DryRun == false`", omitting that both post-commit backfills are skipped when `_services?.GetService<AmbientDbScope>()` is `null` (`ElectronDbImporter.cs:215-219, 240-244`) and that non-cancellation exceptions are recorded as `PostCommitWarnings` rather than failing the import.

## Pencil2.Infrastructure.Importer.LookupResolve (dotnet/src/Pencil2.Infrastructure/Importer/LookupResolve/README.md)
- `README.md:12` lists nonexistent methods `GetCandidates`, `ResolveAlias`, and `ResolveLabel` on `LookupCatalog`; the actual public query members on `LookupCatalog` (`LookupCatalog.cs:86-125`) are `IsKnownCycle`, `KnownCycles`, `TryExactGlobal`, `TryExactScoped`, `AliasCandidates`, `LabelCandidates`, `Candidates`, `CandidateCode`, and `ScopedCodes`.
- `README.md:25-26` omits the public DTO records in `AliasMigration.cs` (`LevelAliasRow`, `SubjectAliasRow`, `TeacherAliasRow`, `SectionAliasRow`, `NameAliasRetirementPlan`, `AliasMigrationResult`, `AliasTableMigrationResult`, `AliasGlobalsMigrationResult`, `AliasSectionMigrationResult`, `AliasRetirementMigrationResult`, `SubjectUsageMap` at `AliasMigration.cs:16-31, 280-313, 1019`) and `SectionLevelBackfill.cs` (`SectionLevelUpdate`, `SectionLevelBackfillResult` at `SectionLevelBackfill.cs:13-21`).
- `README.md` Invariants omit the `Capability.ImportWrite` authorization requirement on `UnresolvedWorklistService.AcceptSuggestionAsync` and `RejectAsync` (`UnresolvedWorklistService.cs:87, 146`), and that `LookupValueResolver.ResolveNormalized` refuses auto-apply when scope is empty (`LookupRules.NormalizedNoScope`) or cross-cycle (`LookupRules.NormalizedCrossCycle`) (`LookupValueResolver.cs:137-149`).

## Pencil2.Infrastructure.Migrations (dotnet/src/Pencil2.Infrastructure/Migrations/README.md)
- `README.md:36` instructs deleting `%LocalAppData%\Pencil2\keys.json (and keys.json.bak, keys.json.tmp)`, referencing `keys.json.bak` even though `DatabaseKeyManager` (`Encryption/DatabaseKeyManager.cs:1131-1142`) passes `destinationBackupFileName: null` to `File.Replace` and explicitly deletes any existing `.bak` file.

## Pencil2.Infrastructure.Repositories (dotnet/src/Pencil2.Infrastructure/Repositories/README.md)
No drift detected.

## Pencil2.Infrastructure.reference-data (dotnet/src/Pencil2.Infrastructure/reference-data/README.md)
No drift detected.

## Pencil2.UI (dotnet/src/Pencil2.UI/README.md)
- `dotnet/src/Pencil2.UI/README.md:22` claims `DateRangePicker` suppresses `Validation.ErrorTemplate` via `Ui.EmptyErrorTemplate` and highlights `Pencil.Danger` on `Validation.HasError="True"` or `ctl:FormField.HasError="True"`. In `dotnet/src/Pencil2.UI/Themes/Templates.Layout.xaml:653-800`, the `DateRangePicker` style does not set `Validation.ErrorTemplate` and only triggers `Pencil.Danger` on `ctl:FormField.HasError="True"` (`dotnet/src/Pencil2.UI/Themes/Templates.Layout.xaml:790-792`), not `Validation.HasError="True"`.
- `dotnet/src/Pencil2.UI/README.md:13` lists keyed styles in `Components.xaml` and layout/typography dictionaries but omits `Ui.IconBadge` (`dotnet/src/Pencil2.UI/Themes/Components.xaml:56-64`), `Ui.FilterPanel` (`dotnet/src/Pencil2.UI/Themes/Components.xaml:66-73`), and all keyed styles/templates defined in `Themes/Controls.Buttons.xaml` (`Ui.ButtonTemplate`, `Ui.Button`, `Ui.Button.Secondary`, `Ui.Button.Primary`, `Ui.Button.Danger`, `Ui.Button.DangerOutline`, `Ui.Button.Ghost`, `Ui.Button.Icon`, `Ui.Button.Toolbar`, `Ui.Button.FilterPill`, `Ui.Button.DataGridHeader`, `Ui.Button.Card`), `Themes/Controls.Inputs.xaml` (`Ui.EmptyErrorTemplate`, `Ui.ToggleButton.Bare`, `Ui.ComboBoxToggleTemplate`, `Ui.ComboBoxItemStyle`), `Themes/Controls.Data.xaml` (`Ui.ScrollPageButton`, `Ui.ScrollThumb`, `Ui.ScrollBarVertical`, `Ui.ScrollBarHorizontal`, `Ui.ColumnHeaderGripper`, `Ui.DataGrid.StretchHeader`, `Ui.DataGridScrollViewerTemplate`, `Ui.DataGrid.Comfortable`, `Ui.Cell.Number`, `Ui.Cell.Center`, `Ui.Cell.Wrap`, `Ui.Cell.NumberMuted`), and `Themes/Controls.Containers.xaml` (`Ui.Window`, `Ui.ExpanderHeader`).

## Pencil2.UI.Controls (dotnet/src/Pencil2.UI/Controls/README.md)
- `dotnet/src/Pencil2.UI/Controls/README.md:38` states `DialogWindow.FocusInitial` "focuses `IsCancel`/non-default buttons first on `DialogSeverity.Danger`", omitting that when `requireInput` is `true`, `FocusInitial` (`dotnet/src/Pencil2.UI/Controls/DialogWindow.xaml.cs:147-151`) focuses `InputBox` and returns early regardless of `severity`.
- Missing behavioral/side-effect coverage for interactive close/clear handlers:
  - `DetailDrawer` sets `IsOpen = false` on `Key.Escape` (`dotnet/src/Pencil2.UI/Controls/DetailDrawer.cs:85-94`), `PART_Close` click (`DetailDrawer.cs:108`), and `PART_Scrim` `MouseLeftButtonDown` (`DetailDrawer.cs:110`).
  - `DateRangePicker` closes `IsDropDownOpen = false` on `Key.Escape` (`dotnet/src/Pencil2.UI/Controls/DateRangePicker.cs:205-213`) and resets `_awaitingEndDate`/`_rangeStart`/`IsDropDownOpen` in `OnPopupClosed` (`DateRangePicker.cs:253-261`).
  - `InfoBar` sets `IsOpen = false` on `PART_CloseButton` click (`dotnet/src/Pencil2.UI/Controls/InfoBar.cs:83`).
  - `SearchBox` clears `_input.Text`, `_input.SearchText`, and focuses `_input` on `PART_Clear` click (`dotnet/src/Pencil2.UI/Controls/SearchBox.cs:98-109`).

## Pencil2.UI.Theming (dotnet/src/Pencil2.UI/Theming/README.md)
No drift detected.

## NavPerf (dotnet/tools/NavPerf/README.md)
- `dotnet/tools/NavPerf/README.md:10` describes `NavPerf.Options` as a "configuration record", whereas `Options` is an `internal sealed class Options` (`dotnet/tools/NavPerf/Options.cs:167`), not a `record`.
- `dotnet/tools/NavPerf/README.md:26` states `Program.Main` exits with code `1` on "fatal, UI, or combine errors", omitting that host setup failure (`HarnessHost.CreateAsync`) also exits with code `1` (`dotnet/tools/NavPerf/Options.cs:68-72`).
- `dotnet/tools/NavPerf/README.md:38` states `ReportWriter.Combine` writes `results.md` and `raw.txt` to `options.OutputDir`, omitting that it also writes the combined compact table to `<WorkspaceRoot>/.scratch/navperf/measurements.md` (`dotnet/tools/NavPerf/ReportWriter.cs:117-127`).
- Missing internal type coverage in `Interface`: `Results.cs:Stats` (`dotnet/tools/NavPerf/Results.cs:130-140`) and `StallSampler.cs:Sample` / `WindowStats` (`dotnet/tools/NavPerf/StallSampler.cs:175-184`).

## SyntheticDb (dotnet/tools/SyntheticDb/README.md)
No drift detected.
