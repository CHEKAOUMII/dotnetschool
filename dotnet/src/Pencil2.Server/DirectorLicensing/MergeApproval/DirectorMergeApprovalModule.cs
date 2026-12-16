// Owner merge-approval HTTP slice: the platform queue of directors whose
// isolated trial work may be merged into their school destination, and
// the proof-bound Approve decision that records the destination approval.
// Routes are absolute /api/v1/platform contract paths; the parent host
// mounts this module and supplies the verified owner through its endpoint
// filter (DirectorActor.Id) — the actor is never taken from request JSON.
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.DirectorLicensing;

internal sealed class DirectorMergeApprovalModule : IDirectorModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = configuration;
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<DirectorMergeApprovalService>(provider =>
            new DirectorMergeApprovalService(
                provider.GetRequiredService<DirectorDatabase>(),
                provider.GetRequiredService<IOwnerSessions>(),
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                provider.GetService<ISchoolSessionDestinationResolver>()));
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapGet("/api/v1/platform/merge-approvals", async (
            HttpContext http,
            DirectorMergeApprovalService service,
            CancellationToken ct) =>
        {
            _ = DirectorActor.Id(http);
            IReadOnlyList<DirectorMergeApprovalItemResponse> items = await service
                .ListForOwnerAsync(ct).ConfigureAwait(false);
            return Results.Ok(new DirectorMergeApprovalListResponse(items));
        });

        routes.MapGet("/api/v1/platform/merge-approvals/{id:guid}", async (
            Guid id,
            HttpContext http,
            DirectorMergeApprovalService service,
            CancellationToken ct) =>
        {
            _ = DirectorActor.Id(http);
            DirectorMergeApprovalItemResponse? item = await service
                .GetForOwnerAsync(id, ct).ConfigureAwait(false);
            return item is null ? Results.NotFound() : Results.Ok(item);
        });

        routes.MapPost("/api/v1/platform/merge-approvals/{id:guid}/decision", async (
            Guid id,
            DirectorMergeApprovalDecisionRequest request,
            HttpContext http,
            DirectorMergeApprovalService service,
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

            if (string.IsNullOrWhiteSpace(request.Proof)
                || request.Proof.Trim().Length > DirectorMergeApprovalValidation.MaxProofLength)
            {
                return ValidationError("proof");
            }

            if (!string.Equals(request.Action, DirectorMergeApprovalValidation.ApproveAction, StringComparison.Ordinal))
            {
                return ValidationError("action");
            }

            if (request.Payload is null)
            {
                return ValidationError("payload");
            }

            if (!DirectorMergeApprovalValidation.TryParseDecisionPayload(
                    request.Payload, out DirectorMergeApprovalDecisionPayload? parsed, out string? payloadErrorField))
            {
                return ValidationError(payloadErrorField ?? "payload");
            }

            string? ownerSessionToken = http.Request.Cookies[DirectorActor.OwnerCookie];
            if (string.IsNullOrEmpty(ownerSessionToken))
            {
                return Results.Unauthorized();
            }

            DirectorMergeApprovalDecisionResult result = await service.DecideAsync(
                ownerId, ownerSessionToken, id, request.Revision.Value, request.ChallengeId.Value,
                request.Proof!, DirectorMergeApprovalValidation.ApproveAction, request.Payload, parsed!, ct)
                .ConfigureAwait(false);
            return result.Outcome switch
            {
                DirectorMergeApprovalDecisionOutcome.Updated => Results.Ok(result.Item!),
                DirectorMergeApprovalDecisionOutcome.NotFound => Results.NotFound(),
                DirectorMergeApprovalDecisionOutcome.ProofFailed => Results.Unauthorized(),
                _ => ConflictError(result.Error ?? DirectorMergeApprovalCodes.StaleRevisionOrState),
            };
        });
    }

    private static IResult ValidationError(string field) =>
        Results.Json(
            new DirectorMergeApprovalErrorResponse(field),
            statusCode: StatusCodes.Status422UnprocessableEntity);

    private static IResult ConflictError(string error) =>
        Results.Json(
            new DirectorMergeApprovalErrorResponse(error),
            statusCode: StatusCodes.Status409Conflict);
}
