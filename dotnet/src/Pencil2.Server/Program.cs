using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Server.Endpoints;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Realtime;
using Pencil2.Server.Security;
using Pencil2.Server.Settings;
using Pencil2.Server.Staff;
using Serilog;
using Pencil2.Contracts;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog((services, loggerConfiguration) =>
    loggerConfiguration
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext());

builder.Services.Configure<ServerOptions>(
    builder.Configuration.GetSection(ServerOptions.SectionName));
builder.Services.Configure<StagedUploadOptions>(
    builder.Configuration.GetSection(StagedUploadOptions.SectionName));
builder.Services.Configure<StructuredDatabaseOptions>(
    builder.Configuration.GetSection(StructuredDatabaseOptions.SectionName));
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IOptions<StructuredDatabaseOptions>>().Value);

StructuredDatabaseOptions dbOptions = new();
builder.Configuration.GetSection(StructuredDatabaseOptions.SectionName).Bind(dbOptions);

switch (dbOptions.Provider)
{
    case DatabaseProvider.PostgreSql:
        builder.Services.AddPencil2PostgreSqlData(
            dbOptions.BuildPostgreSqlConnectionString(),
            dbOptions.MaxPoolSize,
            dbOptions.CommandTimeoutSeconds);
        break;

    case DatabaseProvider.Sqlite:
        if (string.IsNullOrWhiteSpace(dbOptions.ConnectionString))
        {
            throw new InvalidOperationException(
                "Database:ConnectionString must be configured when Database:Provider is Sqlite.");
        }

        builder.Services.AddSingleton<AmbientCurrentUser>();
        builder.Services.AddSingleton<ICurrentUser>(sp => sp.GetRequiredService<AmbientCurrentUser>());
        builder.Services.AddPencil2Data(
            dbOptions.ConnectionString,
            static () => null,
            encryptionEnabled: false);
        break;

    default:
        throw new InvalidOperationException($"Unsupported database provider '{dbOptions.Provider}'.");
}

builder.Services.TryAddSingleton<ISchoolCalendar>(sp => new SchoolCalendar(
    () => sp.GetRequiredService<ISchoolYearCalendarRepository>(),
    sp.GetService<TimeProvider>()));
builder.Services.AddSingleton<IHolidayProvider, DatabaseHolidayProvider>();

builder.Services.AddSingleton<ServerRequestContextAccessor>();
builder.Services.AddSingleton<ServerActorProvider>();
builder.Services.AddSingleton<IActorProvider>(sp => sp.GetRequiredService<ServerActorProvider>());
builder.Services.AddSingleton<ICorrectionSession>(sp => sp.GetRequiredService<ServerActorProvider>());

builder.Services.AddTransient<IAcademicWriteGuard>(sp => new AcademicWriteGuard(
    sp.GetRequiredService<IActorProvider>(),
    sp.GetRequiredService<ISchoolCalendar>(),
    sp.GetService<TimeProvider>()));
builder.Services.AddTransient<AcademicWriteGuard>(sp => new AcademicWriteGuard(
    sp.GetRequiredService<IActorProvider>(),
    sp.GetRequiredService<ISchoolCalendar>(),
    sp.GetService<TimeProvider>()));
builder.Services.AddTransient<IAbsenceCorrectionStore, EfAbsenceCorrectionStore>();
builder.Services.AddTransient<AbsenceService>();
builder.Services.AddTransient<StudentQueryService>();
builder.Services.AddTransient<IStudentTransferOperations, StudentTransferService>();
builder.Services.AddTransient<ISchoolFileCorrespondence, SchoolFileCorrespondenceService>();
builder.Services.AddSingleton<Pencil2.Application.Staff.ISchoolYearProvider, InspectorEndpoints.SelectedSchoolYearProvider>();
builder.Services.AddTransient<Pencil2.Application.Staff.IInspectorService, Pencil2.Application.Staff.InspectorService>();
builder.Services.AddTransient<ISectionLevelProvider, SectionLevelProvider>();
builder.Services.AddTransient<IStudentListPageStore, EfStudentListPageStore>();
builder.Services.AddTransient<StudentAgeRiskQueryService>();
builder.Services.AddTransient<IStudentAgeRiskQueryService>(sp => sp.GetRequiredService<StudentAgeRiskQueryService>());
builder.Services.AddTransient<LevelAgePolicyService>();
builder.Services.AddTransient<RosterArchiveService>();
builder.Services.AddTransient<IStudentListQueryService>(sp => new StudentListQueryService(
    sp.GetRequiredService<StudentQueryService>(),
    sp.GetRequiredService<IActorProvider>(),
    sp.GetRequiredService<ISectionLevelProvider>(),
    sp.GetRequiredService<IStudentListPageStore>(),
    sp.GetRequiredService<IStudentAgeRiskQueryService>()));
builder.Services.AddTransient<SettingsMinService>();
builder.Services.AddTransient<UserAdminService>();
builder.Services.AddTransient<IUserAdminOperations>(sp => sp.GetRequiredService<UserAdminService>());
builder.Services.AddTransient<Pencil2.Application.Issuance.ICalculationIssuanceStore, Pencil2.Infrastructure.Repositories.EfCalculationIssuanceStore>();
builder.Services.AddTransient<ISchoolIdentityService, SchoolIdentityService>();
builder.Services.AddSingleton<ISchoolIdentityImageNormalizer, ServerSchoolIdentityImageNormalizer>();
builder.Services.AddTransient<SchoolCalendarService>();

