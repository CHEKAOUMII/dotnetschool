using System.Threading.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy.Invitations;

/// <summary>
/// Feature 14 gate (batch 14 invitations). <b>Disabled by default:</b> a new
/// <see cref="Enabled"/> option defaulting to <c>false</c>, bound by the host
/// composition from the <c>Invitations</c> section. When disabled — or when
/// the coordinator has not called <see cref="MapInvitationEndpoints"/> at
/// all — no route exists and production behaviour is unchanged.
/// </summary>
public sealed class InvitationActivationOptions
{
    public const string SectionName = "Invitations";

    /// <summary>Master switch for invitation preview/activation routes. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Secondary per-school fixed-window permit limit (1 minute), applied
    /// after the login code is known — the
    /// <c>Pencil2.Server.Tenancy.TenantLoginLimits</c> pattern. Mirrors the
    /// <c>ServerOptions.TenantLoginLimit</c> default of 120.
    /// </summary>
    public int TenantRateLimitPermitLimit { get; set; } = 120;
}

/// <summary>
/// Seam between these HTTP endpoints and the wired activation implementation
/// (<c>RegistryInvitationStore</c> + <c>FirstDirectorActivationService</c> in
/// the migrator tooling). The server process cannot reference the migrator
/// executable, so the coordinator registers an adapter implementing this
/// port against the limited registry activation role plus a per-tenant
/// school destination resolver (a path that deliberately does NOT reuse the
/// ordinary tenant router, which requires <c>Active</c>). Until that adapter
/// is registered the endpoints answer 503 and create nothing.
/// </summary>
public interface IInvitationActivationPort
{
    /// <summary>Identity preview for a normalized login code; null means uniformly invalid.</summary>
    Task<InvitationPreviewResponse?> PreviewAsync(
        string normalizedLoginCode, string invitationToken, CancellationToken ct);

    /// <summary>First-director activation; null means uniformly invalid (no account effect).</summary>
    Task<InvitationActivationResponse?> ActivateAsync(
        string normalizedLoginCode, InvitationActivationRequest request, CancellationToken ct);
}

/// <summary>
/// Secondary per-school limiter, following the
/// <c>Pencil2.Server.Tenancy.TenantLoginLimits</c> pattern (partitioned
/// fixed window, no queue). Keyed by normalized login code because the
/// invitation flow has no authenticated account before activation.
/// </summary>
internal sealed class InvitationTenantRateLimiter(int permitLimit) : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limits =
        PartitionedRateLimiter.Create<string, string>(
            key => RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = permitLimit < 1 ? 1 : permitLimit,
                QueueLimit = 0,
            }));

    public bool Admit(string normalizedLoginCode)
    {
        using RateLimitLease lease = _limits.AttemptAcquire(normalizedLoginCode);
        return lease.IsAcquired;
    }

    public void Dispose() => _limits.Dispose();
}

/// <summary>
/// Batch 14 invitation HTTP surface (feature 14, disabled by default).
/// Routes live directly under <c>/api/v1/auth/invitations</c> and MUST be
/// mapped by the coordinator outside the ordinary tenant-authentication
/// pipeline: a tenant in <c>AwaitingActivation</c> is rejected by that
/// pipeline by design, and activation is the one limited path allowed to
/// resolve it before <c>Active</c>. See the wave-7 agent-4 report for the
/// exact wiring contract (bypass placement, port registration, options).
/// </summary>
/// <remarks>
/// Security order on every request: (1) the per-source rate limiter
/// (<see cref="AuthEndpointProtection.PolicyName"/>, applied as endpoint
/// metadata so it runs before any registry or school contact), (2) exactly
/// one valid <c>X-School-Code</c> header, (3) the secondary per-school
/// limiter, and only then (4) the activation port. Unknown, expired,
/// revoked, superseded, consumed and foreign invitations all return the
/// same 401 payload. No session is created on any path, and neither the
/// invitation token nor the chosen password is ever logged or echoed —
/// these handlers deliberately perform no logging of request data.
/// </remarks>
public static class InvitationEndpoints
{
    private const string InvalidInvitationMessage = "The invitation is invalid or expired.";
    private const string RouteGroup = "/api/v1/auth/invitations";

    /// <summary>
    /// Registers the feature options and the secondary tenant limiter.
    /// The coordinator additionally registers <see cref="IInvitationActivationPort"/>.
    /// </summary>
    public static IServiceCollection AddInvitationActivationServices(
        this IServiceCollection services,
        Action<InvitationActivationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        // Defaults only (Enabled = false). The coordinator binds the real
        // configuration section itself:
        //   services.Configure<InvitationActivationOptions>(
        //       builder.Configuration.GetSection(InvitationActivationOptions.SectionName));
        services.Configure<InvitationActivationOptions>(
            options => configure?.Invoke(options));

        services.TryAddSingleton(sp =>
        {
            int limit = sp.GetService<IOptions<InvitationActivationOptions>>()?.Value.TenantRateLimitPermitLimit ?? 120;
            return new InvitationTenantRateLimiter(limit);
        });
        return services;
    }

