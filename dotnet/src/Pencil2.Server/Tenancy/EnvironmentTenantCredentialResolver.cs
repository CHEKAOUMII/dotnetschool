using System.Globalization;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// One secret-free credential reference entry as bound from configuration:
/// it names <see cref="EnvironmentVariable"/>, never carries the secret
/// itself. The registry row supplies the live
/// (<see cref="ClusterId"/>, <see cref="CredentialRef"/>,
/// <see cref="CredentialVersion"/>) triple; this entry only says which
/// environment variable (populated by the operator's secret store) holds
/// the matching connection material for the server process.
/// </summary>
public sealed class TenantCredentialReferenceOptions
{
    public string ClusterId { get; set; } = string.Empty;

    public string CredentialRef { get; set; } = string.Empty;

    public long CredentialVersion { get; set; }

    public string EnvironmentVariable { get; set; } = string.Empty;
}

/// <summary>
/// Production <see cref="ITenantCredentialResolver"/> backed by secure
/// configured secret references: configuration binds only environment
/// variable <em>names</em> per (cluster, credential reference, version);
/// the values are read from the process environment at resolution time
/// and never from configuration files, logs or clients. Resolution is
/// exact-match and fail-closed: an unconfigured triple, a missing or
/// blank secret, or a secret that does not carry the required single-host
/// PostgreSQL fields all throw without echoing any configured value. The
/// tenant router wraps every failure in its secret-free routing error, so
/// a broken school can never fall back to another school's database.
/// </summary>
internal sealed class EnvironmentTenantCredentialResolver : ITenantCredentialResolver
{
    private readonly Dictionary<(string ClusterId, string CredentialRef, long Version), string> _environmentVariableByReference;
    private readonly Func<string, string?> _environmentReader;

    internal EnvironmentTenantCredentialResolver(
        IReadOnlyDictionary<(string ClusterId, string CredentialRef, long Version), string> environmentVariableByReference,
        Func<string, string?>? environmentReader = null)
    {
        ArgumentNullException.ThrowIfNull(environmentVariableByReference);
        if (environmentVariableByReference.Count == 0)
        {
            throw new ArgumentException(
                "At least one tenant credential reference must be configured.",
                nameof(environmentVariableByReference));
        }

        var validated = new Dictionary<(string ClusterId, string CredentialRef, long Version), string>();
        foreach ((string clusterId, string credentialRef, long version, string environmentVariable) in
                 environmentVariableByReference.Select(entry =>
                     (entry.Key.ClusterId, entry.Key.CredentialRef, entry.Key.Version, entry.Value)))
        {
            AddValidated(validated, clusterId, credentialRef, version, environmentVariable);
        }

        _environmentVariableByReference = validated;
        _environmentReader = environmentReader ?? (name => Environment.GetEnvironmentVariable(name));
    }

    internal EnvironmentTenantCredentialResolver(
        IEnumerable<TenantCredentialReferenceOptions>? references,
        Func<string, string?>? environmentReader = null)
    {
        ArgumentNullException.ThrowIfNull(references);
        var list = references.ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException(
                "At least one tenant credential reference must be configured.",
                nameof(references));
        }

        var validated = new Dictionary<(string ClusterId, string CredentialRef, long Version), string>();
        foreach (TenantCredentialReferenceOptions? reference in list)
        {
            if (reference is null)
            {
                throw new ArgumentException(
                    "Tenant credential reference entries must not be null.",
                    nameof(references));
            }

            AddValidated(
                validated,
                reference.ClusterId,
                reference.CredentialRef,
                reference.CredentialVersion,
                reference.EnvironmentVariable);
        }

