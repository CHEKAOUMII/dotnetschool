using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Pencil2.Contracts;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Resources;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Release-candidate gates for batch 3: client 0.3.0 is compatible with
/// single-school mode and is the multi-school floor, and an enabled production
/// composition rejects an incomplete or conflicting opt-in without selecting
/// a school. These cases do not open a database.
/// </summary>
public sealed class ProductionReleaseCandidateTests
{
    [Fact]
    public void BuildPropsDeclaresCandidateVersion030()
    {
        string props = File.ReadAllText(FindDirectoryBuildProps());
        Assert.Contains("<Version>0.3.0</Version>", props, StringComparison.Ordinal);
    }

    [Fact]
    public void Client030SatisfiesSingleSchoolAndMultiSchoolWhile020DoesNotEnterMultiSchool()
    {
        Version singleSchoolMinimum = Version.Parse(new ServerOptions().MinClientVersion);
        Assert.Equal(new Version(0, 2, 0), singleSchoolMinimum);
        Assert.Equal(new Version(0, 3, 0), ServerOptions.TenantClientVersionFloor);

        Assert.True(Accepts("0.2.0", singleSchoolMinimum));
        Assert.True(Accepts("0.3.0", singleSchoolMinimum));
        Assert.False(Accepts("0.2.0", ServerOptions.TenantClientVersionFloor));
        Assert.True(Accepts("0.3.0", ServerOptions.TenantClientVersionFloor));
        Assert.False(Accepts("0.3.0", Version.Parse("0.4.0")));
        Assert.False(TenantAuthentication.TryValidateTenantVersion(
            Header(null), singleSchoolMinimum, out string missingCode, out _));
        Assert.Equal("APP_VERSION_REQUIRED", missingCode);
    }

    [Fact]
    public void DisabledProductionCompositionIgnoresIncompleteOverlay()
    {
        IReadOnlyList<CandidateMultiSchoolValidationIssue> issues =
            ProductionMultiSchoolComposition.Validate(
                Config(
                    ("CandidateMultiSchool:Enabled", "true"),
                    ("Invitations:Enabled", "true"),
                    ("OfficeBindings:RequireOfficeBinding", "true"),
                    ("Tenancy:RequireOfficeBinding", "false")),
                new ProductionMultiSchoolRuntime(string.Empty, null, string.Empty),
                "Production");

        Assert.Empty(issues);
    }

