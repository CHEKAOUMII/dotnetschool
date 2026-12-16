using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Audit;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// HTTP endpoints for office workstation binding and director-only management:
/// <list type="bullet">
/// <item><c>POST /api/v1/auth/office-bindings/bind-directeur</c> — binds an office
/// workstation using an enabled <c>directeur</c>'s credentials (first-device or
/// direct director enrollment).</item>
/// <item><c>POST /api/v1/auth/office-bindings/redeem</c> — redeems a one-time
/// enrollment token issued by the school's <c>directeur</c>.</item>
/// <item><c>GET /api/v1/auth/office-bindings/current</c> — verifies the caller's
/// <c>X-Office-Binding</c> and returns the bound school's display banner/logo.</item>
/// <item><c>GET /api/v1/admin/office-bindings</c>,
/// <c>POST /api/v1/admin/office-bindings/enrollments</c>, and
/// <c>POST /api/v1/admin/office-bindings/{bindingId}/revoke</c> — director-only
/// management endpoints requiring an authenticated <c>directeur</c> session.</item>
/// </list>
/// </summary>
public static class OfficeBindingEndpoints
{
    public static IEndpointRouteBuilder MapOfficeBindingEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder authGroup = app.MapGroup(OfficeBindingRequestGuard.BaseAuthPath);
        authGroup.MapPost("/bind-directeur", BindDirecteurAsync)
            .RequireRateLimiting(AuthEndpointProtection.PolicyName);
        authGroup.MapPost("/redeem", RedeemAsync)
            .RequireRateLimiting(AuthEndpointProtection.PolicyName);
        authGroup.MapGet("/current", GetCurrentBindingAsync);

