using System.Net;
using System.Threading.RateLimiting;
using Microsoft.Net.Http.Headers;
using ForwardedIPNetwork = System.Net.IPNetwork;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Serilog;

namespace Pencil2.Server.Security;

/// <summary>
/// Trusted-proxy forwarding and per-address limits for credential endpoints.
/// When no trusted network is configured, forwarded client addresses are ignored
/// and the direct connection address is limited instead.
/// </summary>
public static class AuthEndpointProtection
{
    public const string PolicyName = "auth-credentials";

    public static void Add(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        ServerOptions configured = new();
        builder.Configuration.GetSection(ServerOptions.SectionName).Bind(configured);
        int permitLimit = configured.AuthRateLimitPermitLimit < 1 ? 10 : configured.AuthRateLimitPermitLimit;
        int windowSeconds = configured.AuthRateLimitWindowSeconds < 1 ? 60 : configured.AuthRateLimitWindowSeconds;
        IReadOnlyList<ForwardedIPNetwork> trustedNetworks = ParseTrustedNetworks(configured.TrustedProxyNetworks);

        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            // An empty allowlist means the middleware trusts every proxy unless forwarding is disabled.
            options.ForwardedHeaders = trustedNetworks.Count == 0
                ? ForwardedHeaders.None
                : ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            foreach (ForwardedIPNetwork network in trustedNetworks)
            {
                options.KnownIPNetworks.Add(network);
            }
        });

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRejectionAsync;
            options.AddPolicy(PolicyName, httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    ResolveClientKey(httpContext),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permitLimit,
                        Window = TimeSpan.FromSeconds(windowSeconds),
                        QueueLimit = 0,
                        AutoReplenishment = true,
                    }));
        });
    }

    public static void Use(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseForwardedHeaders();
        app.UseRateLimiter();

        if (!app.Environment.IsProduction())
        {
            return;
        }

        ServerOptions options = app.Services.GetRequiredService<IOptions<ServerOptions>>().Value;
        if (ParseTrustedNetworks(options.TrustedProxyNetworks).Count == 0)
        {
            Log.Warning(
                "Server:TrustedProxyNetworks is empty. Authentication rate limits use the direct connection address and ignore forwarded client addresses.");
        }
    }

    public static string ResolveClientKey(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        IPAddress? address = httpContext.Connection.RemoteIpAddress;
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.ToString();
    }

    public static IReadOnlyList<ForwardedIPNetwork> ParseTrustedNetworks(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return [];
        }

        List<ForwardedIPNetwork> networks = [];
        string[] parts = configured.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string part in parts)
        {
            if (!ForwardedIPNetwork.TryParse(part, out ForwardedIPNetwork network) || network.PrefixLength == 0)
            {
                return [];
            }

            networks.Add(network);
        }

        return networks;
    }

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken ct)
    {
        if (context.HttpContext.Response.HasStarted)
        {
            return;
        }

        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
        {
            context.HttpContext.Response.Headers[HeaderNames.RetryAfter] =
                Math.Ceiling(retryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        ApiErrorResponse error = new(
            "RATE_LIMITED",
            "Too many authentication attempts. Try again later.",
            "Authentication",
            context.HttpContext.TraceIdentifier);
        await context.HttpContext.Response.WriteAsJsonAsync(error, ct).ConfigureAwait(false);
    }
}