builder.Services.AddPencil2ServerOperationalPersistence(dbOptions);
builder.Services.AddSingleton<IImportLeaseManager, DbImportLeaseManager>();
builder.Services.AddSingleton<IServerStagedUploadStore, FileSystemStagedUploadStore>();
builder.Services.AddHostedService<StagedUploadPurgeService>();
builder.Services.AddMassarRosterStagedPreview();
builder.Services.AddImportCenterServerServices();
builder.Services.AddTimetableRedistributionServerServices();
builder.Services.AddStudentManagementServerServices();
builder.Services.AddStaffOperationsServerServices();
builder.Services.AddOrientationServerServices();
builder.Services.AddClassCouncilOverview();
builder.Services.AddTransient<IReferenceDataService, EfReferenceDataService>();
builder.Services.AddTransient<Pencil2.Application.Teachers.AssignmentReviewService>();
builder.Services.AddTransient<IContinuousAssessmentMarksQuery, ContinuousAssessmentMarksService>();
builder.Services.AddTransient<IPeriodicGradeSheetQuery, PeriodicGradeSheetService>();
builder.Services.AddTransient<IExamPaperTracking, ExamPaperTrackingService>();
builder.Services.AddTransient<CorrespondenceService>();
builder.Services.AddSingleton<IServerCorrectionTokenService, ServerCorrectionTokenService>();
builder.Services.AddSingleton<CalculationPreviewTokenService>();
builder.Services.AddTransient<IdempotencyEndpointFilter>();

builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddSignalR()
    .AddHubOptions<OfficeRealtimeHub>(options => options.AddFilter<MonitoringOfficeFilter>());
builder.Services.AddTransient<OfficeRevisionReader>();
AuthEndpointProtection.Add(builder);
builder.Services.AddMonitoringAuth();
builder.Services.AddMonitoringMetrics();

WebApplication app = builder.Build();

// Initialize the cached school calendar snapshot (and operational tables only when permitted by config/dev/SQLite;
// in Production PostgreSQL the owning deployment role provisions server_* tables via initdb/02-create-server-operational-tables.sql).
bool autoCreateOperationalSchema = builder.Configuration.GetValue<bool?>(
    "Database:AutoCreateOperationalSchema")
    ?? (dbOptions.Provider == DatabaseProvider.Sqlite || app.Environment.IsDevelopment());

try
{
    ISchoolCalendar startupCalendar = app.Services.GetRequiredService<ISchoolCalendar>();
    await startupCalendar.RefreshAsync().ConfigureAwait(false);

    if (autoCreateOperationalSchema)
    {
        IDbContextFactory<ServerOperationalDbContext> operationalFactory =
            app.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
        await using ServerOperationalDbContext operationalDb =
            await operationalFactory.CreateDbContextAsync().ConfigureAwait(false);
        await operationalDb.EnsureOperationalSchemaAsync().ConfigureAwait(false);
    }
}
catch (Exception ex) when (ex is not OperationCanceledException)
{
    Log.Warning(ex, "Startup calendar/operational schema initialization deferred (database may not yet be initialized).");
}

AuthEndpointProtection.Use(app);
app.UseMonitoringMetrics();
app.UseExceptionHandler();
app.UseWhen(context => !context.Request.Path.StartsWithSegments("/monitor"),
    school => school.UseMiddleware<ServerContextMiddleware>());
app.MapMonitoringConsole();

app.MapHealthEndpoints();
if (dbOptions.Provider == DatabaseProvider.PostgreSql
    && app.Configuration.GetValue<bool>("OfficeRealtime:Enabled"))
{
    app.MapHub<OfficeRealtimeHub>(OfficeWatch.HubPath, options =>
        options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets);
}
app.MapAuthEndpoints();
app.MapPost(OfficeTelemetry.Path, OfficeTelemetryEndpoint.ReceiveAsync);
app.MapRosterEndpoints();
app.MapStudentTransferEndpoints();
app.MapStudentAccessOutputEndpoints();
app.MapSchoolFileEndpoints();
app.MapInspectorEndpoints();
app.MapDailyAbsencesEndpoints();
app.MapPost("/api/v1/drafts/access", DraftAccessEndpoint.OpenAsync);
app.MapWeeklyAbsenceEndpoints();
app.MapImportStagingEndpoints();
app.MapMassarRosterPreviewEndpoints();
app.MapImportCenterServerEndpoints();
app.MapTimetableReadSliceEndpoints();
app.MapTimetableRedistributionEndpoints();
app.MapTimetableAndImportExtrasEndpoints();
app.MapOrientationEndpoints();
app.MapClassCouncilOverviewEndpoints();
app.MapCorrespondenceEndpoints();
app.MapStudentReadSliceEndpoints();
app.MapStudentProfileFullEndpoints();
app.MapStudentManagementEndpoints();
app.MapStaffOperationsEndpoints();
app.MapStaffAttendanceAndTeachersEndpoints();
app.MapCalendarAndSettingsEndpoints();
app.MapAcademicFacadesEndpoints();
app.MapGradeWorkflowEndpoints();
app.MapGradeStoreEndpoints();
app.MapReferenceDataEndpoints();

app.Run();

public partial class Program;
