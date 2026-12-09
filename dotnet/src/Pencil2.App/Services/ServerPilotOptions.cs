using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Pencil2.App.Services;

/// <summary>
/// Opt-in configuration for the central PostgreSQL-backed <c>Pencil2.Server</c> staging pilot.
/// Normal local SQLCipher desktop mode remains active whenever <see cref="Enabled"/> is false.
/// </summary>
public sealed record ServerPilotOptions(
    bool Enabled = false,
    string? BaseUrl = null,
    int RequestTimeoutSeconds = 30,
    bool AllowInsecureLoopbackHttp = false)
{
    public const string SectionName = "ServerPilot";

    public static ServerPilotOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        IConfigurationSection section = configuration.GetSection(SectionName);
        bool enabled = section.GetValue("Enabled", false);
        string? baseUrl = section["BaseUrl"];
        int timeoutSeconds = Math.Clamp(section.GetValue("RequestTimeoutSeconds", 30), 5, 120);
        bool allowInsecureLoopback = section.GetValue("AllowInsecureLoopbackHttp", false);

        return new ServerPilotOptions(
            enabled,
            string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.Trim(),
            timeoutSeconds,
            allowInsecureLoopback);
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

    public static string ResolveClientAppVersion()
    {
        Version? version = typeof(ServerPilotOptions).Assembly.GetName().Version;
        if (version is null)
        {
            return "0.1.0";
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}");
    }
}
