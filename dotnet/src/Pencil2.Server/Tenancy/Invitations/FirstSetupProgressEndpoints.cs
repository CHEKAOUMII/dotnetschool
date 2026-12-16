using System.Globalization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy.Invitations;

/// <summary>
/// Feature-14 first-setup progress gate. <b>Disabled by default:</b>
/// <see cref="Enabled"/> defaults to <c>false</c> (section
/// <c>FirstSetupProgress</c>, absent from appsettings). When disabled — or
/// when the coordinator has not called <see cref="MapFirstSetupProgressEndpoints"/>
/// — no route exists and production behaviour is unchanged.
/// </summary>
public sealed class FirstSetupProgressOptions
{
    public const string SectionName = "FirstSetupProgress";

    /// <summary>Master switch for the progress routes. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Wave-10 bound-session tier switch (<c>FirstSetupProgress:SessionBindingEnabled</c>).
    /// <b>Absent or false is the wave-9 behaviour literally:</b> when the host
    /// registered an <see cref="IFirstSetupProgressAuthorizer"/> every call goes
    /// through the session tier, otherwise every call goes through the
    /// activation-proof tier. When explicitly true the tier is chosen per
    /// request: no session token means the activation-proof tier (the
    /// pre-first-sign-in path), while a presented token is strict — it must be
    /// approved for this exact tenant and an enabled directeur of this school,
    /// with <b>no fallback</b> to the activation proof when the token is
    /// unknown, revoked, expired, bound to another school or bound to another
    /// account. The 404/403 by-code probe distinction is unchanged in both
    /// modes and remains a D08 residue; this switch decides nothing about it.
    /// </summary>
    public bool SessionBindingEnabled { get; set; }
}

/// <summary>
/// HTTP surface for the desktop first-setup wizard progress store
/// (feature 14, disabled by default):
/// <c>GET  /api/v1/auth/invitations/first-setup/progress?tenantId={guid}</c>
/// and <c>PUT /api/v1/auth/invitations/first-setup/progress</c> with the
/// <c>FirstSetupProgressWire</c> body, selected only by the exactly-one
/// normalized <c>X-School-Code</c> header. Routes MUST be mapped by the
/// coordinator inside the same pre-session invitation area as
/// <see cref="InvitationEndpoints"/> (outside the ordinary
/// tenant-authentication pipeline): the wizard saves its first progress
/// right after activation, before any work session exists.
///
/// Security order mirrors the invitation endpoints: (1) per-source rate
/// limiting (<see cref="AuthEndpointProtection"/> policy metadata, before
/// any registry/school contact), (2) exactly one valid school-code header,
/// (3) the secondary per-school invitation limiter when registered, and only
/// then (4) the progress store (which applies the activation-proof tier, the
/// wave-9 session tier, or — only when
/// <see cref="FirstSetupProgressOptions.SessionBindingEnabled"/> is explicitly
/// true — the per-request bound-session tier described on the options).
/// Outcomes: GET 200 wire / 404 no progress /
/// 409 <c>FIRST_SETUP_SCHOOL_MISMATCH</c>; PUT 200 stored wire (+ETag) /
/// 409 mismatch or <c>FIRST_SETUP_PROGRESS_CONFLICT</c> (stale If-Match) /
/// 403 <c>FIRST_SETUP_PROGRESS_FORBIDDEN</c> (no activation proof or session
/// approval) / 400 malformed wire. No session is created here, no request
/// body or session token is ever logged, and no client-supplied database,
/// connection or path is accepted. See <see cref="DbFirstSetupProgressStore"/>
/// for the persistence, pin, permission and concurrency rules.
/// </summary>
public static class FirstSetupProgressEndpoints
{
    internal const string RelativeProgressPath = "api/v1/auth/invitations/first-setup/progress";
    private const string RouteGroup = "/api/v1/auth/invitations/first-setup";
    private const string IfMatchHeader = "If-Match";

