using System.Globalization;
using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace Pencil2.App.Services;

/// <summary>
/// Opt-in configuration for the central PostgreSQL-backed <c>Pencil2.Server</c> staging pilot.
/// Normal local SQLCipher desktop mode remains active whenever <see cref="Enabled"/> is false.
/// </summary>
/// <remarks>
/// Transport hardening (security review H4/M3):
/// <list type="bullet">
/// <item><see cref="AllowedServerOrigins"/> optionally restricts the editable/persisted server
/// address to exact authorized origins (scheme + host + port). When configured — and always when
/// production values are compiled into the binary (see <see cref="ProductionServerTransportSettings"/>)
/// — any other origin is rejected before credentials, a session, or a network probe.</item>
/// <item><see cref="CertificateSpkiPinsSha256Base64"/> optionally pins the server certificate SPKI
/// (base64 SHA-256). Multiple pins are supported for rotation (current + next/backup).</item>
/// <item><see cref="AllowInsecureLoopbackHttp"/> is ignored in Release builds.</item>
/// <item><see cref="IdleLockMinutes"/> bounds client-side inactivity before the pilot session locks.</item>
/// </list>
/// </remarks>
public sealed record ServerPilotOptions(
    bool Enabled = false,
    string? BaseUrl = null,
    int RequestTimeoutSeconds = 30,
    bool AllowInsecureLoopbackHttp = false,
    IReadOnlyList<string>? AllowedServerOrigins = null,
    IReadOnlyList<string>? CertificateSpkiPinsSha256Base64 = null,
    int IdleLockMinutes = 15)
{
    public bool OfficeRealtimeEnabled { get; init; }

    /// <summary>
    /// Opt-in multi-school routing (wave 3, batches 05–08). When <c>false</c> (default)
    /// the desktop stays in preserved single-school mode: no school-code field and no
    /// <c>X-School-Code</c> header. When <c>true</c>, login requires a normalized
    /// tenant login code. Routing never changes the declared app version: the
    /// client always sends its honest assembly version (review #5), so a build
    /// below the server tenant minimum is refused with 426 until the build
    /// version itself is raised.
    /// </summary>
    public bool TenantRoutingEnabled { get; init; }

    /// <summary>
    /// Enables per-office device binding and two-field login (username + password) when tenant routing is active.
    /// Defaults to false to preserve legacy 3-field multi-school login until opted in.
    /// </summary>
    public bool OfficeBindingEnabled { get; init; }

    /// <summary>
    /// Wave-7 feature-14 gate (first-setup wizard). <b>Disabled by default</b>
    /// in code and in configuration: no wizard entry is shown and no
    /// invitation call is made while false. The key
    /// (<c>ServerPilot:FirstSetupEnabled</c>) is intentionally absent from
    /// the shipped appsettings.json; enabling also requires the server-side
    /// <c>Invitations:Enabled</c> gate and its port adapter.
    /// </summary>
    public bool FirstSetupEnabled { get; init; }

    public const string SectionName = "ServerPilot";

    private const bool InsecureLoopbackHttpSupported =
#if DEBUG
        true;
#else
        false;
#endif

    /// <summary>Enables the loopback HTTP opt-in for Debug builds.</summary>
    public bool EffectiveAllowInsecureLoopbackHttp => AllowInsecureLoopbackHttp && InsecureLoopbackHttpSupported;

    /// <summary>
    /// Authorized origins in force: production values compiled into the binary win over
    /// configuration, so an editable <c>appsettings.json</c>, environment variable, or
    /// command-line argument cannot widen a locked production build.
    /// </summary>
    public IReadOnlyList<string> EffectiveAllowedServerOrigins =>
        ProductionServerTransportSettings.AllowedServerOrigins.Count > 0
            ? ProductionServerTransportSettings.AllowedServerOrigins
            : AllowedServerOrigins ?? [];

    /// <summary>SPKI pins in force (compiled-in production values win; see <see cref="EffectiveAllowedServerOrigins"/>).</summary>
    public IReadOnlyList<string> EffectiveCertificateSpkiPinsSha256Base64 =>
        ProductionServerTransportSettings.CertificateSpkiPinsSha256Base64.Count > 0
            ? ProductionServerTransportSettings.CertificateSpkiPinsSha256Base64
            : CertificateSpkiPinsSha256Base64 ?? [];

    public string? SingleAuthorizedServerOrigin => EffectiveAllowedServerOrigins is [string origin]
        && TryNormalizeOrigin(origin, out string normalized) ? normalized : null;

    /// <summary>Idle-lock budget in minutes; zero or negative disables the idle lock (expiry still applies).</summary>
    public int EffectiveIdleLockMinutes => Math.Clamp(IdleLockMinutes, 0, 120);

    public static ServerPilotOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        IConfigurationSection section = configuration.GetSection(SectionName);
        bool enabled = section.GetValue("Enabled", false);
        string? baseUrl = section["BaseUrl"];
        int timeoutSeconds = Math.Clamp(section.GetValue("RequestTimeoutSeconds", 30), 5, 120);
        bool allowInsecureLoopback = section.GetValue("AllowInsecureLoopbackHttp", false);
        int idleLockMinutes = Math.Clamp(section.GetValue("IdleLockMinutes", 15), 0, 120);

        return new ServerPilotOptions(
            enabled,
            string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.Trim(),
            timeoutSeconds,
            allowInsecureLoopback,
            ReadList(section, "AllowedOrigins"),
            ReadList(section, "CertificateSpkiPinsSha256Base64"),
            idleLockMinutes)
        {
            OfficeRealtimeEnabled = section.GetValue("OfficeRealtimeEnabled", false),
            TenantRoutingEnabled = section.GetValue("TenantRoutingEnabled", false),
            OfficeBindingEnabled = section.GetValue("OfficeBindingEnabled", false),
            FirstSetupEnabled = section.GetValue("FirstSetupEnabled", false),
        };
    }

    private static IReadOnlyList<string>? ReadList(IConfigurationSection section, string key)
    {
        string[]? array = section.GetSection(key).Get<string[]>();
        if (array is not null)
        {
            return array
                .Select(static value => value?.Trim())
                .Where(static value => !string.IsNullOrEmpty(value))
                .Select(static value => value!)
                .ToArray();
        }

        string? single = section[key];
        return string.IsNullOrWhiteSpace(single)
            ? null
            : ProductionServerTransportSettings.ParseValues(single);
    }

    /// <summary>
    /// True when <paramref name="uri"/> matches an authorized origin, or when no allowlist is
    /// configured (development/staging builds without production transport settings).
    /// </summary>
    public bool IsAuthorizedServerUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        IReadOnlyList<string> origins = EffectiveAllowedServerOrigins;
        return uri.IsAbsoluteUri && (origins.Count == 0 || origins.Any(raw =>
            TryNormalizeOrigin(raw, out string normalized)
            && string.Equals(normalized, NormalizeOrigin(uri), StringComparison.OrdinalIgnoreCase)));
    }

    internal static string NormalizeOrigin(Uri uri) => uri.GetLeftPart(UriPartial.Authority);

    internal static bool TryNormalizeOrigin(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)
            || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out Uri? candidate)
            || !string.IsNullOrEmpty(candidate.UserInfo)
            || string.IsNullOrEmpty(candidate.Host)
            || candidate.AbsolutePath != "/"
            || candidate.Query.Length != 0
            || candidate.Fragment.Length != 0
            || (!string.Equals(candidate.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(candidate.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        normalized = NormalizeOrigin(candidate);
        return true;
    }

    public static bool TryValidateBaseUrl(
        string? rawUrl,
        bool allowInsecureLoopbackHttp,
        out Uri? normalizedUri,
        out string errorKey)
    {
        normalizedUri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            errorKey = "Pilot.ServerUrlRequired";
            return false;
        }

        string trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? candidate)
            || !string.IsNullOrEmpty(candidate.UserInfo) || string.IsNullOrEmpty(candidate.Host))
        {
            errorKey = "Pilot.ServerUrlInvalid";
            return false;
        }

        bool isHttps = string.Equals(candidate.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        bool isAllowedLoopbackHttp = allowInsecureLoopbackHttp
            && candidate.IsLoopback
            && string.Equals(candidate.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);

        if (!isHttps && !isAllowedLoopbackHttp)
        {
            errorKey = "Pilot.ServerUrlHttpsRequired";
            return false;
        }

        string baseText = candidate.GetLeftPart(UriPartial.Path);
        if (!baseText.EndsWith('/'))
        {
            baseText += "/";
        }

        normalizedUri = new Uri(baseText, UriKind.Absolute);
        errorKey = string.Empty;
        return true;
    }

    /// <summary>
    /// Validates scheme/loopback rules and, when an allowlist is in force, the authorized origin.
    /// Call this before any credential is sent or any network probe is made.
    /// </summary>
    public static bool TryValidateAuthorizedBaseUrl(
        string? rawUrl,
        ServerPilotOptions options,
        out Uri? normalizedUri,
        out string errorKey)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!TryValidateBaseUrl(rawUrl, options.EffectiveAllowInsecureLoopbackHttp, out normalizedUri, out errorKey))
        {
            return false;
        }

        if (!options.IsAuthorizedServerUri(normalizedUri!))
        {
            normalizedUri = null;
            errorKey = "Pilot.ServerUrlNotAuthorized";
            return false;
        }

        return true;
    }

    /// <summary>
    /// App version to declare in <c>X-App-Version</c>: always the honest
    /// assembly version of this build, in both routing modes (review #5).
    /// Previously tenant routing declared the synthetic pair version
    /// (<c>0.3.0</c>) regardless of the actual build version (<c>0.2.0</c>),
    /// which let a pre-release build pass a floor it did not meet. The
    /// server-side minimum is unchanged; admitting this build to a
    /// multi-school host now requires the approved build-version bump (or
    /// an operator minimum at or below the assembly version) instead of a
    /// client-side claim.
    /// </summary>
    public string EffectiveClientAppVersion { get; } = ResolveClientAppVersion();

    public static string ResolveClientAppVersion()
    {
        Version? version = typeof(ServerPilotOptions).Assembly.GetName().Version;
        if (version is null)
        {
            return Pencil2.Contracts.Client.Pencil2HttpPilotClient.CurrentAppVersion;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}");
    }
}

