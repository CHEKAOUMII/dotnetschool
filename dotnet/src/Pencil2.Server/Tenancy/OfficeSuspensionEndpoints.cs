using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Director-only endpoints for inspecting suspended office bindings after a
/// predecessor departure and reapproving one office at a time for an eligible
/// successor director with brand-new binding credentials (B2 / V17).
/// </summary>
public static class OfficeSuspensionEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapOfficeSuspensionEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/admin/offices");
        group.MapGet("/suspended", ListSuspendedAsync);
        group.MapPost("/{bindingId:guid}/reapprove", ReapproveAsync);
        return app;
    }

    private static async Task<IResult> ListSuspendedAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        IActorProvider actor,
        OfficeBindingStore store,
        CancellationToken ct)
    {
        if (!TryRequireDirecteur(httpContext, accessor, actor, out TenantRequestBinding? tenant, out ServerRequestContext? reqCtx, out IResult? denied))
        {
            return denied!;
        }

        (bool allowed, IResult? guardError, _) = await CheckSuccessorEligibilityAsync(
            httpContext, reqCtx!, tenant!, isWrite: false, ct).ConfigureAwait(false);
        if (!allowed)
        {
            return guardError!;
        }

        SuspendedOfficesResponse result = await store
            .ListSuspendedOfficesAsync(tenant!.TenantId, ct)
            .ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> ReapproveAsync(
        HttpContext httpContext,
        Guid bindingId,
        ServerRequestContextAccessor accessor,
        IActorProvider actor,
        OfficeBindingStore store,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (!TryRequireDirecteur(httpContext, accessor, actor, out TenantRequestBinding? tenant, out ServerRequestContext? reqCtx, out IResult? denied))
        {
            return denied!;
        }

        if (bindingId == Guid.Empty)
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                OfficeBindingErrorCodes.InvalidInput,
                "Binding id must not be empty.",
                "Validation");
        }

        (bool parsedOk, string? officeLabelOverride, IResult? parseError) = await TryReadOptionalLabelAsync(
            httpContext, ct).ConfigureAwait(false);
        if (!parsedOk)
        {
            return parseError!;
        }

        (bool allowed, IResult? guardError, Guid? currentAssignmentId) = await CheckSuccessorEligibilityAsync(
            httpContext, reqCtx!, tenant!, isWrite: true, ct).ConfigureAwait(false);
        if (!allowed)
        {
            return guardError!;
        }

        ReapproveOfficeOutcome outcome = await unitOfWork.ExecuteAsync(
            token => store.ReapproveSuspendedOfficeAsync(
                tenant!.TenantId,
                tenant.LoginCode,
                bindingId,
                reqCtx!.Session.UserId,
                reqCtx.Session.UserName,
                currentAssignmentId,
                officeLabelOverride,
                token),
            ct).ConfigureAwait(false);

        return outcome.Kind switch
        {
            ReapproveOfficeOutcomeKind.Succeeded when outcome.Response is not null =>
                Results.Ok(outcome.Response),
            ReapproveOfficeOutcomeKind.NotFound =>
                Error(httpContext, StatusCodes.Status404NotFound,
                    OfficeBindingErrorCodes.BindingNotFound,
                    "Office binding was not found.",
                    "NotFound"),
            ReapproveOfficeOutcomeKind.PreviouslyRevoked =>
                Error(httpContext, StatusCodes.Status409Conflict,
                    OfficeBindingErrorCodes.PreviouslyRevoked,
                    "A previously revoked office binding cannot be reapproved.",
                    "Conflict"),
            ReapproveOfficeOutcomeKind.AlreadyReapproved =>
                Error(httpContext, StatusCodes.Status409Conflict,
                    OfficeBindingErrorCodes.AlreadyReapproved,
                    "This office binding has already been reapproved.",
                    "Conflict"),
            ReapproveOfficeOutcomeKind.NotSuspended =>
                Error(httpContext, StatusCodes.Status409Conflict,
                    OfficeBindingErrorCodes.NotSuspended,
                    "This office binding is not suspended.",
                    "Conflict"),
            ReapproveOfficeOutcomeKind.SuccessorRequired =>
                Error(httpContext, StatusCodes.Status403Forbidden,
                    OfficeBindingErrorCodes.SuccessorRequired,
                    "Only an eligible successor director assignment may reapprove a suspended office.",
                    "Authorization"),
            ReapproveOfficeOutcomeKind.TooManyBindings =>
                Error(httpContext, StatusCodes.Status409Conflict,
                    "OFFICE_BINDING_LIMIT_REACHED",
                    "Maximum number of active office bindings reached for this school.",
                    "Validation"),
            _ => Error(httpContext, StatusCodes.Status409Conflict,
                OfficeBindingErrorCodes.NotSuspended,
                "Office binding could not be reapproved.",
                "Conflict"),
        };
    }

    private static async Task<(bool Ok, string? OfficeLabel, IResult? ErrorResult)> TryReadOptionalLabelAsync(
        HttpContext httpContext, CancellationToken ct)
    {
        if (httpContext.Request.ContentLength is 0
            || (!httpContext.Request.HasJsonContentType() && httpContext.Request.ContentLength is null))
        {
            return (true, null, null);
        }

        ReapproveOfficeRequest? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<ReapproveOfficeRequest>(
                httpContext.Request.Body, JsonOptions, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return (false, null, Error(httpContext, StatusCodes.Status400BadRequest,
                OfficeBindingErrorCodes.InvalidInput,
                "Request body is invalid JSON.",
                "Validation"));
        }

        if (body is null || string.IsNullOrWhiteSpace(body.OfficeLabel))
        {
            return (true, null, null);
        }

        string trimmed = body.OfficeLabel.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 120 || trimmed.Any(char.IsControl))
        {
            return (false, null, Error(httpContext, StatusCodes.Status400BadRequest,
                OfficeBindingErrorCodes.InvalidInput,
                "OfficeLabel must be 1 to 120 non-control characters.",
                "Validation"));
        }

        return (true, trimmed, null);
    }

    private static async Task<(bool Allowed, IResult? ErrorResult, Guid? AssignmentId)> CheckSuccessorEligibilityAsync(
        HttpContext httpContext,
        ServerRequestContext reqCtx,
        TenantRequestBinding tenant,
        bool isWrite,
        CancellationToken ct)
    {
        ISuccessorOfficeApprovalGuard? guard = httpContext.RequestServices.GetService<ISuccessorOfficeApprovalGuard>();
        if (guard is not null)
        {
            SuccessorOfficeApprovalDecision decision = await guard
                .CheckAsync(reqCtx.Session, tenant.TenantId, tenant.AccessGeneration, isWrite, ct)
                .ConfigureAwait(false);
            if (!decision.IsAllowed)
            {
                string failureKind = decision.StatusCode >= 500 ? "Availability" : "Authorization";
                return (false, Error(
                    httpContext,
                    decision.StatusCode,
                    decision.ReasonCode ?? SchoolSessionReasonCodes.Unavailable,
                    decision.Message ?? "Office approval is not authorized.",
                    failureKind), null);
            }

            return (true, null, decision.CurrentAssignmentId);
        }

        return (false, Error(httpContext, StatusCodes.Status503ServiceUnavailable,
            SchoolSessionReasonCodes.Unavailable,
            "Office approval verification is unavailable.",
            "Availability"), null);
    }

    private static bool TryRequireDirecteur(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        IActorProvider actor,
        out TenantRequestBinding? tenant,
        out ServerRequestContext? requestContext,
        out IResult? denied)
    {
        tenant = httpContext.GetTenantBinding();
        requestContext = accessor.Current;
        if (requestContext is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (!string.Equals(Roles.Normalize(requestContext.Session.Role), Roles.Directeur, StringComparison.Ordinal))
        {
            denied = Error(httpContext, StatusCodes.Status403Forbidden,
                OfficeBindingErrorCodes.DirecteurOnly,
                "فقط مدير المؤسسة مخوّل لإدارة ربط المكاتب.",
                "Authorization");
            return false;
        }

        AccessPolicy.Require(actor.Current, Capability.UserAdmin);

        if (tenant is null)
        {
            denied = Error(httpContext, StatusCodes.Status400BadRequest,
                "SCHOOL_CODE_REQUIRED",
                "Multi-school tenant context is required for office bindings.",
                "Validation");
            return false;
        }

        denied = null;
        return true;
    }

    private static IResult Error(
        HttpContext httpContext, int statusCode, string code, string message, string failureKind) =>
        Results.Json(
            new ApiErrorResponse(code, message, failureKind, httpContext.TraceIdentifier),
            statusCode: statusCode);
}