    /// <summary>
    /// Registers the progress options (default off) and the school-database
    /// progress store. Uses the host's <see cref="IInvitationTenantDestinationResolver"/>
    /// when registered (the live invitation wiring supplies one; without it
    /// the store fails closed as unavailable) and an optional
    /// <see cref="IFirstSetupProgressAuthorizer"/> for the session tier;
    /// registration alone maps no routes.
    /// </summary>
    public static IServiceCollection AddFirstSetupProgressServices(
        this IServiceCollection services,
        Action<FirstSetupProgressOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Configure<FirstSetupProgressOptions>(options => configure?.Invoke(options));
        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.TryAddSingleton<IFirstSetupProgressStore>(sp =>
        {
            FirstSetupProgressOptions options =
                sp.GetService<IOptions<FirstSetupProgressOptions>>()?.Value
                ?? new FirstSetupProgressOptions();
            IFirstSetupProgressAuthorizer? authorizer =
                sp.GetService<IFirstSetupProgressAuthorizer>();
            if (authorizer is null && options.SessionBindingEnabled)
            {
                // Wave-10: with the bound-session tier explicitly enabled and no
                // host authorizer, compose the opaque-session authorizer from
                // the host's session store when one is registered. Without a
                // session store the authorizer stays null and a presented token
                // fails closed (403) under the bound-session rules. With the
                // switch absent/false nothing here changes wave-9 composition.
                IOpaqueSessionStore? sessions = sp.GetService<IOpaqueSessionStore>();
                if (sessions is not null)
                {
                    authorizer = new OpaqueSessionFirstSetupProgressAuthorizer(sessions);
                }
            }

            return new DbFirstSetupProgressStore(
                sp.GetService<IInvitationTenantDestinationResolver>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                authorizer,
                options,
                sp.GetService<IFirstSetupProgressCutoverGuard>());
        });
        return services;
    }

    /// <summary>
    /// Maps the progress routes when (and only when) the feature is enabled.
    /// Disabled or unconfigured hosts get no routes at all; an enabled host
    /// without a registered store answers 503 fail-closed.
    /// </summary>
    public static IEndpointRouteBuilder MapFirstSetupProgressEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        FirstSetupProgressOptions? options =
            app.ServiceProvider.GetService<IOptions<FirstSetupProgressOptions>>()?.Value;
        if (options is null || !options.Enabled)
        {
            return app;
        }

