using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.Staff;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Importer;
using Pencil2.Infrastructure.Importer.LookupResolve;
using Pencil2.Infrastructure.Repositories;

namespace Microsoft.Extensions.DependencyInjection;

public static class Pencil2ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Pencil2 data layer: clock + ambient user defaults, context
    /// factory (keyed encryption via <paramref name="keyProvider"/>), repositories,
    /// password hashing, importer. A null key opens plaintext databases and fails
    /// closed on encrypted ones.
    /// </summary>
    public static IServiceCollection AddPencil2Data(
        this IServiceCollection services,
        string dbPath,
        Func<byte[]?> keyProvider,
        bool encryptionEnabled)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentNullException.ThrowIfNull(keyProvider);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICurrentUser>(SystemCurrentUser.Instance);
        services.AddSingleton<IDbContextFactory<Pencil2DbContext>>(sp =>
        {
            ISchoolCalendar? calendar = sp.GetService<ISchoolCalendar>();
            return new Pencil2DbContextFactory(
                dbPath,
                keyProvider,
                encryptionEnabled,
                sp.GetService<TimeProvider>(),
                sp.GetService<ICurrentUser>(),
                snapshotAccessor: calendar is null ? null : () => calendar.Snapshot);
        });
        RegisterSharedRepositoriesAndServices(services);
        return services;
    }

    /// <summary>
    /// Registers the Pencil2 data layer backed by PostgreSQL: clock, ambient per-async-flow
    /// <see cref="ICurrentUser"/>, pooled context factory, repositories, password hashing,
    /// and importer services.
    /// </summary>
    public static IServiceCollection AddPencil2PostgreSqlData(
        this IServiceCollection services,
        string connectionString,
        int? maxPoolSize = null,
        int? commandTimeoutSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (maxPoolSize.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPoolSize.Value);
        }

        if (commandTimeoutSeconds.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(commandTimeoutSeconds.Value);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<AmbientCurrentUser>();
        services.TryAddSingleton<ICurrentUser>(sp => sp.GetRequiredService<AmbientCurrentUser>());
        services.AddSingleton<IDbContextFactory<Pencil2DbContext>>(sp =>
        {
            ISchoolCalendar? calendar = sp.GetService<ISchoolCalendar>();
            // Resolve AmbientCurrentUser explicitly rather than ICurrentUser from the root
            // provider so a host registering a scoped ICurrentUser cannot trigger a captive
            // dependency or scope-validation exception.
            AmbientCurrentUser ambientUser = sp.GetRequiredService<AmbientCurrentUser>();
            return Pencil2DbContextFactory.CreatePostgreSql(
                connectionString,
                sp.GetService<TimeProvider>(),
                () => ambientUser,
                calendar is null ? null : () => calendar.Snapshot,
                maxPoolSize,
                commandTimeoutSeconds);
        });
        RegisterSharedRepositoriesAndServices(services);
        return services;
    }

    /// <summary>
    /// Registers the clock, ambient user and transaction services for tenant hosting.
    /// The context factory resolves the
    /// verified destination of the current <see cref="TenantOperationScope"/>
    /// operation on every creation instead of a startup connection string.
    /// No database is contacted during registration.
    /// </summary>
    public static IServiceCollection AddPencil2TenantPostgreSqlData(
        this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<AmbientCurrentUser>();
        services.TryAddSingleton<ICurrentUser>(sp => sp.GetRequiredService<AmbientCurrentUser>());
        services.TryAddSingleton<TenantOperationScope>();
        services.AddSingleton<IDbContextFactory<Pencil2DbContext>>(sp =>
        {
            AmbientCurrentUser ambientUser = sp.GetRequiredService<AmbientCurrentUser>();
            var scope = sp.GetRequiredService<TenantOperationScope>();
            return new TenantPencil2DbContextFactory(
                scope,
                sp.GetService<TimeProvider>(),
                () => ambientUser,
                () => scope.RequireEntry().Calendar);
        });
        services.AddSingleton<AmbientDbScope>();
        services.AddTransient<IUnitOfWork, EfUnitOfWork>();
        return services;
    }

    public static void AddTenantAcademicData(this IServiceCollection services) =>
        RegisterSharedRepositoriesAndServices(services, tenant: true);

    private static void RegisterSharedRepositoriesAndServices(IServiceCollection services, bool tenant = false)
    {
        if (!tenant)
        {
            services.AddSingleton(sp =>
                new AmbientDbScope(sp.GetRequiredService<IDbContextFactory<Pencil2DbContext>>()));
            services.AddTransient<IUnitOfWork, EfUnitOfWork>();
        }
        // Repositories are transient: they hold the singleton ambient scope and lease
        // a short-lived DbContext per operation, or the unit's context inside a unit;
        // the WPF host has no request scope.
        services.AddTransient<IStudentFileCorrectionStore, EfStudentFileCorrectionStore>();
        services.AddTransient<IStudentMovementCorrectionStore, EfStudentMovementCorrectionStore>();
        services.AddTransient<IStudentRepository, EfStudentRepository>();
        services.AddTransient<IStudentTransferStore, EfStudentTransferStore>();
        services.AddTransient<ISchoolFileLetterStore, EfSchoolFileLetterStore>();
        services.AddTransient<IRosterArchiveStore, EfRosterArchiveStore>();
        services.AddTransient<Pencil2.Application.Students.IAgeRiskExcelExporter,
            Pencil2.Infrastructure.Reporting.ClosedXmlAgeRiskExporter>();
        services.AddTransient<ITeacherRepository, EfTeacherRepository>();
        services.AddTransient<Pencil2.Application.Teachers.ITeacherProfileDetailsRepository,
            Pencil2.Infrastructure.Repositories.EfTeacherProfileDetailsRepository>();
        services.AddTransient<Pencil2.Application.Teachers.ITeacherRosterQuery,
            Pencil2.Infrastructure.Repositories.EfTeacherRosterQuery>();
        services.AddTransient<IAffiliationRepository, EfAffiliationRepository>();
        services.AddTransient<IAssignmentReviewRepository,
            Pencil2.Infrastructure.Repositories.EfAssignmentReviewRepository>();

        // Staff-section rebuild plan §4.2 adapters (async ports over the ambient unit).
        services.AddTransient<IStaffTimetableReader, Pencil2.Infrastructure.Repositories.JsonStaffTimetableReader>();
        services.AddTransient<IInspectorRepository, Pencil2.Infrastructure.Repositories.EfInspectorRepository>();
        services.AddTransient<IStaffAttendanceRepository, Pencil2.Infrastructure.Repositories.EfStaffAttendanceRepository>();
        services.AddTransient<IWorkCertificateRepository, EfWorkCertificateRepository>();
        services.AddTransient<ICompensationRepository, Pencil2.Infrastructure.Repositories.EfCompensationRepository>();
        services.AddTransient<ITagNoteRepository, Pencil2.Infrastructure.Repositories.EfTagNoteRepository>();
        services.AddTransient<ISupportSessionReader, Pencil2.Infrastructure.Repositories.EfSupportSessionReader>();
        services.AddTransient<IGradeStore, Pencil2.Infrastructure.Repositories.EfGradeStore>();
        services.AddTransient<IGradeCorrectionStore, Pencil2.Infrastructure.Repositories.EfGradeCorrectionStore>();
        services.AddTransient<IGradeTeacherCorrectionStore, Pencil2.Infrastructure.Repositories.EfGradeTeacherCorrectionStore>();
        services.AddTransient<IGradeImportStore, Pencil2.Infrastructure.Repositories.EfGradeImportStore>();
        services.AddTransient<IPeriodicTeachingAssignmentReader, EfPeriodicTeachingAssignmentReader>();
        services.AddTransient<IPeriodicGradeSheetExcelExporter, Pencil2.Infrastructure.Reporting.ClosedXmlPeriodicGradeSheetExporter>();
        services.AddTransient<IExamPaperReceiptRepository, EfExamPaperReceiptRepository>();
        services.AddTransient<Pencil2.Application.Councils.IClassCouncilRepository, EfClassCouncilRepository>();
        services.AddTransient<Pencil2.Application.Councils.IClassCouncilDecisionSummaryReader, EfClassCouncilRepository>();
        services.AddTransient<Pencil2.Application.Profile.IOrientationRepository, EfOrientationRepository>();
        services.AddTransient<Pencil2.Application.Profile.IOrientationExcelExporter, Pencil2.Infrastructure.Reporting.ClosedXmlOrientationExporter>();
        services.AddTransient<ITeacherImportStore, Pencil2.Infrastructure.Repositories.EfTeacherImportStore>();
        services.AddTransient<ITimetableDataStore, Pencil2.Infrastructure.Repositories.EfTimetableDataStore>();
        services.AddTransient<Pencil2.Application.ImportCenter.Fet.ISubjectAliasStore, Pencil2.Infrastructure.Repositories.EfSubjectAliasStore>();
        services.AddTransient<Pencil2.Application.ImportCenter.Fet.ISectionStore, Pencil2.Infrastructure.Repositories.EfSectionStore>();
        services.AddTransient<Pencil2.Application.ImportCenter.Fet.IFetSectionMappingStore, Pencil2.Infrastructure.Repositories.EfFetSectionMappingStore>();
        services.AddTransient<Pencil2.Application.ImportCenter.Fet.IFetMappingCorrectionPlanScope, EfFetMappingCorrectionPlanScope>();
        services.AddTransient<IUnresolvedReferenceSink, EfUnresolvedReferenceStore>();
        services.AddTransient<IAliasWriter, EfAliasWriter>();
        services.AddTransient<IUnresolvedEntityWriter, EfUnresolvedEntityWriter>();
        services.AddTransient<IAbsenceRepository, EfAbsenceRepository>();
        services.AddTransient<IAbsenceCorrectionStore, EfAbsenceCorrectionStore>();
        services.AddTransient<ICorrespondenceRepository, EfCorrespondenceRepository>();
        services.AddTransient<EfAbsenceStudentResolver>();
        services.AddTransient<IAbsenceStudentResolver>(sp => sp.GetRequiredService<EfAbsenceStudentResolver>());
        services.AddTransient<Pencil2.Application.Profile.IProfileRepository, EfProfileRepository>();
        services.AddTransient<Pencil2.Application.Profile.IProfileCorrectionStore, EfProfileCorrectionStore>();
        services.AddTransient<Pencil2.Application.Teachers.IAffiliationCorrectionStore, EfAffiliationCorrectionStore>();
        services.AddTransient<Pencil2.Application.Teachers.IAssignmentCorrectionStore, EfAssignmentCorrectionStore>();
        services.AddTransient<ISettingsStore, EfSettingsStore>();
        services.AddTransient<ISchoolIdentityStore, EfSchoolIdentityStore>();
        services.AddTransient<ISchoolYearCalendarRepository, EfSchoolYearCalendarRepository>();
        if (tenant)
        {
            services.AddSingleton<ISchoolCalendar, TenantSchoolCalendar>();
        }
        else
        {
            services.AddSingleton<ISchoolCalendar>(sp =>
                new SchoolCalendar(
                    () => sp.GetRequiredService<ISchoolYearCalendarRepository>(),
                    sp.GetService<TimeProvider>()));
        }
        services.AddTransient<EfUserCredentialStore>();
        services.AddTransient<IUserCredentialStore>(sp => sp.GetRequiredService<EfUserCredentialStore>());
        services.AddTransient<IUserAdminStore, EfUserAdminStore>();
        services.AddTransient<IAuditReader, AuditReader>();
        services.AddTransient<IUserAccountHistoryReader, EfUserAccountHistoryReader>();
        services.AddTransient<IImportAuditSink, EfImportAuditSink>();
        services.AddTransient<IImportLifecycleAuditSink, EfImportAuditSink>();
        services.AddTransient<EfImportBatchStore>();
        services.AddTransient<IImportBatchStore>(sp => sp.GetRequiredService<EfImportBatchStore>());
        services.AddTransient<IImportAttemptRecoveryStore>(sp => sp.GetRequiredService<EfImportBatchStore>());
        services.AddTransient<IImportBatchHistoryReader, EfImportBatchHistoryReader>();
        services.AddTransient<IStudentAccessOutputAudit, EfStudentAccessOutputAudit>();
        services.AddTransient<Pencil2.Application.Timetable.ITimetableAuditSink, EfTimetableAuditSink>();
        // Task 21 / D-RF9: audit retention purge, started once from App after
        // startup under the database lifecycle gate.
        services.AddTransient<AuditRetentionService>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.TryAddSingleton(LookupResolvePolicy.Default);
        services.AddTransient<ILookupResolveStage, LookupResolveStage>();
        services.AddTransient(sp => new UnresolvedWorklistService(
            sp.GetRequiredService<IUnresolvedReferenceSink>(),
            sp.GetRequiredService<IAliasWriter>(),
            sp.GetRequiredService<IUnitOfWork>(),
            sp.GetRequiredService<Pencil2.Application.Auth.IActorProvider>(),
            reResolve: null,
            clock: sp.GetService<TimeProvider>(),
            entityWriter: sp.GetRequiredService<IUnresolvedEntityWriter>()));
        // The importer creates and fully owns the transient target per run
        // (Task 16); the root container must not hand out a disposable writer.
        services.AddTransient<IElectronDbImporter, ElectronDbImporter>();
    }
}
