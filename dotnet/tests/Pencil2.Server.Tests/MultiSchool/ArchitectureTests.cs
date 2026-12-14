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
    private const string ReviewPoint = "before batch 05, no later than 2027-03-31";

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
        };

    /// <summary>Per-flow scope mechanics (not shared school state).</summary>
    private static readonly IReadOnlyDictionary<string, string> ScopeMechanismFields =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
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
        Assert.Equal(5, grantParameters.Length);
        Assert.Equal(typeof(NpgsqlConnection), grantParameters[0].ParameterType);
        Assert.Equal(typeof(string), grantParameters[1].ParameterType);
        Assert.Equal(typeof(string), grantParameters[2].ParameterType);
        Assert.Equal(typeof(string), grantParameters[3].ParameterType);
        Assert.Equal(typeof(CancellationToken), grantParameters[4].ParameterType);
        Assert.True(grantParameters[4].HasDefaultValue);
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
