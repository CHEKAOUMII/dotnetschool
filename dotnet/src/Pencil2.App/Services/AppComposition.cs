// Composition root for application services, session glue and module ports.
// Real adapters: students, absences, correspondence, settings, school identity,
// users/login, page access. Everything else is bound to UnavailablePort<T> until
// its persistence adapter exists (see docs/dotnet-migration/decisions.md).
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Documents;
using Pencil2.App.Absences.Documents;
using Pencil2.App.Correspondence;
using Pencil2.App.Councils;
using Pencil2.App.Dashboard;
using Pencil2.App.Navigation;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Settings;
using Pencil2.App.Shell;
using Pencil2.App.Startup;
using Pencil2.App.Students;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Councils;
using Pencil2.Application.Data;
using Pencil2.Application.Exams;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.ImportCenter.Ppr;
using Pencil2.Application.Issuance;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.App.StudentProfile;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Reporting;
using Serilog;

namespace Pencil2.App.Services;

public static class AppComposition
{
    /// <summary>
    /// Session + audit user. Order is not significant: AddPencil2Data registers
    /// its fallback with TryAdd, and the context factory resolves the last
    /// ICurrentUser registration, so SessionCurrentUser wins either way.
    /// </summary>
    public static IServiceCollection AddPencil2Session(this IServiceCollection services)
    {
        services.AddSingleton<SessionContext>();
        services.AddSingleton<ICurrentUser, SessionCurrentUser>();
        services.AddSingleton<AppSession>(sp =>
        {
            PilotSessionState? pilotSession = sp.GetService<PilotSessionState>();
            var session = new AppSession(
                sp.GetRequiredService<SessionContext>(),
                () => sp.GetRequiredService<IStudentRepository>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetService<Pencil2.Application.Calendar.ISchoolCalendar>(),
                pilotSession);
            ImportStageStore stageStore = sp.GetRequiredService<ImportStageStore>();
            session.ContextChanged += () => stageStore.InvalidatePending();
            // Pending import previews are invalidated when destination preparation
            // starts (while the old destination is still published), so an old
            // preview can never be claimed once a switch begins; the committed
            // notification at publication invalidates anything staged meanwhile.
            session.DestinationPreparing += _ => stageStore.InvalidatePending();
            return session;
        });
        services.AddSingleton<IActorProvider>(sp => sp.GetRequiredService<AppSession>());
        services.AddSingleton<ICorrectionSession>(sp => sp.GetRequiredService<AppSession>());
        services.AddSingleton<ICycleProvider>(sp => sp.GetRequiredService<AppSession>());
        services.AddSingleton<ISchoolYearProvider>(sp => sp.GetRequiredService<AppSession>());
        services.AddSingleton<Pencil2.Application.Staff.ISchoolYearProvider>(sp =>
            sp.GetRequiredService<ISchoolYearProvider>());
        services.AddSingleton<ISchoolYearActivationHooks>(sp => sp.GetRequiredService<AppSession>());
        services.AddSingleton<IDestinationSwitchCoordinator>(sp => sp.GetRequiredService<AppSession>());
        services.AddSingleton<ISessionSwitchGate>(sp => sp.GetRequiredService<AppSession>());
        // The shell is created after DI, so this singleton is attached in App.xaml.cs.
        services.AddSingleton<DestinationSwitchBridge>();
        services.AddSingleton<IDestinationSwitcher>(sp => sp.GetRequiredService<DestinationSwitchBridge>());
        // One-shot hand-off from the old import-center page to the one built after
        // the one-click destination switch (design §7.2, R4.4).
        return services;
    }

