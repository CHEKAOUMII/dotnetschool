// Wave-10 path 5: composition helpers for the limited support-access path.
// The historical wave-9 helper silently fell back to the in-memory audit
// sink, which is exactly why SupportAccessService was never registered;
// this helper removes that fallback. Semantics:
//   * Register a DurableSupportAccessAuditSink FIRST (over the INSERT-only
//     audit-appender registry credential), then AddSupportAccess(...), or
//     use AddSupportAccessWithDurableSink(...) in one call.
//   * Registration alone changes no behaviour: PlatformSupportSessionOptions
//     .Enabled defaults to false, and with the gate off the gate denies
//     every issue/authorization while still auditing the attempt.
//   * FAIL CLOSED WITHOUT THE DURABLE SINK: when SupportAccessService is
//     resolved from DI and the registered ISupportAccessAuditSink is missing
//     or is not an IDurableSupportAccessAuditSink, resolution throws. There
//     is no in-memory fallback on this path, enabled or not. (Constructing
//     the service directly with an in-memory sink remains possible for the
//     pure unit tests; that seam is not reachable through DI.)
//   * The connection string / data source are supplied by the coordinator
//     composition root (this file is unwired in every host today; the exact
//     coordinator wiring snippet is in the wave-10 agent-5 report). Durations
//     stay proposed parameters pending D08 - no approved value is asserted.
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Pencil2.Server.Tenancy.Support;

/// <summary>
/// Registration helper for the coordinator (no host file is edited by this
/// track). See the file header for the fail-closed composition rules.
/// </summary>
public static class SupportAccessServiceCollectionExtensions
{
    /// <summary>Proposed configuration section prefix (Tenancy:SupportAccess:Enabled, durations).</summary>
    public const string SectionName = "Tenancy:SupportAccess";

    /// <summary>
    /// Registers the durable PostgreSQL audit sink over a caller-owned data
    /// source whose login holds INSERT on registry.audit_events (the
    /// audit-appender role). The source is never disposed by the sink.
    /// Register this BEFORE <see cref="AddSupportAccess"/>.
    /// </summary>
    public static IServiceCollection AddDurableSupportAccessAuditSink(
        this IServiceCollection services,
        NpgsqlDataSource registry)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(registry);
        services.AddSingleton<ISupportAccessAuditSink>(
            _ => new DurableSupportAccessAuditSink(registry));
        return services;
    }

    /// <summary>
    /// Registers the durable sink over this sink's own data source built from
    /// the supplied registry connection string (audit-appender credential).
    /// The sink owns and disposes that data source with the provider.
    /// Register this BEFORE <see cref="AddSupportAccess"/>.
    /// </summary>
    public static IServiceCollection AddDurableSupportAccessAuditSink(
        this IServiceCollection services,
        string registryConnectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(registryConnectionString);
        services.AddSingleton<ISupportAccessAuditSink>(
            _ => new DurableSupportAccessAuditSink(registryConnectionString));
        return services;
    }

    /// <summary>
    /// Registers options plus the singleton service over the sink that must
    /// already be registered as a durable one. Resolution fails closed when
    /// no durable sink is present (see the file header). The optional clock
    /// defaults to <see cref="TimeProvider.System"/>; hosts that inject a
    /// TimeProvider singleton get it for clock-driven issue/authorize/revoke
    /// overloads.
    /// </summary>
    public static IServiceCollection AddSupportAccess(
        this IServiceCollection services,
        Action<PlatformSupportSessionOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Configure<PlatformSupportSessionOptions>(options => configure?.Invoke(options));
        services.TryAddSingleton(sp => new SupportAccessService(
            sp.GetRequiredService<IOptions<PlatformSupportSessionOptions>>().Value,
            RequireDurableSink(sp),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        return services;
    }

    /// <summary>
    /// One-call composition: durable sink (owning its data source) plus the
    /// support-access service. Still inert while Tenancy:SupportAccess:Enabled
    /// is not explicitly set true.
    /// </summary>
    public static IServiceCollection AddSupportAccessWithDurableSink(
        this IServiceCollection services,
        string registryConnectionString,
        Action<PlatformSupportSessionOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDurableSupportAccessAuditSink(registryConnectionString);
        return services.AddSupportAccess(configure);
    }

    private static ISupportAccessAuditSink RequireDurableSink(IServiceProvider provider)
    {
        ISupportAccessAuditSink? sink = provider.GetService<ISupportAccessAuditSink>();
        if (sink is not IDurableSupportAccessAuditSink)
        {
            // Deliberately generic: no connection material, role name or
            // supplied value is ever echoed into the composition error.
            throw new InvalidOperationException(
                "SupportAccess requires a durable audit sink: register "
                + "DurableSupportAccessAuditSink (INSERT-only registry.audit_events "
                + "appender) before AddSupportAccess. The in-memory sink is a "
                + "test seam and is never accepted on the DI path.");
        }

        return sink;
    }
}

/// <summary>
/// HTTP status mapping for a support-access authorization result, for the
/// coordinator's future support endpoints (no endpoint is mapped by this
/// track). Contract: an allowed check is 200; every denial - unknown token,
/// tenant mismatch, gate refusal, REVOKED or EXPIRED - is 401, so the first
/// request after a revocation or after the explicit expiry instant is
/// unauthenticated. Denials never echo session detail beyond the result the
/// caller already holds.
/// </summary>
public static class SupportAccessAuthorizationHttp
{
    /// <summary>Status for an allowed authorization check.</summary>
    public const int AllowedStatusCode = 200;

    /// <summary>Status for every denied authorization check (including revoked/expired).</summary>
    public const int DeniedStatusCode = 401;

    /// <summary>Maps one authorization result to its HTTP status code.</summary>
    public static int StatusFor(SupportAccessAuthorization authorization)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        return authorization.Allowed ? AllowedStatusCode : DeniedStatusCode;
    }
}
