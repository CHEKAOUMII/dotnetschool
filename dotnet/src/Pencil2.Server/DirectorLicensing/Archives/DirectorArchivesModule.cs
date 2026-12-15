using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Unit 15 web slice: owner archive lifecycle endpoints under the absolute
/// <c>/api/v1/platform/archives</c> paths. The parent host supplies the verified owner actor
/// (<see cref="DirectorActor.Id(HttpContext)"/>) through its endpoint filter and protects this
/// route group with the owner-session metadata; every mutating endpoint additionally consumes a
/// one-time owner proof via <see cref="IOwnerSessions"/> inside the decision transaction.
/// Purge-plan is a dry run only: no HTTP route in this unit deletes anything.
/// </summary>
internal sealed class DirectorArchivesModule : IDirectorModule
{
    internal const string PurgeExecutionConfigurationKey = "DirectorLicensing:Archives:PurgeExecutionEnabled";

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(_ => new DirectorArchiveOptions(
            PurgeExecutionEnabled: configuration.GetValue(PurgeExecutionConfigurationKey, defaultValue: false)));
        // Factory registration: the service constructor (with its optional external-proof and
        // purge-executor ports) is internal, and the optional ports stay null when the parent
        // has not composed them, which fails purge/restore closed by design.
        services.TryAddSingleton(sp => new DirectorArchiveLifecycleService(
            sp.GetRequiredService<DirectorDatabase>(),
            sp.GetRequiredService<IOwnerSessions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<DirectorArchiveOptions>(),
            sp.GetService<IDirectorArchiveExternalProof>(),
            sp.GetService<IDirectorArchivePurgeExecutor>()));
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapGet("/api/v1/platform/archives/{archiveId:guid}", async (
            Guid archiveId,
            HttpContext http,
            DirectorArchiveLifecycleService service,
            CancellationToken ct) =>
        {
            _ = DirectorActor.Id(http);
            DirectorArchiveHttpOutcome outcome = await service.GetByOwnerAsync(archiveId, ct).ConfigureAwait(false);
            return ToResult(outcome);
        });

        routes.MapPost("/api/v1/platform/archives/{archiveId:guid}/hold", async (
            Guid archiveId,
            DirectorArchiveOwnerDecisionRequest? body,
            HttpContext http,
            DirectorArchiveLifecycleService service,
            CancellationToken ct) =>
        {
            if (!TryOwnerContext(http, out Guid ownerId, out string sessionToken, out IResult? rejected))
            {
                return rejected!;
            }

            if (body is null)
            {
                return BadRequest("Request body is required.");
            }

            DirectorArchiveHttpOutcome outcome = await service
                .HoldByOwnerAsync(ownerId, sessionToken, archiveId, body, ct)
                .ConfigureAwait(false);
            return ToResult(outcome);
        });

        routes.MapPost("/api/v1/platform/archives/{archiveId:guid}/release", async (
            Guid archiveId,
            DirectorArchiveOwnerDecisionRequest? body,
            HttpContext http,
            DirectorArchiveLifecycleService service,
            CancellationToken ct) =>
        {
            if (!TryOwnerContext(http, out Guid ownerId, out string sessionToken, out IResult? rejected))
            {
                return rejected!;
            }

            if (body is null)
            {
                return BadRequest("Request body is required.");
            }

            DirectorArchiveHttpOutcome outcome = await service
                .ReleaseByOwnerAsync(ownerId, sessionToken, archiveId, body, ct)
                .ConfigureAwait(false);
            return ToResult(outcome);
        });

        routes.MapPost("/api/v1/platform/archives/{archiveId:guid}/claim", async (
            Guid archiveId,
            DirectorArchiveOwnerDecisionRequest? body,
            HttpContext http,
            DirectorArchiveLifecycleService service,
            CancellationToken ct) =>
        {
            if (!TryOwnerContext(http, out Guid ownerId, out string sessionToken, out IResult? rejected))
            {
                return rejected!;
            }

            if (body is null)
            {
                return BadRequest("Request body is required.");
            }

            DirectorArchiveHttpOutcome outcome = await service
                .ClaimByOwnerAsync(ownerId, sessionToken, archiveId, body, ct)
                .ConfigureAwait(false);
            return ToResult(outcome);
        });

        routes.MapPost("/api/v1/platform/archives/{archiveId:guid}/purge-plan", async (
            Guid archiveId,
            DirectorArchiveOwnerDecisionRequest? body,
            HttpContext http,
            DirectorArchiveLifecycleService service,
            CancellationToken ct) =>
        {
            if (!TryOwnerContext(http, out Guid ownerId, out string sessionToken, out IResult? rejected))
            {
                return rejected!;
            }

            if (body is null)
            {
                return BadRequest("Request body is required.");
            }

            DirectorArchiveHttpOutcome outcome = await service
                .PurgePlanByOwnerAsync(ownerId, sessionToken, archiveId, body, ct)
                .ConfigureAwait(false);
            return ToResult(outcome);
        });
    }

    private static bool TryOwnerContext(HttpContext http, out Guid ownerId, out string sessionToken, out IResult? rejected)
    {
        ownerId = DirectorActor.Id(http);
        sessionToken = http.Request.Cookies[DirectorActor.OwnerCookie] ?? string.Empty;
        rejected = null;
        if (string.IsNullOrWhiteSpace(sessionToken))
        {
            rejected = Results.Json(
                new DirectorArchiveErrorResponse("OwnerSessionCookieMissing", "The owner session cookie is required."),
                statusCode: StatusCodes.Status401Unauthorized);
            return false;
        }

        return true;
    }

    private static IResult ToResult(DirectorArchiveHttpOutcome outcome) => outcome.StatusCode switch
    {
        StatusCodes.Status200OK => Results.Ok(
            outcome.Plan
                ?? (object?)outcome.Decision
                ?? outcome.Archive
                ?? throw new InvalidOperationException("Archive outcome carried no payload.")),
        StatusCodes.Status404NotFound => Results.Json(
            new DirectorArchiveErrorResponse(outcome.ReasonCode, "The archive was not found."),
            statusCode: StatusCodes.Status404NotFound),
        StatusCodes.Status409Conflict => Results.Json(
            new DirectorArchiveErrorResponse(outcome.ReasonCode, "The archive state does not allow this decision at the supplied revision."),
            statusCode: StatusCodes.Status409Conflict),
        StatusCodes.Status422UnprocessableEntity => Results.Json(
            new DirectorArchiveErrorResponse(outcome.ReasonCode, outcome.Message ?? "The supplied decision payload is invalid."),
            statusCode: StatusCodes.Status422UnprocessableEntity),
        _ => Results.Json(
            new DirectorArchiveErrorResponse(outcome.ReasonCode, "The owner decision proof was rejected."),
            statusCode: outcome.StatusCode),
    };

    private static IResult BadRequest(string message) => Results.Json(
        new DirectorArchiveErrorResponse(DirectorArchiveReasonCodes.InvalidPayload, message),
        statusCode: StatusCodes.Status400BadRequest);
}
