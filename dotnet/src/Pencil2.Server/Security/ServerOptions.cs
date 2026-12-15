using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Security;

/// <summary>Core server security, session lifetime, and client-version configuration.</summary>
public sealed class ServerOptions
{
    public const string SectionName = "Server";

    private byte[]? _ephemeralSigningKey;

    public string MinClientVersion { get; set; } = "0.2.0";

    /// <summary>
    /// Multi-school floor: a tenant-routed request never accepts a client older
    /// than the synthetic tenant pair version, whatever was configured.
    /// Single-school mode is unaffected and keeps <see cref="MinClientVersion"/>
    /// exactly as configured (default <c>0.2.0</c>).
    /// </summary>
    internal static Version TenantClientVersionFloor => Version.Parse(Pencil2HttpHeaders.SyntheticTenantVersion);

    /// <summary>
    /// The one place the effective tenant minimum is decided: the highest of
    /// the multi-school floor and every parseable configured value supplied.
    /// An operator may raise the minimum above the floor (including through
    /// <c>Server:MinClientVersion</c> or the active composition key).
    /// A configured value below the floor never lowers it,
    /// and an unparseable value fails closed to the floor rather than
    /// disabling the check. Both the pre-context tenant guard and the
    /// <c>X-App-Min-Version</c> response header use this result so the
    /// enforced minimum and the advertised minimum cannot drift apart.
    /// </summary>
    internal static Version ResolveTenantMinimumClientVersion(
        string? configuredMinClientVersion, string? fallbackMinClientVersion = null,
        string? compositionMinClientVersion = null)
    {
        Version minimum = TenantClientVersionFloor;
        foreach (string? candidate in new[] { configuredMinClientVersion, fallbackMinClientVersion, compositionMinClientVersion })
        {
            if (Version.TryParse(candidate, out Version? parsed) && parsed is not null && parsed > minimum)
            {
                minimum = parsed;
            }
        }

        return minimum;
    }

    /// <summary>
    /// Formats a minimum version for headers and messages. The revision is
    /// included only when non-zero; the desktop client declares three-part
    /// versions, so a revision-only configured minimum cannot be satisfied
    /// by a three-part client below the next build.
    /// </summary>
    internal static string FormatMinimumClientVersion(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.Revision > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}.{version.Revision}")
            : string.Create(CultureInfo.InvariantCulture, $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}");
    }

    public int TenantLoginLimit { get; set; } = 120;
    public int TenantAccountLoginLimit { get; set; } = 10;

    public int SessionLifetimeHours { get; set; } = 12;

    public int SlidingExpirationMinutes { get; set; } = 60;

    public int CorrectionTokenLifetimeMinutes { get; set; } = 5;

    /// <summary>
    /// Comma- or semicolon-separated CIDR networks of trusted reverse proxies.
    /// Forwarded client addresses are accepted only from these networks.
    /// Environment name: <c>Server__TrustedProxyNetworks</c>. Empty ignores forwarded headers.
    /// </summary>
    public string TrustedProxyNetworks { get; set; } = string.Empty;

    /// <summary>
    /// Successful and failed attempts allowed per client address for login and password change.
    /// Environment name: <c>Server__AuthRateLimitPermitLimit</c>. Values below 1 fall back to 10.
    /// </summary>
    public int AuthRateLimitPermitLimit { get; set; } = 10;

    /// <summary>
    /// Fixed window for <see cref="AuthRateLimitPermitLimit"/>, in seconds.
    /// Environment name: <c>Server__AuthRateLimitWindowSeconds</c>. Values below 1 fall back to 60.
    /// </summary>
    public int AuthRateLimitWindowSeconds { get; set; } = 60;

    /// <summary>
    /// HMAC-SHA256 signing secret for <see cref="ServerCorrectionTokenService"/> tokens.
    /// When unset in dev/test, an ephemeral 32-byte CSPRNG key is generated per instance in memory.
    /// </summary>
    public string? CorrectionSigningKey { get; set; }

    /// <summary>
    /// Resolves the HMAC-SHA256 signing key bytes, generating and caching an ephemeral
    /// 32-byte CSPRNG key when <see cref="CorrectionSigningKey"/> is unset.
    /// </summary>
    public byte[] GetSigningKeyBytes()
    {
        if (!string.IsNullOrWhiteSpace(CorrectionSigningKey))
        {
            return Encoding.UTF8.GetBytes(CorrectionSigningKey);
        }

        byte[]? existing = Volatile.Read(ref _ephemeralSigningKey);
        if (existing is not null)
        {
            return existing;
        }

        byte[] generated = RandomNumberGenerator.GetBytes(32);
        byte[]? prior = Interlocked.CompareExchange(ref _ephemeralSigningKey, generated, null);
        return prior ?? generated;
    }
}

/// <summary>Structured database connection settings supporting PostgreSQL credential fields with safe quoting.</summary>
public sealed class StructuredDatabaseOptions
{
    public const string SectionName = "Database";

    public DatabaseProvider Provider { get; set; } = DatabaseProvider.PostgreSql;

    public string? ConnectionString { get; set; }

    public string? Host { get; set; }

    public int Port { get; set; } = 5432;

    public string? Database { get; set; }

    public string? Username { get; set; }

    public string? Password { get; set; }

    public int MaxPoolSize { get; set; } = PostgresConnectionStringHelper.DefaultMaxPoolSize;

    public int CommandTimeoutSeconds { get; set; } = PostgresConnectionStringHelper.DefaultCommandTimeoutSeconds;

    /// <summary>
    /// Builds and normalizes the PostgreSQL connection string using <see cref="NpgsqlConnectionStringBuilder"/>
    /// (properly quoting passwords containing semicolons) and <see cref="PostgresConnectionStringHelper"/>.
    /// </summary>
    public string BuildPostgreSqlConnectionString()
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString))
        {
            return PostgresConnectionStringHelper.BuildConnectionString(
                ConnectionString,
                MaxPoolSize,
                CommandTimeoutSeconds);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(Host);
        ArgumentException.ThrowIfNullOrWhiteSpace(Database);
        ArgumentException.ThrowIfNullOrWhiteSpace(Username);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Port);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Port, 65535);

        NpgsqlConnectionStringBuilder builder = new()
        {
            Host = Host.Trim(),
            Port = Port,
            Database = Database.Trim(),
            Username = Username.Trim(),
        };

        if (!string.IsNullOrEmpty(Password))
        {
            builder.Password = Password;
        }

        return PostgresConnectionStringHelper.BuildConnectionString(
            builder.ConnectionString,
            MaxPoolSize,
            CommandTimeoutSeconds);
    }
}
