using System.Globalization;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Options for the production multi-school composition (separately
/// opt-in). <b>Disabled by default:</b> <see cref="Enabled"/> defaults to
/// <c>false</c> and the <c>MultiSchool</c> section is absent from every
/// shipped <c>appsettings.json</c> (this change touches no configuration
/// file). The section carries policy and secret <em>references</em> only:
/// tenant connection material lives in the operator's secret store behind
/// the environment variables named by <see cref="TenantCredentials"/>,
/// and the registry reader connection arrives through the host
/// environment, never a file.
/// </summary>
public sealed class ProductionMultiSchoolOptions
{
    public const string SectionName = "MultiSchool";

    /// <summary>Master switch for the production composition. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Optional minimum client version policy. When unset, the multi-school
    /// floor (<see cref="Pencil2HttpHeaders.SyntheticTenantVersion"/>)
    /// applies. A configured value must parse and must not lower that floor.
    /// </summary>
    public string? MinClientVersion { get; set; }

    /// <summary>
    /// Optional storage-root path. The host environment variable
    /// <c>PENCIL2_MULTISCHOOL_STORAGE_ROOT</c> wins when set; a path is not
    /// secret material, but supplying it through the environment keeps the
    /// deployment host-specific.
    /// </summary>
    public string? StorageRoot { get; set; }

    /// <summary>
    /// Secret-free tenant credential references (cluster, reference,
    /// version, environment variable name). Empty by default: with no
    /// entries the composition fails validation instead of booting a
    /// resolver that could only fail per request — and never falls back
    /// to any single-school database.
    /// </summary>
    public List<TenantCredentialReferenceOptions> TenantCredentials { get; set; } = [];
}

/// <summary>
/// Host-supplied runtime inputs for the production composition, mirroring
/// <see cref="CandidateMultiSchoolRuntime"/>: injected by the composition
/// root from the operator's secret store / environment, never read from
/// configuration files beyond the reference names.
/// </summary>
internal sealed record ProductionMultiSchoolRuntime(
    string RegistryReaderConnection,
    ITenantCredentialResolver? Credentials,
    string StorageRoot);

/// <summary>
/// Production multi-school composition builder. This is the real,
/// separately opt-in server path finding 1 asked for: it boots the same
/// shared tenant host as the synthetic composition
/// (<see cref="TenantSchoolHost"/>) — live registry routing with verified
/// per-tenant destinations, tenant authentication, the full academic /
/// staff / document surface and the tenant-aware staged purge — without
/// the synthetic host's Testing guard, and it refuses the Testing
/// environment itself (synthetic data belongs to the candidate
/// composition there).
///
/// Safety fences, all checked before anything is registered; any finding
/// throws with stable secret-free codes and the entry point never falls
/// through to the single-school composition:
/// <list type="bullet">
/// <item>The environment must not be Testing, and the candidate
/// composition must not be enabled on the same host.</item>
/// <item>A registry reader connection, at least one complete tenant
/// credential reference (built into an
/// <see cref="EnvironmentTenantCredentialResolver"/>), and a fully
/// qualified writable storage root are required; values are never logged.
/// Entirely blank credential slots are ignored so an optional second
/// school can stay unset.</item>
/// <item>Credential references that repeat a triple or share one
/// environment variable are an identity conflict.</item>
/// <item>The minimum client version must parse and must not undercut the
/// multi-school floor. Single-school mode keeps its own lower minimum.</item>
/// <item>Any fallback/default/first/last school selection key anywhere
/// in configuration is rejected; the school is chosen only by the
/// per-request login code. The single-school <c>Database</c> section is
/// not a default school.</item>
/// <item>Inline secrets under the <c>MultiSchool</c> section are
/// rejected; the file carries references only.</item>
/// <item>Office-binding policy, when present, must be internally
/// consistent. Invitations, when enabled, require the activation
/// connection from the host environment.</item>
/// <item>Boot preflight reads only the registry routing view. An empty
/// registry is valid and opens no school. Duplicate identity or a
/// credential triple this host cannot serve stops boot. School
/// credentials are resolved per tenant operation, never at boot.</item>
/// </list>
/// Enabling invitations additionally requires the activation connection
/// from the host environment; without a live activation port the
/// invitation routes stay fail-closed (503) exactly as in the candidate
/// composition. When <c>Invitations:Enabled</c> is explicitly <c>true</c>,
/// the composition wires the tenant-bound verified-emptiness proof
/// provider so first-director creation verifies emptiness inside the
/// activation transaction and refuses any missing/foreign proof.
/// </summary>
internal static class ProductionMultiSchoolComposition
{
    internal const string TestingEnvironmentName = "Testing";

    internal const string RegistryReaderEnvironmentVariable = "PENCIL2_MULTISCHOOL_REGISTRY_READER_CS";
    internal const string StorageRootEnvironmentVariable = "PENCIL2_MULTISCHOOL_STORAGE_ROOT";
    internal const string InvitationActivationEnvironmentVariable = "PENCIL2_MULTISCHOOL_INVITATION_ACTIVATION_CS";

    private const string EnvironmentIsTestingCode = "MULTISCHOOL_ENVIRONMENT_IS_TESTING";
    private const string RegistryConnectionMissingCode = "MULTISCHOOL_REGISTRY_CONNECTION_MISSING";
    private const string CredentialMappingMissingCode = "MULTISCHOOL_CREDENTIAL_MAPPING_MISSING";
    private const string StorageRootMissingCode = "MULTISCHOOL_STORAGE_ROOT_MISSING";
    private const string MinClientVersionInvalidCode = "MULTISCHOOL_MIN_CLIENT_VERSION_INVALID";
    private const string MinClientVersionTooLowCode = "MULTISCHOOL_MIN_CLIENT_VERSION_TOO_LOW";
    private const string FallbackSelectionForbiddenCode = "MULTISCHOOL_FALLBACK_SELECTION_FORBIDDEN";
    private const string InlineSecretForbiddenCode = "MULTISCHOOL_INLINE_SECRET_FORBIDDEN";
    private const string RegistryUnreachableCode = "MULTISCHOOL_REGISTRY_UNREACHABLE";
    private const string RegistrySchemaMissingCode = "MULTISCHOOL_REGISTRY_SCHEMA_MISSING";
    private const string RegistryAccessDeniedCode = "MULTISCHOOL_REGISTRY_ACCESS_DENIED";
    private const string CredentialRefMissingCode = "MULTISCHOOL_CREDENTIAL_REF_MISSING";
    private const string InvitationActivationConnectionMissingCode = "MULTISCHOOL_INVITATION_ACTIVATION_CONNECTION_MISSING";
    private const string CandidateAlsoEnabledCode = "MULTISCHOOL_CANDIDATE_ALSO_ENABLED";
    private const string StorageRootInvalidCode = "MULTISCHOOL_STORAGE_ROOT_INVALID";
    private const string StorageRootUnusableCode = "MULTISCHOOL_STORAGE_ROOT_UNUSABLE";
    private const string CredentialReferenceIncompleteCode = "MULTISCHOOL_CREDENTIAL_REFERENCE_INCOMPLETE";
    private const string CredentialIdentityConflictCode = "MULTISCHOOL_CREDENTIAL_IDENTITY_CONFLICT";
    private const string RegistryIdentityConflictCode = "MULTISCHOOL_REGISTRY_IDENTITY_CONFLICT";
    private const string RegistryCredentialUnmappedCode = "MULTISCHOOL_REGISTRY_CREDENTIAL_UNMAPPED";
    private const string OfficeBindingIncompleteCode = "MULTISCHOOL_OFFICE_BINDING_INCOMPLETE";
    private const string OfficeBindingConflictCode = "MULTISCHOOL_OFFICE_BINDING_CONFLICT";
    private const string InvitationConfigurationInvalidCode = "MULTISCHOOL_INVITATION_CONFIGURATION_INVALID";

    /// <summary>True only when <c>MultiSchool:Enabled</c> is explicitly <c>true</c>.</summary>
    internal static bool IsEnabled(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetValue<bool?>(
            ProductionMultiSchoolOptions.SectionName + ":Enabled") == true;
    }

    /// <summary>Binds the production section; absent section yields the disabled defaults.</summary>
    internal static ProductionMultiSchoolOptions GetOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new ProductionMultiSchoolOptions();
        configuration.GetSection(ProductionMultiSchoolOptions.SectionName).Bind(options);
        return options;
    }

    /// <summary>
    /// Builds the runtime inputs for the entry point from the host
    /// environment: the registry reader connection and storage root from
    /// their environment variables (storage root falls back to the
    /// policy path in configuration), and the credential resolver from
    /// the secret-free references in configuration. Missing environment
    /// values surface as empty strings / a null resolver so
    /// <see cref="Validate"/> reports them by stable code. Malformed
    /// reference entries also become a null resolver here; <see cref="Validate"/>
    /// reports the incomplete or conflicting reference without echoing it.
    /// Nothing here logs a secret.
    /// </summary>
    internal static ProductionMultiSchoolRuntime CreateRuntime(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        string registryReaderConnection =
            Environment.GetEnvironmentVariable(RegistryReaderEnvironmentVariable) ?? string.Empty;
        ProductionMultiSchoolOptions options = GetOptions(configuration);
        string storageRoot =
            Environment.GetEnvironmentVariable(StorageRootEnvironmentVariable)
            ?? options.StorageRoot
            ?? string.Empty;
        ITenantCredentialResolver? credentials;
        try
        {
            credentials = EnvironmentTenantCredentialResolver.Create(
                configuration, ProductionMultiSchoolOptions.SectionName);
        }
        catch (ArgumentException)
        {
            // Validate reports a stable code. The exception text stays unused
            // so a badly formed reference cannot surface a secret or a name.
            credentials = null;
        }

        return new ProductionMultiSchoolRuntime(registryReaderConnection, credentials, storageRoot);
    }

    /// <summary>
    /// Secret-free settings validation. A disabled composition validates
    /// to no issues (it registers nothing). An enabled one requires a
    /// non-Testing environment, a registry connection, a credential
    /// resolver built from configured references, a storage root, a
    /// parseable minimum client version at or above the multi-school
    /// floor, no fallback school selection anywhere in configuration,
    /// and no inline secret material under the production section.
    /// </summary>
    internal static IReadOnlyList<CandidateMultiSchoolValidationIssue> Validate(
        IConfiguration configuration,
        ProductionMultiSchoolRuntime runtime,
        string environmentName)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(environmentName);

        if (!IsEnabled(configuration))
        {
            return [];
        }

        var issues = new List<CandidateMultiSchoolValidationIssue>();

        if (string.Equals(environmentName, TestingEnvironmentName, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                EnvironmentIsTestingCode,
                "Production multi-school composition refuses the Testing environment; "
                + "use the candidate/synthetic composition for synthetic labs."));
        }

        if (CandidateMultiSchoolComposition.IsEnabled(configuration))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                CandidateAlsoEnabledCode,
                "Candidate multi-school composition must stay disabled when the production composition is enabled."));
        }

        if (string.IsNullOrWhiteSpace(runtime.RegistryReaderConnection))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                RegistryConnectionMissingCode,
                "A registry reader connection must be supplied by the host from its secret store/environment; "
                + "it is never read from configuration files and never logged."));
        }

        ValidateCredentialReferences(configuration, runtime, issues);
        ValidateStorageRoot(runtime.StorageRoot, issues);
        ValidateMinClientVersion(configuration, issues);
        ValidateNoFallbackSelection(configuration, issues);
        ValidateNoInlineSecrets(configuration, issues);
        ValidateOfficeBinding(configuration, issues);
        ValidateInvitations(configuration, issues);
        return issues;
    }

    /// <summary>
    /// Live registry preflight (enabled compositions only). Shares the
    /// candidate preflight: routing view readable, no blank credential
    /// references, empty registry valid, school credentials never
    /// resolved here.
    /// </summary>
    internal static async Task<IReadOnlyList<CandidateMultiSchoolValidationIssue>> ValidateRegistryAsync(
        ProductionMultiSchoolRuntime runtime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        IReadOnlyList<CandidateMultiSchoolValidationIssue> probe =
            await CandidateMultiSchoolComposition.ValidateRegistryConnectionAsync(
                runtime.RegistryReaderConnection,
                RegistryConnectionMissingCode,
                RegistryUnreachableCode,
                RegistrySchemaMissingCode,
                RegistryAccessDeniedCode,
                CredentialRefMissingCode, ct).ConfigureAwait(false);
        if (probe.Count > 0 || string.IsNullOrWhiteSpace(runtime.RegistryReaderConnection))
        {
            return probe;
        }

        var issues = new List<CandidateMultiSchoolValidationIssue>(probe);
        issues.AddRange(await ValidateRegistryIdentityAsync(runtime, ct).ConfigureAwait(false));
        return issues;
    }

    /// <summary>
    /// Builds the production tenant host when (and only when) the
    /// explicit key is enabled. Disabled/absent key: returns <c>null</c>
    /// and registers nothing. Enabled: validates settings and the live
    /// registry first (throwing <see cref="InvalidOperationException"/>
    /// carrying stable secret-free codes on any finding, before any
    /// registration), then builds the shared tenant host and maps the
    /// feature-14 invitation/first-setup routes on top of it. The caller
    /// owns the returned application's lifetime and must never fall back
    /// to the single-school composition when this throws.
    /// </summary>
    internal static async Task<WebApplication?> BuildProductionHostAsync(
        WebApplicationBuilder builder,
        ProductionMultiSchoolRuntime runtime,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(runtime);

        if (!IsEnabled(builder.Configuration))
        {
            return null;
        }

        var issues = new List<CandidateMultiSchoolValidationIssue>(
            Validate(builder.Configuration, runtime, builder.Environment.EnvironmentName));
        issues.AddRange(await ValidateRegistryAsync(runtime, ct).ConfigureAwait(false));
        if (issues.Count > 0)
        {
            string codes = string.Join(", ",
                issues.Select(issue => issue.Code).Distinct(StringComparer.Ordinal));
            throw new InvalidOperationException(
                "Production multi-school composition validation failed: " + codes);
        }

        string? activationCs = null;
        if (builder.Configuration.GetValue<bool>("Invitations:Enabled"))
        {
            activationCs = Environment.GetEnvironmentVariable(InvitationActivationEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(activationCs))
            {
                throw new InvalidOperationException(
                    "Production multi-school composition validation failed: "
                    + InvitationActivationConnectionMissingCode);
            }
        }

        // Feature-14 surfaces (same disabled-by-default sections as the
        // single-school entry point). Registering before the host build
        // and mapping after it keeps the routes fail-closed (503) until
        // a live activation port is supplied; enabling invitations
        // requires the activation connection from the host environment and
        // wires the tenant-bound verified-emptiness proof provider.
        builder.Services.Configure<InvitationActivationOptions>(
            builder.Configuration.GetSection(InvitationActivationOptions.SectionName));
        builder.Services.AddInvitationActivationServices();
        builder.Services.Configure<FirstSetupProgressOptions>(
            builder.Configuration.GetSection(FirstSetupProgressOptions.SectionName));
        builder.Services.AddFirstSetupProgressServices();
        if (activationCs is not null)
        {
            builder.Services.AddLiveInvitationActivationPortWithVerifiedEmptiness(activationCs);
        }

        // Validation above guarantees a non-null resolver.
        return BuildHost(builder, runtime);
    }

    /// <summary>
    /// Builds the shared tenant host for an already-validated runtime.
    /// Internal seam for the entry point (via
    /// <see cref="BuildProductionHostAsync"/>) and for host-parity tests;
    /// production callers must validate first.
    /// </summary>
    internal static WebApplication BuildHost(WebApplicationBuilder builder, ProductionMultiSchoolRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(runtime.Credentials);

        WebApplication app = TenantSchoolHost.Build(
            builder,
            runtime.RegistryReaderConnection,
            runtime.Credentials,
            runtime.StorageRoot);
        app.MapInvitationEndpoints();
        app.MapFirstSetupProgressEndpoints();
        return app;
    }

    private static void ValidateMinClientVersion(
        IConfiguration configuration, List<CandidateMultiSchoolValidationIssue> issues)
    {
        ProductionMultiSchoolOptions options = GetOptions(configuration);
        string? configured = !string.IsNullOrWhiteSpace(options.MinClientVersion)
            ? options.MinClientVersion
            : configuration["Server:MinClientVersion"];
        if (string.IsNullOrWhiteSpace(configured))
        {
            return;
        }

        if (!Version.TryParse(configured, out Version? parsed) || parsed is null)
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                MinClientVersionInvalidCode,
                "The configured minimum client version is not a valid version."));
            return;
        }

        Version floor = Version.Parse(Pencil2HttpHeaders.SyntheticTenantVersion);
        if (parsed < floor)
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                MinClientVersionTooLowCode,
                $"The configured minimum client version is below the multi-school floor {Pencil2HttpHeaders.SyntheticTenantVersion}."));
        }
    }

    private static void ValidateNoFallbackSelection(
        IConfiguration configuration, List<CandidateMultiSchoolValidationIssue> issues)
    {
        foreach ((string path, string leaf, string? value, bool hasChildren) in
                 CandidateMultiSchoolComposition.Flatten(configuration))
        {
            if (!CandidateMultiSchoolComposition.IsFallbackSelectionLeaf(leaf)
                || (string.IsNullOrWhiteSpace(value) && !hasChildren))
            {
                continue;
            }

            issues.Add(new CandidateMultiSchoolValidationIssue(
                FallbackSelectionForbiddenCode,
                $"Configuration key '{path}' selects a fallback/default/first/last school, which the production "
                + "composition forbids; the school is chosen only by the per-request login code header."));
        }
    }

    private static void ValidateNoInlineSecrets(
        IConfiguration configuration, List<CandidateMultiSchoolValidationIssue> issues)
    {
        foreach ((string path, string leaf, string? value, bool hasChildren) in
                 CandidateMultiSchoolComposition.Flatten(configuration))
        {
            if (!path.StartsWith(ProductionMultiSchoolOptions.SectionName + ":", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(value) && !hasChildren)
            {
                continue;
            }

            foreach (string token in CandidateMultiSchoolComposition.InlineSecretLeafTokens)
            {
                if (leaf.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new CandidateMultiSchoolValidationIssue(
                        InlineSecretForbiddenCode,
                        $"Configuration key '{path}' carries inline secret material; the production section is "
                        + "policy-and-references only and credentials are resolved from environment variables "
                        + "named by TenantCredentials entries."));
                    break;
                }
            }
        }
    }

    /// <summary>
    /// One routing-view row used only for boot-time identity checks.
    /// Values are never copied into validation messages.
    /// </summary>
    internal readonly record struct RegistryRoutingFact(
        string TenantId,
        string LoginCode,
        string ClusterId,
        string DatabaseName,
        string CredentialRef,
        long CredentialVersion,
        string? SchoolCode);

    /// <summary>
    /// Classifies registry rows without selecting a school. An empty list is
    /// valid. Duplicate identity, one credential triple aimed at two databases,
    /// or a triple this host's environment resolver cannot serve are conflicts.
    /// Resolvers other than <see cref="EnvironmentTenantCredentialResolver"/>
    /// are not coverage-checked here.
    /// </summary>
    internal static IReadOnlyList<CandidateMultiSchoolValidationIssue> ClassifyRegistryIdentity(
        IReadOnlyList<RegistryRoutingFact> rows,
        ITenantCredentialResolver? credentials)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var issues = new List<CandidateMultiSchoolValidationIssue>();
        if (HasDuplicate(rows, static row => row.TenantId)
            || HasDuplicate(rows, static row => row.LoginCode)
            || HasDuplicate(rows, static row => row.ClusterId + "\n" + row.DatabaseName)
            || HasDuplicate(
                rows.Where(static row => !string.IsNullOrWhiteSpace(row.SchoolCode)),
                static row => row.SchoolCode!)
            || SharesCredentialAcrossDatabases(rows))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                RegistryIdentityConflictCode,
                "Registry routing rows conflict on tenant identity or destination. No default school is selected."));
        }

        if (credentials is EnvironmentTenantCredentialResolver catalog
            && rows.Any(row => !string.IsNullOrWhiteSpace(row.CredentialRef)
                && !catalog.ContainsReference(row.ClusterId, row.CredentialRef, row.CredentialVersion)))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                RegistryCredentialUnmappedCode,
                "A registry routing row names a credential triple that this host has not configured. "
                + "No default school is selected."));
        }

        return issues;
    }

    private static async Task<IReadOnlyList<CandidateMultiSchoolValidationIssue>> ValidateRegistryIdentityAsync(
        ProductionMultiSchoolRuntime runtime, CancellationToken ct)
    {
        try
        {
            await using var connection = new NpgsqlConnection(runtime.RegistryReaderConnection);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT tenant_id::text, login_code_normalized, cluster_id, database_name,
                       credential_ref, credential_version, school_code_normalized
                FROM registry.routing
                """;
            var rows = new List<RegistryRoutingFact>();
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(new RegistryRoutingFact(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                    reader.GetInt64(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6)));
            }

            return ClassifyRegistryIdentity(rows, runtime.Credentials);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (PostgresException ex) when (string.Equals(ex.SqlState, "42P01", StringComparison.Ordinal))
        {
            return [new CandidateMultiSchoolValidationIssue(
                RegistrySchemaMissingCode,
                "The registry schema is not applied yet (routing view missing).")];
        }
        catch (PostgresException ex) when (string.Equals(ex.SqlState, "42501", StringComparison.Ordinal))
        {
            return [new CandidateMultiSchoolValidationIssue(
                RegistryAccessDeniedCode,
                "The registry reader identity cannot read the routing view.")];
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException or InvalidCastException)
        {
            return [new CandidateMultiSchoolValidationIssue(
                RegistryUnreachableCode,
                "The tenant registry could not be read during multi-school preflight.")];
        }
    }

    private static bool HasDuplicate<T>(
        IEnumerable<RegistryRoutingFact> rows, Func<RegistryRoutingFact, T> key)
        where T : notnull
    {
        var seen = new HashSet<T>();
        foreach (RegistryRoutingFact row in rows)
        {
            if (!seen.Add(key(row)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SharesCredentialAcrossDatabases(IReadOnlyList<RegistryRoutingFact> rows) =>
        rows.Where(static row => !string.IsNullOrWhiteSpace(row.CredentialRef))
            .GroupBy(static row => (row.ClusterId, row.CredentialRef, row.CredentialVersion))
            .Any(static group => group.Select(static row => row.DatabaseName)
                .Distinct(StringComparer.Ordinal)
                .Skip(1)
                .Any());

    private static void ValidateCredentialReferences(
        IConfiguration configuration,
        ProductionMultiSchoolRuntime runtime,
        List<CandidateMultiSchoolValidationIssue> issues)
    {
        List<TenantCredentialReferenceOptions> present = ReadCredentialReferences(configuration)
            .Where(static reference => !EnvironmentTenantCredentialResolver.IsIgnorableBlankCredential(reference))
            .ToList();
        if (present.Count == 0)
        {
            if (runtime.Credentials is null)
            {
                issues.Add(new CandidateMultiSchoolValidationIssue(
                    CredentialMappingMissingCode,
                    "At least one tenant credential reference must be configured under "
                    + "MultiSchool:TenantCredentials, naming the environment variable that holds each "
                    + "tenant's connection material in the secret store."));
            }

            return;
        }

        bool incomplete = present.Exists(IsIncompleteCredential);
        bool conflict = HasCredentialConflict(present);
        if (incomplete)
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                CredentialReferenceIncompleteCode,
                "A tenant credential reference is missing its cluster, reference, positive version, "
                + "or environment variable name."));
        }

        if (conflict)
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                CredentialIdentityConflictCode,
                "Tenant credential references conflict. Each school needs its own reference and environment variable. "
                + "No default school is selected."));
        }

        if (runtime.Credentials is null && !incomplete && !conflict)
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                CredentialReferenceIncompleteCode,
                "Tenant credential references could not be built. No default school is selected."));
        }
    }

    private static List<TenantCredentialReferenceOptions> ReadCredentialReferences(IConfiguration configuration)
    {
        var references = new List<TenantCredentialReferenceOptions>();
        foreach (IConfigurationSection child in configuration
                     .GetSection(ProductionMultiSchoolOptions.SectionName + ":TenantCredentials")
                     .GetChildren())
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
                reference.CredentialVersion = -1;
            }
            else
            {
                reference.CredentialVersion = version;
            }

            references.Add(reference);
        }

        return references;
    }

    private static bool IsIncompleteCredential(TenantCredentialReferenceOptions reference) =>
        string.IsNullOrWhiteSpace(reference.ClusterId)
        || string.IsNullOrWhiteSpace(reference.CredentialRef)
        || reference.CredentialVersion < 1
        || !EnvironmentTenantCredentialResolver.IsValidEnvironmentVariableName(reference.EnvironmentVariable);

    private static bool HasCredentialConflict(List<TenantCredentialReferenceOptions> present)
    {
        var triples = new HashSet<(string Cluster, string Reference, long Version)>();
        var variables = new HashSet<string>(StringComparer.Ordinal);
        foreach (TenantCredentialReferenceOptions reference in present)
        {
            if (IsIncompleteCredential(reference))
            {
                continue;
            }

            var triple = (reference.ClusterId.Trim(), reference.CredentialRef.Trim(), reference.CredentialVersion);
            if (!triples.Add(triple)
                || !variables.Add(reference.EnvironmentVariable.Trim()))
            {
                return true;
            }
        }

        return false;
    }

    private static void ValidateStorageRoot(
        string storageRoot, List<CandidateMultiSchoolValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(storageRoot))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                StorageRootMissingCode,
                "A tenant storage root must be supplied by the host."));
            return;
        }

        if (!Path.IsPathFullyQualified(storageRoot))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                StorageRootInvalidCode,
                "The tenant storage root must be a fully qualified path."));
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(storageRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                StorageRootInvalidCode,
                "The tenant storage root must be a fully qualified path."));
            return;
        }

        if (File.Exists(full) || !Directory.Exists(full))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                StorageRootUnusableCode,
                "The tenant storage root must be an existing directory the host can write."));
            return;
        }

        string probe = Path.Combine(full, ".pencil2-storage-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                StorageRootUnusableCode,
                "The tenant storage root must be an existing directory the host can write."));
            try
            {
                if (File.Exists(probe))
                {
                    File.Delete(probe);
                }
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // The unusable-root finding already stops boot.
            }
        }
    }

    private static void ValidateOfficeBinding(
        IConfiguration configuration, List<CandidateMultiSchoolValidationIssue> issues)
    {
        if (!TryReadOptionalBool(configuration, OfficeBindingOptions.SectionName + ":RequireOfficeBinding", out bool? sectionRequire))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                OfficeBindingIncompleteCode,
                "OfficeBindings:RequireOfficeBinding must be true or false when it is set."));
        }

        if (!TryReadOptionalBool(configuration, OfficeBindingOptions.TenancyRequireKey, out bool? tenancyRequire))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                OfficeBindingIncompleteCode,
                "Tenancy:RequireOfficeBinding must be true or false when it is set."));
        }

        if (sectionRequire is bool left && tenancyRequire is bool right && left != right)
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                OfficeBindingConflictCode,
                "OfficeBindings:RequireOfficeBinding and Tenancy:RequireOfficeBinding disagree."));
        }

        if (!TryReadOptionalInt(
                configuration,
                OfficeBindingOptions.SectionName + ":DefaultEnrollmentLifetimeHours",
                out int? hours)
            || (hours is int hour && (hour < 1 || hour > 168)))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                OfficeBindingIncompleteCode,
                "Office binding enrollment lifetime must be a whole number of hours from 1 to 168 when it is set."));
        }

        if (!TryReadOptionalInt(
                configuration,
                OfficeBindingOptions.SectionName + ":MaxActiveBindingsPerSchool",
                out int? maximum)
            || (maximum is int activeMaximum && (activeMaximum < 1 || activeMaximum > 2000)))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                OfficeBindingIncompleteCode,
                "Office binding maximum must be a whole number from 1 to 2000 when it is set."));
        }
    }

    private static void ValidateInvitations(
        IConfiguration configuration, List<CandidateMultiSchoolValidationIssue> issues)
    {
        if (!TryReadOptionalBool(
                configuration, InvitationActivationOptions.SectionName + ":Enabled", out bool? enabled))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                InvitationConfigurationInvalidCode,
                "Invitations:Enabled must be true or false when it is set."));
            return;
        }

        if (enabled != true)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(InvitationActivationEnvironmentVariable)))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                InvitationActivationConnectionMissingCode,
                "Enabling invitations requires the activation connection from the host environment. "
                + "The value is never read from configuration files and never logged."));
        }
    }

    private static bool TryReadOptionalBool(IConfiguration configuration, string key, out bool? value)
    {
        value = null;
        string? text = configuration[key];
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!bool.TryParse(text, out bool parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryReadOptionalInt(IConfiguration configuration, string key, out int? value)
    {
        value = null;
        string? text = configuration[key];
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }
}
