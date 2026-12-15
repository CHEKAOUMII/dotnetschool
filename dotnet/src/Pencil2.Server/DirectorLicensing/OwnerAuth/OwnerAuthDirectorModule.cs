using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Stage-04 web slice: persistent platform-owner browser authentication and
/// one-time MFA decision challenges. Owns <c>/api/v1/platform/owner/*</c>
/// (the existing operator panel login is a separate, untouched surface) and
/// <c>POST /api/v1/platform/decision-challenges</c>. Registration expects
/// the parent-composed <see cref="DirectorDatabase"/> in DI and uses its
/// Owner data source for every owner-auth table; no connection string or
/// credential lives in this unit. Mounted only by the opted-in host.
/// </summary>
internal sealed class OwnerAuthDirectorModule : IDirectorModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<OwnerAuthOptions>()
            .BindConfiguration("DirectorLicensing:OwnerAuth");
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<OwnerAuthSessions>(sp => new OwnerAuthSessions(
            sp.GetRequiredService<DirectorDatabase>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IOptions<OwnerAuthOptions>>().Value));
        services.TryAddSingleton<IOwnerSessions>(
            sp => sp.GetRequiredService<OwnerAuthSessions>());
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapPost("/api/v1/platform/owner/login", Login)
            .WithMetadata(new RequestSizeLimitAttribute(16_384));
        routes.MapPost("/api/v1/platform/owner/logout", Logout)
            .WithMetadata(new RequestSizeLimitAttribute(4_096));
        routes.MapGet("/api/v1/platform/owner/me", Me);
        routes.MapPost("/api/v1/platform/owner/recovery/start", StartRecovery)
            .WithMetadata(new RequestSizeLimitAttribute(16_384));
        routes.MapPost("/api/v1/platform/owner/recovery/complete", CompleteRecovery)
            .WithMetadata(new RequestSizeLimitAttribute(16_384));
        routes.MapPost("/api/v1/platform/decision-challenges", CreateChallenge)
            .WithMetadata(new RequestSizeLimitAttribute(131_072));
    }

    /// <summary>
    /// POST /api/v1/platform/owner/login — JSON {contact, password, code}.
    /// On success issues the <c>__Host-nibras-owner</c> cookie (HttpOnly,
    /// Secure, SameSite=Strict, Path=/) and returns
    /// {ownerId, csrfToken, expiresAtUtc}; the client sends csrfToken back
    /// as the X-CSRF-Token header on every unsafe owner request.
    /// </summary>
    private static async Task<IResult> Login(
        HttpContext http, OwnerLoginRequest? request, CancellationToken ct)
    {
        OwnerAuthSessions sessions = http.RequestServices.GetRequiredService<OwnerAuthSessions>();
        OwnerLoginResult result = await sessions.LoginAsync(request, ct).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case OwnerLoginOutcome.Success:
                http.Response.Cookies.Append(
                    DirectorActor.OwnerCookie, result.SessionToken!,
                    CreateCookieOptions(result.ExpiresAtUtc!.Value));
                return Results.Ok(new OwnerLoginResponse(
                    result.OwnerId, result.CsrfToken!, result.ExpiresAtUtc!.Value));
            case OwnerLoginOutcome.RateLimited:
                http.Response.Headers.RetryAfter = "60";
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            default:
                return Results.Unauthorized();
        }
    }

    private static async Task<IResult> Logout(HttpContext http, CancellationToken ct)
    {
        OwnerAuthSessions sessions = http.RequestServices.GetRequiredService<OwnerAuthSessions>();
        if (await sessions.AuthenticateAsync(http, ct).ConfigureAwait(false) is null)
        {
            return Results.Unauthorized();
        }

        await sessions.LogoutAsync(http.Request.Cookies[DirectorActor.OwnerCookie], ct)
            .ConfigureAwait(false);
        http.Response.Cookies.Delete(DirectorActor.OwnerCookie, CreateCookieOptions(null));
        return Results.NoContent();
    }

    private static async Task<IResult> Me(HttpContext http, CancellationToken ct)
    {
        OwnerAuthSessions sessions = http.RequestServices.GetRequiredService<OwnerAuthSessions>();
        if (await sessions.AuthenticateAsync(http, ct).ConfigureAwait(false) is null)
        {
            return Results.Unauthorized();
        }

        OwnerAuthSessionInfo? info = await sessions.GetSessionInfoAsync(
            http.Request.Cookies[DirectorActor.OwnerCookie], ct).ConfigureAwait(false);
        return info is null
            ? Results.Unauthorized()
            : Results.Ok(new OwnerMeResponse(info.OwnerId, info.ExpiresAtUtc,
                OwnerAuthCrypto.Sha256Hex("owner-csrf-v1:" + http.Request.Cookies[DirectorActor.OwnerCookie])));
    }

    /// <summary>
    /// POST /api/v1/platform/decision-challenges — authenticated owner +
    /// X-CSRF-Token; JSON {resource, resourceId, revision, action, payload,
    /// code} where code is a FRESH TOTP code minted for this decision.
    /// Returns 201 {challengeId, proof, expiresAtUtc}: the proof is shown
    /// once and must be attached to the matching decision request, whose
    /// transaction consumes it exactly once via IOwnerSessions.ConsumeAsync.
    /// </summary>
    private static async Task<IResult> CreateChallenge(
        HttpContext http, OwnerDecisionChallengeRequest? request, CancellationToken ct)
    {
        OwnerAuthSessions sessions = http.RequestServices.GetRequiredService<OwnerAuthSessions>();
        Guid? ownerId = await sessions.AuthenticateAsync(http, ct).ConfigureAwait(false);
        if (ownerId is null)
        {
            return Results.Unauthorized();
        }

        OwnerChallengeResult result = await sessions.CreateChallengeAsync(
            ownerId.Value, http.Request.Cookies[DirectorActor.OwnerCookie], request, ct)
            .ConfigureAwait(false);
        return result.Outcome switch
        {
            OwnerChallengeOutcome.Success => Results.Created(
                $"/api/v1/platform/decision-challenges/{result.ChallengeId}",
                new OwnerDecisionChallengeResponse(result.ChallengeId, result.Proof!, result.ExpiresAtUtc!.Value)),
            OwnerChallengeOutcome.InvalidRequest => Results.StatusCode(StatusCodes.Status422UnprocessableEntity),
            _ => Results.Unauthorized(),
        };
    }

    /// <summary>POST /api/v1/platform/owner/recovery/start — JSON {contact, code} with a single-use backup code.</summary>
    private static async Task<IResult> StartRecovery(
        HttpContext http, OwnerRecoveryStartRequest? request, CancellationToken ct)
    {
        OwnerAuthSessions sessions = http.RequestServices.GetRequiredService<OwnerAuthSessions>();
        OwnerRecoveryStartResult result = await sessions.StartRecoveryAsync(request, ct).ConfigureAwait(false);
        switch (result.Outcome)
        {
            case OwnerRecoveryOutcome.Success:
                return Results.Ok(new OwnerRecoveryStartResponse(
                    result.RecoveryId, result.RecoveryToken!, result.ExpiresAtUtc!.Value));
            case OwnerRecoveryOutcome.RateLimited:
                http.Response.Headers.RetryAfter = "60";
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            default:
                return Results.Unauthorized();
        }
    }

    /// <summary>
    /// POST /api/v1/platform/owner/recovery/complete — JSON {recoveryId,
    /// recoveryToken, password, totpSecretBase32, code} proving the new factor.
    /// </summary>
    private static async Task<IResult> CompleteRecovery(
        HttpContext http, OwnerRecoveryCompleteRequest? request, CancellationToken ct)
    {
        OwnerAuthSessions sessions = http.RequestServices.GetRequiredService<OwnerAuthSessions>();
        return await sessions.CompleteRecoveryAsync(request, ct).ConfigureAwait(false) switch
        {
            OwnerRecoveryCompleteOutcome.Success => Results.NoContent(),
            OwnerRecoveryCompleteOutcome.InvalidRequest =>
                Results.StatusCode(StatusCodes.Status422UnprocessableEntity),
            _ => Results.Unauthorized(),
        };
    }

    private static CookieOptions CreateCookieOptions(DateTimeOffset? expiresAtUtc) => new()
    {
        Path = "/",
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Expires = expiresAtUtc,
    };
}