/// <summary>
/// Production transport values compiled into the binary at publish time (MSBuild properties
/// <c>Pencil2AllowedServerOrigins</c> / <c>Pencil2CertificateSpkiPinsSha256Base64</c>, supplied by
/// <c>dotnet/package-win-x64.ps1</c>). These cannot be widened by editing local configuration files.
/// Empty when the build was produced without production transport settings.
/// </summary>
internal static class ProductionServerTransportSettings
{
    public const string AllowedOriginsMetadataKey = "Pencil2.AllowedServerOrigins";
    public const string CertificateSpkiPinsMetadataKey = "Pencil2.CertificateSpkiPinsSha256Base64";

    private static readonly Lazy<(IReadOnlyList<string> Origins, IReadOnlyList<string> Pins)> s_values =
        new(Load);

    public static IReadOnlyList<string> AllowedServerOrigins => s_values.Value.Origins;

    public static IReadOnlyList<string> CertificateSpkiPinsSha256Base64 => s_values.Value.Pins;

    private static (IReadOnlyList<string>, IReadOnlyList<string>) Load()
    {
        AssemblyMetadataAttribute[] attributes = typeof(ServerPilotOptions).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToArray();
        return FromMetadata(attributes);
    }

    internal static (IReadOnlyList<string> Origins, IReadOnlyList<string> Pins) FromMetadata(
        IEnumerable<AssemblyMetadataAttribute> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        string? origins = null;
        string? pins = null;
        foreach (AssemblyMetadataAttribute attribute in attributes)
        {
            if (string.Equals(attribute.Key, AllowedOriginsMetadataKey, StringComparison.Ordinal))
            {
                origins = attribute.Value;
            }
            else if (string.Equals(attribute.Key, CertificateSpkiPinsMetadataKey, StringComparison.Ordinal))
            {
                pins = attribute.Value;
            }
        }

        return (ParseValues(origins), ParseValues(pins));
    }

    /// <summary>Splits a semicolon/pipe/comma/whitespace separated value list, trimming and dropping empties.</summary>
    internal static IReadOnlyList<string> ParseValues(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw.Split([';', '|', ',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
