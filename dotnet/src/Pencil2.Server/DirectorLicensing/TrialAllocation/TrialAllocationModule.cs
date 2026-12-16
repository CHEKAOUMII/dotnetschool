using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Tunable policy for unit 12A. The trial lasts <see cref="TrialDays"/> whole
/// days (30 in the test scenario of the plan) from the first successful open;
/// the end instant is exclusive. Bound from section
/// <c>DirectorLicensing:TrialAllocation</c>; absent section keeps the default.
/// </summary>
internal sealed class TrialAllocationOptions
{
    internal const string SectionName = "DirectorLicensing:TrialAllocation";

    internal int TrialDays { get; set; } = 30;

    internal TimeSpan TrialDuration => TimeSpan.FromDays(TrialDays);
}

/// <summary>Director trial review request body. The director identity is never taken from the body.</summary>
internal sealed record TrialReviewCreateWire(Guid? TenantId, string? Reason);

/// <summary>
/// Owner trial review decision body (integration contract): revision,
/// challengeId, proof, action and the exact payload JSON string. All fields
/// are validated by <see cref="TrialAllocationService.DecideReviewAsync"/>
/// before any proof is consumed.
/// </summary>
internal sealed record TrialReviewDecisionWire(
    long? Revision,
    Guid? ChallengeId,
    string? Proof,
    string? Action,
    string? Payload);

