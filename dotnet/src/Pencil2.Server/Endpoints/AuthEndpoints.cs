using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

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
        group.MapPost("/login", LoginAsync).RequireRateLimiting(AuthEndpointProtection.PolicyName);
        group.MapPost("/change-password", ChangePasswordAsync).RequireRateLimiting(AuthEndpointProtection.PolicyName);
        group.MapPost("/logout", LogoutAsync);
        group.MapGet("/me", GetMe);
        return group;
    }

    private static async Task<IResult> LoginAsync(
        HttpContext httpContext,
        LoginRequest request,
        IPasswordHasher passwordHasher,
        IUserCredentialStore credentialStore,
        IDbContextFactory<Pencil2DbContext> dbFactory,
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
            return MapLoginFailure(result, httpContext.TraceIdentifier);
        }

        SessionUser user = result.User;
        IReadOnlyList<string> allowedCycles = await LoadAllowedCyclesAsync(dbFactory, user, ct)
            .ConfigureAwait(false);

        ISchoolCalendar? calendar = httpContext.RequestServices.GetService<ISchoolCalendar>();
        (string rawToken, OpaqueSessionRecord session) = await sessionStore
            .CreateAsync(user.Id, user.Name, user.Email, user.Role, allowedCycles, ct)
            .ConfigureAwait(false);

        SessionInfoDto sessionInfo = BuildSessionInfo(session, calendar, clock, configVersion);

        LoginResponse response = new(
            rawToken,
            session.AbsoluteExpiresAtUtc,
            sessionInfo);

        return Results.Ok(response);
    }

    private static async Task<IResult> ChangePasswordAsync(
        HttpContext httpContext,
        ChangePasswordRequest request,
        IPasswordHasher passwordHasher,
        IUserCredentialStore credentialStore,
        IDbContextFactory<Pencil2DbContext> dbFactory,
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

            return MapLoginFailure(authentication, httpContext.TraceIdentifier);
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
            return MapPasswordChangeFailure(changed, httpContext.TraceIdentifier);
        }

        SessionUser user = changed.User;
        // Finish invalidation even if the client disconnects after the password has changed.
        await sessionStore.RevokeAllForUserAsync(user.Id, CancellationToken.None).ConfigureAwait(false);
        IReadOnlyList<string> allowedCycles = await LoadAllowedCyclesAsync(dbFactory, user, ct)
            .ConfigureAwait(false);
        (string rawToken, OpaqueSessionRecord session) = await sessionStore
            .CreateAsync(user.Id, user.Name, user.Email, user.Role, allowedCycles, ct)
            .ConfigureAwait(false);

        ISchoolCalendar? calendar = httpContext.RequestServices.GetService<ISchoolCalendar>();
        LoginResponse response = new(
            rawToken,
            session.AbsoluteExpiresAtUtc,
            BuildSessionInfo(session, calendar, clock, configVersion));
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
        SessionInfoDto response = BuildSessionInfo(session, calendar, clock, configVersion);

        return Results.Ok(response);
    }

    private static SessionInfoDto BuildSessionInfo(
        OpaqueSessionRecord session,
        ISchoolCalendar? calendar,
        TimeProvider clock,
        IConfigVersionService configVersion)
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
            configVersion.CurrentVersion);
    }

    private static IResult MapLoginFailure(LoginResult result, string traceId)
    {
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

            return Results.Json(passwordChangeError, statusCode: StatusCodes.Status403Forbidden);
        }

        ApiErrorResponse invalidCredentialsError = new(
            string.IsNullOrWhiteSpace(result.ErrorCode) ? "INVALID_CREDENTIALS" : result.ErrorCode,
            string.IsNullOrWhiteSpace(result.Message) ? "Invalid user name or password." : result.Message,
            "Authentication",
            traceId);

        return Results.Json(invalidCredentialsError, statusCode: StatusCodes.Status401Unauthorized);
    }

    private static IResult MapPasswordChangeFailure(LoginResult result, string traceId)
    {
        if (string.Equals(result.ErrorCode, "LOCKED_OUT", StringComparison.Ordinal)
            || string.Equals(result.ErrorCode, "INVALID_CREDENTIALS", StringComparison.Ordinal))
        {
            return MapLoginFailure(result, traceId);
        }

        ApiErrorResponse error = new(
            string.IsNullOrWhiteSpace(result.ErrorCode) ? "PASSWORD_CHANGE_FAILED" : result.ErrorCode,
            string.IsNullOrWhiteSpace(result.Message) ? "Password change failed." : result.Message,
            "Validation",
            traceId);
        return Results.BadRequest(error);
    }

    private static async Task<IReadOnlyList<string>> LoadAllowedCyclesAsync(
        IDbContextFactory<Pencil2DbContext> dbFactory,
        SessionUser user,
        CancellationToken ct)
    {
        if (CycleAccess.HasFullCycleAccess(user.Role))
        {
            return FullAccessCycles;
        }

        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<string> rows = await db.UserCycleAccess
            .AsNoTracking()
            .Where(a => a.UserId == user.Id)
            .Select(a => a.CycleCode)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows
            .Where(CycleCodes.IsKnown)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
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
