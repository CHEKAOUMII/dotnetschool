using Npgsql;
using Pencil2.Contracts;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Wave-10 candidate multi-school composition gate (track 2). <b>Disabled by
/// default:</b> <see cref="Enabled"/> defaults to <c>false</c> and the
/// section (<c>CandidateMultiSchool</c>) is absent from every shipped
/// <c>appsettings.json</c>. When the key is absent or <c>false</c>,
/// <see cref="CandidateMultiSchoolComposition.BuildCandidateHostAsync"/>
/// registers and maps nothing, so the daily single-school composition is
/// unchanged. Enabling is an explicit operator act in a synthetic lab only;
/// it never copies over the daily configuration (see
/// <c>deploy/postgresql/candidate/appsettings.candidate.example.json</c>).
/// </summary>
public sealed class CandidateMultiSchoolOptions
{
    public const string SectionName = "CandidateMultiSchool";

    /// <summary>Master switch for the candidate composition. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Optional minimum client version policy. When unset, the synthetic
    /// multi-school floor (<see cref="Pencil2HttpHeaders.SyntheticTenantVersion"/>)
    /// applies. A configured value must parse and must not lower that floor.
    /// </summary>
    public string? MinClientVersion { get; set; }

    /// <summary>
    /// Secret-free credential references for the entry point to build an
    /// <see cref="EnvironmentTenantCredentialResolver"/> from: each entry
    /// names the environment variable holding one tenant's connection
    /// material. Absent by default; the resolver is null (and candidate
    /// boot fails closed) until an operator configures at least one entry
    /// in the deployment environment. Values never belong in this section.
    /// </summary>
    public List<TenantCredentialReferenceOptions> TenantCredentials { get; set; } = [];
}

/// <summary>
/// One secret-free validation finding. <see cref="Code"/> is stable and safe
/// to log; <see cref="Message"/> never echoes a configured value (no
/// connection material, password, token or registry credential reference,
/// which stays server-side in <c>registry.routing</c> only).
/// </summary>
public sealed record CandidateMultiSchoolValidationIssue(string Code, string Message);

/// <summary>
/// Host-supplied runtime inputs for the candidate composition. These are
/// deliberately NOT configuration-file values: the registry reader connection
/// and the per-school credential resolution belong to the operator's secret
/// store / environment, injected by the composition root that calls
/// <see cref="CandidateMultiSchoolComposition.BuildCandidateHostAsync"/>.
/// <see cref="Credentials"/> is nullable by design so that a missing
/// production <see cref="ITenantCredentialResolver"/> is reported as a
/// validation finding instead of an unhandled null dereference deep inside
/// routing. The entry point supplies the environment-backed resolver
/// (<see cref="EnvironmentTenantCredentialResolver"/>); the separate
/// school-database verified-empty attestation provider for invitations
/// remains a human <c>D08</c>/operator decision and is not done here.
/// </summary>
internal sealed record CandidateMultiSchoolRuntime(
    string RegistryReaderConnection,
    ITenantCredentialResolver? Credentials,
    string StorageRoot);

/// <summary>
/// Candidate multi-school composition builder (wave 10, track 2).
/// Reuse, not duplication: when explicitly enabled the builder validates its
/// inputs and then delegates the actual hosting to the existing
/// <see cref="SyntheticSchoolHost"/> composition (tenant hosting, tenant
/// authentication, academics, resources, health and platform panel),
/// additionally mapping the feature-14 invitation/first-setup routes the
/// synthetic host does not map (wave-9 report P1-4). Those routes stay
/// fail-closed (503) until the coordinator registers a live activation port;
/// mapping them here does not enable creation of anything.
///
/// Safety fences, all checked before anything is registered:
/// <list type="bullet">
/// <item>The synthetic host requires the <c>Testing</c> environment, so
/// this candidate composition can only boot in a synthetic lab. Production
/// boot is the separate opt-in <c>ProductionMultiSchoolComposition</c>
/// (which refuses Testing); lifting the synthetic guard itself is never
/// done by a configuration flip.</item>
/// <item>Registry reader connection presence, credential-resolver presence
/// and storage-root presence are required; values are never logged.</item>
/// <item>The minimum client version must parse and must not undercut the
/// synthetic tenant floor; the tenant-authentication pipeline still rejects
/// missing/outdated versions with 426 before any school connection.</item>
/// <item>Any fallback/default/first/last school selection key anywhere in
/// configuration is rejected: a candidate request with a missing or unknown
/// school code fails closed and never falls back to a first, last-used or
/// legacy single-school database.</item>
/// <item>Inline secrets under the <c>CandidateMultiSchool</c> section are
/// rejected; the file carries policy only, credentials stay in the secret
/// store behind <c>CredentialRef</c> values held in the registry.</item>
/// <item>Boot preflight reads only the registry (routing view readable, no
/// blank credential references, empty registry is valid). It never resolves
/// school credentials, so one broken school cannot block platform boot and
/// <c>/readyz</c> keeps reflecting platform readiness only.</item>
/// </list>
/// <c>Program.cs</c> wires this builder behind the disabled-by-default
/// key; its credential resolver is the environment-backed
/// <see cref="EnvironmentTenantCredentialResolver"/> built from the
/// secret-free <see cref="CandidateMultiSchoolOptions.TenantCredentials"/>
/// references, so a lab boot without configured references fails closed
/// at validation instead of falling back to any school database.
/// </summary>
internal static class CandidateMultiSchoolComposition
{
    internal const string TestingEnvironmentName = "Testing";

