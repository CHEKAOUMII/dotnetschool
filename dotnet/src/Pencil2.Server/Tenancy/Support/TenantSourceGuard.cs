// Wave-8 track 1 (security S1): per-source throttling for ALL tenant routes,
// applied BEFORE tenant routing so an unauthenticated caller cannot force a
// registry read + credential resolve + verified school connection per
// request, and cannot enumerate tenant existence/status at full speed.
// DISABLED BY DEFAULT: TenantSourceGuardOptions.Enabled defaults to false and
// nothing registers or installs this middleware (Program.cs /
// SyntheticSchoolHost.cs are coordinator-owned). The coordinator wires it by
// calling AddTenantSourceGuard + UseTenantSourceGuard after
// AuthEndpointProtection.Use (so forwarded client addresses are already
// resolved) and before UseTenantAuthentication. See the wave-8 agent-1
// report for the exact patch text. Thresholds here are proposed parameters
// pending the D08 owner decision; no value is an approved limit.
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy.Support;

/// <summary>Options for <see cref="TenantSourceGuardMiddleware"/>. Default off.</summary>
public sealed class TenantSourceGuardOptions
{
    /// <summary>Proposed configuration section for the coordinator to bind (default off).</summary>
    public const string SectionName = "Tenancy:SupportSourceGuard";

    /// <summary>Master switch. False (default) means the middleware is a pass-through.</summary>
    public bool Enabled { get; set; }

    /// <summary>Proposed per-source permit limit per window (pending D08).</summary>
    public int PermitLimit { get; set; } = 60;

    /// <summary>Proposed fixed window length in seconds (pending D08).</summary>
    public int WindowSeconds { get; set; } = 60;
}

/// <summary>
/// Fixed-window per-source limiter shared by the guard middleware. The
/// partition key is the client key produced by
/// <see cref="AuthEndpointProtection.ResolveClientKey"/> (direct address
/// unless trusted proxies are configured), so this component inherits the
/// existing fail-closed proxy handling instead of inventing a second one.
/// </summary>
public sealed class TenantSourceLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter;
    private readonly int _permitLimit;
    private readonly TimeSpan _window;

    public TenantSourceLimiter(int permitLimit, TimeSpan window)
    {
        _permitLimit = permitLimit < 1 ? 60 : permitLimit;
        _window = window <= TimeSpan.Zero ? TimeSpan.FromSeconds(60) : window;
        int configuredPermits = _permitLimit;
        TimeSpan configuredWindow = _window;
        _limiter = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = configuredPermits,
                Window = configuredWindow,
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
    }

    /// <summary>Attempts to acquire one permit for <paramref name="sourceKey"/>.</summary>
    public bool TryAcquire(string sourceKey, out TimeSpan retryAfter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKey);
        using RateLimitLease lease = _limiter.AttemptAcquire(sourceKey);
        retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan value)
            ? value
            : TimeSpan.Zero;
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// Edge guard for tenant routes (wave-8 S1). Installed by the coordinator
/// before <c>UseTenantAuthentication</c>: when enabled it throttles every
/// non-bypassed tenant path by source <em>before</em> any registry or school
/// connection is considered, and answers over-limit callers with a generic
/// 429 that reveals nothing about tenant existence. When disabled (default)
/// it is a transparent pass-through and behaviour is exactly as today.
/// Health/monitor bypasses mirror <c>TenantAuthentication</c> so platform
/// probes never consume tenant budget. The long-lived office-watch hub is
/// deliberately not bypassed: the guard counts HTTP requests (negotiation
/// and any HTTP ticks), never WebSocket frames; tuning for office NATs is a
/// D08/coordinator decision made through the options above.
/// </summary>
public sealed class TenantSourceGuardMiddleware(RequestDelegate next, IOptions<TenantSourceGuardOptions> options)
{
    private readonly RequestDelegate _next = next ?? throw new ArgumentNullException(nameof(next));
    private readonly TenantSourceGuardOptions _options =
        (options ?? throw new ArgumentNullException(nameof(options))).Value;

    public async Task InvokeAsync(HttpContext context, TenantSourceLimiter limiter)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(limiter);

        if (!_options.Enabled || IsBypassedPath(context.Request.Path))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        string sourceKey = AuthEndpointProtection.ResolveClientKey(context);
        if (!limiter.TryAcquire(sourceKey, out TimeSpan retryAfter))
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            if (retryAfter > TimeSpan.Zero)
            {
                context.Response.Headers.RetryAfter =
                    Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            }

            ApiErrorResponse error = new(
                "RATE_LIMITED",
                "Too many requests. Try again later.",
                "Routing",
                context.TraceIdentifier);
            await context.Response.WriteAsJsonAsync(error, context.RequestAborted).ConfigureAwait(false);
            return;
        }

        await _next(context).ConfigureAwait(false);
    }

    private static bool IsBypassedPath(PathString path) =>
        path.Equals("/healthz", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/readyz", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/monitor");
}

/// <summary>Registration helpers the coordinator calls (owned here; no host file is edited by this track).</summary>
public static class TenantSourceGuardServiceCollectionExtensions
{
    /// <summary>
    /// Registers the guard options (bound by the coordinator from
    /// <see cref="TenantSourceGuardOptions.SectionName"/>) and the singleton
    /// limiter. Registration alone changes nothing while Enabled is false.
    /// </summary>
    public static IServiceCollection AddTenantSourceGuard(
        this IServiceCollection services,
        Action<TenantSourceGuardOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Configure<TenantSourceGuardOptions>(options => configure?.Invoke(options));
        services.TryAddSingleton(sp =>
        {
            TenantSourceGuardOptions options =
                sp.GetService<IOptions<TenantSourceGuardOptions>>()?.Value ?? new TenantSourceGuardOptions();
            int permitLimit = options.PermitLimit < 1 ? 60 : options.PermitLimit;
            TimeSpan window = options.WindowSeconds < 1
                ? TimeSpan.FromSeconds(60)
                : TimeSpan.FromSeconds(options.WindowSeconds);
            return new TenantSourceLimiter(permitLimit, window);
        });
        return services;
    }

    /// <summary>
    /// Installs <see cref="TenantSourceGuardMiddleware"/>. The coordinator
    /// places this after <c>AuthEndpointProtection.Use</c> (forwarded headers
    /// resolved) and before <c>UseTenantAuthentication</c> (routing).
    /// </summary>
    public static IApplicationBuilder UseTenantSourceGuard(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<TenantSourceGuardMiddleware>();
    }
}
