// Composition root for application services, session glue and module ports.
// Real adapters: students, absences, correspondence, settings, school identity,
// users/login, page access. Everything else is bound to UnavailablePort<T> until
// its persistence adapter exists (see docs/dotnet-migration/decisions.md).
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Dashboard;
using Pencil2.App.Navigation;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.App.Students;
using Pencil2.App.Timetable;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Exams;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Reporting;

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
            IDbContextFactory<Pencil2DbContext> factory = sp.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
            return new AppSession(
                sp.GetRequiredService<SessionContext>(),
                async userId =>
                {
                    await using Pencil2DbContext db = await factory.CreateDbContextAsync().ConfigureAwait(false);
                    return await db.UserCycleAccess.AsNoTracking().Where(a => a.UserId == userId)
                        .Select(a => a.CycleCode).ToListAsync().ConfigureAwait(false);
                },
                () => sp.GetRequiredService<ISchoolIdentityStore>(),
                () => sp.GetRequiredService<IStudentRepository>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System);
        });
        services.AddSingleton<IActorProvider>(sp => sp.GetRequiredService<AppSession>());
        services.AddSingleton<ICycleProvider>(sp => sp.GetRequiredService<AppSession>());
        services.AddSingleton<ISchoolYearProvider>(sp => sp.GetRequiredService<AppSession>());
        services.AddSingleton<Pencil2.Application.Staff.ISchoolYearProvider>(sp =>
            new StaffSchoolYearAdapter(sp.GetRequiredService<ISchoolYearProvider>()));
        services.AddSingleton<ISchoolYearActivationHooks>(sp => sp.GetRequiredService<AppSession>());
        return services;
    }

    public static IServiceCollection AddPencil2Application(this IServiceCollection services)
    {
        services.AddSingleton<IUserPrompts, WpfUserPrompts>();
        services.AddSingleton<IModuleAvailability, ModuleAvailability>();
        services.AddSingleton<StartupCoordinator>();
        services.AddSingleton<IFirstRunSetup, FirstRunSetupService>();
        services.AddSingleton<IPageAccessStore>(sp =>
            new RepositoryPageAccessStore(() => sp.GetRequiredService<EfPageRoleAccessRepository>()));

        // Real, persistence-backed application services.
        services.AddTransient<StudentQueryService>();
        services.AddTransient<ISectionLevelProvider, SectionLevelProvider>();
        services.AddTransient<IStudentListQueryService>(sp => new StudentListQueryService(
            sp.GetRequiredService<StudentQueryService>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<ISectionLevelProvider>()));
        // Task 15: the card query degrades gracefully when a store is missing or
        // fail-closed (UnavailablePort), so the stores resolve leniently here.
        services.AddTransient<IStudentCardQuery>(sp => new StudentCardQuery(
            sp.GetRequiredService<IActorProvider>(),
            sp.GetService<IAbsenceRepository>(),
            sp.GetService<IGradeStore>(),
            sp.GetService<IStageRuleSetStore>()));
        services.AddTransient<IStudentListPrintService, FlowDocumentStudentListPrintService>();
        // Unresolved-reference worklist (re-resolve callback unwired: no runtime
        // re-import API exists; Accept/Reject/Refresh are fully functional).
        services.AddTransient<Pencil2.Infrastructure.Importer.LookupResolve.UnresolvedWorklistService>();
        services.AddTransient<StudentCommandService>();
        services.AddTransient<IStudentYearClear>(sp => sp.GetRequiredService<StudentCommandService>());
        services.AddTransient<AbsenceService>();
        services.AddTransient<CorrespondenceService>();
        services.AddTransient<SettingsMinService>();
        services.AddTransient<UserAdminService>();
        services.AddTransient<LoginService>();
        services.AddTransient<IDashboardQuery, StudentDashboardQuery>();
        services.AddTransient<Pencil2.Application.Staff.IInspectorService, Pencil2.Application.Staff.InspectorService>();

        // Reference-data reads/writes + the admin/principal edit gate (Tasks 6/7).
        services.AddReferenceDataServices();

        // Services over ports with no adapter yet (fail closed).
        services.AddTransient<TeacherService>();
        services.AddTransient<AffiliationService>();
        services.AddTransient<ProfileTabService>();
        services.AddTransient<GradeService>();
        services.AddTransient<OrientationService>();
        services.AddTransient<StageTransitionService>();
        // Import Center real pipeline (Phase A: students + readers)
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.XlsxReader>();
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.XlsReader>();
        services.AddTransient<IImportReader, Pencil2.Infrastructure.ImportCenter.Readers.CsvReader>();
        services.AddTransient<IImportValidator, StudentsValidator>();
        services.AddTransient<IImportValidator, StudentStatusValidator>();
        services.AddTransient<IImportCommitter, StudentsCommitter>();
        services.AddTransient<IImportCommitter, StudentStatusCommitter>();
        services.AddSingleton<ImportStageStore>();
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
                    if (ex is UserFacingException)
                    {
                        Serilog.Log.Information("Import failure {ErrorId} {ExceptionType}", id, ex.GetType().Name);
                    }
                    else
                    {
                        Serilog.Log.Error(ex, "Import failure {ErrorId}", id);
                    }

                    return id;
                },
                stages: sp.GetRequiredService<ImportStageStore>());
        });
        services.AddTransient<Pencil2.App.ImportCenter.ImportCenterViewModel>();

        AddUnavailable<IProfileRepository>(services);
        AddUnavailable<IOrientationRepository>(services);
        AddUnavailable<IStageTransitionRepository>(services);
        // IGradeStore is real now (EfGradeStore, registered by the Infrastructure layer).
        services.AddSingleton<IStageRuleSetStore, Pencil2.Infrastructure.Data.StageRules.EfStageRuleSetStore>();
        AddUnavailable<ITimetableQuery>(services);
        AddUnavailable<IExamScheduleService>(services);
        AddUnavailable<IReportRenderer>(services);
        AddUnavailable<IStudentStatusExcelExporter>(services);

        // Exam-proctor/other VMs without ports resolve as plain types.
        return services;
    }

    private static void AddUnavailable<T>(IServiceCollection services)
        where T : class =>
        services.AddSingleton<T>(_ => UnavailablePort.Create<T>());
}

file sealed class StaffSchoolYearAdapter(ISchoolYearProvider inner) : Pencil2.Application.Staff.ISchoolYearProvider
{
    public Task<string?> GetActiveAsync(CancellationToken ct = default) => inner.GetActiveAsync(ct);
}