    private const string RegistryConnectionMissingCode = "CANDIDATE_REGISTRY_CONNECTION_MISSING";
    private const string CredentialResolverMissingCode = "CANDIDATE_CREDENTIAL_RESOLVER_MISSING";
    private const string StorageRootMissingCode = "CANDIDATE_STORAGE_ROOT_MISSING";
    private const string MinClientVersionInvalidCode = "CANDIDATE_MIN_CLIENT_VERSION_INVALID";
    private const string MinClientVersionTooLowCode = "CANDIDATE_MIN_CLIENT_VERSION_TOO_LOW";
    private const string FallbackSelectionForbiddenCode = "CANDIDATE_FALLBACK_SELECTION_FORBIDDEN";
    private const string InlineSecretForbiddenCode = "CANDIDATE_INLINE_SECRET_FORBIDDEN";
    private const string EnvironmentNotTestingCode = "CANDIDATE_ENVIRONMENT_NOT_TESTING";
    private const string RegistryUnreachableCode = "CANDIDATE_REGISTRY_UNREACHABLE";
    private const string RegistrySchemaMissingCode = "CANDIDATE_REGISTRY_SCHEMA_MISSING";
    private const string RegistryAccessDeniedCode = "CANDIDATE_REGISTRY_ACCESS_DENIED";
    private const string CredentialRefMissingCode = "CANDIDATE_CREDENTIAL_REF_MISSING";

    internal static readonly string[] InlineSecretLeafTokens =
    [
        "password", "secret", "connectionstring", "token", "apikey", "privatekey",
    ];

    /// <summary>True only when <c>CandidateMultiSchool:Enabled</c> is explicitly <c>true</c>.</summary>
    internal static bool IsEnabled(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetValue<bool?>(
            CandidateMultiSchoolOptions.SectionName + ":Enabled") == true;
    }

