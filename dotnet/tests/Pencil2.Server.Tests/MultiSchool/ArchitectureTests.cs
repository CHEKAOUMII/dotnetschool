using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Architecture guards for wave-2 batches 02-04 (spec 2.3): school-database
/// connection creation stays confined to approved factories/tools, endpoint
/// handlers never open raw PostgreSQL connections, tenant factories resolve
/// the operation scope before building contexts, the tenant path carries no
/// shared mutable static school state, and the registry provisioning contract
/// used by <see cref="MultiSchoolFixture"/> stays intact. Every approved
/// exception records an owning role, a reason and a review point; stale
/// exceptions fail the test so the lists cannot silently rot.
/// </summary>
public sealed class ArchitectureTests
{
    // Wave-11 (agent-8 F7): the original "before batch 05" wording is
    // time-expired for the wave-9/10 sites added later; keep the single
    // hard deadline and let owners record real per-site review dates
    // when they next touch each exception.
    private const string ReviewPoint = "reviewed exception; re-review no later than 2027-03-31";

    private static readonly string RepoRootPath = FindRepoRoot();

    private static readonly string[] ConnectionCreationPatterns =
    [
        @"new\s+NpgsqlConnection\s*\(",
        @"new\s+Npgsql(?:Slim)?DataSourceBuilder\s*\(",
        @"NpgsqlConnection\s+\w+\s*=\s*new\s*\(",
        @"NpgsqlDataSource\s*\.\s*Create\s*\(",
        @"\.UseNpgsql\s*\(",
        @"new\s+(?:Pencil2DbContext|ServerOperationalDbContext)\s*\(",
        @"DbContextOptionsBuilder\s*<\s*(?:Pencil2DbContext|ServerOperationalDbContext)\s*>",
        @"CreatePostgreSql\s*\(",
    ];

    private static readonly string[] EndpointForbiddenPatterns =
    [
        @"new\s+NpgsqlConnection\s*\(",
        @"\.GetDbConnection\s*\(",
        @"\.CreateCommand\s*\(",
        @"NpgsqlDataSource\s*\.\s*Create\s*\(",
        @"\.UseNpgsql\s*\(",
        @"new\s+(?:Pencil2DbContext|ServerOperationalDbContext)\s*\(",
    ];

    private static readonly string[] StaticAccessPrefixes =
    [
        "private static",
        "internal static",
        "public static",
        "protected static",
    ];