        RouteGroupBuilder group = app.MapGroup(RouteGroup);
        group.MapGet("/progress", LoadAsync)
            .RequireRateLimiting(Security.AuthEndpointProtection.PolicyName);
        group.MapPut("/progress", SaveAsync)
            .RequireRateLimiting(Security.AuthEndpointProtection.PolicyName);
        return app;
    }

    private static async Task<IResult> LoadAsync(HttpContext httpContext, CancellationToken ct)
    {
        if (!TryAdmit(httpContext, out string normalizedLoginCode, out IResult? early))
        {
            return early!;
        }

        if (!TryReadSessionToken(httpContext, out string? sessionToken, out IResult? sessionEarly))
        {
            return sessionEarly!;
        }

        // Wave-9 coordinator alignment with the desktop by-code resume
        // (FirstSetupProgressHttpStore.LoadByLoginCodeAsync): the tenantId
        // query is OPTIONAL. Absent/blank means by-code: the tenant is
        // resolved from the X-School-Code header alone (Guid.Empty sentinel
        // to the store). A present value must be a non-empty GUID and still
        // pin-checks against the header-resolved school in the store.
        Guid tenantId = Guid.Empty;
        string? rawTenantId = httpContext.Request.Query["tenantId"];
        if (!string.IsNullOrWhiteSpace(rawTenantId)
            && (!Guid.TryParse(rawTenantId, out tenantId) || tenantId == Guid.Empty))
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                FirstSetupProgressErrorCodes.InvalidProgress,
                "Query parameter 'tenantId' must be a non-empty GUID when supplied.", "Validation");
        }

        IFirstSetupProgressStore? store =
            httpContext.RequestServices.GetService<IFirstSetupProgressStore>();
        if (store is null)
        {
            return Unavailable(httpContext);
        }

        FirstSetupProgressResult result = await store.LoadAsync(
            normalizedLoginCode, tenantId, sessionToken, ct).ConfigureAwait(false);
        return MapResult(httpContext, result);
    }

    private static async Task<IResult> SaveAsync(
        HttpContext httpContext, FirstSetupProgressWire? wire, CancellationToken ct)
    {
        if (!TryAdmit(httpContext, out string normalizedLoginCode, out IResult? early))
        {
            return early!;
        }

        if (!TryReadSessionToken(httpContext, out string? sessionToken, out IResult? sessionEarly))
        {
            return sessionEarly!;
        }

        if (!TryParseExpectedRevision(httpContext, out FirstSetupProgressExpectedRevision expected, out IResult? ifMatchEarly))
        {
            return ifMatchEarly!;
        }

        if (wire is null)
        {
            return Error(httpContext, StatusCodes.Status400BadRequest,
                FirstSetupProgressErrorCodes.InvalidProgress,
                "A first-setup progress body is required.", "Validation");
        }

        IFirstSetupProgressStore? store =
            httpContext.RequestServices.GetService<IFirstSetupProgressStore>();
        if (store is null)
        {
            return Unavailable(httpContext);
        }

        FirstSetupProgressResult result = await store.SaveAsync(
            normalizedLoginCode, wire, expected, sessionToken, ct).ConfigureAwait(false);
        return MapResult(httpContext, result);
    }

    private static IResult MapResult(HttpContext httpContext, FirstSetupProgressResult result) => result.Outcome switch
    {
        FirstSetupProgressOutcome.Found or FirstSetupProgressOutcome.Saved
            => WithETag(httpContext, result),
        FirstSetupProgressOutcome.NotFound => Error(httpContext, StatusCodes.Status404NotFound,
            FirstSetupProgressErrorCodes.NotFound, "No first-setup progress exists for this school.", "NotFound"),
        FirstSetupProgressOutcome.SchoolMismatch => Error(httpContext, StatusCodes.Status409Conflict,
            FirstSetupProgressErrorCodes.SchoolMismatch, "The progress belongs to another school.", "Validation"),
        FirstSetupProgressOutcome.Conflict => Error(httpContext, StatusCodes.Status409Conflict,
            FirstSetupProgressErrorCodes.ProgressConflict, "The progress was changed by another request.", "Concurrency"),
        FirstSetupProgressOutcome.Forbidden => Error(httpContext, StatusCodes.Status403Forbidden,
            FirstSetupProgressErrorCodes.Forbidden, "The caller is not authorized for this school's first setup.", "Authentication"),
        FirstSetupProgressOutcome.Invalid => Error(httpContext, StatusCodes.Status400BadRequest,
            FirstSetupProgressErrorCodes.InvalidProgress, "The first-setup progress is invalid.", "Validation"),
        _ => Unavailable(httpContext),
    };

    private static IResult WithETag(HttpContext httpContext, FirstSetupProgressResult result)
    {
        httpContext.Response.Headers.ETag =
            new Microsoft.Extensions.Primitives.StringValues($"\"v{result.Revision.ToString(CultureInfo.InvariantCulture)}\"");
        return Results.Ok(result.Progress);
    }

    private static bool TryParseExpectedRevision(
        HttpContext httpContext, out FirstSetupProgressExpectedRevision expected, out IResult? early)
    {
        expected = FirstSetupProgressExpectedRevision.None;
        early = null;
        var segments = ReadSegments(httpContext.Request.Headers[IfMatchHeader]);
        if (segments.Count == 0)
        {
            return true;
        }

        if (segments.Count > 1)
        {
            early = BadIfMatch(httpContext);
            return false;
        }

        string value = segments[0].Trim();
        if (value.StartsWith("W/", StringComparison.Ordinal))
        {
            value = value[2..].Trim();
        }

        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
        }

        if (string.Equals(value, "*", StringComparison.Ordinal))
        {
            expected = FirstSetupProgressExpectedRevision.Star;
            return true;
        }

        if (value.StartsWith('v'))
        {
            value = value[1..];
        }

        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long revision)
            || revision < 0)
        {
            early = BadIfMatch(httpContext);
            return false;
        }

        expected = FirstSetupProgressExpectedRevision.Exact(revision);
        return true;
    }

    private static IResult BadIfMatch(HttpContext httpContext) =>
        Error(httpContext, StatusCodes.Status400BadRequest,
            FirstSetupProgressErrorCodes.InvalidProgress,
            "Header 'If-Match' is malformed.", "Validation");

    private static bool TryReadSessionToken(
        HttpContext httpContext, out string? sessionToken, out IResult? early)
    {
        sessionToken = null;
        early = null;
        var segments = ReadSegments(httpContext.Request.Headers[Pencil2HttpHeaders.SessionToken]);
        if (segments.Count > 1)
        {
            early = Error(httpContext, StatusCodes.Status400BadRequest,
                FirstSetupProgressErrorCodes.InvalidProgress,
                "The session token header must be supplied at most once.", "Validation");
            return false;
        }

        sessionToken = segments.Count == 1 ? segments[0] : null;
        return true;
    }

    /// <summary>Same admission order as the invitation endpoints: proven school code, then the per-school limiter, both before the store.</summary>
    private static bool TryAdmit(HttpContext httpContext, out string normalizedLoginCode, out IResult? early)
    {
        normalizedLoginCode = string.Empty;
        early = null;

        var segments = ReadSegments(httpContext.Request.Headers[Pencil2HttpHeaders.SchoolCode]);
        if (segments.Count == 0)
        {
            early = Error(httpContext, StatusCodes.Status400BadRequest, "SCHOOL_CODE_REQUIRED",
                $"Header '{Pencil2HttpHeaders.SchoolCode}' is required.", "Validation");
            return false;
        }

        if (segments.Count > 1)
        {
            early = Error(httpContext, StatusCodes.Status400BadRequest, "SCHOOL_CODE_CONFLICT",
                $"Header '{Pencil2HttpHeaders.SchoolCode}' must be supplied exactly once.", "Validation");
            return false;
        }

        try
        {
            normalizedLoginCode = LoginCode.Normalize(segments[0]);
        }
        catch (ArgumentException)
        {
            early = Error(httpContext, StatusCodes.Status400BadRequest, "SCHOOL_CODE_INVALID",
                $"Header '{Pencil2HttpHeaders.SchoolCode}' value is not a valid school code.", "Validation");
            return false;
        }

        InvitationTenantRateLimiter? limiter =
            httpContext.RequestServices.GetService<InvitationTenantRateLimiter>();
        if (limiter is not null && !limiter.Admit(normalizedLoginCode))
        {
            early = Error(httpContext, StatusCodes.Status429TooManyRequests, "RATE_LIMITED",
                "Too many first-setup requests. Try again later.", "Authentication");
            return false;
        }

        return true;
    }

    private static List<string> ReadSegments(Microsoft.Extensions.Primitives.StringValues values)
    {
        List<string> segments = [];
        foreach (string? value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                segments.Add(part);
            }
        }

        return segments;
    }

    private static IResult Unavailable(HttpContext httpContext) =>
        Error(httpContext, StatusCodes.Status503ServiceUnavailable,
            FirstSetupProgressErrorCodes.Unavailable,
            "First-setup progress is not available.", "Authentication");

    private static IResult Error(HttpContext httpContext, int statusCode, string code, string message, string failureKind) =>
        Results.Json(
            new ApiErrorResponse(code, message, failureKind, httpContext.TraceIdentifier),
            statusCode: statusCode);
}
