using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Councils;
using Pencil2.Application.Profile;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Read-only, cycle- and session-school-year-scoped orientation screen endpoint
/// backed by the authoritative <see cref="OrientationService"/> read logic.
/// </summary>
public static class OrientationEndpoints
{
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 200;
    private const int MaxFilterLength = 200;

    /// <summary>
    /// Registers <see cref="OrientationService"/> for server dependency injection when not already registered.
    /// </summary>
    public static IServiceCollection AddOrientationServerServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddTransient<OrientationService>(static sp => new OrientationService(
            sp.GetRequiredService<IOrientationRepository>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetService<IAcademicWriteGuard>(),
            sp.GetService<IClassCouncilDecisionSummaryReader>(),
            sp.GetService<TimeProvider>()));

        return services;
    }

    /// <summary>Maps read-only orientation screen endpoint under <c>/api/v1/orientation</c>.</summary>
    public static RouteGroupBuilder MapOrientationEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/orientation");
        group.MapGet("/screen", GetOrientationScreenAsync);
        group.MapPost("/choices", SaveChoicesAsync)
            .WithMetadata(new IdempotencyMetadata("orientation.choices", Capability.OrientationWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/approve", ApproveDecisionAsync)
            .WithMetadata(new IdempotencyMetadata("orientation.approve", Capability.OrientationApprove, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/reopen", ReopenDecisionAsync)
            .WithMetadata(new IdempotencyMetadata("orientation.reopen", Capability.OrientationApprove, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        return group;
    }

    private static async Task<IResult> GetOrientationScreenAsync(
        HttpContext httpContext,
        string? schoolYear,
        string? search,
        string? section,
        string? finalStream,
        string? receivingInstitution,
        bool? transferredOnly,
        string? status,
        int? page,
        int? pageSize,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            OrientationService.OrientationPageId);

        string? resolvedSchoolYear = ResolveSchoolYear(schoolYear, requestContext);
        if (string.IsNullOrWhiteSpace(resolvedSchoolYear))
        {
            return BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The schoolYear query parameter is required.");
        }

        if (requestContext.SelectedSchoolYear is { } sessionYear
            && !string.Equals(sessionYear.Trim(), resolvedSchoolYear, StringComparison.Ordinal))
        {
            return BadRequest(
                httpContext,
                "ORIENTATION_SCOPE_MISMATCH",
                "The orientation school year must match the session school year.");
        }

        string validSchoolYear;
        try
        {
            validSchoolYear = SchoolYearCalendar.ValidateSchoolYear(resolvedSchoolYear);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(httpContext, "INVALID_SCHOOL_YEAR", ex.Message);
        }

        if (!TryValidateFilterLength(httpContext, search, nameof(search), out IResult? lengthError)
            || !TryValidateFilterLength(httpContext, section, nameof(section), out lengthError)
            || !TryValidateFilterLength(httpContext, finalStream, nameof(finalStream), out lengthError)
            || !TryValidateFilterLength(httpContext, receivingInstitution, nameof(receivingInstitution), out lengthError)
            || !TryValidateFilterLength(httpContext, status, nameof(status), out lengthError))
        {
            return lengthError!;
        }

        OrientationDecisionStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            try
            {
                parsedStatus = OrientationDecisionStatusCodes.Parse(status);
            }
            catch (BusinessRuleException ex)
            {
                return BadRequest(httpContext, ex.Code ?? "INVALID_ORIENTATION_STATUS", ex.Message);
            }
        }

        int resolvedPage = Math.Max(1, page ?? 1);
        int resolvedPageSize = Math.Clamp(pageSize ?? DefaultPageSize, 1, MaxPageSize);

        OrientationCaseFilter filter = new(
            SearchTerm: string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            Section: string.IsNullOrWhiteSpace(section) ? null : section.Trim(),
            FinalStream: string.IsNullOrWhiteSpace(finalStream) ? null : finalStream.Trim(),
            ReceivingInstitution: string.IsNullOrWhiteSpace(receivingInstitution) ? null : receivingInstitution.Trim(),
            TransferredOnly: transferredOnly ?? false,
            Status: parsedStatus);

        OrientationService orientationService = ResolveOrientationService(httpContext.RequestServices);
        AmbientDbScope? ambientDbScope = httpContext.RequestServices.GetService<AmbientDbScope>();

        OrientationWorkspaceSnapshot workspace = ambientDbScope is not null
            ? await ambientDbScope
                .ReadAsync(token => orientationService.LoadWorkspaceAsync(validSchoolYear, filter, token), ct)
                .ConfigureAwait(false)
            : await orientationService.LoadWorkspaceAsync(validSchoolYear, filter, ct).ConfigureAwait(false);

        int totalCount = workspace.Cases.Count;
        long offset = (long)(resolvedPage - 1) * resolvedPageSize;
        IReadOnlyList<OrientationScreenCaseDto> pagedItems = totalCount == 0 || offset >= totalCount
            ? []
            : workspace.Cases
                .Skip((int)offset)
                .Take(resolvedPageSize)
                .Select(MapMinimizedCase)
                .ToList();

        List<string> finalStreamOptions = workspace.AllCasesUnfiltered
            .Select(c => c.AssignedStream)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();

        CultureInfo arMa = CultureInfo.GetCultureInfo("ar-MA");
        List<string> receivingInstitutionOptions = workspace.AllCasesUnfiltered
            .Select(c => c.ReceivingInstitution)
            .Where(i => !string.IsNullOrWhiteSpace(i))
            .Select(i => i!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(i => i, StringComparer.Create(arMa, ignoreCase: true))
            .ToList();

        OrientationScreenResponse response = new(
            workspace.CycleCode,
            workspace.SchoolYear,
            workspace.CurrentSchoolName,
            resolvedPage,
            resolvedPageSize,
            totalCount,
            workspace.AllCasesUnfiltered.Count,
            MapSummary(workspace.Summary),
            workspace.StreamOptions.Select(s => new OrientationStreamOptionDto(s.Code, s.LabelAr, s.CycleCode)).ToList(),
            workspace.SectionOptions,
            workspace.InstitutionOptions,
            finalStreamOptions,
            receivingInstitutionOptions,
            pagedItems);

        return Results.Ok(response);
    }

    private static async Task<IResult> SaveChoicesAsync(
        HttpContext httpContext,
        SaveOrientationChoicesRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            request.SchoolYear,
            OrientationService.OrientationPageId,
            ct).ConfigureAwait(false);
        OrientationService service = ResolveOrientationService(httpContext.RequestServices);
        OrientationOperationOutcome outcome = await service.SaveChoicesAsync(request, ct).ConfigureAwait(false);
        return Results.Ok(outcome);
    }

    private static async Task<IResult> ApproveDecisionAsync(
        HttpContext httpContext,
        ApproveOrientationDecisionRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            request.SchoolYear,
            OrientationService.OrientationPageId,
            ct).ConfigureAwait(false);
        OrientationService service = ResolveOrientationService(httpContext.RequestServices);
        OrientationOperationOutcome outcome = await service.ApproveDecisionAsync(request, ct).ConfigureAwait(false);
        return Results.Ok(outcome);
    }

    private static async Task<IResult> ReopenDecisionAsync(
        HttpContext httpContext,
        ReopenOrientationDecisionRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            request.SchoolYear,
            OrientationService.OrientationPageId,
            ct).ConfigureAwait(false);
        OrientationService service = ResolveOrientationService(httpContext.RequestServices);
        OrientationOperationOutcome outcome = await service.ReopenDecisionAsync(request, ct).ConfigureAwait(false);
        return Results.Ok(outcome);
    }

    private static OrientationService ResolveOrientationService(IServiceProvider services) =>
        services.GetService<OrientationService>()
        ?? new OrientationService(
            services.GetRequiredService<IOrientationRepository>(),
            services.GetRequiredService<IActorProvider>(),
            services.GetService<IAcademicWriteGuard>(),
            services.GetService<IClassCouncilDecisionSummaryReader>(),
            services.GetService<TimeProvider>());

    private static OrientationScreenSummaryDto MapSummary(OrientationKpiSummary summary) =>
        new(
            summary.TotalStudents,
            summary.NoRequestCount,
            summary.UnderReviewCount,
            summary.ApprovedCount,
            summary.TransferredCount,
            summary.DeviatedCount,
            summary.StreamStats
                .Select(s => new OrientationStreamStatDto(s.StreamCode, s.StreamLabel, s.Count))
                .ToList(),
            summary.InstitutionStats
                .Select(i => new OrientationInstitutionStatDto(i.InstitutionName, i.Count, i.IsExternal))
                .ToList());

    private static OrientationScreenCaseDto MapMinimizedCase(OrientationCaseDto item) =>
        new(
            item.StudentCode,
            item.FullName,
            item.Section,
            item.OriginStream,
            item.RankedChoices
                .Select(c => new OrientationChoiceDto(c.Rank, c.StreamCode, c.TargetInstitution))
                .ToList(),
            item.Choice1,
            item.Choice1Institution,
            item.Choice2,
            item.Choice2Institution,
            item.Choice3,
            item.Choice3Institution,
            item.AssignedStream,
            item.ReceivingInstitution,
            OrientationDecisionStatusCodes.ToCode(item.DecisionStatus),
            item.DeviationReason,
            item.DiffersFromChoices,
            item.IsTransferred,
            item.Notes,
            item.ApprovedByName,
            item.ApprovedAtUtc,
            item.CouncilDecisionLabel);

    private static bool TryValidateFilterLength(
        HttpContext httpContext,
        string? value,
        string parameterName,
        out IResult? errorResult)
    {
        if (!string.IsNullOrEmpty(value) && value.Trim().Length > MaxFilterLength)
        {
            errorResult = BadRequest(
                httpContext,
                "FILTER_TOO_LONG",
                $"The '{parameterName}' query parameter exceeds {MaxFilterLength} characters.");
            return false;
        }

        errorResult = null;
        return true;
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

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