    public static IServiceCollection AddPencil2Application(this IServiceCollection services)
    {
        services.AddCorrectionExecution();
        services.AddSingleton<IUserPrompts, WpfUserPrompts>();
        // Tenant admission pin (wave-3 batch 08): the active pilot session's
        // school identity, when a pilot session exists; null in local mode.
        services.AddSingleton(sp =>
        {
            var pilot = sp.GetService<PilotSessionState>();
            bool enabled = DirectorLicensing.DirectorLicensingOptions.FromEnvironment().Enabled ||
                DirectorLicenseDocumentGate.ReadEnabled(sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>());
            return new DirectorLicenseDocumentGate(enabled,
                pilot is null ? null : new PilotSessionDirectorLicenseVerifier(pilot), () => pilot?.School);
        });
        services.AddSingleton<DocumentOutputService>(sp => new DocumentOutputService(
            sp.GetRequiredService<SessionContext>(),
            sp.GetService<ISessionSwitchGate>(),
            () => sp.GetService<PilotSessionState>()?.School,
            sp.GetRequiredService<DirectorLicenseDocumentGate>()));
        services.AddSingleton<IDocumentOutputService>(sp => sp.GetRequiredService<DocumentOutputService>());
        services.AddSingleton<IDocumentPreviewPresentation>(sp => sp.GetRequiredService<DocumentOutputService>());
        services.AddSingleton<IModuleAvailability, ModuleAvailability>();
        services.AddTransient<Pencil2.Application.Auth.IAcademicWriteGuard, Pencil2.Application.Auth.AcademicWriteGuard>();
        services.AddTransient<Pencil2.Application.Calendar.SchoolCalendarService>();
        services.AddSingleton<StartupCoordinator>();
        services.AddSingleton<IFirstRunSetup, FirstRunSetupService>();
        // No local IPageAccessStore: the fixed role matrix (ADR 0004) is the only
        // local authority. Pilot mode registers PilotPageAccessStore, which
        // narrows the matrix from the server bootstrap for the signed-in role.

        // Real, persistence-backed application services.
        services.AddTransient<StudentQueryService>();
        services.AddTransient<StudentTransferService>();
        services.AddTransient<IStudentTransferOperations>(sp => sp.GetRequiredService<StudentTransferService>());
        services.AddTransient<Pencil2.App.Students.StudentMovementReports>();
        services.AddTransient<ISectionLevelProvider, SectionLevelProvider>();
        services.AddTransient<IStudentListPageStore, EfStudentListPageStore>();
        services.AddTransient<IStudentListQueryService>(sp => new StudentListQueryService(
            sp.GetRequiredService<StudentQueryService>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<ISectionLevelProvider>(),
            sp.GetRequiredService<IStudentListPageStore>(),
            sp.GetRequiredService<IStudentAgeRiskQueryService>()));
        // Task 15: the card query degrades gracefully when a store is missing or
        // fail-closed (UnavailablePort), so the stores resolve leniently here.
        services.AddTransient<IStudentCardQuery>(sp => new StudentCardQuery(
            sp.GetRequiredService<IActorProvider>(),
            sp.GetService<IAbsenceRepository>(),
            sp.GetService<IGradeStore>(),
            sp.GetService<IStageRuleSetStore>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<ISectionLevelProvider>()));
        services.AddTransient<IStudentListPrintService, FlowDocumentStudentListPrintService>();
        services.AddTransient<ICalculationIssuanceStore, EfCalculationIssuanceStore>();
        services.AddTransient<IProfilePrinterAdapter, WpfProfilePrinterAdapter>();
        services.AddTransient<IStudentProfilePrintCoordinator, StudentProfilePrintCoordinator>();
        services.AddTransient<IStudentProfilePrintService, StudentProfilePrintService>();
        services.AddTransient<StudentProfileViewModel>();
        services.AddSingleton<Func<StudentProfileViewModel>>(sp =>
            () => ActivatorUtilities.CreateInstance<StudentProfileViewModel>(sp));
        // Unresolved-reference worklist (re-resolve callback unwired: no runtime
        // re-import API exists; Accept/Reject/Refresh are fully functional).
        services.AddTransient<Pencil2.Infrastructure.Importer.LookupResolve.UnresolvedWorklistService>();
        services.AddTransient<StudentCommandService>();
        services.AddTransient<IStudentYearClear>(sp => sp.GetRequiredService<StudentCommandService>());
        services.AddSingleton<IHolidayProvider, Pencil2.Infrastructure.Data.DatabaseHolidayProvider>();
        services.AddTransient<AbsenceService>();
        services.AddTransient<CorrespondenceService>();
        services.AddTransient<SchoolFileCorrespondenceService>();
        services.AddTransient<ISchoolFileCorrespondence>(sp => sp.GetRequiredService<SchoolFileCorrespondenceService>());
        services.AddTransient<RosterArchiveService>();
        services.AddTransient<Pencil2.App.Correspondence.Documents.SchoolFileLetterOutput>();
        services.AddTransient<IAbsenceDocumentOutput, AbsenceDocumentOutput>();
        services.AddTransient<SettingsMinService>();
        services.AddTransient<LevelAgePolicyService>();
        services.AddTransient<Pencil2.App.Settings.AgePolicySettingsViewModel>();
        services.AddTransient<StudentAgeRiskQueryService>();
        services.AddTransient<IStudentAgeRiskQueryService>(sp =>
            sp.GetRequiredService<StudentAgeRiskQueryService>());
        services.AddTransient<ISchoolIdentityImageNormalizer, Pencil2.App.Settings.WpfSchoolIdentityImageNormalizer>();
        services.AddTransient<Pencil2.App.Settings.ISchoolIdentityImagePicker, Pencil2.App.Settings.WpfSchoolIdentityImagePicker>();
        services.AddTransient<ISchoolIdentityService, SchoolIdentityService>();
        Action<Exception, long> reportPromotionFailure = static (ex, userId) =>
            Log.Error(ex, "DB-key password slot promotion failed for user {UserId}", userId);
        services.AddTransient<UserAdminService>(sp =>
            ActivatorUtilities.CreateInstance<UserAdminService>(sp, reportPromotionFailure));
        services.AddTransient<LoginService>(sp =>
            ActivatorUtilities.CreateInstance<LoginService>(sp, reportPromotionFailure));
        services.AddTransient<IDashboardQuery, StudentDashboardQuery>();
        services.AddTransient<Pencil2.Application.Staff.IInspectorService, Pencil2.Application.Staff.InspectorService>();
        services.AddTransient<Pencil2.Application.Staff.IStaffAttendanceService, Pencil2.Application.Staff.StaffAttendanceService>();
        services.AddTransient<Pencil2.Application.Staff.WorkCertificateService>();
        services.AddTransient<Pencil2.Application.Staff.StaffMinutesService>();
        services.AddTransient<Pencil2.Application.Staff.IStaffOfficeExporter,
            Pencil2.Infrastructure.Reporting.OpenXmlStaffOfficeExporter>();
        services.AddTransient<Pencil2.App.Staff.IStaffSaveFileDialog,
            Pencil2.App.Staff.WpfStaffSaveFileDialog>();
        services.AddTransient<Pencil2.App.Staff.StaffDocumentOutput>();
        services.AddTransient<Pencil2.Application.Staff.ICompensationService, Pencil2.Application.Staff.CompensationService>();
        services.AddTransient<Pencil2.App.Staff.ICompensationPrintService,
            Pencil2.App.Staff.FlowDocumentCompensationPrintService>();
        services.AddTransient<Pencil2.Application.Staff.IStaffSectionCatalog,
            Pencil2.Application.Staff.StudentSectionCatalog>();
        services.AddTransient<Pencil2.Application.Staff.IMentionIndex, Pencil2.Application.Staff.MentionIndex>();
        services.AddTransient<Pencil2.Application.Staff.ITagNoteService, Pencil2.Application.Staff.TagNoteService>();
        Action<Exception, DateOnly, int> reportSeedFailure = static (ex, date, count) =>
            Log.Warning(ex, "Daily report compensation seed failed for {Date} ({Count} rows)", date, count);
        services.AddTransient<Pencil2.Application.Staff.IDailyReportService>(sp =>
            ActivatorUtilities.CreateInstance<Pencil2.Application.Staff.DailyReportService>(sp, reportSeedFailure));

        services.AddTransient<Pencil2.App.Staff.IDailyReportPrintService,
            Pencil2.App.Staff.FlowDocumentDailyReportPrintService>();
        services.AddTransient<Pencil2.Application.Staff.ITeacherPerformanceService,
            Pencil2.Application.Staff.TeacherPerformanceService>();
        services.AddTransient<Pencil2.App.Services.ICsvExportSink,
            Pencil2.App.Services.SaveFileDialogCsvExportSink>();
        services.AddTransient<Pencil2.App.Staff.IPerformancePrintService,
            Pencil2.App.Staff.FlowDocumentPerformancePrintService>();
        services.AddTransient<Pencil2.App.Teachers.ITeacherListPrintService,
            Pencil2.App.Teachers.FlowDocumentTeacherListPrintService>();
        services.AddTransient<Pencil2.App.Teachers.Documents.ITeacherDocumentPrintService,
            Pencil2.App.Teachers.Documents.FlowDocumentTeacherDocumentPrintService>();
        services.AddTransient<Pencil2.App.Teachers.TeacherWorkspaceViewModel>();
        services.AddTransient<Pencil2.Application.Teachers.TeacherProfileService>();
        services.AddTransient<Pencil2.Application.Teachers.TeacherTeachingDataService>();

        // Reference-data reads/writes and the RuleEdit gate.
        services.AddReferenceDataServices();

        // Services over ports with no adapter yet (fail closed).
        services.AddTransient<TeacherService>();
        services.AddTransient<AffiliationService>();
        services.AddTransient<Pencil2.Application.Teachers.AssignmentReviewService>();
        services.AddTransient<Pencil2.App.Teachers.TeacherDetailViewModel>();
        services.AddTransient<Pencil2.App.Teachers.TeacherEditorViewModel>();
        services.AddTransient<ProfileTabService>();
        services.AddTransient<IStudentProfileQuery, StudentProfileQuery>();
        services.AddTransient<GradeService>();
        services.AddTransient<IClassResultsCalculationService, ClassResultsCalculationService>();
        services.AddTransient<IGradeGroupedResultsQuery>(sp => sp.GetRequiredService<IClassResultsCalculationService>());
        services.AddTransient<IMassarAverageWorkbookReader,
            Pencil2.Infrastructure.ImportCenter.Readers.MassarAverageWorkbookReader>();
        services.AddTransient<IMassarAverageComparisonService, MassarAverageComparisonService>();
        services.AddTransient<IPeriodicGradeSheetQuery, PeriodicGradeSheetService>();
        services.AddTransient<Pencil2.App.Grades.Documents.IPeriodicGradeSheetPrintService,
            Pencil2.App.Grades.Documents.FlowDocumentPeriodicGradeSheetPrintService>();
        services.AddTransient<Pencil2.App.Grades.PeriodicGradeSheetsViewModel>();
        services.AddTransient<IExamPaperTracking, ExamPaperTrackingService>();
        services.AddTransient<Pencil2.App.Grades.Documents.IExamPaperTrackingPrintService,
            Pencil2.App.Grades.Documents.FlowDocumentExamPaperTrackingPrintService>();
        services.AddTransient<Pencil2.App.Grades.ExamPaperTrackingViewModel>();
        services.AddTransient<IContinuousAssessmentMarksQuery, ContinuousAssessmentMarksService>();
        services.AddTransient<Pencil2.App.Grades.ContinuousAssessmentMarksViewModel>();
        services.AddTransient<Pencil2.Application.Councils.ClassCouncilService>();
        services.AddTransient<Pencil2.App.Councils.Documents.IClassCouncilPrintService,
            Pencil2.App.Councils.Documents.FlowDocumentClassCouncilPrintService>();
        services.AddTransient<Pencil2.App.Councils.ClassCouncilViewModel>();
        services.AddTransient<OrientationService>();
        services.AddTransient<Pencil2.App.Orientation.Documents.IOrientationPrintService,
            Pencil2.App.Orientation.Documents.FlowDocumentOrientationPrintService>();
        services.AddTransient<Pencil2.App.Orientation.OrientationViewModel>();
        services.AddTransient<StageTransitionService>();
        // Import Center real pipeline (Phase A: students + readers)
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.XlsxReader>();
        services.AddTransient<Pencil2.Application.Students.IStudentAccessWorkbook,
            Pencil2.Infrastructure.ImportCenter.Readers.MassarStudentAccessWorkbook>();
        services.AddTransient<Pencil2.App.Students.Documents.StudentAccessOutput>();
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.XlsReader>();
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.CsvReader>();
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.NotesCcReader>();
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.PprXmlReader>();
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.FetReader>();
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.MassarAbsenceReader>();
        services.AddTransient<IMassarAbsenceIdentityProbe, Pencil2.Infrastructure.ImportCenter.Readers.MassarAbsenceIdentityProbe>();
        services.AddTransient<INotesCcIdentityProbe, Pencil2.Infrastructure.ImportCenter.Readers.NotesCcIdentityProbe>();
        services.AddTransient<IImportValidator, StudentsValidator>();
        services.AddTransient<IImportValidator, StudentStatusValidator>();
        foreach (ImportKind transferKind in new[] { ImportKind.StudentArrivals, ImportKind.StudentDepartures })
        {
            services.AddTransient<IImportReader>(_ => new Pencil2.Infrastructure.ImportCenter.Readers.MassarStudentTransferReader(transferKind));
            services.AddTransient<IImportValidator>(sp => new StudentTransferImport(
                transferKind, sp.GetRequiredService<IStudentTransferStore>(),
                sp.GetRequiredService<IStudentRepository>(), sp.GetRequiredService<IAcademicWriteGuard>()));
            services.AddTransient<IImportCommitter>(sp => new StudentTransferImport(
                transferKind, sp.GetRequiredService<IStudentTransferStore>(),
                sp.GetRequiredService<IStudentRepository>(), sp.GetRequiredService<IAcademicWriteGuard>()));
        }
        services.AddTransient<IImportValidator, GradesValidator>();
        services.AddTransient<IImportValidator, PprTeachersValidator>();
        services.AddTransient<IImportValidator, FetTimetableValidator>();
        services.AddTransient<IImportValidator, Pencil2.Application.ImportCenter.Absences.AbsencesValidator>();
        services.AddTransient<IImportCommitter, StudentsCommitter>();
        services.AddTransient<IImportCommitter, StudentStatusCommitter>();
        services.AddTransient<IImportCommitter, GradesCommitter>();
        services.AddTransient<IImportCommitter, PprTeachersCommitter>();
        services.AddTransient<IImportCommitter, FetTimetableCommitter>();
        services.AddTransient<IImportCommitter, Pencil2.Application.ImportCenter.Absences.AbsencesCommitter>();
        services.AddTransient<FetTeacherMappingService>();
        services.AddTransient<FetSubjectMappingService>();
        services.AddTransient<FetSectionMappingService>();
        services.AddTransient<GradeImportUndoService>();
        services.AddTransient<IGradeImportUndo>(sp => sp.GetRequiredService<GradeImportUndoService>());
        services.AddSingleton<ImportStageStore>();
        // Typed import-attempt metadata history (ticket 04, metadata milestone).
        services.AddTransient<ImportBatchHistoryService>();
        services.AddTransient<ImportAttemptRecovery>();
        services.AddTransient<ImportPipeline>(sp =>
        {
            ILocalizer localizer = sp.GetRequiredService<ILocalizer>();
            return new ImportPipeline(
                sp.GetServices<IImportReader>(),
                sp.GetServices<IImportValidator>(),
                sp.GetServices<IImportCommitter>(),
                sp.GetRequiredService<IActorProvider>(),
                key => localizer.GetString(key),
                sp.GetService<IImportAuditSink>(),
                sp.GetRequiredService<Pencil2.Application.Data.IUnitOfWork>(),
                logFailure: ex =>
                {
                    string id = CommandErrorSink.NewErrorId();
                    if (ex is UserFacingException uex)
                    {
                        Serilog.Log.Information(
                            "Import failure {ErrorId} {ExceptionType} {ErrorCode}: {UserMessage}",
                            id,
                            uex.GetType().Name,
                            uex.Code,
                            uex.Message);
                    }
                    else
                    {
                        Serilog.Log.Error(ex, "Import failure {ErrorId}", id);
                    }

                    return id;
                },
                stages: sp.GetRequiredService<ImportStageStore>(),
                guard: sp.GetService<Pencil2.Application.Auth.IAcademicWriteGuard>(),
                batchStore: sp.GetRequiredService<IImportBatchStore>(),
                clock: sp.GetService<TimeProvider>(),
                switchGate: sp.GetService<ISessionSwitchGate>());
        });
        services.AddTransient<Pencil2.App.ImportCenter.ImportCenterViewModel>();
        services.AddSingleton(sp =>
        {
            var handoff = new Pencil2.App.ImportCenter.StudentAccessCodesHandoffStore();
            sp.GetRequiredService<AppSession>().ContextChanged += handoff.ClearAll;
            return handoff;
        });
        services.AddTransient<Pencil2.App.ImportCenter.PilotMassarRosterPreviewViewModel>();
        services.AddTransient<Pencil2.App.Absences.DailyAbsencesViewModel>();

        // Timetable Rebuild: Validator, Save Service, and Shared Workspace Session
        services.AddSingleton<ITimetableValidator, TimetableValidator>();
        services.AddTransient<ITimetableSaveService, TimetableSaveService>();
        services.AddTransient<ITimetableGradeSyncParticipantFactory, GradeReassignmentParticipantFactory>();
        services.AddTransient<GradeReassignmentReviewService>();
        services.AddSingleton<ITimetableWorkspaceSession, TimetableWorkspaceSession>();
        services.AddSingleton<INavigationLeaveGuard, TimetableNavigationLeaveGuard>();
        services.AddTimetableOutputServices();
        services.AddTransient<ICandidateTeachersProvider, TimetableCandidateTeachersProvider>();
        services.AddTransient<Pencil2.App.Timetable.TimetableRedistributionViewModel>();

        AddUnavailable<IStageTransitionRepository>(services);
        // IGradeStore is real now (EfGradeStore, registered by the Infrastructure layer).
        services.AddSingleton<IStageRuleSetStore, Pencil2.Infrastructure.Data.StageRules.EfStageRuleSetStore>();
        services.AddTransient<ITimetableQuery, JsonTimetableQuery>();
        services.AddTransient<Pencil2.App.Timetable.TimetableViewModel>();
        AddUnavailable<IExamScheduleService>(services);
        AddUnavailable<IReportRenderer>(services);
        AddUnavailable<IStudentStatusExcelExporter>(services);
        AddUnavailable<IPilotMassarRosterPreviewClient>(services);

        // Exam-proctor/other VMs without ports resolve as plain types.
        return services;
    }

