// Opt-in configuration for production SMTP delivery (stages 03/09/15
// delivery integration), a sibling of the HTTPS gateway in
// DirectorDeliveryGatewayOptions.cs. Everything defaults off: without
// Delivery=Smtp plus a valid host/port/from address and BOTH credentials
// in the environment variables below, registration keeps the modules'
// fail-closed defaults exactly as when no delivery mode is configured.
// Credentials live ONLY in the environment -- a username or password
// present only in configuration is deliberately ignored, and neither is
// ever logged. TLS is mandatory: the production client factory always
// enables it, and an explicit SmtpRequireTls=false fails closed instead
// of silently downgrading to plaintext.
using System.Net.Mail;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Validated, fail-closed options for the opt-in SMTP delivery mode.</summary>
internal sealed class DirectorDeliverySmtpOptions
{
    /// <summary>Environment variable holding the SMTP username. The ONLY accepted username source.</summary>
    internal const string UsernameEnvironmentVariable = "PENCIL2_DIRECTOR_SMTP_USERNAME";

    /// <summary>Environment variable holding the SMTP password. The ONLY accepted password source.</summary>
    internal const string PasswordEnvironmentVariable = "PENCIL2_DIRECTOR_SMTP_PASSWORD";

    internal const string SmtpMode = "Smtp";
    internal const string HostKey = "DirectorLicensing:Identity:SmtpHost";
    internal const string PortKey = "DirectorLicensing:Identity:SmtpPort";
    internal const string FromAddressKey = "DirectorLicensing:Identity:SmtpFromAddress";
    internal const string FromNameKey = "DirectorLicensing:Identity:SmtpFromName";
    internal const string RequireTlsKey = "DirectorLicensing:Identity:SmtpRequireTls";
    internal const string TimeoutSecondsKey = "DirectorLicensing:Identity:SmtpTimeoutSeconds";

    internal const int DefaultPort = 587;
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(60);

    internal DirectorDeliverySmtpOptions(
        string? host,
        int port,
        string? fromAddress,
        string? fromName,
        string? username,
        string? password,
        TimeSpan timeout,
        bool requireTlsConfigured = true)
    {
        Host = host;
        Port = port;
        FromAddress = fromAddress;
        FromName = fromName;
        Username = username;
        Password = password;
        Timeout = timeout;
        RequireTlsConfigured = requireTlsConfigured;
    }

    internal string? Host { get; }

    internal int Port { get; }

    /// <summary>Bare sender mailbox (no display name embedded); the display name is <see cref="FromName"/>.</summary>
    internal string? FromAddress { get; }

    internal string? FromName { get; }

    /// <summary>SMTP username captured from the environment at registration. Never logged.</summary>
    internal string? Username { get; }

    /// <summary>SMTP password captured from the environment at registration. Never logged or exposed.</summary>
    internal string? Password { get; }

    internal TimeSpan Timeout { get; }

    /// <summary>False only when configuration explicitly disabled TLS. Such options are never configured.</summary>
    internal bool RequireTlsConfigured { get; }

    /// <summary>TLS is always required by the production SMTP path; there is no plaintext mode.</summary>
    internal static bool RequireTls => true;

    /// <summary>
    /// True only for a valid host, an in-range port, a bare valid sender
    /// address, a header-safe optional display name, environment
    /// credentials, TLS not disabled, and a sane timeout.
    /// </summary>
    internal bool IsConfigured =>
        IsValidHost(Host)
        && Port is >= 1 and <= 65535
        && IsValidBareAddress(FromAddress)
        && IsValidFromName(FromName)
        && !string.IsNullOrWhiteSpace(Username)
        && !ContainsCrLf(Username)
        && !string.IsNullOrWhiteSpace(Password)
        && !ContainsCrLf(Password)
        && RequireTlsConfigured
        && Timeout > TimeSpan.Zero
        && Timeout <= MaxTimeout;

    internal static bool IsSmtpMode(IConfiguration configuration) =>
        string.Equals(
            configuration[DirectorDeliveryGatewayOptions.DeliveryModeKey], SmtpMode, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Builds options from configuration plus the environment credentials
    /// supplied by the caller. Credentials present only in configuration
    /// are deliberately ignored. An explicitly present but invalid port,
    /// timeout or TLS setting fails closed (unconfigured) instead of
    /// guessing a fallback.
    /// </summary>
    internal static DirectorDeliverySmtpOptions From(
        IConfiguration configuration, string? environmentUsername, string? environmentPassword)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Trim only: internal whitespace stays and fails the validators.
        string? host = configuration[HostKey]?.Trim();
        int port = DefaultPort;
        string? rawPort = configuration[PortKey];
        if (!string.IsNullOrWhiteSpace(rawPort))
        {
            port = int.TryParse(rawPort, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int parsedPort)
                && parsedPort is >= 1 and <= 65535
                ? parsedPort
                : 0; // invalid explicit port -> IsConfigured stays false
        }

        string? fromAddress = configuration[FromAddressKey]?.Trim();
        string? fromName = configuration[FromNameKey]?.Trim();
        if (string.IsNullOrEmpty(fromName))
        {
            fromName = null;
        }

        bool requireTlsConfigured = true;
        string? rawRequireTls = configuration[RequireTlsKey];
        if (!string.IsNullOrWhiteSpace(rawRequireTls))
        {
            requireTlsConfigured = bool.TryParse(rawRequireTls, out bool requireTls) && requireTls;
        }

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

        return new DirectorDeliverySmtpOptions(
            host, port, fromAddress, fromName, environmentUsername, environmentPassword, timeout, requireTlsConfigured);
    }

    /// <summary>DNS name or IP literal only: no scheme, port, user-info, path, whitespace or controls.</summary>
    internal static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253 || host.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (host.IndexOfAny([':', '/', '\\', '@', '?', '#']) >= 0 || host.Any(char.IsControl))
        {
            return false;
        }

        return Uri.CheckHostName(host) != UriHostNameType.Unknown;
    }

    /// <summary>One bare mailbox: parses as a single address and equals the input (no embedded display name).</summary>
    internal static bool IsValidBareAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || ContainsCrLf(address))
        {
            return false;
        }

        try
        {
            var parsed = new MailAddress(address.Trim());
            return string.Equals(parsed.Address, address.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    internal static bool IsValidFromName(string? fromName) =>
        fromName is null
        || (fromName.Length <= 100 && !ContainsCrLf(fromName) && !fromName.Any(char.IsControl));

    internal static bool ContainsCrLf(string? value) =>
        value is not null && (value.Contains('\r') || value.Contains('\n'));
}
