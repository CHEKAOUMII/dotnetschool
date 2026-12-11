using System.Diagnostics;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Server-owned Massar roster import preview. Staging and lease routes stay on
/// <see cref="ImportStagingEndpoints"/>; this route does not commit.
/// </summary>
public static class MassarRosterPreviewEndpoints
{
    /// <summary>Maps <c>POST /api/v1/imports/massar-roster/preview</c>.</summary>
    public static RouteGroupBuilder MapMassarRosterPreviewEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/imports/massar-roster");
        group.MapPost("/preview", PreviewAsync);
        return group;
    }

    private static async Task<IResult> PreviewAsync(
        HttpContext httpContext,
        MassarRosterStagedPreviewRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        MassarRosterStagedPreviewService previewService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        string? schoolYear = Normalize(requestContext.SelectedSchoolYear);
        if (schoolYear is null)
        {
            return BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "SchoolYear is required.");
        }

        MassarRosterPreviewCaller caller = new(
            requestContext.Session.UserId,
            requestContext.Session.TokenHash,
            requestContext.ActiveCycleCode!.Trim(),
            schoolYear);

        try
        {
            MassarRosterPreviewWork work = await previewService.PreviewAsync(caller, request, ct).ConfigureAwait(false);
            if (work.Refusal is { } refusal)
            {
                string failureKind = refusal.StatusCode == StatusCodes.Status400BadRequest
                    ? "Validation"
                    : "ImportPreview";
                return Results.Json(
                    new ApiErrorResponse(refusal.ErrorCode, refusal.Message, failureKind, GetTraceId(httpContext)),
                    statusCode: refusal.StatusCode);
            }

            if (work.Preview is null)
            {
                return Results.Json(
                    new ApiErrorResponse(
                        "IMPORT_PREVIEW_FAILED",
                        "The import preview did not produce a review.",
                        "ImportPreview",
                        GetTraceId(httpContext)),
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            return Results.Ok(work.Preview);
        }
        catch (StagedUploadAccessException ex)
        {
            string failureKind = ex.StatusCode == StatusCodes.Status404NotFound ? "NotFound" : "Forbidden";
            return Results.Json(
                new ApiErrorResponse(ex.ErrorCode, ex.Message, failureKind, GetTraceId(httpContext)),
                statusCode: ex.StatusCode);
        }
    }

    private static ServerRequestContext RequireAuthorizedImportContext(
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        AccessPolicy.Require(actorProvider.Current, Capability.ImportWrite);

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        return context;
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", GetTraceId(httpContext)));

    private static string GetTraceId(HttpContext httpContext) =>
        Activity.Current?.Id ?? httpContext.TraceIdentifier;
}