        _environmentVariableByReference = validated;
        _environmentReader = environmentReader ?? (name => Environment.GetEnvironmentVariable(name));
    }

    internal int ConfiguredReferenceCount => _environmentVariableByReference.Count;

    /// <summary>
    /// True when this resolver has an exact (cluster, reference, version) entry.
    /// Used by production boot to reject a registry row the secret store cannot serve.
    /// </summary>
    internal bool ContainsReference(string clusterId, string credentialRef, long credentialVersion)
    {
        if (string.IsNullOrWhiteSpace(clusterId) || string.IsNullOrWhiteSpace(credentialRef))
        {
            return false;
        }

        return _environmentVariableByReference.ContainsKey(
            (clusterId.Trim(), credentialRef.Trim(), credentialVersion));
    }

    /// <summary>
    /// A compose slot left entirely empty is not a configured school. A partially
    /// filled slot is not blank and still fails validation.
    /// </summary>
    internal static bool IsIgnorableBlankCredential(TenantCredentialReferenceOptions? reference) =>
        reference is null
        || (string.IsNullOrWhiteSpace(reference.ClusterId)
            && string.IsNullOrWhiteSpace(reference.CredentialRef)
            && reference.CredentialVersion <= 0
            && string.IsNullOrWhiteSpace(reference.EnvironmentVariable));

    /// <summary>
    /// Builds a resolver from the <c>TenantCredentials</c> list under
    /// <paramref name="sectionName"/>. Returns <c>null</c> when no entries
    /// are configured (including a list of entirely blank slots), so
    /// composition validation can report the missing mapping instead of
    /// booting with a resolver that resolves nothing. Invalid entries throw
    /// <see cref="ArgumentException"/> with a value-free message (fail-closed
    /// at boot, never a silent fallback). Version text is parsed here so an
    /// empty optional slot does not throw a binder conversion error.
    /// </summary>
    internal static ITenantCredentialResolver? Create(
        IConfiguration configuration,
        string sectionName,
        Func<string, string?>? environmentReader = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        var references = new List<TenantCredentialReferenceOptions>();
        foreach (IConfigurationSection child in configuration.GetSection(sectionName + ":TenantCredentials").GetChildren())
        {
            var reference = new TenantCredentialReferenceOptions
            {
                ClusterId = child["ClusterId"] ?? string.Empty,
                CredentialRef = child["CredentialRef"] ?? string.Empty,
                EnvironmentVariable = child["EnvironmentVariable"] ?? string.Empty,
            };
            string? versionText = child["CredentialVersion"];
            if (string.IsNullOrWhiteSpace(versionText))
            {
                reference.CredentialVersion = 0;
            }
            else if (!long.TryParse(versionText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long version))
            {
                throw new ArgumentException(
                    "Tenant credential reference entries require a cluster, a reference, "
                    + "a positive credential version and a valid environment variable name.");
            }
            else
            {
                reference.CredentialVersion = version;
            }

            if (!IsIgnorableBlankCredential(reference))
            {
                references.Add(reference);
            }
        }

        if (references.Count == 0)
        {
            return null;
        }

        return new EnvironmentTenantCredentialResolver(references, environmentReader);
    }

    public Task<string> ResolveAsync(
        string clusterId,
        string credentialRef,
        long credentialVersion,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(clusterId);
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialRef);

        var key = (clusterId.Trim(), credentialRef.Trim(), credentialVersion);
        if (!_environmentVariableByReference.TryGetValue(key, out string? environmentVariable))
        {
            throw new InvalidOperationException("Tenant credential reference is not configured.");
        }

        string? secret = _environmentReader(environmentVariable);
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException("Tenant credential secret is not available.");
        }

        return Task.FromResult(ValidateConnectionMaterial(secret.Trim()));
    }

    private static void AddValidated(
        Dictionary<(string ClusterId, string CredentialRef, long Version), string> validated,
        string? clusterId,
        string? credentialRef,
        long credentialVersion,
        string? environmentVariable)
    {
        if (string.IsNullOrWhiteSpace(clusterId)
            || string.IsNullOrWhiteSpace(credentialRef)
            || credentialVersion < 1
            || !IsValidEnvironmentVariableName(environmentVariable))
        {
            throw new ArgumentException(
                "Tenant credential reference entries require a cluster, a reference, "
                + "a positive credential version and a valid environment variable name.");
        }

        var key = (clusterId.Trim(), credentialRef.Trim(), credentialVersion);
        string variable = environmentVariable!.Trim();
        if (validated.Values.Any(existing => string.Equals(existing, variable, StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                "Tenant credential references must not share one environment variable.");
        }

        if (!validated.TryAdd(key, variable))
        {
            throw new ArgumentException("Duplicate tenant credential reference entries are not allowed.");
        }
    }

    internal static bool IsValidEnvironmentVariableName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string trimmed = name.Trim();
        if (trimmed.Length != name.Length || trimmed.Length == 0)
        {
            return false;
        }

        if (!char.IsAsciiLetter(trimmed[0]) && trimmed[0] != '_')
        {
            return false;
        }

        return trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    private static string ValidateConnectionMaterial(string secret)
    {
        NpgsqlConnectionStringBuilder settings;
        try
        {
            settings = new NpgsqlConnectionStringBuilder(secret);
        }
        catch (Exception)
        {
            // Parser exceptions may embed the supplied material; never chain them.
            throw new InvalidOperationException(
                "Tenant credential secret is not a valid PostgreSQL connection string.");
        }

        if (string.IsNullOrWhiteSpace(settings.Host)
            || settings.Host.Contains(',', StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(settings.Database)
            || string.IsNullOrWhiteSpace(settings.Username)
            || string.IsNullOrWhiteSpace(settings.Password))
        {
            throw new InvalidOperationException(
                "Tenant credential secret is missing required connection fields.");
        }

        return secret;
    }
}
