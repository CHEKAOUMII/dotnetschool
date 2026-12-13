using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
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

        ServerPageAccessGuard.RequirePageAccess(
            requestContextAccessor.Current!.Session.Role,
            DashboardPageKey);

        var rows = await students.ListDashboardRowsAsync(resolvedYear, cycleCode, ct).ConfigureAwait(false);
        MovementStats movements = await students.GetMovementStatsAsync(resolvedYear, cycleCode, ct).ConfigureAwait(false);
        DateOnly today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        StudentDashboardSummary summary = StudentDashboardSummaryBuilder.BuildFromRows(cycleCode, resolvedYear, rows, movements, today);
        IReadOnlyList<StudentDashboardSubjectRatioDto> ratios = await BuildDashboardSubjectRatiosAsync(
            httpContext.RequestServices, resolvedYear, cycleCode, rows, ct).ConfigureAwait(false);
        return Results.Ok(ToResponse(summary, ratios));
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

        ServerPageAccessGuard.RequirePageAccess(
            requestContextAccessor.Current!.Session.Role,
            ProfilePageKey);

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

    private static readonly HashSet<string> ExcludedRatioSubjects = new(StringComparer.OrdinalIgnoreCase)
    {
        "الاقتصاد العام والإحصاء",
        "القانون",
        "المحاسبة والرياضيات المالية",
        "معلوميات التدبير",
        "المواكبة",
        "الاقتصاد والتنظيم الإداري للمقاولات",
        "المواظبة والسلوك",
    };

    private static async Task<IReadOnlyList<StudentDashboardSubjectRatioDto>> BuildDashboardSubjectRatiosAsync(
        IServiceProvider services,
        string schoolYear,
        string cycleCode,
        IReadOnlyList<StudentDashboardRow> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        ITimetableDataStore? timetableStore = services.GetService<ITimetableDataStore>();
        if (timetableStore is null)
        {
            return [];
        }

        TimetableDataRow? timetableRow = await timetableStore.GetAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        if (timetableRow is null
            || string.IsNullOrWhiteSpace(timetableRow.DataJson)
            || !TimetableDocumentCodec.TryDecode(timetableRow.DataJson, out TimetableDocument? doc, out _)
            || doc is null
            || doc.Activities.Count == 0)
        {
            return [];
        }

        IReadOnlyCollection<SubjectAlias>? aliases = null;
        ISubjectAliasStore? aliasStore = services.GetService<ISubjectAliasStore>();
        if (aliasStore is not null)
        {
            try
            {
                aliases = await aliasStore.ListByCycleAsync(cycleCode, ct).ConfigureAwait(false);
            }
            catch
            {
                aliases = null;
            }
        }

        var sectionCounts = new Dictionary<string, (int Total, int Males, int Females)>(StringComparer.OrdinalIgnoreCase);
        foreach (StudentDashboardRow student in rows)
        {
            string? sec = student.Section?.Trim();
            if (string.IsNullOrEmpty(sec))
            {
                continue;
            }

            sectionCounts.TryGetValue(sec, out var cur);
            sectionCounts[sec] = (
                cur.Total + 1,
                cur.Males + (StudentGender.IsMale(student.Gender) ? 1 : 0),
                cur.Females + (StudentGender.IsFemale(student.Gender) ? 1 : 0));
        }

        if (sectionCounts.Count == 0)
        {
            return [];
        }

        var assignments = new Dictionary<string, (HashSet<string> Sections, HashSet<string> Teachers)>(StringComparer.OrdinalIgnoreCase);
        // Alias mappings belong to this cycle and can change on the next request.
        var subjectNames = new Dictionary<SubjectIdentity, string>();
        foreach (TimetableActivity activity in doc.Activities)
        {
            if (!subjectNames.TryGetValue(activity.Subject, out string? subject))
            {
                subject = ResolveCanonicalSubjectName(activity.Subject, aliases);
                subjectNames.Add(activity.Subject, subject);
            }

            if (string.IsNullOrWhiteSpace(subject) || ExcludedRatioSubjects.Contains(subject))
            {
                continue;
            }

            List<string> sections = [];
            if (activity.Classes.Count > 0)
            {
                foreach (string cls in activity.Classes)
                {
                    string candidate = doc.ResolveSectionCode(cls) ?? cls.Trim();
                    if (!string.IsNullOrEmpty(candidate) && sectionCounts.ContainsKey(candidate))
                    {
                        sections.Add(candidate);
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(activity.StudentsLabel))
            {
                foreach (StudentGroupReference group in StudentGroupReference.ParseAll(activity.StudentsLabel))
                {
                    string candidate = doc.ResolveSectionCode(group.ClassName) ?? group.ClassName.Trim();
                    if (!string.IsNullOrEmpty(candidate) && sectionCounts.ContainsKey(candidate))
                    {
                        sections.Add(candidate);
                    }
                }
            }

            if (sections.Count == 0)
            {
                continue;
            }

            if (!assignments.TryGetValue(subject, out var entry))
            {
                entry = (new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                assignments[subject] = entry;
            }

            foreach (string sec in sections)
            {
                entry.Sections.Add(sec);
            }

            string teacherKey = ResolveCanonicalTeacherKey(activity, doc);
            if (!string.IsNullOrEmpty(teacherKey))
            {
                entry.Teachers.Add(teacherKey);
            }
        }

        var results = new List<StudentDashboardSubjectRatioDto>(assignments.Count);
        foreach ((string subject, (HashSet<string> sections, HashSet<string> teachers)) in assignments)
        {
            if (teachers.Count == 0 || sections.Count == 0)
            {
                continue;
            }

            int totalStudents = 0, maleStudents = 0, femaleStudents = 0;
            foreach (string sec in sections)
            {
                if (sectionCounts.TryGetValue(sec, out var counts))
                {
                    totalStudents += counts.Total;
                    maleStudents += counts.Males;
                    femaleStudents += counts.Females;
                }
            }

            if (totalStudents == 0)
            {
                continue;
            }

            int ratio = (int)Math.Round(totalStudents / (double)teachers.Count, MidpointRounding.AwayFromZero);
            int femaleRatio = (int)Math.Round(femaleStudents / (double)teachers.Count, MidpointRounding.AwayFromZero);
            int sharePercent = Math.Min((int)Math.Round(totalStudents * 100d / rows.Count, MidpointRounding.AwayFromZero), 100);
            results.Add(new StudentDashboardSubjectRatioDto(
                subject, ratio, femaleRatio, teachers.Count, totalStudents, maleStudents, femaleStudents, sections.Count, sharePercent));
        }

        return results
            .OrderByDescending(r => r.StudentCount)
            .ThenByDescending(r => r.Ratio)
            .ThenBy(r => r.Subject, StringComparer.Ordinal)
            .ToArray();
    }

    private static string ResolveCanonicalSubjectName(SubjectIdentity subject, IReadOnlyCollection<SubjectAlias>? aliases)
    {
        if (!string.IsNullOrWhiteSpace(subject.SubjectCode)
            && SubjectCatalog.CodeToLabel.TryGetValue(subject.SubjectCode.Trim(), out string? directLabel))
        {
            return directLabel;
        }

        string raw = !string.IsNullOrWhiteSpace(subject.SubjectName)
            ? subject.SubjectName.Trim()
            : subject.SourceName?.Trim() ?? string.Empty;
        if (raw.Length == 0)
        {
            return string.Empty;
        }

        FetSubjectResolution res = FetSubjectResolver.Resolve(raw, aliases);
        string? code = res.SubjectCode ?? res.SuggestedCode;
        if (!string.IsNullOrWhiteSpace(code)
            && SubjectCatalog.CodeToLabel.TryGetValue(code.Trim(), out string? resolvedLabel))
        {
            return resolvedLabel;
        }

        return raw;
    }

    private static string ResolveCanonicalTeacherKey(TimetableActivity activity, TimetableDocument doc)
    {
        TeacherIdentity? teacher = activity.Teacher ?? doc.ResolveTeacher(activity.TeacherKey);
        if (teacher?.TeacherId is > 0 and int id)
        {
            return "id:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        string? name = teacher?.TeacherName ?? teacher?.DisplayName;
        if (!string.IsNullOrWhiteSpace(name))
        {
            return "name:" + name.Trim().ToLowerInvariant();
        }

        return activity.TeacherKey?.Trim() ?? string.Empty;
    }

    private static StudentDashboardSummaryResponse ToResponse(
        StudentDashboardSummary summary,
        IReadOnlyList<StudentDashboardSubjectRatioDto> ratios) =>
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
                milestone.Kind, milestone.Title, milestone.Date, milestone.Text, milestone.MetricsText)).ToArray(),
            ratios);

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