    [Fact]
    public void EnabledCompositionRejectsCandidateMixAndIncompletePolicyWithoutEchoingValues()
    {
        string root = NewDirectory();
        try
        {
            var runtime = new ProductionMultiSchoolRuntime(
                FakeConnection("registry"), new StubCredentials(), root);
            const string secretName = "PENCIL2_TENANT_SECRET_SHARED";

            IReadOnlyList<CandidateMultiSchoolValidationIssue> mixed =
                ProductionMultiSchoolComposition.Validate(
                    Config(
                        ("MultiSchool:Enabled", "true"),
                        ("CandidateMultiSchool:Enabled", "true")),
                    runtime,
                    "Production");
            Assert.Contains(mixed, issue => issue.Code == "MULTISCHOOL_CANDIDATE_ALSO_ENABLED");

            IConfiguration shared = Config(
                ("MultiSchool:Enabled", "true"),
                ("MultiSchool:TenantCredentials:0:ClusterId", "cluster-left"),
                ("MultiSchool:TenantCredentials:0:CredentialRef", "ref-left"),
                ("MultiSchool:TenantCredentials:0:CredentialVersion", "1"),
                ("MultiSchool:TenantCredentials:0:EnvironmentVariable", secretName),
                ("MultiSchool:TenantCredentials:1:ClusterId", "cluster-right"),
                ("MultiSchool:TenantCredentials:1:CredentialRef", "ref-right"),
                ("MultiSchool:TenantCredentials:1:CredentialVersion", "1"),
                ("MultiSchool:TenantCredentials:1:EnvironmentVariable", secretName));
            ArgumentException thrown = Assert.Throws<ArgumentException>(() =>
                EnvironmentTenantCredentialResolver.Create(shared, "MultiSchool"));
            Assert.DoesNotContain(secretName, thrown.Message, StringComparison.Ordinal);
            ProductionMultiSchoolRuntime created = ProductionMultiSchoolComposition.CreateRuntime(shared);
            Assert.Null(created.Credentials);
            CandidateMultiSchoolValidationIssue conflict = Assert.Single(
                ProductionMultiSchoolComposition.Validate(shared, created, "Production"),
                issue => issue.Code == "MULTISCHOOL_CREDENTIAL_IDENTITY_CONFLICT");
            Assert.DoesNotContain(secretName, conflict.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("cluster-left", conflict.Message, StringComparison.Ordinal);
            Assert.Contains("No default school", conflict.Message, StringComparison.Ordinal);

            IReadOnlyList<CandidateMultiSchoolValidationIssue> office =
                ProductionMultiSchoolComposition.Validate(
                    Config(
                        ("MultiSchool:Enabled", "true"),
                        ("OfficeBindings:RequireOfficeBinding", "true"),
                        ("Tenancy:RequireOfficeBinding", "false"),
                        ("OfficeBindings:DefaultEnrollmentLifetimeHours", "0")),
                    runtime,
                    "Production");
            Assert.Contains(office, issue => issue.Code == "MULTISCHOOL_OFFICE_BINDING_CONFLICT");
            Assert.Contains(office, issue => issue.Code == "MULTISCHOOL_OFFICE_BINDING_INCOMPLETE");

            IReadOnlyList<CandidateMultiSchoolValidationIssue> invitations =
                ProductionMultiSchoolComposition.Validate(
                    Config(
                        ("MultiSchool:Enabled", "true"),
                        ("Invitations:Enabled", "yes")),
                    runtime,
                    "Production");
            Assert.Contains(invitations, issue => issue.Code == "MULTISCHOOL_INVITATION_CONFIGURATION_INVALID");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void BlankCredentialSlotIsIgnoredAndPartialSlotIsIncomplete()
    {
        IConfiguration oneSchool = Config(
            ("MultiSchool:TenantCredentials:0:ClusterId", "cluster-1"),
            ("MultiSchool:TenantCredentials:0:CredentialRef", "ref-a"),
            ("MultiSchool:TenantCredentials:0:CredentialVersion", "1"),
            ("MultiSchool:TenantCredentials:0:EnvironmentVariable", "PENCIL2_TENANT_SECRET_A_V1"),
            ("MultiSchool:TenantCredentials:1:ClusterId", ""),
            ("MultiSchool:TenantCredentials:1:CredentialRef", ""),
            ("MultiSchool:TenantCredentials:1:CredentialVersion", ""),
            ("MultiSchool:TenantCredentials:1:EnvironmentVariable", ""));
        EnvironmentTenantCredentialResolver resolver = Assert.IsType<EnvironmentTenantCredentialResolver>(
            EnvironmentTenantCredentialResolver.Create(oneSchool, "MultiSchool"));
        Assert.Equal(1, resolver.ConfiguredReferenceCount);

        IConfiguration partial = Config(
            ("MultiSchool:Enabled", "true"),
            ("MultiSchool:TenantCredentials:0:ClusterId", "cluster-only"));
        Assert.Throws<ArgumentException>(() =>
            EnvironmentTenantCredentialResolver.Create(partial, "MultiSchool"));
        IReadOnlyList<CandidateMultiSchoolValidationIssue> issues =
            ProductionMultiSchoolComposition.Validate(
                partial,
                ProductionMultiSchoolComposition.CreateRuntime(partial),
                "Production");
        Assert.Contains(issues, issue => issue.Code == "MULTISCHOOL_CREDENTIAL_REFERENCE_INCOMPLETE");
        Assert.DoesNotContain(issues, issue => issue.Code == "MULTISCHOOL_CREDENTIAL_MAPPING_MISSING");
        Assert.DoesNotContain(
            issues, issue => issue.Message.Contains("cluster-only", StringComparison.Ordinal));
    }

    [Fact]
    public void StorageRootMustBeWritableAndTenantTempCleanupStaysSeparated()
    {
        string root = NewDirectory();
        string filePath = Path.Combine(root, "not-a-directory");
        File.WriteAllBytes(filePath, [1]);
        try
        {
            IReadOnlyList<CandidateMultiSchoolValidationIssue> unusable =
                ProductionMultiSchoolComposition.Validate(
                    Config(("MultiSchool:Enabled", "true")),
                    new ProductionMultiSchoolRuntime(FakeConnection("registry"), new StubCredentials(), filePath),
                    "Production");
            Assert.Contains(unusable, issue => issue.Code == "MULTISCHOOL_STORAGE_ROOT_UNUSABLE");
            Assert.DoesNotContain(unusable, issue => issue.Message.Contains(filePath, StringComparison.Ordinal));

            IReadOnlyList<CandidateMultiSchoolValidationIssue> relative =
                ProductionMultiSchoolComposition.Validate(
                    Config(("MultiSchool:Enabled", "true")),
                    new ProductionMultiSchoolRuntime(FakeConnection("registry"), new StubCredentials(), "school-files"),
                    "Production");
            Assert.Contains(relative, issue => issue.Code == "MULTISCHOOL_STORAGE_ROOT_INVALID");

            var layout = new TenantFileLayout(new TenantResourceOptions { StorageRoot = root });
            Guid schoolA = Guid.Parse("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
            Guid schoolB = Guid.Parse("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
            layout.EnsureTenantDirectories(schoolA);
            layout.EnsureTenantDirectories(schoolB);
            File.WriteAllText(Path.Combine(layout.TemporaryOutputsDirectory(schoolA), "upload.tmp"), "a");
            File.WriteAllText(Path.Combine(layout.TemporaryOutputsDirectory(schoolB), "upload.tmp"), "b");
            File.WriteAllText(Path.Combine(layout.StagedUploadsDirectory(schoolA), "keep.bin"), "keep");

            Directory.Delete(layout.TemporaryOutputsDirectory(schoolA), recursive: true);

            Assert.NotEqual(layout.TenantDirectory(schoolA), layout.TenantDirectory(schoolB));
            Assert.False(Directory.Exists(layout.TemporaryOutputsDirectory(schoolA)));
            Assert.Equal("b", File.ReadAllText(Path.Combine(layout.TemporaryOutputsDirectory(schoolB), "upload.tmp")));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(layout.StagedUploadsDirectory(schoolA), "keep.bin")));
            Assert.True(layout.IsPathUnderTenantDirectory(layout.TemporaryOutputsDirectory(schoolB), schoolB));
            Assert.False(layout.IsPathUnderTenantDirectory(layout.TemporaryOutputsDirectory(schoolB), schoolA));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void RegistryIdentityConflictDoesNotSelectASchoolAndUnmappedCredentialIsReported()
    {
        IReadOnlyList<CandidateMultiSchoolValidationIssue> empty =
            ProductionMultiSchoolComposition.ClassifyRegistryIdentity([], new StubCredentials());
        Assert.Empty(empty);

        const string login = "DEMO-CONFLICT";
        CandidateMultiSchoolValidationIssue conflict = Assert.Single(
            ProductionMultiSchoolComposition.ClassifyRegistryIdentity(
                [
                    Fact("1", login, "cluster", "db-a", "ref-a"),
                    Fact("2", login, "cluster", "db-b", "ref-b"),
                ],
                new StubCredentials()));
        Assert.Equal("MULTISCHOOL_REGISTRY_IDENTITY_CONFLICT", conflict.Code);
        Assert.DoesNotContain(login, conflict.Message, StringComparison.Ordinal);
        Assert.Contains("No default school", conflict.Message, StringComparison.Ordinal);

        CandidateMultiSchoolValidationIssue destination = Assert.Single(
            ProductionMultiSchoolComposition.ClassifyRegistryIdentity(
                [
                    Fact("1", "DEMO-A", "cluster", "db-a", "ref-shared"),
                    Fact("2", "DEMO-B", "cluster", "db-b", "ref-shared"),
                ],
                new StubCredentials()));
        Assert.Equal("MULTISCHOOL_REGISTRY_IDENTITY_CONFLICT", destination.Code);

        var catalog = new EnvironmentTenantCredentialResolver(
            new[]
            {
                new TenantCredentialReferenceOptions
                {
                    ClusterId = "cluster",
                    CredentialRef = "ref-a",
                    CredentialVersion = 1,
                    EnvironmentVariable = "PENCIL2_TENANT_SECRET_A_V1",
                },
            });
        IReadOnlyList<CandidateMultiSchoolValidationIssue> unmapped =
            ProductionMultiSchoolComposition.ClassifyRegistryIdentity(
                [Fact("1", "DEMO-A", "cluster", "db-a", "ref-missing")],
                catalog);
        CandidateMultiSchoolValidationIssue unmappedIssue = Assert.Single(unmapped);
        Assert.Equal("MULTISCHOOL_REGISTRY_CREDENTIAL_UNMAPPED", unmappedIssue.Code);
        Assert.DoesNotContain("ref-missing", unmappedIssue.Message, StringComparison.Ordinal);

        Assert.Empty(ProductionMultiSchoolComposition.ClassifyRegistryIdentity(
            [Fact("1", "DEMO-A", "cluster", "db-a", "ref-a")],
            catalog));
    }

    [Fact]
    public void SingleSchoolDatabaseSectionIsNotAFallbackSchool()
    {
        string root = NewDirectory();
        try
        {
            IReadOnlyList<CandidateMultiSchoolValidationIssue> issues =
                ProductionMultiSchoolComposition.Validate(
                    Config(
                        ("MultiSchool:Enabled", "true"),
                        ("Database:Database", "pencil2"),
                        ("Database:Host", "postgres")),
                    new ProductionMultiSchoolRuntime(FakeConnection("registry"), new StubCredentials(), root),
                    "Production");

            Assert.DoesNotContain(issues, issue => issue.Code == "MULTISCHOOL_FALLBACK_SELECTION_FORBIDDEN");
        }
        finally
        {
            Delete(root);
        }
    }

    private static bool Accepts(string client, Version minimum)
    {
        bool accepted = TenantAuthentication.TryValidateTenantVersion(Header(client), minimum, out string code, out _);
        if (!accepted)
        {
            Assert.Equal("APP_VERSION_OUTDATED", code);
        }

        return accepted;
    }

    private static HeaderDictionary Header(string? version)
    {
        var headers = new HeaderDictionary();
        if (version is not null)
        {
            headers[Pencil2HttpHeaders.AppVersion] = version;
        }

        return headers;
    }

    private static ProductionMultiSchoolComposition.RegistryRoutingFact Fact(
        string tenant, string login, string cluster, string database, string credential) =>
        new(tenant, login, cluster, database, credential, 1, null);

    private static IConfiguration Config(params (string Key, string? Value)[] pairs) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)))
            .Build();

    private static string FakeConnection(string database) =>
        new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = 5432,
            Database = database,
            Username = "synthetic_app",
            Password = "synthetic-test-password",
        }.ConnectionString;

    private static string FindDirectoryBuildProps()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "Directory.Build.props");
            if (File.Exists(candidate) && dir.Name.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("dotnet/Directory.Build.props was not found from the test output directory.");
    }

    private static string NewDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-release-candidate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class StubCredentials : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            Task.FromResult(FakeConnection("unused"));
    }
}
