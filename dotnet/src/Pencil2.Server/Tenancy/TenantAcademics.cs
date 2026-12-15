using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Absences;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Staff;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Tenant-host academic surface: the same application services and HTTP
/// routes the single-school entry point composes (<c>Program.cs</c>),
/// resolved per tenant operation through the tenant factories. Parity is
/// deliberate: teachers, weekly absences, school files, correspondence,
/// timetable redistribution, orientation, class councils, staff
/// operations, grade workflow/facades and reference data must behave
/// identically in a multi-school host, with every read/write bound to
/// the verified operation scope — no startup connection, no shared
/// school calendar snapshot, no first/last-school fallback. The few
/// singletons these registrations introduce are stateless (validators,
/// option holders, the per-request selected-year provider) or hold only
/// the scope-resolving context factory, never school data.
/// </summary>
internal static class TenantAcademics
{
    internal static void AddTenantAcademics(this IServiceCollection services)
    {
        services.AddTenantAcademicData();
        services.AddSchoolServices();
        services.AddStudentManagementServerServices();
        services.AddTimetableRedistributionServerServices();
        services.AddStaffOperationsServerServices();
        services.AddOrientationServerServices();
        services.AddClassCouncilOverview();
        services.TryAddTransient<IReferenceDataService, EfReferenceDataService>();
        services.TryAddTransient<AssignmentReviewService>();
        services.TryAddTransient<IContinuousAssessmentMarksQuery, ContinuousAssessmentMarksService>();
        services.TryAddTransient<IPeriodicGradeSheetQuery, PeriodicGradeSheetService>();
        services.TryAddTransient<IExamPaperTracking, ExamPaperTrackingService>();
        services.TryAddTransient<CorrespondenceService>();
        // In-memory office telemetry sink only (no database, no school
        // state): the endpoint itself requires the tenant-bound request
        // context, exactly as in the single-school host.
        services.TryAddSingleton<OfficeMetrics>();
        services.AddTransient<IdempotencyEndpointFilter>();
        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddProblemDetails();
    }

    // Installed inside the verified routing and live authorization scopes.
    internal static void UseTenantAcademics(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var services = context.RequestServices;
            if (services.GetRequiredService<ServerRequestContextAccessor>().Current is not null
                && !context.Request.Path.StartsWithSegments("/api/v1/auth"))
            {
                await services.GetRequiredService<ISchoolCalendar>().RefreshAsync(context.RequestAborted);
            }
            await next(context);
        });
        // The outer filter resumes after the idempotency transaction commits.
        app.MapCalendarAndSettingsEndpoints().AddEndpointFilter(async (invocation, next) =>
        {
            object? result = await next(invocation);
            var http = invocation.HttpContext;
            if (!HttpMethods.IsGet(http.Request.Method) && !http.Response.HasStarted)
            {
                long version = http.RequestServices.GetRequiredService<IConfigVersionService>().CurrentVersion;
                http.Response.Headers[Pencil2.Contracts.Pencil2HttpHeaders.ConfigVersion] =
                    version.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return result;
        });
        app.MapPost("/api/v1/drafts/access", DraftAccessEndpoint.OpenAsync);
        app.MapPost(Pencil2.Contracts.OfficeTelemetry.Path, OfficeTelemetryEndpoint.ReceiveAsync);
        app.MapRosterEndpoints();
        app.MapStudentTransferEndpoints();
        app.MapStudentAccessOutputEndpoints();
        app.MapSchoolFileEndpoints();
        app.MapInspectorEndpoints();
        app.MapStudentManagementEndpoints();
        app.MapDailyAbsencesEndpoints();
        app.MapWeeklyAbsenceEndpoints();
        app.MapTimetableReadSliceEndpoints();
        app.MapTimetableRedistributionEndpoints();
        app.MapTimetableAndImportExtrasEndpoints();
        app.MapOrientationEndpoints();
        app.MapClassCouncilOverviewEndpoints();
        app.MapCorrespondenceEndpoints();
        app.MapStudentReadSliceEndpoints();
        app.MapStudentProfileFullEndpoints();
        app.MapStaffOperationsEndpoints();
        app.MapStaffAttendanceAndTeachersEndpoints();
        app.MapAcademicFacadesEndpoints();
        app.MapGradeWorkflowEndpoints();
        app.MapGradeStoreEndpoints();
        app.MapReferenceDataEndpoints();
    }
}
