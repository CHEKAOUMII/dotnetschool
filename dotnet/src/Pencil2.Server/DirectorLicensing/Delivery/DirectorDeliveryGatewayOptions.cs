// Opt-in configuration for the real HTTPS JSON delivery gateway (stages
// 03/09/15 delivery integration). No external provider is chosen by this
// code: the deployment supplies ONE explicit gateway endpoint that accepts
// the JSON payloads defined in DirectorDeliveryGateway.cs, authenticated
// with a bearer token that exists ONLY in the environment variable below
// (never in configuration files, never logged). Everything defaults off:
// without Delivery=Gateway plus a valid HTTPS URL plus the environment
// token, registration keeps the fail-closed defaults registered by the
// modules, exactly as before this integration existed.
namespace Pencil2.Server.DirectorLicensing;

/// <summary>Tunable, validated options for <see cref="DirectorDeliveryRegistration"/>.</summary>
internal sealed class DirectorDeliveryGatewayOptions
{
    /// <summary>Environment variable holding the gateway bearer token. The ONLY accepted token source.</summary>
    internal const string TokenEnvironmentVariable = "PENCIL2_DIRECTOR_DELIVERY_TOKEN";

    internal const string DeliveryModeKey = "DirectorLicensing:Identity:Delivery";
    internal const string GatewayMode = "Gateway";
    internal const string GatewayUrlKey = "DirectorLicensing:Identity:DeliveryGatewayUrl";
    internal const string TimeoutSecondsKey = "DirectorLicensing:Identity:DeliveryGatewayTimeoutSeconds";

    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(60);

    internal DirectorDeliveryGatewayOptions(Uri? gatewayUrl, string? token, TimeSpan timeout)
    {
        GatewayUrl = gatewayUrl;
        Token = token;
        Timeout = timeout;
    }

    internal Uri? GatewayUrl { get; }

    /// <summary>Bearer token captured from the environment at registration. Never logged or exposed.</summary>
    internal string? Token { get; }

    internal TimeSpan Timeout { get; }

    /// <summary>True only for an explicit HTTPS gateway URL with no user-info/query/fragment, a token, and a sane timeout.</summary>
    internal bool IsConfigured =>
        GatewayUrl is not null
        && IsValidGatewayUrl(GatewayUrl)
        && !string.IsNullOrWhiteSpace(Token)
        && Timeout > TimeSpan.Zero
        && Timeout <= MaxTimeout;

    internal static bool IsGatewayMode(IConfiguration configuration) =>
        string.Equals(
            configuration[DeliveryModeKey], GatewayMode, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Builds options from configuration plus the environment token supplied
    /// by the caller. A token present only in configuration is deliberately
    /// ignored: secrets must not live in appsettings. An explicitly present
    /// but invalid timeout fails closed (unconfigured) instead of guessing.
    /// </summary>
    internal static DirectorDeliveryGatewayOptions From(IConfiguration configuration, string? environmentToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        Uri? url = Uri.TryCreate(configuration[GatewayUrlKey], UriKind.Absolute, out Uri? parsed)
            && IsValidGatewayUrl(parsed)
            ? parsed
            : null;

        TimeSpan timeout = DefaultTimeout;
        string? rawTimeout = configuration[TimeoutSecondsKey];
        if (!string.IsNullOrWhiteSpace(rawTimeout))
        {
            timeout = int.TryParse(rawTimeout, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int seconds)
                && seconds > 0
                ? TimeSpan.FromSeconds(seconds)
                : TimeSpan.Zero; // invalid explicit timeout -> IsConfigured stays false
        }

        return new DirectorDeliveryGatewayOptions(url, environmentToken, timeout);
    }

    /// <summary>HTTPS only, no embedded credentials, no query/fragment (nothing secret-bearing may ride in the URL).</summary>
    internal static bool IsValidGatewayUrl(Uri url) =>
        url.IsAbsoluteUri
        && string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrEmpty(url.Host)
        && string.IsNullOrEmpty(url.UserInfo)
        && string.IsNullOrEmpty(url.Query)
        && string.IsNullOrEmpty(url.Fragment);
}
