using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Authentication endpoints for opaque session sign-in, sign-out, and active session inspection.
/// </summary>
public static class AuthEndpoints
{
    private static readonly string[] FullAccessCycles =
    [
        CycleCodes.Collegial,
        CycleCodes.Qualifiant,
        CycleCodes.Primary,
    ];

    /// <summary>Maps authentication endpoints under <c>/api/v1/auth</c>.</summary>
    public static RouteGroupBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/auth");
        group.MapPost("/login", LoginAsync)
            .RequireRateLimiting(AuthEndpointProtection.PolicyName)
            .AddEndpointFilter(AuthenticateInTransactionAsync);
        group.MapPost("/change-password", ChangePasswordAsync)
            .RequireRateLimiting(AuthEndpointProtection.PolicyName)
            .AddEndpointFilter(AuthenticateInTransactionAsync);
        group.MapPost("/logout", LogoutAsync);
        group.MapGet("/me", GetMe);
        return group;
    }

    // Keep credential verification, password updates and session issuance atomic.
    // Login refusals still commit their failed-attempt counters.
    private static async ValueTask<object?> AuthenticateInTransactionAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (context.HttpContext.GetTenantBinding() is { } binding)
        {
            string? name = context.Arguments[1] switch
            {
                LoginRequest login => login.UserName,
                ChangePasswordRequest change => change.UserName,
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(name) && !context.HttpContext.RequestServices
                .GetRequiredService<TenantLoginLimits>().Admit(binding.TenantId, name))
            {
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }
        }
        var unit = context.HttpContext.RequestServices.GetRequiredService<IUnitOfWork>();
        object? result = await unit.ExecuteAsync(_ => next(context).AsTask(), context.HttpContext.RequestAborted);
        if (result is IValueHttpResult { Value: LoginResponse { Session.School: not null } response })
        {
            context.HttpContext.Response.Headers[Pencil2HttpHeaders.ConfigVersion] =
                response.Session.ConfigVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return result;
    }

    private static async Task<IResult> LoginAsync(
        HttpContext httpContext,
        LoginRequest request,
        IPasswordHasher passwordHasher,
        IUserCredentialStore credentialStore,
        IOpaqueSessionStore sessionStore,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.UserName)
            || string.IsNullOrWhiteSpace(request.Password))
        {
            return Results.BadRequest(new ApiErrorResponse(
                "INVALID_INPUT",
                "UserName and Password are required.",
                "Validation",
                httpContext.TraceIdentifier));
        }

        TimeProvider clock = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;

        // Construct a per-request SessionContext so concurrent logins never share mutable session state.
        LoginService loginService = new(passwordHasher, credentialStore, new SessionContext(), clock);
        LoginResult result = await loginService
            .LoginAsync(request.UserName, request.Password, ct)
            .ConfigureAwait(false);

        if (!result.Succeeded || result.User is null)
        {
            return await MapLoginFailureAsync(httpContext, result, ct).ConfigureAwait(false);
        }

        SessionUser user = result.User;

        ISchoolCalendar? calendar = httpContext.RequestServices.GetService<ISchoolCalendar>();
        (string rawToken, OpaqueSessionRecord session) = await sessionStore
            .CreateAsync(user.Id, user.Name, user.Email, user.Role, FullAccessCycles, ct)
            .ConfigureAwait(false);

        SessionInfoDto sessionInfo = BuildSessionInfo(session, calendar, clock, configVersion, ResolveSchool(httpContext));

        LoginResponse response = new(
            rawToken,
            session.AbsoluteExpiresAtUtc,
            sessionInfo) { OfficeTelemetryEnabled = OfficeTelemetryEndpoint.Enabled(httpContext) };

        return Results.Ok(response);
    }

    private static async Task<IResult> ChangePasswordAsync(
        HttpContext httpContext,
        ChangePasswordRequest request,
        IPasswordHasher passwordHasher,
        IUserCredentialStore credentialStore,
        IOpaqueSessionStore sessionStore,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.UserName)
            || string.IsNullOrWhiteSpace(request.CurrentPassword)
            || string.IsNullOrWhiteSpace(request.NewPassword))
        {
            return Results.BadRequest(new ApiErrorResponse(
                "INVALID_INPUT",
                "UserName, CurrentPassword, and NewPassword are required.",
                "Validation",
                httpContext.TraceIdentifier));
        }

        TimeProvider clock = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        LoginService loginService = new(passwordHasher, credentialStore, new SessionContext(), clock);
        LoginResult authentication = await loginService
            .LoginAsync(request.UserName, request.CurrentPassword, ct)
            .ConfigureAwait(false);

        if (!authentication.PasswordChangeRequired
            || authentication.UserId <= 0)
        {
            if (authentication.Succeeded)
            {
                return Results.Conflict(new ApiErrorResponse(
                    "PASSWORD_CHANGE_NOT_REQUIRED",
                    "A password change is not required for this account.",
                    "Authentication",
                    httpContext.TraceIdentifier));
            }

            return await MapLoginFailureAsync(httpContext, authentication, ct).ConfigureAwait(false);
        }

        // Multi-school mode: the password change must present the one-use reference
        // issued for this tenant and account at sign-in. It is consumed inside this
        // request's unit of work, atomically with the password update below, so a
        // reference from another school (or a replay) changes nothing. Validation of
        // the new password runs first so a weak or reused choice does not burn it.
        TenantRequestBinding? tenantBinding = httpContext.GetTenantBinding();
        if (tenantBinding is not null)
        {
            if (string.IsNullOrWhiteSpace(request.PasswordChangeReference))
            {
                return Results.BadRequest(new ApiErrorResponse(
                    "PASSWORD_CHANGE_REFERENCE_REQUIRED",
                    "A password-change reference is required.",
                    "Authentication",
                    httpContext.TraceIdentifier));
            }

            if (request.NewPassword.Length < 8)
            {
                return Results.BadRequest(new ApiErrorResponse(
                    LoginService.WeakPasswordCode,
                    "كلمة المرور الجديدة يجب أن تكون 8 أحرف على الأقل",
                    "Validation",
                    httpContext.TraceIdentifier));
            }

            if (string.Equals(request.NewPassword, request.CurrentPassword, StringComparison.Ordinal))
            {
                return Results.BadRequest(new ApiErrorResponse(
                    LoginService.PasswordReusedCode,
                    "لا يمكن إعادة استخدام كلمة المرور الحالية",
                    "Validation",
                    httpContext.TraceIdentifier));
            }

            IPasswordChangeReferenceStore references =
                httpContext.RequestServices.GetRequiredService<IPasswordChangeReferenceStore>();
            bool consumed = await references
                .TryConsumeAsync(request.PasswordChangeReference, authentication.UserId, tenantBinding.TenantId, ct)
                .ConfigureAwait(false);
            if (!consumed)
            {
                return Results.BadRequest(new ApiErrorResponse(
                    "PASSWORD_CHANGE_REFERENCE_INVALID",
                    "مرجع تغيير كلمة المرور غير صالح أو منتهٍ.",
                    "Authentication",
                    httpContext.TraceIdentifier));
            }
        }

        LoginResult changed = await loginService
            .CompletePasswordChangeAsync(
                authentication.UserId,
                request.CurrentPassword,
                request.NewPassword,
                CancellationToken.None)
            .ConfigureAwait(false);
        if (!changed.Succeeded || changed.User is null)
        {
            return await MapPasswordChangeFailureAsync(httpContext, changed, ct).ConfigureAwait(false);
        }

        SessionUser user = changed.User;
        (string rawToken, OpaqueSessionRecord session) = await sessionStore
            .ReplaceAllAsync(user.Id, user.Name, user.Email, user.Role, FullAccessCycles, ct)
            .ConfigureAwait(false);

        ISchoolCalendar? calendar = httpContext.RequestServices.GetService<ISchoolCalendar>();
        LoginResponse response = new(
            rawToken,
            session.AbsoluteExpiresAtUtc,
            BuildSessionInfo(session, calendar, clock, configVersion, ResolveSchool(httpContext)))
            { OfficeTelemetryEnabled = OfficeTelemetryEndpoint.Enabled(httpContext) };
        return Results.Ok(response);
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext httpContext,
        IOpaqueSessionStore sessionStore,
        CancellationToken ct)
    {
        string? token = ReadOptionalHeader(httpContext.Request.Headers, Pencil2HttpHeaders.SessionToken);
        if (token is not null)
        {
            await sessionStore.RevokeAsync(token, ct).ConfigureAwait(false);
        }

        return Results.NoContent();
    }

    private static IResult GetMe(
        HttpContext httpContext,
        ServerRequestContextAccessor requestContextAccessor,
        IConfigVersionService configVersion)
    {
        ServerRequestContext? requestContext = requestContextAccessor.Current;
        if (requestContext is null)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.AuthRequired,
                "Authentication is required.");
        }

        OpaqueSessionRecord session = requestContext.Session;
        TimeProvider clock = httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        ISchoolCalendar? calendar = httpContext.RequestServices.GetService<ISchoolCalendar>();
        SessionInfoDto response = BuildSessionInfo(session, calendar, clock, configVersion, ResolveSchool(httpContext));

        return Results.Ok(response);
    }

    private static SessionInfoDto BuildSessionInfo(
        OpaqueSessionRecord session,
        ISchoolCalendar? calendar,
        TimeProvider clock,
        IConfigVersionService configVersion,
        SchoolSessionIdentity? school)
    {
        string defaultSchoolYear = ResolveDefaultSchoolYear(calendar, clock);
        return new SessionInfoDto(
            session.UserId,
            session.UserName,
            session.Email,
            session.Role,
            MustChangePassword: false,
            session.AllowedCycles,
            defaultSchoolYear,
            configVersion.CurrentVersion)
        {
            // Null in the single-school pattern: the property is omitted from JSON.
            School = school,
        };
    }

    /// <summary>School identity proven by tenant routing; null outside multi-school mode.</summary>
    private static SchoolSessionIdentity? ResolveSchool(HttpContext httpContext)
    {
        TenantRequestBinding? binding = httpContext.GetTenantBinding();
        return binding is null
            ? null
            : new SchoolSessionIdentity(binding.TenantId, binding.LoginCode, binding.AccessGeneration)
                { TenantKind = binding.TenantKind };
    }

    private static async Task<IResult> MapLoginFailureAsync(HttpContext httpContext, LoginResult result, CancellationToken ct)
    {
        string traceId = httpContext.TraceIdentifier;
        if (string.Equals(result.ErrorCode, "LOCKED_OUT", StringComparison.Ordinal))
        {
            ApiErrorResponse lockedError = new(
                "LOCKED_OUT",
                string.IsNullOrWhiteSpace(result.Message)
                    ? "Account is temporarily locked due to failed login attempts."
                    : result.Message,
                "Authentication",
                traceId);

            return Results.Json(lockedError, statusCode: StatusCodes.Status423Locked);
        }

        if (result.PasswordChangeRequired
            || string.Equals(result.ErrorCode, LoginService.PasswordChangeRequiredCode, StringComparison.Ordinal))
        {
            ApiErrorResponse passwordChangeError = new(
                LoginService.PasswordChangeRequiredCode,
                string.IsNullOrWhiteSpace(result.Message)
                    ? "Password change is required before signing in."
                    : result.Message,
                "Authentication",
                traceId);

            // Multi-school mode: issue the one-use reference bound to this tenant and
            // account. No work session is created. Single-school mode is unchanged and
            // the optional property stays absent.
            TenantRequestBinding? binding = httpContext.GetTenantBinding();
            if (binding is not null && result.UserId > 0)
            {
                IPasswordChangeReferenceStore references =
                    httpContext.RequestServices.GetRequiredService<IPasswordChangeReferenceStore>();
                string rawReference = await references
                    .IssueAsync(result.UserId, binding.TenantId, ct)
                    .ConfigureAwait(false);
                passwordChangeError = passwordChangeError with { PasswordChangeReference = rawReference };
            }

            return Results.Json(passwordChangeError, statusCode: StatusCodes.Status403Forbidden);
        }

        ApiErrorResponse invalidCredentialsError = new(
            string.IsNullOrWhiteSpace(result.ErrorCode) ? "INVALID_CREDENTIALS" : result.ErrorCode,
            string.IsNullOrWhiteSpace(result.Message) ? "Invalid user name or password." : result.Message,
            "Authentication",
            traceId);

        return Results.Json(invalidCredentialsError, statusCode: StatusCodes.Status401Unauthorized);
    }

    private static async Task<IResult> MapPasswordChangeFailureAsync(HttpContext httpContext, LoginResult result, CancellationToken ct)
    {
        string traceId = httpContext.TraceIdentifier;
        if (string.Equals(result.ErrorCode, "LOCKED_OUT", StringComparison.Ordinal)
            || string.Equals(result.ErrorCode, "INVALID_CREDENTIALS", StringComparison.Ordinal))
        {
            return await MapLoginFailureAsync(httpContext, result, ct).ConfigureAwait(false);
        }

        ApiErrorResponse error = new(
            string.IsNullOrWhiteSpace(result.ErrorCode) ? "PASSWORD_CHANGE_FAILED" : result.ErrorCode,
            string.IsNullOrWhiteSpace(result.Message) ? "Password change failed." : result.Message,
            "Validation",
            traceId);
        return Results.BadRequest(error);
    }

    private static string ResolveDefaultSchoolYear(ISchoolCalendar? calendar, TimeProvider clock)
    {
        DateTimeOffset localNow = clock.GetLocalNow();
        string fallbackYear = SchoolYearCalendar.FromDateTime(localNow);
        string? resolved = calendar?.Snapshot.ResolveDefaultYear(
            storedYear: null,
            now: localNow,
            fallbackYear: fallbackYear);

        return string.IsNullOrWhiteSpace(resolved) ? fallbackYear : resolved;
    }

    private static string? ReadOptionalHeader(IHeaderDictionary headers, string headerName)
    {
        if (!headers.TryGetValue(headerName, out StringValues values))
        {
            return null;
        }

        for (int i = 0; i < values.Count; i++)
        {
            string? value = values[i];
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }
}