    /// <summary>
    /// Maps the invitation routes when (and only when) the feature is
    /// enabled. Disabled or unconfigured hosts get no routes at all, which
    /// keeps the default-off gate independent of middleware ordering.
    /// </summary>
    public static IEndpointRouteBuilder MapInvitationEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        InvitationActivationOptions? options =
            app.ServiceProvider.GetService<IOptions<InvitationActivationOptions>>()?.Value;
        if (options is null || !options.Enabled)
        {
            return app;
        }

        RouteGroupBuilder group = app.MapGroup(RouteGroup);
        group.MapPost("/preview", PreviewAsync)
            .RequireRateLimiting(AuthEndpointProtection.PolicyName);
        group.MapPost("/activate", ActivateAsync)
            .RequireRateLimiting(AuthEndpointProtection.PolicyName);
        return app;
    }

    private static async Task<IResult> PreviewAsync(
        HttpContext httpContext,
        InvitationPreviewRequest? request,
        CancellationToken ct)
    {
        if (!TryAdmit(httpContext, out string normalizedLoginCode, out IResult? early))
        {
            return early!;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.InvitationToken))
        {
            return BadInput(httpContext, "An invitation token is required.");
        }

        IInvitationActivationPort? port = httpContext.RequestServices.GetService<IInvitationActivationPort>();
        if (port is null)
        {
            return Unavailable(httpContext);
        }

        InvitationPreviewResponse? preview;
        try
        {
            preview = await port.PreviewAsync(
                normalizedLoginCode, request.InvitationToken.Trim(), ct).ConfigureAwait(false);
        }
        catch (InvitationActivationUnavailableException)
        {
            // Wave-11 fail-closed composition: documented 503, never a DI
            // 500 and never a uniform-401 that would make an operator
            // mistake look like an invalid invitation.
            return Unavailable(httpContext);
        }
        return preview is null ? InvalidInvitation(httpContext) : Results.Ok(preview);
    }

    private static async Task<IResult> ActivateAsync(
        HttpContext httpContext,
        InvitationActivationRequest? request,
        CancellationToken ct)
    {
        if (!TryAdmit(httpContext, out string normalizedLoginCode, out IResult? early))
        {
            return early!;
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.InvitationToken)
            || string.IsNullOrWhiteSpace(request.OperationId)
            || string.IsNullOrWhiteSpace(request.UserName)
            || request.NewPassword is null
            || request.NewPassword.Length < 8)
        {
            return BadInput(httpContext, "Invitation token, operation id, user name and a password of at least 8 characters are required.");
        }

        IInvitationActivationPort? port = httpContext.RequestServices.GetService<IInvitationActivationPort>();
        if (port is null)
        {
            return Unavailable(httpContext);
        }

        // Rebuild the request trimmed; the password is passed through
        // byte-for-byte (never trimmed, never logged).
        string? rawDocName = request.DocumentSchoolName?.Trim();
        if (string.Equals(rawDocName, InvitationConstants.UnspecifiedDocumentSchoolName, StringComparison.Ordinal))
        {
            return BadInput(httpContext, "Placeholder text cannot be saved as the document school name.");
        }

        var trimmed = new InvitationActivationRequest(
            request.InvitationToken.Trim(),
            request.OperationId.Trim(),
            request.UserName.Trim(),
            request.FullName?.Trim(),
            request.Email?.Trim(),
            request.NewPassword,
            string.IsNullOrWhiteSpace(rawDocName) ? null : rawDocName);
        InvitationActivationResponse? response;
        try
        {
            response = await port.ActivateAsync(
                normalizedLoginCode, trimmed, ct).ConfigureAwait(false);
        }
        catch (InvitationActivationUnavailableException)
        {
            return Unavailable(httpContext);
        }
        return response is null ? InvalidInvitation(httpContext) : Results.Ok(response);
    }

    /// <summary>
    /// Source limiting has already run as middleware; here the login code is
    /// proven (exactly one, normalizable) and the secondary per-school limit
    /// is applied — both before the activation port touches any database.
    /// </summary>
    private static bool TryAdmit(HttpContext httpContext, out string normalizedLoginCode, out IResult? early)
    {
        normalizedLoginCode = string.Empty;
        early = null;

        var segments = ReadSchoolCodeSegments(httpContext.Request.Headers[Pencil2HttpHeaders.SchoolCode]);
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
                "Too many invitation attempts. Try again later.", "Authentication");
            return false;
        }

        return true;
    }

    private static List<string> ReadSchoolCodeSegments(Microsoft.Extensions.Primitives.StringValues values)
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

    private static IResult InvalidInvitation(HttpContext httpContext) =>
        Error(httpContext, StatusCodes.Status401Unauthorized, InvitationErrorCodes.InvalidInvitation,
            InvalidInvitationMessage, "Authentication");

    private static IResult BadInput(HttpContext httpContext, string message) =>
        Error(httpContext, StatusCodes.Status400BadRequest, InvitationErrorCodes.InvalidInput,
            message, "Validation");

    private static IResult Unavailable(HttpContext httpContext) =>
        Error(httpContext, StatusCodes.Status503ServiceUnavailable, InvitationErrorCodes.InvitationUnavailable,
            "Invitation activation is not available.", "Authentication");

    private static IResult Error(HttpContext httpContext, int statusCode, string code, string message, string failureKind) =>
        Results.Json(
            new ApiErrorResponse(code, message, failureKind, httpContext.TraceIdentifier),
            statusCode: statusCode);
}