    /// <summary>Binds the candidate section; absent section yields the disabled defaults.</summary>
    internal static CandidateMultiSchoolOptions GetOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new CandidateMultiSchoolOptions();
        configuration.GetSection(CandidateMultiSchoolOptions.SectionName).Bind(options);
        return options;
    }

    /// <summary>
    /// Secret-free settings validation. A disabled composition validates to
    /// no issues (it registers nothing). An enabled one requires the testing
    /// environment, a registry connection, a credential resolver, a storage
    /// root, a parseable minimum client version at or above the synthetic
    /// floor, no fallback school selection anywhere in configuration, and no
    /// inline secret material under the candidate section.
    /// </summary>
    internal static IReadOnlyList<CandidateMultiSchoolValidationIssue> Validate(
        IConfiguration configuration,
        CandidateMultiSchoolRuntime runtime,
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

        if (!string.Equals(environmentName, TestingEnvironmentName, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                EnvironmentNotTestingCode,
                "Candidate multi-school composition is restricted to the Testing environment in wave 10; "
                + "production enablement requires a coordinator/operator decision (pending D08)."));
        }

        if (string.IsNullOrWhiteSpace(runtime.RegistryReaderConnection))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                RegistryConnectionMissingCode,
                "A registry reader connection must be supplied by the host from its secret store/environment; "
                + "it is never read from configuration files and never logged."));
        }

        if (runtime.Credentials is null)
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                CredentialResolverMissingCode,
                "A tenant credential resolver must be registered by the host; registry CredentialRef values "
                + "cannot be resolved without one."));
        }

        if (string.IsNullOrWhiteSpace(runtime.StorageRoot))
        {
            issues.Add(new CandidateMultiSchoolValidationIssue(
                StorageRootMissingCode,
                "A tenant storage root must be supplied by the host."));
        }

        ValidateMinClientVersion(configuration, issues);
        ValidateNoFallbackSelection(configuration, issues);
        ValidateNoInlineSecrets(configuration, issues);
        return issues;
    }

    /// <summary>
    /// Live registry preflight (enabled compositions only, called by
    /// <see cref="BuildCandidateHostAsync"/>). Reads the registry only: the
    /// routing view must be queryable (the same probe <c>/readyz</c> uses, so
    /// a correctly migrated but EMPTY registry passes) and no tenant row may
    /// carry a blank credential reference. School credentials are never
    /// resolved here. Failures are reported by stable code only; driver
    /// exception text (which may name hosts or databases) is never echoed.
    /// </summary>
    internal static async Task<IReadOnlyList<CandidateMultiSchoolValidationIssue>> ValidateRegistryAsync(
        CandidateMultiSchoolRuntime runtime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        return await ValidateRegistryConnectionAsync(
            runtime.RegistryReaderConnection,
            RegistryConnectionMissingCode,
            RegistryUnreachableCode,
            RegistrySchemaMissingCode,
            RegistryAccessDeniedCode,
            CredentialRefMissingCode, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Shared registry preflight behind <see cref="ValidateRegistryAsync"/>,
    /// also used by the production multi-school composition with its own
    /// stable codes. Reads only the registry routing view (never resolves
    /// school credentials); an empty registry passes.
    /// </summary>
    internal static async Task<IReadOnlyList<CandidateMultiSchoolValidationIssue>> ValidateRegistryConnectionAsync(
        string registryReaderConnection,
        string connectionMissingCode,
        string unreachableCode,
        string schemaMissingCode,
        string accessDeniedCode,
        string credentialRefMissingCode,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(registryReaderConnection))
        {
            return
            [
                new CandidateMultiSchoolValidationIssue(
                    connectionMissingCode,
                    "A registry reader connection must be supplied by the host."),
            ];
        }

        try
        {
            await using var connection = new NpgsqlConnection(registryReaderConnection);
            await connection.OpenAsync(ct).ConfigureAwait(false);

            await using (var probe = connection.CreateCommand())
            {
                probe.CommandText = """
                    SELECT tenant_id, login_code_normalized, status, cluster_id, database_name,
                           credential_ref, credential_version, revision, access_generation, tenant_kind, school_code_normalized
                    FROM registry.routing LIMIT 0
                    """;
                await probe.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            // The reader role is granted the routing view only (never the
            // tenants table), so every preflight read goes through it.
            await using var blankRefs = connection.CreateCommand();
            blankRefs.CommandText =
                "SELECT count(*) FROM registry.routing WHERE credential_ref IS NULL OR btrim(credential_ref) = ''";
            long blank = Convert.ToInt64(
                await blankRefs.ExecuteScalarAsync(ct).ConfigureAwait(false),
                System.Globalization.CultureInfo.InvariantCulture);
            if (blank > 0)
            {
                return
                [
                    new CandidateMultiSchoolValidationIssue(
                        credentialRefMissingCode,
                        string.Create(System.Globalization.CultureInfo.InvariantCulture,
                            $"Registry contains {blank} tenant row(s) without a credential reference.")),
                ];
            }

            return [];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (PostgresException ex) when (string.Equals(ex.SqlState, "42P01", StringComparison.Ordinal))
        {
            return [RegistryIssue(schemaMissingCode, "The registry schema is not applied yet (routing view missing).")];
        }
        catch (PostgresException ex) when (string.Equals(ex.SqlState, "42501", StringComparison.Ordinal))
        {
            return [RegistryIssue(accessDeniedCode, "The registry reader identity cannot read the routing view.")];
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException or ArgumentException)
        {
            return [RegistryIssue(
                unreachableCode,
                "The tenant registry could not be read during multi-school preflight.")];
        }
    }

    /// <summary>
    /// Builds the candidate host when (and only when) the explicit key is
    /// enabled. Disabled/absent key: returns <c>null</c> and registers
    /// nothing. Enabled: validates settings and the live registry first
    /// (throwing <see cref="InvalidOperationException"/> carrying stable
    /// secret-free codes on any finding, before any registration), then
    /// delegates hosting to <see cref="SyntheticSchoolHost.Build"/> and maps
    /// the feature-14 invitation/first-setup routes on top of it.
    /// The caller owns the returned application's lifetime.
    /// </summary>
    internal static async Task<WebApplication?> BuildCandidateHostAsync(
        WebApplicationBuilder builder,
        CandidateMultiSchoolRuntime runtime,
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
                "Candidate multi-school composition validation failed: " + codes);
        }

        // Feature-14 surfaces (same disabled-by-default sections as the
        // single-school entry point). The synthetic host does not register
        // or map them (wave-9 P1-4); registering before its Build() call and
        // mapping after it keeps the routes fail-closed until the
        // coordinator supplies a live activation/destination port.
        builder.Services.Configure<InvitationActivationOptions>(
            builder.Configuration.GetSection(InvitationActivationOptions.SectionName));
        builder.Services.AddInvitationActivationServices();
        builder.Services.Configure<FirstSetupProgressOptions>(
            builder.Configuration.GetSection(FirstSetupProgressOptions.SectionName));
        builder.Services.AddFirstSetupProgressServices();

        // Validation above guarantees a non-null resolver; the synthetic host
        // re-checks the Testing environment as defense in depth.
        WebApplication app = SyntheticSchoolHost.Build(
            builder,
            runtime.RegistryReaderConnection,
            runtime.Credentials!,
            runtime.StorageRoot);
        app.MapInvitationEndpoints();
        app.MapFirstSetupProgressEndpoints();
        return app;
    }

    private static CandidateMultiSchoolValidationIssue RegistryIssue(string code, string message) => new(code, message);

    private static void ValidateMinClientVersion(
        IConfiguration configuration, List<CandidateMultiSchoolValidationIssue> issues)
    {
        CandidateMultiSchoolOptions options = GetOptions(configuration);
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
                $"The configured minimum client version is below the synthetic multi-school floor {Pencil2HttpHeaders.SyntheticTenantVersion}."));
        }
    }

    private static void ValidateNoFallbackSelection(
        IConfiguration configuration, List<CandidateMultiSchoolValidationIssue> issues)
    {
        foreach ((string path, string leaf, string? value, bool hasChildren) in Flatten(configuration))
        {
            if (!IsFallbackSelectionLeaf(leaf) || (string.IsNullOrWhiteSpace(value) && !hasChildren))
            {
                continue;
            }

            issues.Add(new CandidateMultiSchoolValidationIssue(
                FallbackSelectionForbiddenCode,
                $"Configuration key '{path}' selects a fallback/default/first/last school, which the candidate "
                + "composition forbids; the school is chosen only by the per-request login code header."));
        }
    }

    internal static bool IsFallbackSelectionLeaf(string leaf) =>
        leaf.Contains("fallback", StringComparison.OrdinalIgnoreCase)
        || leaf.Contains("firstschool", StringComparison.OrdinalIgnoreCase)
        || leaf.Contains("lastschool", StringComparison.OrdinalIgnoreCase)
        || leaf.Contains("lastused", StringComparison.OrdinalIgnoreCase)
        || string.Equals(leaf, "DefaultSchoolCode", StringComparison.OrdinalIgnoreCase)
        || string.Equals(leaf, "DefaultTenantId", StringComparison.OrdinalIgnoreCase)
        || string.Equals(leaf, "DefaultTenant", StringComparison.OrdinalIgnoreCase)
        || string.Equals(leaf, "DefaultSchool", StringComparison.OrdinalIgnoreCase);

    private static void ValidateNoInlineSecrets(
        IConfiguration configuration, List<CandidateMultiSchoolValidationIssue> issues)
    {
        foreach ((string path, string leaf, string? value, bool hasChildren) in Flatten(configuration))
        {
            if (!path.StartsWith(CandidateMultiSchoolOptions.SectionName + ":", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(value) && !hasChildren)
            {
                continue;
            }

            foreach (string token in InlineSecretLeafTokens)
            {
                if (leaf.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new CandidateMultiSchoolValidationIssue(
                        InlineSecretForbiddenCode,
                        $"Configuration key '{path}' carries inline secret material; the candidate section is "
                        + "policy-only and credentials are resolved from CredentialRef values via the secret store."));
                    break;
                }
            }
        }
    }

    internal static IEnumerable<(string Path, string Leaf, string? Value, bool HasChildren)> Flatten(
        IConfiguration configuration)
    {
        foreach (IConfigurationSection section in configuration.GetChildren())
        {
            foreach (var entry in FlattenSection(section, section.Key))
            {
                yield return entry;
            }
        }
    }

    private static IEnumerable<(string Path, string Leaf, string? Value, bool HasChildren)> FlattenSection(
        IConfigurationSection section, string path)
    {
        var children = section.GetChildren().ToList();
        yield return (path, section.Key, section.Value, children.Count > 0);
        foreach (IConfigurationSection child in children)
        {
            foreach (var entry in FlattenSection(child, path + ":" + child.Key))
            {
                yield return entry;
            }
        }
    }
}
