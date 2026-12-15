// Stage 09 HTTP slice: director subscription-request create (Idempotency-Key
// required) / read / resubmit and the owner queue + proof-bound decision.
// Routes are absolute /api/v1 contract paths; the parent host mounts this
// module and supplies the verified actor through its endpoint filter
// (DirectorActor.Id) — the actor is never taken from request JSON. Creating
// a request has no financial effect; only an owner approval that consumes a
// fresh decision proof writes licence time, exactly once.
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.DirectorLicensing;

internal sealed class SubscriptionRequestsModule : IDirectorModule
{
    public SubscriptionRequestsModule()
    {
    }

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = configuration;
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<SubscriptionRequestService>();
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapPost("/api/v1/director/subscription-requests", async (
            SubscriptionRequestCreateRequest request,
            HttpContext http,
            SubscriptionRequestService service,
            CancellationToken ct) =>
        {
            Guid directorId = DirectorActor.Id(http);
            if (!TryGetIdempotencyKey(http, out string idempotencyKey))
            {
                return ValidationError("idempotencyKey");
            }

            if (!SubscriptionRequestKinds.TryNormalize(request.Kind, out string kind))
            {
                return ValidationError("kind");
            }

            SubscriptionRequestWriteResult result = await service
                .CreateAsync(directorId, kind, idempotencyKey, ct).ConfigureAwait(false);
            return result.Outcome switch
            {
                SubscriptionRequestWriteOutcome.Created => Results.Created(
                    $"/api/v1/director/subscription-requests/{result.Record!.Id}",
                    SubscriptionRequestResponses.ToDirector(result.Record)),
                SubscriptionRequestWriteOutcome.Replay => Results.Ok(
                    SubscriptionRequestResponses.ToDirector(result.Record!)),
                SubscriptionRequestWriteOutcome.NotFound => Results.NotFound(),
                _ => ConflictError(result.Error ?? "duplicate_open_request"),
            };
        });

        routes.MapGet("/api/v1/director/subscription-requests", async (
            HttpContext http,
            SubscriptionRequestService service,
            CancellationToken ct) =>
        {
            Guid directorId = DirectorActor.Id(http);
            IReadOnlyList<SubscriptionRequestRecord> records = await service
                .ListForDirectorAsync(directorId, ct).ConfigureAwait(false);
            var items = records.Select(SubscriptionRequestResponses.ToDirector).ToArray();
            return Results.Ok(new SubscriptionRequestDirectorListResponse(items));
        });

        routes.MapGet("/api/v1/director/subscription-requests/{id:guid}", async (
            Guid id,
            HttpContext http,
            SubscriptionRequestService service,
            CancellationToken ct) =>
        {
            Guid directorId = DirectorActor.Id(http);
            SubscriptionRequestRecord? record = await service
                .GetForDirectorAsync(directorId, id, ct).ConfigureAwait(false);
            return record is null
                ? Results.NotFound()
                : Results.Ok(SubscriptionRequestResponses.ToDirector(record));
        });

        routes.MapPost("/api/v1/director/subscription-requests/{id:guid}/resubmit", async (
            Guid id,
            SubscriptionRequestResubmitRequest request,
            HttpContext http,
            SubscriptionRequestService service,
            CancellationToken ct) =>
        {
            Guid directorId = DirectorActor.Id(http);
            if (request.Revision is null or < 1)
            {
                return ValidationError("revision");
            }

            string? kind = null;
            if (request.Kind is not null)
            {
                if (!SubscriptionRequestKinds.TryNormalize(request.Kind, out string correctedKind))
                {
                    return ValidationError("kind");
                }

                kind = correctedKind;
            }

            SubscriptionRequestWriteResult result = await service.ResubmitAsync(
                directorId, id, request.Revision.Value, kind, ct).ConfigureAwait(false);
            return result.Outcome switch
            {
                SubscriptionRequestWriteOutcome.Updated => Results.Ok(
                    SubscriptionRequestResponses.ToDirector(result.Record!)),
                SubscriptionRequestWriteOutcome.NotFound => Results.NotFound(),
                _ => ConflictError(result.Error ?? "stale_revision_or_state"),
            };
        });

