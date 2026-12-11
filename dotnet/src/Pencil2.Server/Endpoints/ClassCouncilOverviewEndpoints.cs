using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Calendar;
using Pencil2.Application.Councils;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Bounded Phase 3 read-only class councils overview facade endpoints
/// (<c>/api/v1/councils/class-council/*</c>) reusing existing Application queries
/// and denying unsupported write/approval operations without SQLite fallback.
/// </summary>
public static class ClassCouncilOverviewEndpoints
{
    private const string PageKey = "class-council";

    /// <summary>
    /// Registers the stage rule store, results calculation service, and <see cref="ClassCouncilService"/>
    /// needed by the read-only class council overview endpoints.
    /// </summary>
    public static IServiceCollection AddClassCouncilOverview(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IStageRuleSetStore, EfStageRuleSetStore>();
        services.TryAddTransient<IClassResultsCalculationService, ClassResultsCalculationService>();
        services.TryAddTransient<ClassCouncilService>();
        return services;
    }

    /// <summary>Maps bounded read-only class council overview endpoints under <c>/api/v1/councils/class-council</c>.</summary>
    public static RouteGroupBuilder MapClassCouncilOverviewEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/councils/class-council");
        group.MapGet("/scope", GetScopeAsync);
        group.MapGet("/overview", GetOverviewAsync);
        group.MapPost("/review", SaveDraftReviewAsync)
            .WithMetadata(new IdempotencyMetadata("councils.review", Capability.ClassCouncilReview, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/approve", ApproveDecisionsAsync)
            .WithMetadata(new IdempotencyMetadata("councils.approve", Capability.ClassCouncilApprove, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/revise", CreateRevisionAsync)
            .WithMetadata(new IdempotencyMetadata("councils.revise", Capability.ClassCouncilApprove, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        return group;
    }

    private static async Task<IResult> GetScopeAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        AmbientDbScope ambientDbScope,
        ClassCouncilService councilService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        await RequireClassCouncilPageAccessAsync(
            dbFactory, requestContext.Session.Role, ct).ConfigureAwait(false);

        string cycleCode = requestContext.ActiveCycleCode!.Trim();
        if (!TryResolveAndValidateSchoolYear(httpContext, schoolYear, requestContext, out string resolvedSchoolYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        ActorContext actor = actorProvider.Current;
        bool canReview = AccessPolicy.IsAllowed(actor, Capability.ClassCouncilReview);
        bool canApprove = AccessPolicy.IsAllowed(actor, Capability.ClassCouncilApprove);

        (List<ClassCouncilSectionOptionDto> sections, ClassCouncilOverviewResponse? defaultOverview) =
            await ambientDbScope.ReadAsync(async innerCt =>
            {
                await using DbContextLease lease = ambientDbScope.Lease();
                List<ClassCouncilSectionOptionDto> scopedSections = await LoadScopedSectionsAsync(
                    lease.Context, cycleCode, resolvedSchoolYear, innerCt).ConfigureAwait(false);

                ClassCouncilOverviewResponse? initial = null;
                if (scopedSections.Count == 1)
                {
                    string defaultSection = scopedSections[0].Code;
                    ClassCouncilLoadResult loaded = await councilService.LoadSectionCouncilAsync(
                        resolvedSchoolYear,
                        ClassCouncilTermCodes.Term1,
                        defaultSection,
                        referenceDate: null,
                        referenceDateText: null,
                        innerCt).ConfigureAwait(false);

                    IReadOnlyList<ClassCouncilStudentRowDto> printableRows = loaded.IsInvalidReferenceDate
                        ? []
                        : await councilService.GetPrintableRowsAsync(
                            resolvedSchoolYear,
                            ClassCouncilTermCodes.Term1,
                            defaultSection,
                            loaded.Rows,
                            innerCt).ConfigureAwait(false);

                    initial = new ClassCouncilOverviewResponse(
                        cycleCode,
                        resolvedSchoolYear,
                        ClassCouncilTermCodes.Term1,
                        defaultSection,
                        IsReadOnlyMode: false,
                        canReview,
                        canApprove,
                        loaded,
                        printableRows);
                }

                return (scopedSections, initial);
            }, ct).ConfigureAwait(false);

        return Results.Ok(new ClassCouncilOverviewScopeResponse(
            cycleCode,
            resolvedSchoolYear,
            IsReadOnlyMode: false,
            CanView: true,
            CanReview: canReview,
            CanApprove: canApprove,
            Sections: sections,
            DefaultOverview: defaultOverview));
    }

    private static async Task<IResult> GetOverviewAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? termCode,
        string? sectionCode,
        string? referenceDateText,
        string? referenceDate,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        AmbientDbScope ambientDbScope,
        ClassCouncilService councilService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        await RequireClassCouncilPageAccessAsync(
            dbFactory, requestContext.Session.Role, ct).ConfigureAwait(false);

        string cycleCode = requestContext.ActiveCycleCode!.Trim();
        if (!TryResolveAndValidateSchoolYear(httpContext, schoolYear, requestContext, out string resolvedSchoolYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        string resolvedTermCode = termCode is null ? ClassCouncilTermCodes.Term1 : termCode.Trim();
        if (!ClassCouncilTermCodes.IsValid(resolvedTermCode))
        {
            return BadRequest(httpContext, "INVALID_TERM", "The termCode query parameter must be '1' or '2'.");
        }

        if (string.IsNullOrWhiteSpace(sectionCode))
        {
            return BadRequest(httpContext, "SECTION_REQUIRED", "The sectionCode query parameter is required.");
        }

        string requestedSection = sectionCode.Trim();
        string? effectiveReferenceDateText = !string.IsNullOrWhiteSpace(referenceDateText)
            ? referenceDateText.Trim()
            : string.IsNullOrWhiteSpace(referenceDate) ? null : referenceDate.Trim();
        DateOnly? parsedRefDate = CalculationReferenceDate.TryParseDate(effectiveReferenceDateText);

        ActorContext actor = actorProvider.Current;
        bool canReview = AccessPolicy.IsAllowed(actor, Capability.ClassCouncilReview);
        bool canApprove = AccessPolicy.IsAllowed(actor, Capability.ClassCouncilApprove);

        (ClassCouncilSectionOptionDto? matchedSection, ClassCouncilLoadResult? loaded, IReadOnlyList<ClassCouncilStudentRowDto> printableRows) =
            await ambientDbScope.ReadAsync<(ClassCouncilSectionOptionDto?, ClassCouncilLoadResult?, IReadOnlyList<ClassCouncilStudentRowDto>)>(async innerCt =>
            {
                await using DbContextLease lease = ambientDbScope.Lease();
                List<ClassCouncilSectionOptionDto> scopedSections = await LoadScopedSectionsAsync(
                    lease.Context, cycleCode, resolvedSchoolYear, innerCt).ConfigureAwait(false);

                ClassCouncilSectionOptionDto? found = scopedSections.FirstOrDefault(s =>
                    string.Equals(s.Code, requestedSection, StringComparison.OrdinalIgnoreCase));
                if (found is null)
                {
                    return (null, null, Array.Empty<ClassCouncilStudentRowDto>());
                }

                ClassCouncilLoadResult result = await councilService.LoadSectionCouncilAsync(
                    resolvedSchoolYear,
                    resolvedTermCode,
                    found.Code,
                    parsedRefDate,
                    effectiveReferenceDateText,
                    innerCt).ConfigureAwait(false);

                IReadOnlyList<ClassCouncilStudentRowDto> printable = result.IsInvalidReferenceDate
                    ? []
                    : await councilService.GetPrintableRowsAsync(
                        resolvedSchoolYear,
                        resolvedTermCode,
                        found.Code,
                        result.Rows,
                        innerCt).ConfigureAwait(false);

                return ((ClassCouncilSectionOptionDto?)found, (ClassCouncilLoadResult?)result, printable);
            }, ct).ConfigureAwait(false);

        if (matchedSection is null || loaded is null)
        {
            return BadRequest(
                httpContext,
                "SECTION_SCOPE_MISMATCH",
                $"Section '{requestedSection}' does not belong to school year '{resolvedSchoolYear}' and education cycle '{cycleCode}'.");
        }

        return Results.Ok(new ClassCouncilOverviewResponse(
            cycleCode,
            resolvedSchoolYear,
            resolvedTermCode,
            matchedSection.Code,
            IsReadOnlyMode: false,
            canReview,
            canApprove,
            loaded,
            printableRows));
    }

    private static async Task<IResult> SaveDraftReviewAsync(
        HttpContext httpContext,
        SaveClassCouncilReviewRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ClassCouncilService councilService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        await RequireClassCouncilPageAccessAsync(
            dbFactory, requestContext.Session.Role, ct).ConfigureAwait(false);
        AccessPolicy.Require(actorProvider.Current, Capability.ClassCouncilReview);

        if (!TryResolveAndValidateSchoolYear(httpContext, request.SchoolYear, requestContext, out string resolvedYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Class council review saves require an idempotency claim.");
        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            ClassCouncilDecision saved = await councilService
                .SaveDraftReviewAsync(request with { SchoolYear = resolvedYear }, writeCt)
                .ConfigureAwait(false);
            IResult response = Results.Ok(saved);
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> ApproveDecisionsAsync(
        HttpContext httpContext,
        ApproveClassCouncilRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ClassCouncilService councilService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        await RequireClassCouncilPageAccessAsync(
            dbFactory, requestContext.Session.Role, ct).ConfigureAwait(false);
        AccessPolicy.Require(actorProvider.Current, Capability.ClassCouncilApprove);

        if (!TryResolveAndValidateSchoolYear(httpContext, request.SchoolYear, requestContext, out string resolvedYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Class council approvals require an idempotency claim.");
        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            ApproveClassCouncilResult result = await councilService
                .ApproveDecisionsAsync(request with { SchoolYear = resolvedYear }, writeCt)
                .ConfigureAwait(false);
            IResult response = Results.Ok(result);
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> CreateRevisionAsync(
        HttpContext httpContext,
        ReviseClassCouncilDecisionRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ClassCouncilService councilService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        await RequireClassCouncilPageAccessAsync(
            dbFactory, requestContext.Session.Role, ct).ConfigureAwait(false);
        AccessPolicy.Require(actorProvider.Current, Capability.ClassCouncilApprove);

        if (!TryResolveAndValidateSchoolYear(httpContext, request.SchoolYear, requestContext, out string resolvedYear, out IResult? errorResult))
        {
            return errorResult!;
        }

        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Class council revisions require an idempotency claim.");
        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            ClassCouncilDecision revised = await councilService
                .CreateRevisionAsync(request with { SchoolYear = resolvedYear }, writeCt)
                .ConfigureAwait(false);
            IResult response = Results.Ok(revised);
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<List<ClassCouncilSectionOptionDto>> LoadScopedSectionsAsync(
        Pencil2DbContext db,
        string cycleCode,
        string schoolYear,
        CancellationToken ct)
    {
        var catalog = await db.Sections
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear
                && s.CycleCode == cycleCode
                && s.IsActive
                && s.DeletedAt == null)
            .Select(s => new { s.SectionCode, s.RawName })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        List<string?> studentSections = await db.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear
                && s.CycleCode == cycleCode
                && s.ArchivedAt == null)
            .Select(s => s.Section)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        Dictionary<string, SectionBucket> buckets = new(StringComparer.OrdinalIgnoreCase);
        foreach (var row in catalog)
        {
            string code = (row.SectionCode ?? string.Empty).Trim();
            if (code.Length == 0)
            {
                continue;
            }

            string label = string.IsNullOrWhiteSpace(row.RawName) ? code : row.RawName.Trim();
            buckets[code] = new SectionBucket(code, label, label);
        }

        foreach (string? rawSection in studentSections)
        {
            if (string.IsNullOrWhiteSpace(rawSection))
            {
                continue;
            }

            string code = rawSection.Trim();
            if (!buckets.TryGetValue(code, out SectionBucket? bucket))
            {
                bucket = new SectionBucket(code, code, null);
                buckets[code] = bucket;
            }

            bucket.StudentCount++;
        }

        return buckets.Values
            .OrderBy(s => s.LabelAr, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Code, StringComparer.OrdinalIgnoreCase)
            .Select(s => new ClassCouncilSectionOptionDto(s.Code, s.LabelAr, s.LabelFr, s.StudentCount))
            .ToList();
    }

    private static async Task RequireClassCouncilPageAccessAsync(
        IDbContextFactory<Pencil2DbContext> dbFactory,
        string? role,
        CancellationToken ct)
    {
        string resolvedRole = Roles.ResolveRole(role);
        if (string.Equals(resolvedRole, Roles.Developer, StringComparison.Ordinal)
            || string.Equals(resolvedRole, Roles.Admin, StringComparison.Ordinal))
        {
            return;
        }

        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<Domain.Identity.PageRoleAccessRow> rows = await db.PageRoleAccess
            .AsNoTracking()
            .Where(row => row.PageKey == PageKey)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        bool allowed = rows.Count == 0
            ? RoleCapabilities.CanViewPage(resolvedRole, PageKey)
            : rows.Any(r => r.Allowed && string.Equals(Roles.ResolveRole(r.Role), resolvedRole, StringComparison.Ordinal));

        if (!allowed)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                $"Role '{resolvedRole}' is not authorized to access '{PageKey}'.");
        }
    }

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

    private static bool TryResolveAndValidateSchoolYear(
        HttpContext httpContext,
        string? requestedSchoolYear,
        ServerRequestContext requestContext,
        out string resolvedSchoolYear,
        out IResult? errorResult)
    {
        string? candidate = !string.IsNullOrWhiteSpace(requestedSchoolYear)
            ? requestedSchoolYear.Trim()
            : (string.IsNullOrWhiteSpace(requestContext.SelectedSchoolYear)
                ? null
                : requestContext.SelectedSchoolYear.Trim());

        if (string.IsNullOrWhiteSpace(candidate))
        {
            resolvedSchoolYear = string.Empty;
            errorResult = BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The schoolYear query parameter is required.");
            return false;
        }

        if (requestContext.SelectedSchoolYear is { } sessionYear
            && !string.Equals(sessionYear.Trim(), candidate, StringComparison.Ordinal))
        {
            resolvedSchoolYear = string.Empty;
            errorResult = BadRequest(
                httpContext,
                "COUNCIL_SCOPE_MISMATCH",
                "The class council school year must match the session school year.");
            return false;
        }

        try
        {
            resolvedSchoolYear = SchoolYearCalendar.ValidateSchoolYear(candidate);
        }
        catch (ArgumentException ex)
        {
            resolvedSchoolYear = string.Empty;
            errorResult = BadRequest(httpContext, "INVALID_SCHOOL_YEAR", ex.Message);
            return false;
        }

        errorResult = null;
        return true;
    }

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));

    private sealed class SectionBucket(string code, string labelAr, string? labelFr)
    {
        public string Code { get; } = code;
        public string LabelAr { get; } = labelAr;
        public string? LabelFr { get; } = labelFr;
        public int StudentCount { get; set; }
    }
}