/// <summary>Owner login body {contact, password, code}; no identity field is accepted from JSON.</summary>
internal sealed record OwnerLoginRequest(string? Contact, string? Password, string? Code);

internal sealed record OwnerLoginResponse(Guid OwnerId, string CsrfToken, DateTimeOffset ExpiresAtUtc);

internal sealed record OwnerMeResponse(Guid OwnerId, DateTimeOffset ExpiresAtUtc, string CsrfToken);

/// <summary>
/// Decision-challenge body {resource, resourceId, revision, action, payload,
/// code}: resource is the plural path segment (e.g. subscription-requests),
/// payload is the exact JSON string of all business inputs, and code is a
/// fresh TOTP code for this one decision.
/// </summary>
internal sealed record OwnerDecisionChallengeRequest(
    string? Resource, Guid ResourceId, long Revision, string? Action, string? Payload, string? Code);

internal sealed record OwnerDecisionChallengeResponse(
    Guid ChallengeId, string Proof, DateTimeOffset ExpiresAtUtc);

internal sealed record OwnerRecoveryStartRequest(string? Contact, string? Code);

internal sealed record OwnerRecoveryStartResponse(
    Guid RecoveryId, string RecoveryToken, DateTimeOffset ExpiresAtUtc);

internal sealed record OwnerRecoveryCompleteRequest(
    Guid RecoveryId, string? RecoveryToken, string? Password, string? TotpSecretBase32, string? Code);
