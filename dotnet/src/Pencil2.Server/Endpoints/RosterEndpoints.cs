using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Cycle- and school-year-scoped student roster list and search endpoints.
/// </summary>
public static class RosterEndpoints
{
    private const int MaxPageSize = 200;

    /// <summary>Maps roster endpoints under <c>/api/v1/roster/students</c>.</summary>
    public static RouteGroupBuilder MapRosterEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/roster/students");
        group.MapPost("/list", ListStudentsAsync);
        group.MapPost("/search", SearchStudentsAsync);
        group.MapGet("/age-risk", GetAgeRiskCohortAsync);

        RouteGroupBuilder archive = app.MapGroup("/api/v1/roster/archive");
        archive.MapGet("/students", ListArchivedStudentsAsync);
        archive.MapGet("/teachers", ListArchivedTeachersAsync);
        archive.MapGet("/students/by-code", FindArchivedStudentByCodeAsync);
        archive.MapPost("/students", ArchiveStudentAsync)
            .WithMetadata(new IdempotencyMetadata("roster.archive.student", Capability.StudentsWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        archive.MapPost("/teachers", ArchiveTeacherAsync)
            .WithMetadata(new IdempotencyMetadata("roster.archive.teacher", Capability.TeachersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        return group;
    }

    private static async Task<IResult> ListStudentsAsync(
        HttpContext httpContext,
        StudentListRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository studentRepository,
        CancellationToken ct)
    {
        if (!TryResolveScope(
            httpContext,
            requestContextAccessor,
            request,
            request?.SchoolYear,
            out string activeCycle,
            out string schoolYear,
            out IResult? errorResult))
        {
            return errorResult!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, "students-list", ct).ConfigureAwait(false);

        int page = Math.Max(1, request!.Page);
        int pageSize = Math.Clamp(request.PageSize, 1, MaxPageSize);
        long offset = (long)(page - 1) * pageSize;

        string section = request.Section?.Trim() ?? string.Empty;
        string search = request.Search?.Trim() ?? string.Empty;
        string statusFilter = request.StatusFilter?.Trim() ?? string.Empty;

        if (statusFilter.Length > 0 && !IsValidStatusFilter(statusFilter))
        {
            return Results.BadRequest(new ApiErrorResponse(
                "INVALID_STATUS_FILTER",
                $"Unsupported student status filter '{statusFilter}'.",
                "Validation",
                httpContext.TraceIdentifier));
        }

        IStudentListPageStore? pageStore = httpContext.RequestServices.GetService<IStudentListPageStore>();
        if (pageStore is not null && search.Length == 0 && statusFilter.Length == 0)
        {
            StudentListScopeReadResult pageResult = await pageStore
                .ReadAsync(
                    new StudentListScopeRead(
                        schoolYear,
                        activeCycle,
                        section,
                        page,
                        pageSize,
                        DatabasePage: true),
                    ct)
                .ConfigureAwait(false);

            IReadOnlyList<StudentListItemDto> pagedItems = pageResult.Total == 0 || offset >= pageResult.Total
                ? []
                : pageResult.Rows.Select(MapDto).ToList();

            return Results.Ok(new StudentListResponse(pagedItems, pageResult.Total, page, pageSize,
                pageResult.Choices.StoredPairs.Select(pair => new StudentSectionLevelDto(pair.Section, pair.Level)).ToArray(),
                pageResult.Choices.FirstStoredLevelBySection));
        }

        IReadOnlyList<Student> students = await studentRepository
            .SearchAsync(schoolYear, activeCycle, string.Empty, string.Empty, string.Empty, ct)
            .ConfigureAwait(false);

        IEnumerable<Student> filtered = students;
        if (section.Length > 0)
        {
            filtered = filtered.Where(student =>
                string.Equals(student.Section?.Trim(), section, StringComparison.Ordinal));
        }

        if (statusFilter.Length > 0)
        {
            filtered = filtered.Where(student =>
                string.Equals(StudentStatusCodes.ToCode(student.Status), statusFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (search.Length > 0)
        {
            string normalizedSearch = LookupNormalizer.Normalize(search);
            filtered = filtered.Where(student => MatchesSearch(student, search, normalizedSearch));
        }

        List<Student> matched = filtered
            .OrderBy(student => student.FullName, StringComparer.Ordinal)
            .ThenBy(student => student.Id)
            .ToList();
        IReadOnlyList<StudentListItemDto> items = offset >= matched.Count
            ? []
            : matched
                .Skip((int)offset)
                .Take(pageSize)
                .Select(MapEntity)
                .ToList();

        return Results.Ok(new StudentListResponse(items, matched.Count, page, pageSize));
    }

    private static async Task<IResult> SearchStudentsAsync(
        HttpContext httpContext,
        StudentSearchRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository studentRepository,
        CancellationToken ct)
    {
        if (!TryResolveScope(
            httpContext,
            requestContextAccessor,
            request,
            request?.SchoolYear,
            out string activeCycle,
            out string schoolYear,
            out IResult? errorResult))
        {
            return errorResult!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, "students-list", ct).ConfigureAwait(false);

        string query = request!.Query?.Trim() ?? string.Empty;
        string section = request.Section?.Trim() ?? string.Empty;

        IReadOnlyList<Student> students = await studentRepository
            .SearchAsync(schoolYear, activeCycle, string.Empty, string.Empty, string.Empty, ct)
            .ConfigureAwait(false);

        IEnumerable<Student> matched = students;
        if (section.Length > 0)
        {
            matched = matched.Where(student =>
                string.Equals(student.Section?.Trim(), section, StringComparison.Ordinal));
        }

        if (query.Length > 0)
        {
            string normalizedQuery = LookupNormalizer.Normalize(query);
            matched = matched.Where(student => MatchesSearch(student, query, normalizedQuery));
        }

        List<StudentListItemDto> items = matched
            .OrderBy(student => student.FullName, StringComparer.Ordinal)
            .ThenBy(student => student.Id)
            .Take(MaxPageSize)
            .Select(MapEntity)
            .ToList();

        return Results.Ok(new StudentSearchResponse(items));
    }

    private static bool IsValidStatusFilter(string statusCode) =>
        Enum.GetValues<StudentStatus>().Any(status =>
            string.Equals(StudentStatusCodes.ToCode(status), statusCode, StringComparison.OrdinalIgnoreCase));

    private static bool TryResolveScope(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        object? requestBody,
        string? requestedSchoolYear,
        out string activeCycle,
        out string schoolYear,
        out IResult? errorResult)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.AuthRequired,
                "Authentication is required.");
        }

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            activeCycle = string.Empty;
            schoolYear = string.Empty;
            errorResult = Results.BadRequest(new ApiErrorResponse(
                AuthorizationErrorCodes.CycleRequired,
                "An active education cycle is required.",
                "Validation",
                httpContext.TraceIdentifier));
            return false;
        }

        if (requestBody is null)
        {
            activeCycle = string.Empty;
            schoolYear = string.Empty;
            errorResult = Results.BadRequest(new ApiErrorResponse(
                "INVALID_INPUT",
                "Request body is required.",
                "Validation",
                httpContext.TraceIdentifier));
            return false;
        }

        string? resolvedSchoolYear = ResolveSchoolYear(requestedSchoolYear, context);
        if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
        {
            activeCycle = string.Empty;
            schoolYear = string.Empty;
            errorResult = Results.BadRequest(new ApiErrorResponse(
                "SCHOOL_YEAR_REQUIRED",
                "SchoolYear is required.",
                "Validation",
                httpContext.TraceIdentifier));
            return false;
        }

        if (context.SelectedSchoolYear is { } sessionYear && sessionYear != resolvedSchoolYear)
        {
            activeCycle = string.Empty;
            schoolYear = string.Empty;
            errorResult = Results.BadRequest(new ApiErrorResponse(
                "ROSTER_SCOPE_MISMATCH", "The roster school year must match the session school year.",
                "Validation", httpContext.TraceIdentifier));
            return false;
        }

        activeCycle = context.ActiveCycleCode.Trim();
        schoolYear = resolvedSchoolYear;
        errorResult = null;
        return true;
    }

    private static string? ResolveSchoolYear(string? requestedSchoolYear, ServerRequestContext requestContext)
    {
        if (!string.IsNullOrWhiteSpace(requestedSchoolYear))
        {
            return requestedSchoolYear.Trim();
        }

        return string.IsNullOrWhiteSpace(requestContext.SelectedSchoolYear)
            ? null
            : requestContext.SelectedSchoolYear.Trim();
    }

    private static bool MatchesSearch(Student student, string query, string normalizedQuery)
    {
        if (student.Code.Contains(query, StringComparison.OrdinalIgnoreCase)
            || student.FullName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(student.FamilyName)
                && student.FamilyName.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (normalizedQuery.Length == 0)
        {
            return false;
        }

        string normalizedName = !string.IsNullOrEmpty(student.NormalizedFullName)
            ? student.NormalizedFullName
            : LookupNormalizer.Normalize(student.FullName);

        return normalizedName.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<IResult> GetAgeRiskCohortAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentAgeRiskQueryService ageRisk,
        CancellationToken ct)
    {
        if (!TryResolveScope(
            httpContext,
            requestContextAccessor,
            requestBody: schoolYear ?? string.Empty,
            schoolYear,
            out string activeCycle,
            out string resolvedYear,
            out IResult? errorResult))
        {
            return errorResult!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, "students-list", ct).ConfigureAwait(false);

        AgeRiskCohortSnapshot snapshot = await ageRisk.BuildAsync(resolvedYear, activeCycle, ct).ConfigureAwait(false);
        return Results.Ok(snapshot);
    }

    private static async Task<IResult> ListArchivedStudentsAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? scope,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        RosterArchiveService archive,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, requestContextAccessor, schoolYear ?? string.Empty, schoolYear,
                out string activeCycle, out string resolvedYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, "students-list", ct).ConfigureAwait(false);

        RosterListScope listScope = Enum.TryParse(scope, ignoreCase: true, out RosterListScope parsed)
            ? parsed
            : RosterListScope.Archived;
        return Results.Ok(await archive.ListStudentsAsync(resolvedYear, activeCycle, listScope, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> ListArchivedTeachersAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? scope,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        RosterArchiveService archive,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, requestContextAccessor, schoolYear ?? string.Empty, schoolYear,
                out string activeCycle, out string resolvedYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, "teachers-list", ct).ConfigureAwait(false);

        RosterListScope listScope = Enum.TryParse(scope, ignoreCase: true, out RosterListScope parsed)
            ? parsed
            : RosterListScope.Archived;
        return Results.Ok(await archive.ListTeachersAsync(resolvedYear, activeCycle, listScope, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> FindArchivedStudentByCodeAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? code,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        RosterArchiveService archive,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, requestContextAccessor, schoolYear ?? string.Empty, schoolYear,
                out string activeCycle, out string resolvedYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, "students-list", ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(code))
        {
            return Results.NotFound();
        }

        RosterArchiveCandidate? match = await archive
            .FindStudentByCodeAsync(code.Trim(), resolvedYear, activeCycle, ct)
            .ConfigureAwait(false);
        return match is null ? Results.NotFound() : Results.Ok(match);
    }

    private static async Task<IResult> ArchiveStudentAsync(
        HttpContext httpContext,
        RosterArchiveRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        RosterArchiveService archive,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, requestContextAccessor, request, request?.SchoolYear,
                out string activeCycle, out string resolvedYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, "students-list", ct).ConfigureAwait(false);

        RosterArchiveResult result = await archive.ArchiveStudentAsync(
            request! with { SchoolYear = resolvedYear, CycleCode = activeCycle }, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> ArchiveTeacherAsync(
        HttpContext httpContext,
        RosterArchiveRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        RosterArchiveService archive,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, requestContextAccessor, request, request?.SchoolYear,
                out string activeCycle, out string resolvedYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContextAccessor.Current!.Session.Role, "teachers-list", ct).ConfigureAwait(false);

        RosterArchiveResult result = await archive.ArchiveTeacherAsync(
            request! with { SchoolYear = resolvedYear, CycleCode = activeCycle }, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static StudentListItemDto MapDto(StudentDto student)
    {
        DateOnly? birthDate = null;
        if (!string.IsNullOrWhiteSpace(student.BirthDate)
            && DateOnly.TryParseExact(student.BirthDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateOnly parsed))
        {
            birthDate = parsed;
        }

        return new(
            student.Id,
            student.Code,
            student.FullName,
            student.Section,
            student.Level,
            student.Status,
            student.CycleCode,
            student.SchoolYear,
            student.Gender,
            birthDate,
            student.UpdatedAt);
    }

    private static StudentListItemDto MapEntity(Student student) =>
        new(
            student.Id,
            student.Code,
            student.FullName,
            student.Section,
            student.Level,
            StudentStatusCodes.ToCode(student.Status),
            student.CycleCode,
            student.SchoolYear,
            student.Gender,
            student.BirthDate,
            student.UpdatedAt == default ? null : student.UpdatedAt);
}