    /// <summary>Approved school/registry connection-creation sites: path -> owner; reason; review point.</summary>
    private static readonly IReadOnlyDictionary<string, string> ApprovedConnectionCreationSites =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dotnet/src/Pencil2.Migrator/Schools/SchoolProductionProvisionService.cs"] =
                $"owner: provisioning; reason: offline operator tool connecting to registry, maintenance and explicitly provisioned databases; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/ProductionMultiSchoolComposition.cs"] =
                $"owner: hosting; reason: startup registry reader verifies routing identities before serving requests; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContextFactory.cs"] =
                $"owner: data layer; reason: single-school factory seam; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Infrastructure/Data/TenantPencil2DbContextFactory.cs"] =
                $"owner: data layer; reason: tenant factory bound to the active operation scope; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Infrastructure/Data/ServiceCollectionExtensions.cs"] =
                $"owner: data layer; reason: composition root selecting the single-school factory; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Infrastructure/Migrations/Pencil2DesignTimeDbContextFactory.cs"] =
                $"owner: data layer; reason: EF design-time tooling only, never deployed; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Infrastructure.PostgreSql/PostgreSqlDesignTimeDbContextFactory.cs"] =
                $"owner: data layer; reason: EF design-time tooling only, never deployed; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Migrator/PostgresSchemaApplicator.cs"] =
                $"owner: migration tooling; reason: explicit operator-run schema application; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Migrator/Schools/SchoolConnections.cs"] =
                $"owner: migration tooling; reason: dedicated non-pooled registry, school and maintenance sessions for offline provisioning; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Migrator/Program.cs"] =
                $"owner: migration tooling; reason: operator CLI connection; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Migrator/SqliteToPostgresMigrator.cs"] =
                $"owner: migration tooling; reason: isolated migration target; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Migrator/AccountPreflight.cs"] =
                $"owner: migration tooling; reason: operator preflight; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Migrator/SchemaTopologicalOrder.cs"] =
                $"owner: migration tooling; reason: offline EF model construction without a live connection; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Persistence/ServerOperationalServiceExtensions.cs"] =
                $"owner: server persistence; reason: operational-context factory for the configured school; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Persistence/TenantServerOperationalDbContextFactory.cs"] =
                $"owner: server persistence; reason: tenant operational factory bound to the active operation scope; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Monitoring/History/PostgreSqlMonitoringHistoryStore.cs"] =
                $"owner: monitoring; reason: dedicated monitoring-history store connection; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Routing/TenantRouter.cs"] =
                $"owner: tenancy routing; reason: per-operation tenant data source created from the verified destination; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/TenantHosting.cs"] =
                $"owner: tenancy hosting; reason: registry routing data source for the composition root; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/DirectorLicensing/DirectorLicenseHost.cs"] =
                $"owner: director licensing; reason: startup registers separate registry data sources for identity, owner, entitlement reads and reports from required host settings; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/DirectorLicensing/LifecycleWorker/DirectorLifecycleComposition.cs"] =
                $"owner: director lifecycle; reason: offline worker uses its configured registry and checks the routed database name and school identity before caching a tenant source; review by: {ReviewPoint}",
            // Wave-10 coordinator additions (reviewed 2026-12-14): each site
            // creates connections only from operator/coordinator-supplied
            // registry or destination material at a composition seam, never
            // from client input and never as a school-state fallback.
            ["dotnet/src/Pencil2.Migrator/Schools/Invitations/RegistryInvitationStore.cs"] =
                $"owner: migration tooling; reason: offline operator invitation registry store; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/CandidateMultiSchoolComposition.cs"] =
                $"owner: tenancy hosting; reason: candidate boot preflight reads only the registry routing view via the operator-supplied reader connection, only when explicitly enabled; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationActivationPortAdapter.cs"] =
                $"owner: invitations; reason: live activation port writes the first directeur through the verified destination connection; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationActivationServiceCollectionExtensions.cs"] =
                $"owner: invitations; reason: composition of the activation port over the registry activation data source; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Support/DurableSupportAccessAuditSink.cs"] =
                $"owner: support; reason: durable INSERT-only support audit sink over the coordinator-supplied appender credential; review by: {ReviewPoint}",
        };

    private static readonly IReadOnlyDictionary<string, string> CredentialLiteralAllowlist =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dotnet/src/Pencil2.Infrastructure.PostgreSql/PostgreSqlDesignTimeDbContextFactory.cs"] =
                $"owner: data layer; reason: localhost design-time default, never deployed; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Migrator/SchemaTopologicalOrder.cs"] =
                $"owner: migration tooling; reason: offline model-building placeholder, never connected; review by: {ReviewPoint}",
        };

    /// <summary>Justified shared-static exceptions on the tenant path: path:field -> owner; reason; review point.</summary>
    private static readonly IReadOnlyDictionary<string, string> JustifiedStaticExceptions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dotnet/src/Pencil2.Server/Tenancy/Routing/TenantRouter.cs:ExpectedPostgreSqlMigrationIds"] =
                $"owner: tenancy routing; reason: process-wide EF migration catalogue, identical for every tenant and never mutated after load; review by: {ReviewPoint}",
            // Wave-10 coordinator review (2026-12-14): every entry below is a
            // process-wide constant, catalogue, immutable delegate or computed
            // get-only property. None carries per-school or per-request state;
            // any mutable collection here is built once at type init and only
            // read afterwards on production paths.
            ["dotnet/src/Pencil2.Server/Tenancy/CandidateMultiSchoolComposition.cs:InlineSecretLeafTokens"] =
                $"owner: tenancy hosting; reason: fixed token catalogue for inline-secret detection, read-only; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressContracts.cs:All"] =
                $"owner: invitations; reason: fixed first-setup step catalogue, built once and only read; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressStore.cs:None"] =
                $"owner: invitations; reason: computed expected-revision factory, no backing state; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressStore.cs:Star"] =
                $"owner: invitations; reason: computed expected-revision factory, no backing state; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/FirstSetupProgressStore.cs:WebJson"] =
                $"owner: invitations; reason: shared immutable JsonSerializerOptions instance; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationActivationPortAdapter.cs:ExpectedPostgreSqlMigrationIds"] =
                $"owner: invitations; reason: process-wide EF migration catalogue, identical for every tenant and never mutated after load; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Routing/TenantRouter.cs:LogSubscriptionDenied"] =
                $"owner: tenancy routing; reason: LoggerMessage delegate, immutable and thread-safe by design; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/ExportPackageManifestIsolated.cs:CanonicalJsonOptions"] =
                $"owner: subscriptions; reason: shared immutable JsonSerializerOptions instance; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformDualControlService.cs:DefaultAssertionMaxAge"] =
                $"owner: subscriptions; reason: fixed TimeSpan default, value type; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorMfa.cs:DummySalt"] =
                $"owner: subscriptions; reason: fixed all-zero PBKDF2 dummy salt for timing equalization, never written; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorMfa.cs:DummyHash"] =
                $"owner: subscriptions; reason: fixed all-zero PBKDF2 dummy hash for timing equalization, never written; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/PlatformOperatorMfa.cs:Dummy"] =
                $"owner: subscriptions; reason: fixed dummy auth state for unknown-operator timing equalization, never mutated on production paths; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionExportDelivery.cs:PathComparison"] =
                $"owner: subscriptions; reason: fixed StringComparison value, enum; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionLedger.cs:ForbiddenMarkers"] =
                $"owner: subscriptions; reason: fixed sensitive-marker catalogue, read-only; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionLedgerExport.cs:JsonOptions"] =
                $"owner: subscriptions; reason: shared immutable JsonSerializerOptions instance; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionSchedulingExtensions.cs:LogTickFailure"] =
                $"owner: subscriptions; reason: LoggerMessage delegate, immutable and thread-safe by design; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs:W"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-path inventory catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs:P"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-path inventory catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs:S"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-path inventory catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs:R"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-path inventory catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs:A"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-path inventory catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs:U"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-path inventory catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationEmptinessProof.cs:MaxProofAge"] =
                $"owner: invitations; reason: fixed proof lifetime, immutable TimeSpan; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationEmptinessProof.cs:MaxClockSkew"] =
                $"owner: invitations; reason: fixed clock tolerance, immutable TimeSpan; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Invitations/InvitationEmptinessProof.cs:ProcessDefault"] =
                $"owner: invitations; reason: process signing authority holds a random key and clock, no school records; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/OfficeBindingStore.cs:JsonOptions"] =
                $"owner: office binding; reason: fixed web serializer settings, no request data; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs:Entries"] =
                $"owner: subscriptions; reason: get-only write-path inventory property (Entries), fixed catalogue built at type init and only read; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWriteGate.cs:WriteGatedEntries"] =
                $"owner: subscriptions; reason: computed get-only view over the fixed inventory, no backing state; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:W"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-route rule catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:P"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-route rule catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:S"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-route rule catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:Rq"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-route rule catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:A"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-route rule catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:U"] =
                $"owner: subscriptions; reason: enum shorthand constant for the write-route rule catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:ExplicitExclusions"] =
                $"owner: subscriptions; reason: fixed write-route exclusion catalogue; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:Rules"] =
                $"owner: subscriptions; reason: get-only write-route rule property (Rules), fixed catalogue built at type init and only read; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Subscriptions/SubscriptionWritePolicy.cs:WriteGatedRules"] =
                $"owner: subscriptions; reason: computed get-only view over the fixed rule catalogue, no backing state; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/Support/TenantRoutingFailureMasking.cs:GenericUnauthenticated"] =
                $"owner: support; reason: get-only fixed generic-unauthenticated response property, constructs a fresh value per access; review by: {ReviewPoint}",
        };

    /// <summary>Per-flow scope mechanics (not shared school state).</summary>
    private static readonly IReadOnlyDictionary<string, string> ScopeMechanismFields =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dotnet/src/Pencil2.Server/Tenancy/OfficeBindingSessionPinning.cs:CurrentScope"] =
                $"owner: office binding; reason: AsyncLocal request slot restored on scope disposal; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Server/Tenancy/OfficeBindingSessionPinning.cs:Current"] =
                $"owner: office binding; reason: read-only view of the current async flow's binding; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Infrastructure/Data/TenantOperationScope.cs:s_current"] =
                $"owner: data layer; reason: AsyncLocal per-operation scope slot; review by: {ReviewPoint}",
            ["dotnet/src/Pencil2.Infrastructure/Data/TenantOperationScope.cs:s_contextStamps"] =
                $"owner: data layer; reason: ConditionalWeakTable binding contexts to their creating operation; review by: {ReviewPoint}",
        };

    [Fact]
    public void SchoolConnectionCreationIsConfinedToApprovedFactoriesAndTools()
    {
        List<string> files = SourceFiles("dotnet/src");
        Assert.True(files.Count > 100, $"Architecture scan is unexpectedly vacuous: only {files.Count} source files.");

        var offenders = new List<string>();
        var matchedApproved = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in files)
        {
            string relative = Relative(file);
            string content = File.ReadAllText(file);
            bool matches = ConnectionCreationPatterns.Any(pattern =>
                Regex.IsMatch(content, pattern, RegexOptions.CultureInvariant));
            if (!matches)
            {
                continue;
            }

            if (ApprovedConnectionCreationSites.ContainsKey(relative))
            {
                matchedApproved.Add(relative);
            }
            else
            {
                offenders.Add(relative);
            }
        }

        Assert.True(
            offenders.Count == 0,
            "School/registry connection creation appeared outside the approved factories and tools. "
            + "Add the site only through the tenant scope/factory seam, or record a reviewed exception "
            + $"(owner, reason, review by {ReviewPoint}). Offenders: {string.Join(", ", offenders)}");

        // Every recorded exception must still exist and still create connections.
        var stale = ApprovedConnectionCreationSites.Keys
            .Where(path => !matchedApproved.Contains(path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
        Assert.True(
            stale.Count == 0,
            $"Stale connection-creation exceptions (file gone or no longer creating connections): {string.Join(", ", stale)}");
    }

    [Fact]
    public void ProductionSourceDoesNotHardcodePostgreSqlCredentialsOutsideDesignTimeTools()
    {
        var offenders = new List<string>();
        var matchedApproved = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in SourceFiles("dotnet/src"))
        {
            string relative = Relative(file);
            bool hasCredentialLiteral = File.ReadLines(file).Any(line =>
                line.Contains("Host=", StringComparison.Ordinal)
                && line.Contains("Password=", StringComparison.Ordinal));
            if (!hasCredentialLiteral)
            {
                continue;
            }

            if (CredentialLiteralAllowlist.ContainsKey(relative))
            {
                matchedApproved.Add(relative);
            }
            else
            {
                offenders.Add(relative);
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"Hardcoded PostgreSQL credential literals outside design-time tools: {string.Join(", ", offenders)}");

        var stale = CredentialLiteralAllowlist.Keys
            .Where(path => !matchedApproved.Contains(path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
        Assert.True(
            stale.Count == 0,
            $"Stale credential-literal exceptions (literal gone): {string.Join(", ", stale)}");
    }

    [Fact]
    public void EndpointHandlersDoNotOpenRawPostgreSqlConnections()
    {
        List<string> files = SourceFiles("dotnet/src/Pencil2.Server/Endpoints");
        Assert.True(files.Count > 20, $"Endpoint scan is unexpectedly vacuous: only {files.Count} files.");

        var offenders = new List<string>();
        var sqlSites = new List<string>();
        foreach (string file in files)
        {
            string content = File.ReadAllText(file);
            if (Regex.IsMatch(content, @"\.(?:ExecuteSql|SqlQuery|FromSql)\w*\s*[(<]", RegexOptions.CultureInvariant))
            {
                sqlSites.Add(Path.GetFileName(file));
            }
            if (EndpointForbiddenPatterns.Any(pattern => Regex.IsMatch(content, pattern, RegexOptions.CultureInvariant)))
            {
                offenders.Add(Relative(file));
            }
        }

        Assert.True(
            offenders.Count == 0,
            $"Endpoint handlers must go through the tenant factories/scope, never raw connections: {string.Join(", ", offenders)}");
        // Server team, review by the same deadline. Only transaction advisory locks via an ambient lease.
        Assert.Equal(["CalendarAndSettingsEndpoints.cs", "SchoolFileEndpoints.cs"], sqlSites);
    }

    [Fact]
    public void TenantRegistrationDoesNotShareSchoolState()
    {
        // Exact list for the isolated persistence root. Every addition requires a lifetime review.
        var services = new ServiceCollection();
        services.AddTenantSchoolPersistence();
        Type[] reviewed =
        [
            typeof(TimeProvider), typeof(AmbientCurrentUser), typeof(ICurrentUser),
            typeof(TenantOperationScope), typeof(AmbientDbScope),
            typeof(IDbContextFactory<Pencil2DbContext>), typeof(IDbContextFactory<ServerOperationalDbContext>),
            typeof(DbOpaqueSessionStore), typeof(IOpaqueSessionStore), typeof(IUserSessionRevocation),
            typeof(DbPasswordChangeReferenceStore), typeof(IPasswordChangeReferenceStore),
            typeof(DbOperationIdempotencyStore), typeof(IOperationIdempotencyStore),
            typeof(DbConfigVersionService), typeof(IConfigVersionService)
        ];
        var singletons = services.Where(d => d.Lifetime == ServiceLifetime.Singleton
            && d.ServiceType.Namespace != "Microsoft.Extensions.Options").Select(d => d.ServiceType);
        Assert.Equal(reviewed.OrderBy(t => t.FullName, StringComparer.Ordinal),
            singletons.OrderBy(t => t.FullName, StringComparer.Ordinal));
        using var provider = services.BuildServiceProvider();
        var ambient = provider.GetRequiredService<AmbientDbScope>();
        Assert.Throws<InvalidOperationException>(() => ambient.HasActiveUnit);
    }

    [Fact]
    public void TenantFactoriesResolveScopeBeforeBuildingContexts()
    {
        AssertFactoryResolvesScopeFirst(
            "dotnet/src/Pencil2.Infrastructure/Data/TenantPencil2DbContextFactory.cs");
        AssertFactoryResolvesScopeFirst(
            "dotnet/src/Pencil2.Server/Persistence/TenantServerOperationalDbContextFactory.cs");
    }

    [Fact]
    public void TenantPathHasNoSharedMutableStaticSchoolState()
    {
        List<string> files =
        [
            .. SourceFiles("dotnet/src/Pencil2.Server/Tenancy"),
            .. SourceFiles("dotnet/src/Pencil2.Infrastructure.PostgreSql/Registry"),
            .. Directory.EnumerateFiles(
                    Path.Combine(RepoRootPath, "dotnet/src/Pencil2.Infrastructure/Data"), "Tenant*.cs")
                .Where(IsSourceFile),
            .. Directory.EnumerateFiles(
                    Path.Combine(RepoRootPath, "dotnet/src/Pencil2.Server/Persistence"), "Tenant*.cs")
                .Where(IsSourceFile),
        ];
        Assert.True(files.Count >= 6, $"Tenant-path scan is unexpectedly vacuous: only {files.Count} files.");

        var offenders = new List<string>();
        var foundExceptions = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in files)
        {
            string relative = Relative(file);
            int lineNumber = 0;
            foreach (string line in File.ReadLines(file))
            {
                lineNumber++;
                string? fieldName = StaticFieldName(line);
                if (fieldName is null)
                {
                    continue;
                }

                string key = relative + ":" + fieldName;
                if (JustifiedStaticExceptions.ContainsKey(key) || ScopeMechanismFields.ContainsKey(key))
                {
                    foundExceptions.Add(key);
                }
                else
                {
                    offenders.Add($"{relative}:{lineNumber}:{fieldName}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Shared mutable static state on the tenant path; school state must be scoped per tenant operation. "
            + $"Record a reviewed exception (owner, reason, review by {ReviewPoint}) only for proven process-wide constants. "
            + $"Offenders: {string.Join(", ", offenders)}");

        var stale = JustifiedStaticExceptions.Keys.Concat(ScopeMechanismFields.Keys)
            .Where(key => !foundExceptions.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        Assert.True(
            stale.Count == 0,
            $"Stale static-state exceptions (field gone): {string.Join(", ", stale)}");
    }

    [Fact]
    public void RegistrySchemaExposesTheProvisioningContractUsedByTheFixture()
    {
        MethodInfo? migrate = typeof(RegistrySchema).GetMethod(
            nameof(RegistrySchema.MigrateAsync), BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(migrate);
        ParameterInfo[] migrateParameters = migrate.GetParameters();
        Assert.Equal(2, migrateParameters.Length);
        Assert.Equal(typeof(NpgsqlConnection), migrateParameters[0].ParameterType);
        Assert.Equal(typeof(CancellationToken), migrateParameters[1].ParameterType);
        Assert.True(migrateParameters[1].HasDefaultValue);

        MethodInfo? grant = typeof(RegistrySchema).GetMethod(
            nameof(RegistrySchema.GrantAsync), BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(grant);
        ParameterInfo[] grantParameters = grant.GetParameters();
        // Wave-9 coordinator: optional fourth (subscriptions) role before
        // the token; null/default keeps every earlier call site unchanged.
        Assert.Equal(6, grantParameters.Length);
        Assert.Equal(typeof(NpgsqlConnection), grantParameters[0].ParameterType);
        Assert.Equal(typeof(string), grantParameters[1].ParameterType);
        Assert.Equal(typeof(string), grantParameters[2].ParameterType);
        Assert.Equal(typeof(string), grantParameters[3].ParameterType);
        Assert.Equal(typeof(string), grantParameters[4].ParameterType);
        Assert.True(grantParameters[4].HasDefaultValue);
        Assert.Equal(typeof(CancellationToken), grantParameters[5].ParameterType);
        Assert.True(grantParameters[5].HasDefaultValue);
    }

    [Fact]
    public void MultiSchoolFixtureFailsClosedWithoutLoopbackSyntheticEnvironment()
    {
        string path = Path.Combine(
            RepoRootPath, "dotnet/tests/Pencil2.Server.Tests/MultiSchool/MultiSchoolFixture.cs");
        Assert.True(File.Exists(path), "MultiSchoolFixture.cs is missing.");
        string content = File.ReadAllText(path);

        Assert.Contains("IsLoopbackConnectionString", content, StringComparison.Ordinal);
        Assert.Contains("PENCIL2_REQUIRE_POSTGRES_TESTS", content, StringComparison.Ordinal);
        Assert.Contains("RegistrySchema.MigrateAsync", content, StringComparison.Ordinal);
        Assert.Contains("RegistrySchema.GrantAsync", content, StringComparison.Ordinal);
        Assert.Contains("IsOwnedDatabaseName", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Host=localhost;Port=5432", content, StringComparison.Ordinal);
        Assert.DoesNotContain("pencil2_design_time", content, StringComparison.Ordinal);
    }

    private static void AssertFactoryResolvesScopeFirst(string relativePath)
    {
        string path = Path.Combine(RepoRootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Tenant factory source is missing: {relativePath}");
        string content = File.ReadAllText(path);

        int resolveIndex = content.IndexOf("ResolveCurrent", StringComparison.Ordinal);
        int useNpgsqlIndex = content.IndexOf(".UseNpgsql(", StringComparison.Ordinal);
        Assert.True(
            resolveIndex >= 0,
            $"{relativePath} must resolve the active tenant operation scope (ResolveCurrent) before building contexts.");
        Assert.True(
            useNpgsqlIndex >= 0 && resolveIndex < useNpgsqlIndex,
            $"{relativePath} must resolve the tenant scope before configuring Npgsql.");
        Assert.DoesNotContain("new NpgsqlConnection(", content, StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns the field name when the line declares a static field (not a
    /// method, class or const), else <c>null</c>. Single-line declarations
    /// only, which is the form used across the tenant path.
    /// </summary>
    private static string? StaticFieldName(string line)
    {
        string trimmed = line.Trim();
        string? rest = null;
        foreach (string prefix in StaticAccessPrefixes)
        {
            if (trimmed.StartsWith(prefix + " ", StringComparison.Ordinal))
            {
                rest = trimmed[prefix.Length..].Trim();
                break;
            }
        }

        if (rest is null
            || rest.StartsWith("class ", StringComparison.Ordinal)
            || rest.StartsWith("const ", StringComparison.Ordinal))
        {
            return null;
        }

        int equalsIndex = rest.IndexOf('=');
        int parenIndex = rest.IndexOf('(');
        if (parenIndex >= 0 && (equalsIndex < 0 || parenIndex < equalsIndex))
        {
            return null;
        }

        string declaration = equalsIndex >= 0 ? rest[..equalsIndex] : rest.TrimEnd(';');
        // Match each auto-property by name so one exception cannot cover every property in a file.
        int accessor = declaration.IndexOf('{');
        if (accessor >= 0)
        {
            declaration = declaration[..accessor];
        }
        string[] words = declaration.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2 ? words[^1] : null;
    }

    private static string FindRepoRoot()
    {
        string? start = AppContext.BaseDirectory;
        for (int attempt = 0; attempt < 2 && start is not null; attempt++)
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "dotnet", "Pencil2.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            start = Directory.GetCurrentDirectory();
        }

        throw new InvalidOperationException(
            $"Could not find Pencil2.sln above {AppContext.BaseDirectory}.");
    }

    private static List<string> SourceFiles(string relativeDirectory)
    {
        string fullDirectory = Path.Combine(
            RepoRootPath, relativeDirectory.Replace('/', Path.DirectorySeparatorChar));
        return Directory.EnumerateFiles(fullDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(IsSourceFile)
            .OrderBy(file => file, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsSourceFile(string file)
    {
        string[] segments = file.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        return !segments.Contains("obj", StringComparer.Ordinal)
            && !segments.Contains("bin", StringComparer.Ordinal);
    }

    private static string Relative(string file) =>
        Path.GetRelativePath(RepoRootPath, file).Replace('\\', '/');
}
