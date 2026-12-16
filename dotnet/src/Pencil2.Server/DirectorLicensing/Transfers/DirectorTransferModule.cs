// Stage 14 HTTP slice: director transfer create/read and the owner's
// proof-bound cutoff confirmation. Routes are absolute /api/v1 contract
// paths; the parent host mounts this module and supplies the verified actor
// through its endpoint filter (DirectorActor.Id) — the actor is never taken
// from request JSON. Neither confirming nor rejecting a transfer touches the
// director's licence, and no cutover step runs inside HTTP: the lifecycle
// pipeline (DirectorTransferLifecycleService) executes outside requests.
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.DirectorLicensing;

internal sealed class DirectorTransferModule : IDirectorModule
{
    public DirectorTransferModule()
    {
    }

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = configuration;
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<DirectorTransferService>();
        services.TryAddSingleton<DirectorTransferLifecycleService>();
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapPost("/api/v1/director/transfers", async (
            DirectorTransferCreateRequest request,
            HttpContext http,
            DirectorTransferService service,
            CancellationToken ct) =>
        {
            Guid directorId = DirectorActor.Id(http);
            if (request.TargetTenantId == Guid.Empty)
            {
                return ValidationError("targetTenantId");
            }

            if (request.AssignmentId == Guid.Empty)
            {
                return ValidationError("assignmentId");
            }

            DirectorTransferWriteResult result = await service.CreateAsync(
                directorId, request.AssignmentId, request.TargetTenantId, request.Reason, ct)
                .ConfigureAwait(false);
            return result.Outcome switch
            {
                DirectorTransferWriteOutcome.Created => Results.Created(
                    $"/api/v1/director/transfers/{result.Record!.Id}",
                    new DirectorTransferCreatedResponse(
                        result.Record.Id, result.Record.Status, result.Record.Revision)),
                DirectorTransferWriteOutcome.NotFound => Results.NotFound(),
                DirectorTransferWriteOutcome.Validation => ValidationError(result.Error ?? "assignmentId"),
                _ => ConflictError(result.Error ?? "duplicate_open_transfer"),
            };
        });

        routes.MapGet("/api/v1/director/transfers/{id:guid}", async (
            Guid id,
            HttpContext http,
            DirectorTransferService service,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            Guid directorId = DirectorActor.Id(http);
            DirectorTransferRecord? record = await service
                .GetForDirectorAsync(directorId, id, ct).ConfigureAwait(false);
            return record is null
                ? Results.NotFound()
                : Results.Ok(DirectorTransferResponses.ToResponse(
                    record, timeProvider.GetUtcNow()));
        });

        routes.MapGet("/api/v1/platform/transfers/{id:guid}", async (
            Guid id,
            HttpContext http,
            DirectorTransferService service,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            _ = DirectorActor.Id(http);
            DirectorTransferRecord? record = await service
                .GetForOwnerAsync(id, ct).ConfigureAwait(false);
            return record is null
                ? Results.NotFound()
                : Results.Ok(DirectorTransferResponses.ToResponse(
                    record, timeProvider.GetUtcNow()));
        });

        routes.MapPost("/api/v1/platform/transfers/{id:guid}/confirm", async (
            Guid id,
            DirectorTransferConfirmRequest request,
            HttpContext http,
            DirectorTransferService service,
            TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            Guid ownerId = DirectorActor.Id(http);

            if (request.Revision is null or < 1)
            {
                return ValidationError("revision");
            }

            if (request.ChallengeId is null || request.ChallengeId.Value == Guid.Empty)
            {
                return ValidationError("challengeId");
            }

            if (string.IsNullOrWhiteSpace(request.Proof))
            {
                return ValidationError("proof");
            }

            if (!DirectorTransferActions.TryNormalize(request.Action, out string normalizedAction))
            {
                return ValidationError("action");
            }

            if (request.Payload is null)
            {
                return ValidationError("payload");
            }

            if (!DirectorTransferValidation.TryParseDecisionPayload(
                    request.Payload, normalizedAction, timeProvider.GetUtcNow(),
                    out DirectorTransferDecisionInput? input, out string? errorField))
            {
                return ValidationError(errorField ?? "payload");
            }

            string? ownerSessionToken = http.Request.Cookies[DirectorActor.OwnerCookie];
            if (string.IsNullOrEmpty(ownerSessionToken))
            {
                return Results.Unauthorized();
            }

            DirectorTransferDecisionResult result = await service.DecideAsync(
                ownerId, ownerSessionToken, id, request.Revision.Value, request.ChallengeId.Value,
                request.Proof!, request.Action!, request.Payload, input!, ct).ConfigureAwait(false);
            return result.Outcome switch
            {
                DirectorTransferDecisionOutcome.Updated => Results.Ok(
                    DirectorTransferResponses.ToResponse(
                        result.Record!, timeProvider.GetUtcNow())),
                DirectorTransferDecisionOutcome.NotFound => Results.NotFound(),
                DirectorTransferDecisionOutcome.ProofFailed => Results.Unauthorized(),
                _ => ConflictError(result.Error ?? "stale_revision_or_state"),
            };
        });
    }

    private static IResult ValidationError(string field) =>
        Results.Json(
            new DirectorTransferErrorResponse(field),
            statusCode: StatusCodes.Status422UnprocessableEntity);

    private static IResult ConflictError(string error) =>
        Results.Json(
            new DirectorTransferErrorResponse(error),
            statusCode: StatusCodes.Status409Conflict);
}
