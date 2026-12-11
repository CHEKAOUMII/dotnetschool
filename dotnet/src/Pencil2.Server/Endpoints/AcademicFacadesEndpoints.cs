using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Grading;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Coarse 1-round-trip screen read facades for teachers list, staff daily attendance, and grades sheet overview.
/// </summary>
public static partial class AcademicFacadesEndpoints
{
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 200;

    /// <summary>Maps coarse academic screen read endpoints under <c>/api/v1</c>.</summary>
    public static RouteGroupBuilder MapAcademicFacadesEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1");
        group.MapGet("/teachers/list", GetTeachersListAsync);
        group.MapGet("/staff/attendance-screen", GetStaffAttendanceScreenAsync);
        group.MapGet("/grades/sheet-overview", GetGradesSheetOverviewAsync);
        group.MapGet("/grades/sheet-overview/scope", GetGradeSheetOverviewScopeAsync);
        return group;
    }

    private static async Task<IResult> GetTeachersListAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? search,
        int? page,
        int? pageSize,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContext.Session.Role, "teachers-list", ct).ConfigureAwait(false);

        string cycleCode = requestContext.ActiveCycleCode!.Trim();
        string? resolvedSchoolYear = ResolveSchoolYear(schoolYear, requestContext);
        if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
        {
            return BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The schoolYear query parameter is required.");
        }

        int resolvedPage = Math.Max(1, page ?? 1);
        int resolvedPageSize = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize);
        long offset = (long)(resolvedPage - 1) * resolvedPageSize;

        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        IsolationLevel isolation = db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Unspecified;
        await using IDbContextTransaction tx = isolation == IsolationLevel.Unspecified
            ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false)
            : await db.Database.BeginTransactionAsync(isolation, ct).ConfigureAwait(false);

        IQueryable<Teacher> query = db.Teachers
            .AsNoTracking()
            .Where(t => t.SchoolYear == resolvedSchoolYear
                && t.ArchivedAt == null
                && db.TeacherCycleAffiliations.Any(a =>
                    a.TeacherId == t.Id
                    && a.SchoolYear == resolvedSchoolYear
                    && a.CycleCode == cycleCode
                    && a.IsActive));

        if (!string.IsNullOrWhiteSpace(search))
        {
            string pattern = "%" + EscapeLike(search.Trim()) + "%";
            bool isNpgsql = db.Database.IsNpgsql();
            query = isNpgsql
                ? query.Where(t =>
                    EF.Functions.ILike(t.FullName, pattern, "\\")
                    || (t.FullNameFr != null && EF.Functions.ILike(t.FullNameFr, pattern, "\\"))
                    || (t.Ppr != null && EF.Functions.ILike(t.Ppr, pattern, "\\"))
                    || (t.Subject != null && EF.Functions.ILike(t.Subject, pattern, "\\"))
                    || (t.SpecialtySubject != null && EF.Functions.ILike(t.SpecialtySubject, pattern, "\\"))
                    || (t.FunctionTitle != null && EF.Functions.ILike(t.FunctionTitle, pattern, "\\")))
                : query.Where(t =>
                    EF.Functions.Like(t.FullName, pattern, "\\")
                    || (t.FullNameFr != null && EF.Functions.Like(t.FullNameFr, pattern, "\\"))
                    || (t.Ppr != null && EF.Functions.Like(t.Ppr, pattern, "\\"))
                    || (t.Subject != null && EF.Functions.Like(t.Subject, pattern, "\\"))
                    || (t.SpecialtySubject != null && EF.Functions.Like(t.SpecialtySubject, pattern, "\\"))
                    || (t.FunctionTitle != null && EF.Functions.Like(t.FunctionTitle, pattern, "\\")));
        }

        int totalCount = await query.CountAsync(ct).ConfigureAwait(false);
        List<TeacherListItemDto> items;
        if (totalCount == 0 || offset >= totalCount)
        {
            items = [];
        }
        else
        {
            var rows = await query
                .OrderBy(t => t.FullName)
                .ThenBy(t => t.Id)
                .Skip((int)offset)
                .Take(resolvedPageSize)
                .Select(t => new
                {
                    t.Id,
                    t.FullName,
                    t.Ppr,
                    t.SpecialtySubject,
                    t.Subject,
                    t.FunctionTitle,
                    t.FunctionCode,
                    t.Active,
                    AssignmentCount = db.Set<TeacherTeachingAssignment>()
                        .Count(a => a.TeacherId == t.Id
                            && a.SchoolYear == resolvedSchoolYear
                            && a.CycleCode == cycleCode
                            && a.IsActive),
                })
                .ToListAsync(ct)
                .ConfigureAwait(false);

            items = rows
                .Select(row => new TeacherListItemDto(
                    row.Id,
                    row.FullName,
                    row.Ppr,
                    ResolveSubjectName(row.SpecialtySubject, row.Subject),
                    ResolveFunctionName(row.FunctionTitle, row.FunctionCode),
                    row.Active,
                    row.AssignmentCount))
                .ToList();
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);

        return Results.Ok(new TeachersListPageResponse(
            cycleCode,
            resolvedSchoolYear,
            resolvedPage,
            resolvedPageSize,
            totalCount,
            items));
    }

    private static async Task<IResult> GetStaffAttendanceScreenAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? date,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContext.Session.Role, "staff-attendance", ct).ConfigureAwait(false);

        string cycleCode = requestContext.ActiveCycleCode!.Trim();
        string? resolvedSchoolYear = ResolveSchoolYear(schoolYear, requestContext);
        if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
        {
            return BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The schoolYear query parameter is required.");
        }

        if (string.IsNullOrWhiteSpace(date)
            || !DateOnly.TryParseExact(
                date.Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly attendanceDate))
        {
            return BadRequest(httpContext, "INVALID_DATE", "The date query parameter must be formatted as yyyy-MM-dd.");
        }

        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        IsolationLevel isolation = db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Unspecified;
        await using IDbContextTransaction tx = isolation == IsolationLevel.Unspecified
            ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false)
            : await db.Database.BeginTransactionAsync(isolation, ct).ConfigureAwait(false);

        int totalTeachers = await db.Teachers
            .AsNoTracking()
            .CountAsync(
                t => t.SchoolYear == resolvedSchoolYear
                    && t.Active
                    && t.ArchivedAt == null
                    && db.TeacherCycleAffiliations.Any(a =>
                        a.TeacherId == t.Id
                        && a.SchoolYear == resolvedSchoolYear
                        && a.CycleCode == cycleCode
                        && a.IsActive),
                ct)
            .ConfigureAwait(false);

        var rawEntries = await (
            from record in db.StaffAttendanceRecords.AsNoTracking()
            join teacher in db.Teachers.AsNoTracking()
                .Where(t => t.SchoolYear == resolvedSchoolYear && t.ArchivedAt == null)
                on record.TeacherId equals (int?)teacher.Id into teacherGroup
            from teacher in teacherGroup.DefaultIfEmpty()
            where record.SchoolYear == resolvedSchoolYear
                && record.AttendanceDate == attendanceDate
                && ((record.TeacherId != null
                        && teacher != null
                        && db.TeacherCycleAffiliations.Any(a =>
                            a.TeacherId == record.TeacherId.Value
                            && a.SchoolYear == resolvedSchoolYear
                            && a.CycleCode == cycleCode
                            && a.IsActive))
                    || (record.TeacherId == null
                        && record.TeacherName != null
                        // Withhold ambiguous same-name legacy rows across cycles: require a unique
                        // non-archived teacher match across the entire school year who belongs to cycleCode.
                        && db.Teachers.Count(t =>
                            t.SchoolYear == resolvedSchoolYear
                            && t.ArchivedAt == null
                            && t.FullName == record.TeacherName) == 1
                        && db.Teachers.Any(t =>
                            t.SchoolYear == resolvedSchoolYear
                            && t.ArchivedAt == null
                            && t.FullName == record.TeacherName
                            && db.TeacherCycleAffiliations.Any(a =>
                                a.TeacherId == t.Id
                                && a.SchoolYear == resolvedSchoolYear
                                && a.CycleCode == cycleCode
                                && a.IsActive))))
            select new
            {
                record.Id,
                record.TeacherId,
                RecordTeacherName = record.TeacherName,
                JoinedTeacherName = teacher != null ? teacher.FullName : null,
                record.Type,
                record.Reason,
                record.LateDuration,
                record.Notes,
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);

        List<StaffAttendanceEntryDto> entries = rawEntries
            .Select(row => new StaffAttendanceEntryDto(
                row.Id,
                row.TeacherId,
                ResolveTeacherDisplayName(row.RecordTeacherName, row.JoinedTeacherName),
                AttendanceTypeCodes.Format(row.Type),
                row.Reason,
                row.LateDuration.HasValue ? Math.Round(row.LateDuration.Value / 60.0, 2) : null,
                row.Notes))
            .OrderBy(e => e.TeacherName, StringComparer.Ordinal)
            .ThenBy(e => e.Id)
            .ToList();

        return Results.Ok(new StaffAttendanceScreenResponse(
            cycleCode,
            resolvedSchoolYear,
            attendanceDate,
            entries,
            totalTeachers,
            entries.Count));
    }

    private static async Task<IResult> GetGradesSheetOverviewAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? section,
        int? semester,
        string? subject,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContext.Session.Role, "grades-sheets", ct).ConfigureAwait(false);

        string cycleCode = requestContext.ActiveCycleCode!.Trim();
        string? resolvedSchoolYear = ResolveSchoolYear(schoolYear, requestContext);
        if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
        {
            return BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The schoolYear query parameter is required.");
        }

        if (string.IsNullOrWhiteSpace(section))
        {
            return BadRequest(httpContext, "SECTION_REQUIRED", "The section query parameter is required.");
        }

        int resolvedSemester = semester ?? 1;
        if (resolvedSemester is not (1 or 2))
        {
            return BadRequest(httpContext, "INVALID_SEMESTER", "The semester query parameter must be 1 or 2.");
        }

        GradesSheetOverviewResponse sheet = await LoadGradeSheetAsync(
            dbFactory,
            cycleCode,
            resolvedSchoolYear,
            section.Trim(),
            resolvedSemester,
            string.IsNullOrWhiteSpace(subject) ? null : subject.Trim(),
            ct).ConfigureAwait(false);
        return Results.Ok(sheet);
    }

    private static IQueryable<GradeRecord> ApplySubjectFilter(
        IQueryable<GradeRecord> query,
        string trimmedSubject,
        bool isNpgsql)
    {
        List<string> candidates = [trimmedSubject];
        string? canonicalCode = SubjectCatalog.ResolveCode(trimmedSubject)
            ?? MassarSubjectAliases.ResolveCode(trimmedSubject);
        if (!string.IsNullOrWhiteSpace(canonicalCode)
            && !candidates.Contains(canonicalCode, StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(canonicalCode);
        }

        string? canonicalLabel = canonicalCode is not null ? SubjectCatalog.GetLabel(canonicalCode) : null;
        if (!string.IsNullOrWhiteSpace(canonicalLabel)
            && !candidates.Contains(canonicalLabel, StringComparer.OrdinalIgnoreCase))
        {
            candidates.Add(canonicalLabel);
        }

        string p0 = EscapeLike(candidates[0]);
        string? p1 = candidates.Count > 1 ? EscapeLike(candidates[1]) : null;
        string? p2 = candidates.Count > 2 ? EscapeLike(candidates[2]) : null;

        return isNpgsql
            ? query.Where(g =>
                EF.Functions.ILike(g.Subject, p0, "\\")
                || (g.SubjectCode != null && EF.Functions.ILike(g.SubjectCode, p0, "\\"))
                || (p1 != null && (EF.Functions.ILike(g.Subject, p1, "\\")
                    || (g.SubjectCode != null && EF.Functions.ILike(g.SubjectCode, p1, "\\"))))
                || (p2 != null && (EF.Functions.ILike(g.Subject, p2, "\\")
                    || (g.SubjectCode != null && EF.Functions.ILike(g.SubjectCode, p2, "\\")))))
            : query.Where(g =>
                EF.Functions.Like(g.Subject, p0, "\\")
                || (g.SubjectCode != null && EF.Functions.Like(g.SubjectCode, p0, "\\"))
                || (p1 != null && (EF.Functions.Like(g.Subject, p1, "\\")
                    || (g.SubjectCode != null && EF.Functions.Like(g.SubjectCode, p1, "\\"))))
                || (p2 != null && (EF.Functions.Like(g.Subject, p2, "\\")
                    || (g.SubjectCode != null && EF.Functions.Like(g.SubjectCode, p2, "\\")))));
    }

    private static string? ResolveSubjectName(string? specialtySubject, string? subject)
    {
        if (!string.IsNullOrWhiteSpace(specialtySubject))
        {
            return specialtySubject.Trim();
        }

        return string.IsNullOrWhiteSpace(subject) ? null : subject.Trim();
    }

    private static string? ResolveFunctionName(string? functionTitle, string? functionCode)
    {
        if (!string.IsNullOrWhiteSpace(functionTitle))
        {
            return functionTitle.Trim();
        }

        string? defaultTitle = TeacherFunctionCatalog.GetDefaultTitle(functionCode);
        if (!string.IsNullOrWhiteSpace(defaultTitle))
        {
            return defaultTitle;
        }

        return string.IsNullOrWhiteSpace(functionCode) ? null : functionCode.Trim();
    }

    private static string ResolveTeacherDisplayName(string? recordTeacherName, string? joinedTeacherName)
    {
        if (!string.IsNullOrWhiteSpace(recordTeacherName))
        {
            return recordTeacherName.Trim();
        }

        return string.IsNullOrWhiteSpace(joinedTeacherName) ? string.Empty : joinedTeacherName.Trim();
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static ServerRequestContext RequireActiveContext(ServerRequestContextAccessor accessor)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        return context;
    }

    private static string? ResolveSchoolYear(string? requestedSchoolYear, ServerRequestContext requestContext)
    {
        string? sessionYear = string.IsNullOrWhiteSpace(requestContext.SelectedSchoolYear)
            ? null
            : requestContext.SelectedSchoolYear.Trim();
        string? explicitYear = string.IsNullOrWhiteSpace(requestedSchoolYear)
            ? null
            : requestedSchoolYear.Trim();
        if (sessionYear is not null
            && explicitYear is not null
            && !string.Equals(sessionYear, explicitYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "The requested school year does not match the selected session school year.",
                "SESSION_SCHOOL_YEAR_MISMATCH");
        }

        return explicitYear ?? sessionYear;
    }

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