/// <summary>
/// Unit 12A HTTP slice. The parent host wires this module and protects the
/// routes with its path-specific session checks: <c>/api/v1/director/*</c>
/// endpoints read the verified director from <see cref="DirectorActor.Id"/>
/// (director bearer), and the <c>/api/v1/platform/*</c> endpoints read the
/// verified owner the same way (owner cookie, passed to the owner session
/// service). This module maps absolute contract paths only and starts no
/// school-database connection: the trial workspace is an isolated pool slot
/// whose session issuance belongs to unit 11.
///
/// Routes:
/// <list type="bullet">
/// <item><c>POST /api/v1/director/trial-workspaces/{id}/open</c> — first use /
/// reopening of the director's allocated isolated workspace.</item>
/// <item><c>POST /api/v1/director/trial-reviews</c> — director requests a
/// review of a suspected prior benefit (or resubmits evidence).</item>
/// <item><c>GET /api/v1/director/trial-reviews/{id}</c> — the director reads
/// their own review, including the owner message declared to them.</item>
/// <item><c>GET /api/v1/platform/trial-reviews/{id}</c> — the owner reads a
/// review before deciding.</item>
/// <item><c>POST /api/v1/platform/trial-reviews/{id}/decision</c> — the
/// owner's verified decision (single-use challenge proof, resource
/// <c>trial-reviews</c>).</item>
/// </list>
/// Merge preview/commit routes deliberately do not exist here (unit 12B).
/// </summary>
internal sealed class TrialAllocationModule : IDirectorModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.Configure<TrialAllocationOptions>(
            configuration.GetSection(TrialAllocationOptions.SectionName));
        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.TryAddSingleton<TrialAllocationService>(sp => new TrialAllocationService(
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetService<IOptions<TrialAllocationOptions>>()?.Value));
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapPost("/api/v1/director/trial-workspaces/{id:guid}/open", OpenWorkspaceAsync);
        routes.MapPost("/api/v1/director/assignments/{id:guid}/trial", AllocateAsync);
        routes.MapPost("/api/v1/director/trial-reviews", CreateReviewAsync);
        routes.MapGet("/api/v1/director/trial-reviews/{id:guid}", GetDirectorReviewAsync);
        routes.MapGet("/api/v1/platform/trial-reviews/{id:guid}", GetOwnerReviewAsync);
        routes.MapPost("/api/v1/platform/trial-reviews/{id:guid}/decision", DecideReviewAsync);
    }

    private static async Task<IResult> AllocateAsync(HttpContext http, Guid id, CancellationToken ct)
    {
        if (ActorId(http) is not Guid director)
        {
            return Results.Unauthorized();
        }

        try
        {
            var sessions = http.RequestServices.GetRequiredService<DirectorTrialSessions>();
            return await sessions.AllocateAsync(director, id,
                http.RequestServices.GetRequiredService<TrialAllocationService>(), ct).ConfigureAwait(false);
        }
        catch (TrialAllocationException ex)
        {
            return ProblemFor(ex);
        }
    }

    private static async Task<IResult> OpenWorkspaceAsync(
        HttpContext http, Guid id, CancellationToken ct)
    {
        Guid? directorId = ActorId(http);
        if (directorId is null)
        {
            return Problem(401, "DIRECTOR_SESSION_REQUIRED", "A verified director session is required.");
        }

        (TrialAllocationService? service, DirectorDatabase? database, _) = Resolve(http);
        if (service is null || database is null)
        {
            return Problem(503, "TRIAL_ALLOCATION_UNAVAILABLE", "Trial allocation is unavailable.");
        }

        try
        {
            if (http.RequestServices.GetService<DirectorTrialSessions>() is { } sessions)
            {
                return await sessions.OpenAsync(http, directorId.Value, id, service, ct).ConfigureAwait(false);
            }

            TrialWorkspaceState state = await service.OpenAsync(
                database.Identity, id, directorId.Value, ct).ConfigureAwait(false);
            return state.Status switch
            {
                TrialStatuses.TrialActive => Results.Json(WorkspaceBody(state), statusCode: 200),
                TrialStatuses.TrialExpired => Results.Json(
                    WorkspaceBody(state, "TRIAL_EXPIRED"), statusCode: 409),
                _ => Results.Json(WorkspaceBody(state, "TRIAL_NOT_OPENABLE"), statusCode: 409),
            };
        }
        catch (TrialAllocationException ex)
        {
            return ProblemFor(ex);
        }
    }

    private static async Task<IResult> CreateReviewAsync(
        HttpContext http, TrialReviewCreateWire? body, CancellationToken ct)
    {
        Guid? directorId = ActorId(http);
        if (directorId is null)
        {
            return Problem(401, "DIRECTOR_SESSION_REQUIRED", "A verified director session is required.");
        }

        (TrialAllocationService? service, DirectorDatabase? database, _) = Resolve(http);
        if (service is null || database is null)
        {
            return Problem(503, "TRIAL_ALLOCATION_UNAVAILABLE", "Trial allocation is unavailable.");
        }

        try
        {
            TrialReviewState state = await service.RequestReviewAsync(
                database.Identity, directorId.Value, body?.TenantId, body?.Reason ?? string.Empty, ct)
                .ConfigureAwait(false);
            string location = FormattableString.Invariant(
                $"/api/v1/director/trial-reviews/{state.Id}");
            return Results.Created(location, ReviewBody(state));
        }
        catch (TrialAllocationException ex)
        {
            return ProblemFor(ex);
        }
    }

    private static async Task<IResult> GetDirectorReviewAsync(
        HttpContext http, Guid id, CancellationToken ct)
    {
        Guid? directorId = ActorId(http);
        if (directorId is null)
        {
            return Problem(401, "DIRECTOR_SESSION_REQUIRED", "A verified director session is required.");
        }

        (TrialAllocationService? service, DirectorDatabase? database, _) = Resolve(http);
        if (service is null || database is null)
        {
            return Problem(503, "TRIAL_ALLOCATION_UNAVAILABLE", "Trial allocation is unavailable.");
        }

        try
        {
            TrialReviewState state = await TrialAllocationService.GetReviewAsync(
                database.Identity, id, directorId.Value, ct).ConfigureAwait(false);
            return Results.Json(ReviewBody(state), statusCode: 200);
        }
        catch (TrialAllocationException ex)
        {
            return ProblemFor(ex);
        }
    }

    private static async Task<IResult> GetOwnerReviewAsync(
        HttpContext http, Guid id, CancellationToken ct)
    {
        Guid? ownerId = ActorId(http);
        if (ownerId is null)
        {
            return Problem(401, "OWNER_SESSION_REQUIRED", "A verified platform owner session is required.");
        }

        (TrialAllocationService? service, DirectorDatabase? database, _) = Resolve(http);
        if (service is null || database is null)
        {
            return Problem(503, "TRIAL_ALLOCATION_UNAVAILABLE", "Trial allocation is unavailable.");
        }

        try
        {
            TrialReviewState state = await TrialAllocationService.GetReviewForOwnerAsync(
                database.Owner, id, ct).ConfigureAwait(false);
            return Results.Json(ReviewBody(state), statusCode: 200);
        }
        catch (TrialAllocationException ex)
        {
            return ProblemFor(ex);
        }
    }

    private static async Task<IResult> DecideReviewAsync(
        HttpContext http, Guid id, TrialReviewDecisionWire? body, CancellationToken ct)
    {
        Guid? ownerId = ActorId(http);
        if (ownerId is null)
        {
            return Problem(401, "OWNER_SESSION_REQUIRED", "A verified platform owner session is required.");
        }

        (TrialAllocationService? service, DirectorDatabase? database, IOwnerSessions? ownerSessions) =
            Resolve(http);
        if (service is null || database is null)
        {
            return Problem(503, "TRIAL_ALLOCATION_UNAVAILABLE", "Trial allocation is unavailable.");
        }

        // Decisions stay closed when no owner factor/session service is composed.
        if (ownerSessions is null)
        {
            return Problem(
                503, "OWNER_VERIFICATION_UNAVAILABLE", "Owner decision verification is unavailable.");
        }

        string token = http.Request.Cookies.TryGetValue(DirectorActor.OwnerCookie, out string? cookie)
            ? cookie
            : string.Empty;
        var request = new TrialReviewDecisionRequest(
            body?.Revision ?? 0,
            body?.ChallengeId ?? Guid.Empty,
            body?.Proof ?? string.Empty,
            body?.Action ?? string.Empty,
            body?.Payload ?? string.Empty);

        try
        {
            TrialReviewDecisionResult result = await service.DecideReviewAsync(
                database.Owner, ownerSessions, ownerId.Value, token, id, request, ct)
                .ConfigureAwait(false);
            return Results.Json(
                new
                {
                    reviewId = result.Review.Id,
                    directorId = result.Review.DirectorId,
                    tenantId = result.Review.TenantId,
                    status = result.Review.Status,
                    ownerMessage = result.Review.OwnerMessage,
                    revision = result.Review.Revision,
                    decidedAt = result.Review.DecidedAt,
                    trialStatus = result.Trial.Status,
                    trialRevision = result.Trial.Revision,
                    workspaceId = result.Trial.WorkspaceId,
                    workspaceGeneration = result.Trial.WorkspaceGeneration,
                },
                statusCode: 200);
        }
        catch (TrialAllocationException ex)
        {
            return ProblemFor(ex);
        }
    }

    private static (TrialAllocationService? Service, DirectorDatabase? Database, IOwnerSessions? Owners)
        Resolve(HttpContext http) =>
        (
            http.RequestServices.GetService<TrialAllocationService>(),
            http.RequestServices.GetService<DirectorDatabase>(),
            http.RequestServices.GetService<IOwnerSessions>());

    private static Guid? ActorId(HttpContext http)
    {
        try
        {
            return DirectorActor.Id(http);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static object WorkspaceBody(TrialWorkspaceState state, string? code = null) => code is null
        ? new
        {
            workspaceId = state.WorkspaceId,
            tenantId = state.TenantId,
            status = state.Status,
            startsAt = state.StartsAt,
            endsAt = state.EndsAt,
            revision = state.Revision,
            generation = state.WorkspaceGeneration,
        }
        : new
        {
            code,
            workspaceId = state.WorkspaceId,
            tenantId = state.TenantId,
            status = state.Status,
            startsAt = state.StartsAt,
            endsAt = state.EndsAt,
            revision = state.Revision,
            generation = state.WorkspaceGeneration,
        };

    private static object ReviewBody(TrialReviewState state) => new
    {
        reviewId = state.Id,
        directorId = state.DirectorId,
        tenantId = state.TenantId,
        status = state.Status,
        reason = state.Reason,
        ownerMessage = state.OwnerMessage,
        revision = state.Revision,
        createdAt = state.CreatedAt,
        decidedAt = state.DecidedAt,
    };

    private static IResult ProblemFor(TrialAllocationException ex) => ex switch
    {
        TrialAllocationValidationException => Problem(422, ex.Code, ex.Message),
        TrialAllocationConflictException => Problem(409, ex.Code, ex.Message),
        TrialAllocationForbiddenException => Problem(403, ex.Code, ex.Message),
        TrialAllocationNotFoundException => Problem(404, ex.Code, ex.Message),
        _ => Problem(503, ex.Code, ex.Message),
    };

    private static IResult Problem(int statusCode, string code, string message) =>
        Results.Json(new { code, message }, statusCode: statusCode);
}
