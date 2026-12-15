// Stage 06 HTTP slice: director school-request create / read / resubmit and
// the owner review queue + proof-bound decision. Routes are absolute
// /api/v1 contract paths; the parent host mounts this module and supplies
// the verified actor through its endpoint filter (DirectorActor.Id) — the
// actor is never taken from request JSON. School approval grants no paid
// access and starts no provisioning here (stage 07 owns the worker).
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.DirectorLicensing;

internal sealed class SchoolRequestModule : IDirectorModule
{
    public SchoolRequestModule()
    {
    }

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = configuration;
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<SchoolRequestService>();
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapPost("/api/v1/director/school-requests", async (
            SchoolRequestCreateRequest request,
            HttpContext http,
            SchoolRequestService service,
            CancellationToken ct) =>
        {
            Guid directorId = DirectorActor.Id(http);
            if (!SchoolRequestValidation.TryValidateCreate(
                    request.Kind, request.SchoolCode, request.SchoolName, request.Academy,
                    request.Directorate, request.Commune, request.Cycles,
                    out SchoolRequestValidatedInput? input, out string? errorField))
            {
                return ValidationError(errorField ?? "kind");
            }

            SchoolRequestWriteResult result = await service
                .CreateAsync(directorId, input!, ct).ConfigureAwait(false);
            if (result.Outcome == SchoolRequestWriteOutcome.Conflict)
            {
                return ConflictError(result.Error ?? "duplicate_open_request");
            }
            if (result.Outcome == SchoolRequestWriteOutcome.RateLimited)
            {
                http.Response.Headers.RetryAfter = "3600";
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }

            SchoolRequestRecord record = result.Record!;
            return Results.Created(
                $"/api/v1/director/school-requests/{record.Id}",
                new SchoolRequestCreatedResponse(record.Id, record.Status, record.Revision));
        });

        routes.MapGet("/api/v1/director/school-requests/{id:guid}", async (
            Guid id,
            HttpContext http,
            SchoolRequestService service,
            CancellationToken ct) =>
        {
            Guid directorId = DirectorActor.Id(http);
            SchoolRequestRecord? record = await service
                .GetForDirectorAsync(directorId, id, ct).ConfigureAwait(false);
            return record is null
                ? Results.NotFound()
                : Results.Ok(SchoolRequestResponses.ToDetail(record));
        });

        routes.MapPost("/api/v1/director/school-requests/{id:guid}/resubmit", async (
            Guid id,
            SchoolRequestResubmitRequest request,
            HttpContext http,
            SchoolRequestService service,
            CancellationToken ct) =>
        {
            Guid directorId = DirectorActor.Id(http);
            if (request.Revision is null or < 1)
            {
                return ValidationError("revision");
            }

            if (!SchoolRequestValidation.TryValidateCreate(
                    request.Kind, request.SchoolCode, request.SchoolName, request.Academy,
                    request.Directorate, request.Commune, request.Cycles,
                    out SchoolRequestValidatedInput? input, out string? errorField))
            {
                return ValidationError(errorField ?? "kind");
            }

            SchoolRequestWriteResult result = await service.ResubmitAsync(
                directorId, id, request.Revision.Value, input!, ct).ConfigureAwait(false);
            return result.Outcome switch
            {
                SchoolRequestWriteOutcome.Updated => Results.Ok(
                    SchoolRequestResponses.ToDetail(result.Record!)),
                SchoolRequestWriteOutcome.NotFound => Results.NotFound(),
                _ => ConflictError(result.Error ?? "stale_revision_or_state"),
            };
        });

        routes.MapGet("/api/v1/platform/school-requests", async (
            HttpContext http,
            SchoolRequestService service,
            CancellationToken ct) =>
        {
            _ = DirectorActor.Id(http);
            IReadOnlyList<SchoolRequestRecord> records = await service
                .ListForOwnerAsync(ct).ConfigureAwait(false);
            var items = records.Select(SchoolRequestResponses.ToListItem).ToArray();
            return Results.Ok(new SchoolRequestListResponse(items));
        });

        routes.MapGet("/api/v1/platform/school-requests/{id:guid}", async (
            Guid id,
            HttpContext http,
            SchoolRequestService service,
            CancellationToken ct) =>
        {
            _ = DirectorActor.Id(http);
            SchoolRequestRecord? record = await service
                .GetForOwnerAsync(id, ct).ConfigureAwait(false);
            return record is null
                ? Results.NotFound()
                : Results.Ok(SchoolRequestResponses.ToOwnerDetail(record));
        });

        routes.MapPost("/api/v1/platform/school-requests/{id:guid}/decision", async (
            Guid id,
            SchoolRequestDecisionRequest request,
            HttpContext http,
            SchoolRequestService service,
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

            if (!SchoolRequestActions.IsDecisionAction(request.Action))
            {
                return ValidationError("action");
            }

            if (request.Payload is null)
            {
                return ValidationError("payload");
            }

            if (!SchoolRequestValidation.TryParseDecisionMessage(
                    request.Payload, out string? message, out string? payloadErrorField))
            {
                return ValidationError(payloadErrorField ?? "payload");
            }

            string action = request.Action!;
            if (SchoolRequestActions.RequiresMessage(action) && string.IsNullOrEmpty(message))
            {
                return ValidationError("message");
            }

            string? ownerSessionToken = http.Request.Cookies[DirectorActor.OwnerCookie];
            if (string.IsNullOrEmpty(ownerSessionToken))
            {
                return Results.Unauthorized();
            }

            SchoolRequestDecisionResult result = await service.DecideAsync(
                ownerId, ownerSessionToken, id, request.Revision.Value, request.ChallengeId.Value,
                request.Proof!, action, request.Payload, message, ct).ConfigureAwait(false);
            return result.Outcome switch
            {
                SchoolRequestDecisionOutcome.Updated => Results.Ok(
                    SchoolRequestResponses.ToOwnerDetail(result.Record!)),
                SchoolRequestDecisionOutcome.NotFound => Results.NotFound(),
                SchoolRequestDecisionOutcome.ProofFailed => Results.Unauthorized(),
                _ => ConflictError(result.Error ?? "stale_revision_or_state"),
            };
        });
    }

    private static IResult ValidationError(string field) =>
        Results.Json(
            new SchoolRequestErrorResponse(field),
            statusCode: StatusCodes.Status422UnprocessableEntity);

    private static IResult ConflictError(string error) =>
        Results.Json(
            new SchoolRequestErrorResponse(error),
            statusCode: StatusCodes.Status409Conflict);
}