        routes.MapGet("/api/v1/platform/subscription-requests", async (
            HttpContext http,
            SubscriptionRequestService service,
            string? status,
            string? kind,
            string? search,
            long? limit,
            long? offset,
            CancellationToken ct) =>
        {
            _ = DirectorActor.Id(http);

            string? canonicalStatus = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                canonicalStatus = status.Trim();
                if (!SubscriptionRequestStatuses.IsKnown(canonicalStatus))
                {
                    return ValidationError("status");
                }
            }

            string? canonicalKind = null;
            if (!string.IsNullOrWhiteSpace(kind))
            {
                if (!SubscriptionRequestKinds.TryNormalize(kind, out string normalizedKind))
                {
                    return ValidationError("kind");
                }

                canonicalKind = normalizedKind;
            }

            if (limit is < 1)
            {
                return ValidationError("limit");
            }

            if (offset is < 0)
            {
                return ValidationError("offset");
            }

            long effectiveLimit = Math.Min(limit ?? 100, 500);
            long effectiveOffset = offset ?? 0;
            IReadOnlyList<SubscriptionRequestRecord> records = await service
                .ListForOwnerAsync(canonicalStatus, canonicalKind, search, effectiveLimit, effectiveOffset, ct)
                .ConfigureAwait(false);
            var items = records.Select(SubscriptionRequestResponses.ToOwnerListItem).ToArray();
            return Results.Ok(new SubscriptionRequestOwnerListResponse(items));
        });

        routes.MapGet("/api/v1/platform/subscription-requests/{id:guid}", async (
            Guid id,
            HttpContext http,
            SubscriptionRequestService service,
            CancellationToken ct) =>
        {
            _ = DirectorActor.Id(http);
            SubscriptionRequestRecord? record = await service
                .GetForOwnerAsync(id, ct).ConfigureAwait(false);
            return record is null
                ? Results.NotFound()
                : Results.Ok(SubscriptionRequestResponses.ToOwnerDetail(record));
        });

        routes.MapPost("/api/v1/platform/subscription-requests/{id:guid}/decision", async (
            Guid id,
            SubscriptionRequestDecisionRequest request,
            HttpContext http,
            SubscriptionRequestService service,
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

            if (!SubscriptionRequestActions.IsDecisionAction(request.Action))
            {
                return ValidationError("action");
            }

            if (request.Payload is null)
            {
                return ValidationError("payload");
            }

            if (!SubscriptionRequestValidation.TryParseDecisionPayload(
                    request.Payload, out SubscriptionRequestDecisionPayload? parsed, out string? payloadErrorField))
            {
                return ValidationError(payloadErrorField ?? "payload");
            }

            string action = request.Action!;
            if (!SubscriptionRequestValidation.TryValidatePayloadForAction(action, parsed!, out string? fieldError))
            {
                return ValidationError(fieldError ?? "payload");
            }

            string? ownerSessionToken = http.Request.Cookies[DirectorActor.OwnerCookie];
            if (string.IsNullOrEmpty(ownerSessionToken))
            {
                return Results.Unauthorized();
            }

            SubscriptionRequestDecisionResult result = await service.DecideAsync(
                ownerId, ownerSessionToken, id, request.Revision.Value, request.ChallengeId.Value,
                request.Proof!, action, request.Payload, parsed!, ct).ConfigureAwait(false);
            return result.Outcome switch
            {
                SubscriptionRequestDecisionOutcome.Updated => Results.Ok(
                    new SubscriptionRequestDecisionResponse(
                        id,
                        result.Values!.Status,
                        result.Values.Revision,
                        result.Values.OperationId,
                        result.Values.StartsAt,
                        result.Values.EndsAt,
                        result.Values.AlreadyApplied)),
                SubscriptionRequestDecisionOutcome.NotFound => Results.NotFound(),
                SubscriptionRequestDecisionOutcome.ProofFailed => Results.Unauthorized(),
                _ => ConflictError(result.Error ?? "stale_revision_or_state"),
            };
        });
    }

    private static bool TryGetIdempotencyKey(HttpContext http, out string idempotencyKey)
    {
        idempotencyKey = string.Empty;
        if (!http.Request.Headers.TryGetValue("Idempotency-Key", out Microsoft.Extensions.Primitives.StringValues values)
            || values.Count != 1)
        {
            return false;
        }

        string? key = values.ToString().Trim();
        if (string.IsNullOrEmpty(key) || key.Length > SubscriptionRequestValidation.MaxIdempotencyKeyLength)
        {
            return false;
        }

        idempotencyKey = key;
        return true;
    }

    private static IResult ValidationError(string field) =>
        Results.Json(
            new SubscriptionRequestErrorResponse(field),
            statusCode: StatusCodes.Status422UnprocessableEntity);

    private static IResult ConflictError(string error) =>
        Results.Json(
            new SubscriptionRequestErrorResponse(error),
            statusCode: StatusCodes.Status409Conflict);
}
