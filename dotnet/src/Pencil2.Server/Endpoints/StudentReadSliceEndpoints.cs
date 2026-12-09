using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Read-only student dashboard summary and scoped profile header/overview.
/// Parent wires this with <c>app.MapStudentReadSliceEndpoints()</c> from <c>Program.cs</c>.
/// </summary>
public static class StudentReadSliceEndpoints
{
    public const string DashboardPageKey = "index";
    public const string ProfilePageKey = "student-profile-prototype";

    /// <summary>Maps <c>GET /api/v1/students/dashboard-summary</c> and <c>GET /api/v1/students/profile-overview</c>.</summary>
    public static RouteGroupBuilder MapStudentReadSliceEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/students");
        group.MapGet("/dashboard-summary", GetDashboardSummaryAsync);
        group.MapGet("/profile-overview", GetProfileOverviewAsync);
        return group;
    }

    private static async Task<IResult> GetDashboardSummaryAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository students,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, requestContextAccessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, DashboardPageKey, ct).ConfigureAwait(false);

        IReadOnlyList<Student> rows = await students.ListByYearAsync(resolvedYear, cycleCode, ct).ConfigureAwait(false);
        MovementStats movements = await students.GetMovementStatsAsync(resolvedYear, cycleCode, ct).ConfigureAwait(false);
        DateOnly today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        StudentDashboardSummary summary = StudentDashboardSummaryBuilder.Build(cycleCode, resolvedYear, rows, movements, today);
        return Results.Ok(ToResponse(summary));
    }

    private static async Task<IResult> GetProfileOverviewAsync(
        HttpContext httpContext,
        string? studentCode,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository students,
        IActorProvider actor,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, requestContextAccessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        string code = studentCode?.Trim() ?? string.Empty;
        if (code.Length == 0 || code.Length > 64)
        {
            return BadRequest(httpContext, "STUDENT_CODE_REQUIRED", "A student code is required.");
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, ProfilePageKey, ct).ConfigureAwait(false);

        StudentProfileQuery query = CreateProfileQuery(httpContext, actor, students);
        StudentProfileDto profile = await query.BuildAsync(code, resolvedYear, ct).ConfigureAwait(false);
        return Results.Ok(ToOverview(cycleCode, resolvedYear, code, profile));
    }

    private static StudentProfileQuery CreateProfileQuery(
        HttpContext httpContext,
        IActorProvider actor,
        IStudentRepository students)
    {
        IServiceProvider services = httpContext.RequestServices;
        return new StudentProfileQuery(
            actor,
            students,
            services.GetService<IGradeStore>(),
            services.GetService<IAbsenceRepository>(),
            services.GetService<IStageRuleSetStore>(),
            services.GetService<TimeProvider>(),
            services.GetService<ISectionLevelProvider>());
    }

    private static StudentDashboardSummaryResponse ToResponse(StudentDashboardSummary summary) =>
        new(
            summary.CycleCode,
            summary.SchoolYear,
            summary.Total,
            summary.Active,
            summary.Sections,
            summary.Levels,
            summary.AveragePerSection,
            summary.NotEnrolled,
            summary.Dropouts,
            summary.Males,
            summary.Females,
            summary.Arrivals,
            summary.Departures,
            summary.LevelBreakdowns.Select(level => new StudentDashboardLevelSummaryDto(
                level.LevelCode,
                level.Name,
                level.Classes,
                level.TotalStudents,
                level.Males,
                level.Females,
                level.AvgPerClass,
                level.SharePercent,
                level.ActiveStudents,
                level.NotEnrolledStudents)).ToArray(),
            summary.Ages.Select(age => new StudentDashboardAgeBucketDto(age.Age, age.Males, age.Females)).ToArray(),
            summary.Risks.Select(risk => new StudentDashboardRiskDto(
                risk.Level, risk.Label, risk.Note, risk.Value, risk.WidthPercent)).ToArray(),
            summary.Milestones.Select(milestone => new StudentDashboardMilestoneDto(
                milestone.Kind, milestone.Title, milestone.Date, milestone.Text, milestone.MetricsText)).ToArray());

    private static StudentProfileOverviewResponse ToOverview(
        string cycleCode,
        string schoolYear,
        string studentCode,
        StudentProfileDto profile)
    {
        StudentDto? student = profile.Student;
        bool inScope = profile.IdentityAvailable
            && student is not null
            && string.Equals(student.CycleCode, cycleCode, StringComparison.Ordinal)
            && string.Equals(student.SchoolYear, schoolYear, StringComparison.Ordinal);
        if (!inScope || student is null)
        {
            return new StudentProfileOverviewResponse(
                cycleCode,
                schoolYear,
                studentCode,
                Found: false,
                IdentityAvailable: profile.IdentityAvailable,
                Header: null,
                History: []);
        }

        StudentProfileHeaderDto header = new(
            student.Id,
            student.Code,
            student.FullName,
            string.IsNullOrWhiteSpace(student.Section) ? null : student.Section.Trim(),
            student.Level,
            student.Status,
            student.Gender,
            student.BirthDate,
            student.BirthPlace,
            student.RegistrationType);
        StudentProfileEnrollmentDto[] history = profile.History
            .Select(row => new StudentProfileEnrollmentDto(
                row.SchoolYear,
                row.Section,
                row.Level,
                StudentStatusCodes.ToCode(row.Status)))
            .ToArray();
        return new StudentProfileOverviewResponse(
            cycleCode,
            schoolYear,
            student.Code,
            Found: true,
            IdentityAvailable: true,
            header,
            history);
    }

    private static bool TryResolveScope(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        string? requestedSchoolYear,
        out string cycleCode,
        out string schoolYear,
        out IResult? error)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            cycleCode = string.Empty;
            schoolYear = string.Empty;
            error = BadRequest(httpContext, AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(context.SelectedSchoolYear))
        {
            cycleCode = string.Empty;
            schoolYear = string.Empty;
            error = BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The session school year is required.");
            return false;
        }

        string sessionYear = context.SelectedSchoolYear.Trim();
        string resolvedYear = string.IsNullOrWhiteSpace(requestedSchoolYear) ? sessionYear : requestedSchoolYear.Trim();
        if (!string.Equals(resolvedYear, sessionYear, StringComparison.Ordinal))
        {
            cycleCode = string.Empty;
            schoolYear = string.Empty;
            error = BadRequest(
                httpContext,
                "SESSION_SCHOOL_YEAR_MISMATCH",
                "The requested school year must match the session school year.");
            return false;
        }

        cycleCode = context.ActiveCycleCode.Trim();
        schoolYear = resolvedYear;
        error = null;
        return true;
    }

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