    private static void AddUnavailable<T>(IServiceCollection services)
        where T : class =>
        services.AddSingleton<T>(_ => UnavailablePort.Create<T>());

    /// <summary>
    /// Replaces local SQLite persistence/access adapters with fail-closed HTTPS pilot adapters
    /// when <see cref="ServerPilotOptions.Enabled"/> is true.
    /// </summary>
    public static IServiceCollection AddPencil2PilotOverrides(this IServiceCollection services)
    {
        services.AddSingleton<IModuleAvailability>(sp =>
            new PilotModuleAvailability(new ModuleAvailability(sp), sp.GetService<PilotSessionState>()));
        services.AddSingleton<IStudentListFilterStore, InMemoryStudentListFilterStore>();

        services.AddSingleton<PilotHolidayProvider>();
        services.AddSingleton<IHolidayProvider>(sp => sp.GetRequiredService<PilotHolidayProvider>());
        services.AddSingleton<PilotSchoolCalendar>(sp => new PilotSchoolCalendar(
            sp.GetRequiredService<PilotSessionState>(),
            sp.GetRequiredService<PilotHolidayProvider>(),
            sp.GetService<TimeProvider>()));
        services.AddSingleton<ISchoolCalendar>(sp => sp.GetRequiredService<PilotSchoolCalendar>());
        services.AddSingleton<IPageAccessStore, PilotPageAccessStore>();
        services.AddTransient<ISettingsStore, PilotSettingsStore>();
        services.AddTransient<ISchoolIdentityStore>(sp => new PilotSchoolIdentityStore(
            sp.GetRequiredService<PilotSessionState>(),
            () => sp.GetRequiredService<AppSession>().ActiveSchoolYear));
        services.AddTransient<ISchoolIdentityService, PilotSchoolIdentitySettingsService>();
        services.AddTransient<PilotUserAdminDirectory>();
        services.AddTransient<IUserAdminDirectory>(sp => sp.GetRequiredService<PilotUserAdminDirectory>());
        services.AddTransient<IUserAdminOperations>(sp => sp.GetRequiredService<PilotUserAdminDirectory>());
        services.AddKeyedTransient<Func<object>>(typeof(Pencil2.App.Settings.UsersAdminViewModel), (sp, _) =>
            () => new Pencil2.App.Settings.UsersAdminViewModel(
                sp.GetRequiredService<IUserAdminOperations>(),
                sp.GetRequiredService<IUserPrompts>(),
                sp.GetRequiredService<ICommandErrorSink>(),
                sp.GetService<IMessageService>(),
                sp.GetService<IActorProvider>(),
                sp.GetService<PilotSessionState>(),
                sp.GetService<SessionContext>(),
                () => sp.GetService<PilotSessionState>()?.Bootstrap?.RoleLabels));

        services.AddSingleton<IPilotStudentManagementGateway, PilotStudentManagementGateway>();
        services.AddTransient<PilotStudentRepository>();
        services.AddTransient<IStudentRepository>(sp => sp.GetRequiredService<PilotStudentRepository>());
        services.AddTransient<IStudentMovementCorrectionStore, PilotStudentMovementCorrectionStore>();
        services.AddTransient<IStudentFileCorrectionStore, PilotStudentFileCorrectionStore>();
        services.AddTransient<IStudentListPageStore, PilotStudentListPageStore>();
        services.AddTransient<ISectionLevelProvider, PilotSectionLevelProvider>();
        services.AddTransient<IStudentAgeRiskQueryService, PilotStudentAgeRiskQueryService>();
        services.AddTransient<IRosterArchiveStore, PilotRosterArchiveStore>();

        services.AddTransient<IPilotDailyAbsencesGateway, PilotDailyAbsencesGateway>();
        services.AddTransient<IAbsenceRepository, PilotAbsenceRepository>();
        services.AddTransient<PilotWeeklyAbsenceReader>();
        services.AddTransient<PilotSchoolFileWorkflows>();
        services.AddTransient<Pencil2.Application.Staff.IInspectorService, PilotInspectorService>();
        services.AddTransient<IStudentTransferOperations>(sp => sp.GetRequiredService<PilotSchoolFileWorkflows>());
        services.AddTransient<IStudentAccessOutputAudit, PilotStudentAccessOutputAudit>();
        services.AddTransient<ISchoolFileCorrespondence>(sp => sp.GetRequiredService<PilotSchoolFileWorkflows>());
        services.AddTransient<IAbsenceStudentResolver, PilotAbsenceStudentResolver>();
        services.AddTransient<IAbsenceCorrectionStore, PilotAbsenceCorrectionStore>();
        services.AddTransient<IUnitOfWork, PilotPassThroughUnitOfWork>();
        services.AddSingleton<ITimetableReadSliceSource, PilotTimetableReadSliceSource>();
        services.AddTransient<ITimetableQuery, PilotTimetableQuery>();
        services.AddSingleton<IPilotOrientationScreenGateway, PilotOrientationScreenGateway>();
        services.AddTransient<IOrientationRepository, PilotOrientationRepository>();
        services.AddTransient<IClassCouncilDecisionSummaryReader, PilotOrientationCouncilSummaryReader>();
        services.AddSingleton<ITeachersStaffAttendanceScreenGateway, TeachersStaffAttendanceScreenGateway>();
        services.AddSingleton<ICorrespondencePilotReader, PilotCorrespondenceReader>();
        services.AddSingleton<IClassCouncilOverviewClient, ClassCouncilPilotOverviewClient>();
        services.AddSingleton<IStudentDashboardRemoteSource, PilotStudentDashboardRemoteSource>();
        services.AddSingleton<IStudentProfileRemoteSource, PilotStudentProfileRemoteSource>();
        services.AddSingleton<IGradeSheetOverviewClient, PilotGradeSheetOverviewGateway>();
        services.AddTransient<IContinuousAssessmentMarksQuery, PilotContinuousAssessmentMarksQuery>();
        services.AddTransient<IPeriodicGradeSheetQuery, PilotPeriodicGradeSheetQuery>();
        services.AddTransient<IGradeGroupedResultsQuery, PilotGradeGroupedResultsQuery>();
        services.AddTransient<IExamPaperTracking, PilotExamPaperTracking>();
        services.AddTransient<PilotReferenceDataReader>();
        services.AddTransient<IReferenceDataReader>(sp => sp.GetRequiredService<PilotReferenceDataReader>());
        services.AddTransient<IReferenceDataService>(sp => sp.GetRequiredService<PilotReferenceDataReader>());
        services.AddKeyedTransient<Func<object>>(typeof(Pencil2.App.StageRules.StageRulesViewModel), (sp, _) =>
            () => new Pencil2.App.StageRules.StageRulesViewModel(
                sp.GetRequiredService<IReferenceDataService>(),
                sp.GetRequiredService<IRuleEditAuthorizer>(),
                sp.GetRequiredService<ISchoolYearProvider>(),
                sp.GetRequiredService<ICycleProvider>(),
                sp.GetRequiredService<ICommandErrorSink>(),
                agePolicy: sp.GetRequiredService<Pencil2.App.Settings.AgePolicySettingsViewModel>()));
        services.AddSingleton<IPilotMassarRosterPreviewClient, PilotMassarRosterPreviewGateway>();
        services.AddSingleton<IImportCenterPilotGateway, PilotImportCenterGateway>();
        services.AddSingleton<IPilotTimetableRedistributionGateway, PilotTimetableRedistributionGateway>();
        services.AddPilotStaffOperationsOverrides();
        services.AddTransient<Pencil2.Application.Staff.IStaffAttendanceService, PilotStaffAttendanceService>();
        services.AddTransient<ITeacherRepository, PilotTeacherRepository>();
        services.AddTransient<ITeacherRosterQuery, PilotTeacherRosterQuery>();
        services.AddTransient<ITeacherProfileDetailsRepository, PilotTeacherProfileDetailsRepository>();
        services.AddTransient<IAffiliationRepository, PilotAffiliationRepository>();
        services.AddTransient<IAssignmentReviewRepository, PilotAssignmentReviewRepository>();
        services.AddSingleton<ITimetableDataStore, PilotTimetableDataStore>();
        services.AddSingleton<Pencil2.Application.Timetable.ITimetableAuditSink, PilotTimetableAuditSink>();
        services.AddSingleton<ISubjectAliasStore, PilotSubjectAliasStore>();
        services.AddSingleton<ISectionStore, PilotSectionStore>();
        services.AddSingleton<IFetSectionMappingStore, PilotFetSectionMappingStore>();
        services.AddSingleton<IGradeStore, PilotGradeStore>();
        services.AddSingleton<IGradeCorrectionStore, PilotGradeCorrectionStore>();
        services.AddSingleton<IGradeTeacherCorrectionStore, PilotGradeTeacherCorrectionStore>();
        services.AddSingleton<PilotStudentProfileFullGateway>();
        services.AddTransient<PilotStudentProfileQuery>();
        services.AddTransient<IStudentProfileQuery>(sp => sp.GetRequiredService<PilotStudentProfileQuery>());
        services.AddTransient<PilotProfileRepository>();
        services.AddTransient<IProfileRepository>(sp => sp.GetRequiredService<PilotProfileRepository>());
        services.AddTransient<PilotStageRuleSetStore>();
        services.AddTransient<IStageRuleSetStore>(sp => sp.GetRequiredService<PilotStageRuleSetStore>());
        services.AddTransient<PilotCalculationIssuanceStore>();
        services.AddTransient<ICalculationIssuanceStore>(sp => sp.GetRequiredService<PilotCalculationIssuanceStore>());

        return services;
    }