        RouteGroupBuilder adminGroup = app.MapGroup("/api/v1/admin/office-bindings");
        adminGroup.MapGet("/", ListAsync);
        adminGroup.MapPost("/enrollments", CreateEnrollmentAsync);
        adminGroup.MapPost("/{bindingId:guid}/revoke", RevokeAsync)
            .WithMetadata(new IdempotencyMetadata(
                "admin.office-bindings.revoke",
                Capability.UserAdmin,
                IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        app.MapOfficeSuspensionEndpoints();

        return app;
    }

    private static async Task<IResult> BindDirecteurAsync(
        HttpContext httpContext,
        BindDirecteurOfficeRequest? request,
        OfficeBindingStore store,
        IUnitOfWork unitOfWork,
        TenantLoginLimits limits,
        CancellationToken ct)
    {
        TenantRequestBinding? binding = httpContext.GetTenantBinding();
        if (binding is null)
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                "SCHOOL_CODE_REQUIRED", "A valid school code is required.", "Validation");
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.OfficeLabel)
            || string.IsNullOrWhiteSpace(request.UserName)
            || string.IsNullOrWhiteSpace(request.Password))
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                OfficeBindingErrorCodes.InvalidInput,
                "OfficeLabel, UserName, and Password are required.",
                "Validation");
        }

        if (!limits.Admit(binding.TenantId, request.UserName))
        {
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        string officeLabel;
        try
        {
            officeLabel = request.OfficeLabel.Trim();
            if (officeLabel.Length == 0 || officeLabel.Length > 120 || officeLabel.Any(char.IsControl))
            {
                return Error(httpContext, StatusCodes.Status400BadRequest,
                    OfficeBindingErrorCodes.InvalidInput,
                    "OfficeLabel must be 1 to 120 non-control characters.",
                    "Validation");
            }
        }
        catch (ArgumentException)
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                OfficeBindingErrorCodes.InvalidInput,
                "OfficeLabel is invalid.",
                "Validation");
        }

        BindDirecteurOutcome outcome = await unitOfWork.ExecuteAsync(
            token => store.BindWithDirecteurAsync(
                binding.TenantId,
                binding.LoginCode,
                officeLabel,
                request.UserName,
                request.Password,
                token),
            ct).ConfigureAwait(false);

        switch (outcome.Kind)
        {
            case BindDirecteurOutcomeKind.Succeeded when outcome.Credentials is not null:
                return Results.Ok(outcome.Credentials);

            case BindDirecteurOutcomeKind.LockedOut:
                return Results.Json(
                    new ApiErrorResponse(
                        "LOCKED_OUT",
                        string.IsNullOrWhiteSpace(outcome.LoginResult?.Message)
                            ? "Account is temporarily locked due to failed login attempts."
                            : outcome.LoginResult.Message,
                        "Authentication",
                        httpContext.TraceIdentifier),
                    statusCode: StatusCodes.Status423Locked);

            case BindDirecteurOutcomeKind.PasswordChangeRequired when outcome.LoginResult is { UserId: > 0 }:
                IPasswordChangeReferenceStore references =
                    httpContext.RequestServices.GetRequiredService<IPasswordChangeReferenceStore>();
                string rawReference = await references
                    .IssueAsync(outcome.LoginResult.UserId, binding.TenantId, ct)
                    .ConfigureAwait(false);
                return Results.Json(
                    new ApiErrorResponse(
                        LoginService.PasswordChangeRequiredCode,
                        string.IsNullOrWhiteSpace(outcome.LoginResult.Message)
                            ? "Password change is required before signing in."
                            : outcome.LoginResult.Message,
                        "Authentication",
                        httpContext.TraceIdentifier)
                    {
                        PasswordChangeReference = rawReference,
                    },
                    statusCode: StatusCodes.Status403Forbidden);

            case BindDirecteurOutcomeKind.TooManyBindings:
                return Error(httpContext, StatusCodes.Status409Conflict,
                    "OFFICE_BINDING_LIMIT_REACHED",
                    "Maximum number of active office bindings reached for this school.",
                    "Validation");

            default:
                return Error(httpContext, StatusCodes.Status401Unauthorized,
                    "INVALID_CREDENTIALS",
                    OfficeBindingRequestGuard.InvalidCredentialsMessage,
                    "Authentication");
        }
    }

    private static async Task<IResult> RedeemAsync(
        HttpContext httpContext,
        RedeemOfficeBindingRequest? request,
        OfficeBindingStore store,
        IUnitOfWork unitOfWork,
        TenantLoginLimits limits,
        CancellationToken ct)
    {
        TenantRequestBinding? binding = httpContext.GetTenantBinding();
        if (binding is null)
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                "SCHOOL_CODE_REQUIRED", "A valid school code is required.", "Validation");
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.EnrollmentToken)
            || string.IsNullOrWhiteSpace(request.OfficeLabel))
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                OfficeBindingErrorCodes.InvalidInput,
                "EnrollmentToken and OfficeLabel are required.",
                "Validation");
        }

        string officeLabel = request.OfficeLabel.Trim();
        if (officeLabel.Length == 0 || officeLabel.Length > 120 || officeLabel.Any(char.IsControl))
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                OfficeBindingErrorCodes.InvalidInput,
                "OfficeLabel must be 1 to 120 non-control characters.",
                "Validation");
        }

        if (!limits.Admit(binding.TenantId, "office-redeem"))
        {
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        RedeemEnrollmentOutcome outcome = await unitOfWork.ExecuteAsync(
            token => store.RedeemEnrollmentAsync(
                binding.TenantId,
                binding.LoginCode,
                request.EnrollmentToken,
                officeLabel,
                token),
            ct).ConfigureAwait(false);

        return outcome.Kind switch
        {
            RedeemEnrollmentOutcomeKind.Succeeded when outcome.Credentials is not null =>
                Results.Ok(outcome.Credentials),
            RedeemEnrollmentOutcomeKind.TooManyBindings =>
                Error(httpContext, StatusCodes.Status409Conflict,
                    "OFFICE_BINDING_LIMIT_REACHED",
                    "Maximum number of active office bindings reached for this school.",
                    "Validation"),
            _ => Error(httpContext, StatusCodes.Status401Unauthorized,
                OfficeBindingErrorCodes.EnrollmentInvalid,
                OfficeBindingRequestGuard.InvalidEnrollmentMessage,
                "Authentication"),
        };
    }

    private static IResult GetCurrentBindingAsync(HttpContext httpContext)
    {
        TenantRequestBinding? tenant = httpContext.GetTenantBinding();
        OfficeBindingValidationResult? validation = httpContext.GetOfficeBindingResult();
        if (tenant is null || validation is null || validation.Status != OfficeBindingValidationStatus.Active)
        {
            return Error(httpContext, StatusCodes.Status401Unauthorized,
                OfficeBindingErrorCodes.OfficeBindingRequired,
                OfficeBindingRequestGuard.RequiredBindingMessage,
                "Authentication");
        }

        return Results.Ok(new OfficeBindingCurrentResponse(
            tenant.TenantId,
            tenant.LoginCode,
            validation.SchoolDisplayName,
            validation.LogoBase64,
            validation.BindingId,
            validation.OfficeLabel,
            OfficeBindingStatuses.Active));
    }

    private static async Task<IResult> ListAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        IActorProvider actor,
        OfficeBindingStore store,
        CancellationToken ct)
    {
        if (!TryRequireDirecteur(httpContext, accessor, actor, out TenantRequestBinding? tenant, out _, out IResult? denied))
        {
            return denied!;
        }

        OfficeBindingDirectoryResponse directory = await store
            .ListDirectoryAsync(tenant!.TenantId, ct)
            .ConfigureAwait(false);
        return Results.Ok(directory);
    }

    private static async Task<IResult> CreateEnrollmentAsync(
        HttpContext httpContext,
        CreateOfficeEnrollmentRequest? request,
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

        if (request is null || string.IsNullOrWhiteSpace(request.OfficeLabel))
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                OfficeBindingErrorCodes.InvalidInput,
                "OfficeLabel is required.",
                "Validation");
        }

        string officeLabel = request.OfficeLabel.Trim();
        if (officeLabel.Length == 0 || officeLabel.Length > 120 || officeLabel.Any(char.IsControl))
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                OfficeBindingErrorCodes.InvalidInput,
                "OfficeLabel must be 1 to 120 non-control characters.",
                "Validation");
        }

        CreateOfficeEnrollmentResponse created = await unitOfWork.ExecuteAsync(
            token => store.CreateEnrollmentAsync(
                tenant!.TenantId,
                tenant.LoginCode,
                reqCtx!.Session.UserId,
                reqCtx.Session.UserName,
                officeLabel,
                request.ExpiresInHours,
                token),
            ct).ConfigureAwait(false);
        return Results.Ok(created);
    }

    private static async Task<IResult> RevokeAsync(
        HttpContext httpContext,
        Guid bindingId,
        ServerRequestContextAccessor accessor,
        IActorProvider actor,
        OfficeBindingStore store,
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

        RevokeOfficeBindingOutcome outcome = await store
            .RevokeBindingAsync(tenant!.TenantId, bindingId, reqCtx!.Session.UserId, ct)
            .ConfigureAwait(false);
        if (outcome.Kind == RevokeOfficeBindingOutcomeKind.NotFound || outcome.Response is null)
        {
            return Error(httpContext, StatusCodes.Status404NotFound,
                OfficeBindingErrorCodes.BindingNotFound,
                "Office binding was not found.",
                "NotFound");
        }

        return Results.Ok(outcome.Response);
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
