using Pencil2.Server;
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
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Realtime;
using Pencil2.Server.Security;
using Pencil2.Server.Settings;
using Pencil2.Server.Staff;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Invitations;
using Serilog;
using Pencil2.Contracts;

if (args.Contains(DirectorLifecycleCommand.Flag, StringComparer.Ordinal))
{
    Environment.ExitCode = await DirectorLifecycleCommand.RunAsync(args);
    return;
}

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddSerilog((services, loggerConfiguration) =>
    loggerConfiguration
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext());

// Production multi-school composition (separately opt-in, DISABLED BY
// DEFAULT): absent/false MultiSchool:Enabled registers and maps nothing,
// so the single-school composition below is unchanged. When explicitly
// enabled, the process runs ONLY the production tenant host (live
// registry routing, verified per-tenant destinations, credential
// resolution from the secret-store environment variables named by the
// MultiSchool:TenantCredentials references). Validation failures throw
// with stable secret-free codes -- the process never falls through to
// the single-school composition, and no fallback school is ever picked.
// The Testing environment is refused here (synthetic labs use the
// candidate composition below).
if (ProductionMultiSchoolComposition.IsEnabled(builder.Configuration))
{
    ProductionMultiSchoolRuntime productionRuntime =
        ProductionMultiSchoolComposition.CreateRuntime(builder.Configuration);
    WebApplication? productionApp = await ProductionMultiSchoolComposition.BuildProductionHostAsync(
        builder, productionRuntime);
    if (productionApp is null)
    {
        // Unreachable while enabled (BuildProductionHostAsync throws on
        // any validation finding); belt-and-braces fail-closed guard so
        // an enabled production composition can never silently degrade
        // into the single-school host below.
        throw new InvalidOperationException(
            "Production multi-school composition validation failed: MULTISCHOOL_HOST_NOT_BUILT");
    }

    await productionApp.RunAsync();
    return;
}

// Wave-10 candidate multi-school composition (track 2, DISABLED BY DEFAULT):
// absent/false CandidateMultiSchool:Enabled registers and maps nothing, so
// the single-school composition below is unchanged. When explicitly enabled
// (synthetic lab only; the delegated synthetic host requires the Testing
// environment) the candidate host is built instead and this process runs
// it. Its credential resolver is the environment-backed resolver built
// from the secret-free CandidateMultiSchool:TenantCredentials references;
// with no references configured it is null and candidate validation fails
// closed (no fallback school, no single-school database).
if (CandidateMultiSchoolComposition.IsEnabled(builder.Configuration))
{
    var candidateRuntime = new CandidateMultiSchoolRuntime(
        Environment.GetEnvironmentVariable("PENCIL2_CANDIDATE_REGISTRY_READER_CS") ?? string.Empty,
        EnvironmentTenantCredentialResolver.Create(
            builder.Configuration, CandidateMultiSchoolOptions.SectionName),
        StorageRoot: Environment.GetEnvironmentVariable("PENCIL2_CANDIDATE_STORAGE_ROOT") ?? string.Empty);
    WebApplication? candidateApp = await CandidateMultiSchoolComposition.BuildCandidateHostAsync(builder, candidateRuntime);
    if (candidateApp is not null)
    {
        await candidateApp.RunAsync();
        return;
    }
}

if (builder.Configuration.GetValue<bool>("DirectorLicensing:Enabled"))
{
    throw new InvalidOperationException("Director licensing requires a multi-school host.");
}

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
builder.Services.AddSchoolServices();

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
// Wave-7/8 feature-14 wiring (DISABLED BY DEFAULT): Invitations:Enabled
// defaults to false, so MapInvitationEndpoints maps no routes and behaviour
// is unchanged. When explicitly enabled, the wave-8 live port adapter is
// registered against the least-privilege activation-role connection string
// from the environment (never appsettings); it additionally requires a
// registered ITenantCredentialResolver in this composition, which the
// operator integration must supply before enabling.
builder.Services.Configure<InvitationActivationOptions>(
    builder.Configuration.GetSection(InvitationActivationOptions.SectionName));
builder.Services.AddInvitationActivationServices();
// Wave-9 feature-14 progress wiring (DISABLED BY DEFAULT): the
// FirstSetupProgress section is absent from appsettings, so routes map
// nothing until an operator sets FirstSetupProgress:Enabled=true in the
// server environment. Enabling also requires Invitations:Enabled (the live
// destination resolver above); without it the store fails closed (503).
builder.Services.Configure<FirstSetupProgressOptions>(
    builder.Configuration.GetSection(FirstSetupProgressOptions.SectionName));
builder.Services.AddFirstSetupProgressServices();
if (builder.Configuration.GetValue<bool>("Invitations:Enabled"))
{
    string activationCs = Environment.GetEnvironmentVariable("PENCIL2_INVITATION_ACTIVATION_CS")
        ?? throw new InvalidOperationException(
            "PENCIL2_INVITATION_ACTIVATION_CS is required when Invitations:Enabled is true.");
    builder.Services.AddLiveInvitationActivationPort(
        activationCs,
        schoolDatabaseVerifiedEmptyProvider: null /* TODO: wire provisioning attestation; null = resume-only, fail-safe */);
}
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
// Feature-14 routes live outside the tenant-authentication pipeline by
// design (AwaitingActivation tenants are rejected there); with the gate
// off this maps nothing at all.
app.MapInvitationEndpoints();
// Wave-9: first-setup progress routes (same pre-session area; the
// /api/v1/auth/invitations prefix exemption in ServerContextMiddleware
// covers the first-setup subpath). Maps nothing while disabled.
app.MapFirstSetupProgressEndpoints();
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