    /// <summary>
    /// Binds preview requests to the current pilot server without opening a connection during page discovery.
    /// </summary>
    private sealed class PilotMassarRosterPreviewGateway(PilotSessionState sessionState)
        : IPilotMassarRosterPreviewClient, IDisposable
    {
        private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        private readonly Lock _sync = new();
        private HttpClient? _httpClient;
        private PilotMassarRosterPreviewClient? _client;
        private bool _disposed;

        public async Task<MassarRosterStagedPreviewResponse> PreviewAsync(
            Stream content,
            string fileName,
            PilotMassarRosterPreviewScope scope,
            CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(content);
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            ArgumentNullException.ThrowIfNull(scope);

            PilotSessionState.RequestScope activeScope = _sessionState.CaptureScope();
            if (activeScope.Token != scope.SessionToken
                || activeScope.CycleCode != scope.CycleCode
                || activeScope.SchoolYear != scope.SchoolYear)
            {
                throw new BusinessRuleException(
                    "تغيرت الجلسة أو الوجهة الدراسية؛ أعد تحميل البيانات.",
                    AcademicWriteGuardErrorCodes.NonCurrentYear);
            }

            Uri baseUri = _sessionState.ServerBaseUri ?? throw new AuthorizationException(
                AuthorizationErrorCodes.AuthRequired,
                "عنوان خادم الوضع التجريبي غير متوفر.");

            PilotMassarRosterPreviewClient client = GetOrCreateClient(baseUri);
            MassarRosterStagedPreviewResponse result = await client.PreviewAsync(content, fileName, scope, ct).ConfigureAwait(false);
            if (client.HasObservedConfigVersion)
            {
                _sessionState.ObserveConfigVersion(activeScope, client.LastObservedConfigVersion);
            }

            return result;
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                ReleaseClient();
            }
        }

        private PilotMassarRosterPreviewClient GetOrCreateClient(Uri baseUri)
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_client is not null && _httpClient?.BaseAddress == baseUri)
                {
                    return _client;
                }

                ReleaseClient();
                _httpClient = new(PilotTransport.CreateHandler(_sessionState.Options))
                {
                    BaseAddress = baseUri,
                    Timeout = TimeSpan.FromSeconds(Math.Clamp(_sessionState.Options.RequestTimeoutSeconds, 5, 120)),
                };
                _client = new(_httpClient);
                return _client;
            }
        }

        private void ReleaseClient()
        {
            if (_client is not null)
            {
                _client = null;
            }

            _httpClient?.Dispose();
            _httpClient = null;
        }
    }
}
