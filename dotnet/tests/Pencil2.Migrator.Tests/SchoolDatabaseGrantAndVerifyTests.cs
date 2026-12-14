using Pencil2.Migrator.Schools.Database;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Grants-after-schema and practical runtime verification (spec §3.2 steps 4 and 7):
/// no CONNECT/DML grant before the EF schema head is proven, owner/runtime
/// separation proven with a real runtime session, and a denied CREATE TABLE probe.
/// Synthetic data only.
/// </summary>
public sealed class SchoolDatabaseGrantAndVerifyTests
{
    private const string Password = "synthetic-runtime-password-42";
    private const string HeadMigration = "0007_FourSchoolRoles";

    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static SchoolDatabaseProvisionRequest Request() =>
        new(
            TenantId,
            "cluster-test-1",
            "pencil2_school_demo_a",
            "pencil2_school_demo_a_owner",
            "pencil2_school_demo_a_app",
            "op-synthetic-001",
            Password);

    private static SchoolDatabaseFakeCluster ProvisionedCluster(SchoolDatabaseProvisionRequest request)
    {
        var cluster = new SchoolDatabaseFakeCluster
        {
            DatabaseExists = true,
            DatabaseOwner = request.OwnerRoleName,
            DatabaseComment =
                "pencil2:v1 kind=school-database tenant=11111111111111111111111111111111 " +
                "cluster=cluster-test-1 database=pencil2_school_demo_a operation=op-synthetic-001",
            PublicConnect = false,
            AppliedHeadMigration = HeadMigration,
            CurrentUserName = request.RuntimeRoleName,
            FirstPublicTable = "students",
        };
        cluster.Roles[request.OwnerRoleName] = SchoolDatabaseFakeCluster.StampedOwnerRole(request);
        cluster.Roles[request.RuntimeRoleName] = SchoolDatabaseFakeCluster.StampedRuntimeRole(request);
        return cluster;
    }

    [Fact]
    public async Task GrantRefusedWhenSchemaHistoryMissing()
    {
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster cluster = ProvisionedCluster(request);
        cluster.HistoryTablePresent = false;

        SchoolDatabaseProvisionException ex = await Assert.ThrowsAsync<SchoolDatabaseProvisionException>(
            () => SchoolDatabaseProvisioner.GrantRuntimeAccessAfterSchemaAsync(
                request, cluster, cluster, HeadMigration));

        Assert.Equal(SchoolDatabaseStep.VerifySchemaApplied, ex.Step);
        Assert.DoesNotContain(cluster.Executed, sql => sql.Contains("GRANT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GrantRefusedWhenAppliedHeadDiffersFromExpected()
    {
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster cluster = ProvisionedCluster(request);
        cluster.AppliedHeadMigration = "0005_OlderHead";

        SchoolDatabaseProvisionException ex = await Assert.ThrowsAsync<SchoolDatabaseProvisionException>(
            () => SchoolDatabaseProvisioner.GrantRuntimeAccessAfterSchemaAsync(
                request, cluster, cluster, HeadMigration));

        Assert.Equal(SchoolDatabaseStep.VerifySchemaApplied, ex.Step);
        Assert.Contains("0005_OlderHead", ex.Message);
        Assert.DoesNotContain(cluster.Executed, sql => sql.Contains("GRANT", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GrantAfterSchemaIssuesConnectAndRestrictedSchemaAccessUnderLock()
    {
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster cluster = ProvisionedCluster(request);

        IReadOnlyList<SchoolDatabaseStepResult> steps = await SchoolDatabaseProvisioner
            .GrantRuntimeAccessAfterSchemaAsync(request, cluster, cluster, HeadMigration);

        Assert.Contains(steps, step => step.Step == SchoolDatabaseStep.GrantRuntimeConnect);
        Assert.Contains(steps, step => step.Step == SchoolDatabaseStep.GrantRuntimeSchemaAccess);
        Assert.Contains("pg_advisory_lock", cluster.Executed[0]);
        Assert.Contains("pg_advisory_unlock", cluster.Executed[^1]);
        Assert.Contains(cluster.Executed, sql => sql.Contains(
            "GRANT CONNECT ON DATABASE \"pencil2_school_demo_a\" TO \"pencil2_school_demo_a_app\"",
            StringComparison.Ordinal));
        Assert.Contains(cluster.Executed, sql => sql.Contains("REVOKE ALL ON SCHEMA public FROM PUBLIC", StringComparison.Ordinal));
        Assert.Contains(cluster.Executed, sql => sql.Contains("GRANT USAGE ON SCHEMA public TO \"pencil2_school_demo_a_app\"", StringComparison.Ordinal));
        Assert.Contains(cluster.Executed, sql => sql.Contains("REVOKE CREATE ON SCHEMA public FROM \"pencil2_school_demo_a_app\"", StringComparison.Ordinal));
        Assert.Contains(cluster.Executed, sql => sql.Contains("GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public", StringComparison.Ordinal));
        Assert.Contains(cluster.Executed, sql => sql.Contains("GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public", StringComparison.Ordinal));
        Assert.Contains(cluster.Executed, sql => sql.Contains("ALTER DEFAULT PRIVILEGES FOR ROLE \"pencil2_school_demo_a_owner\"", StringComparison.Ordinal));
        Assert.True(cluster.RuntimeConnect);
        Assert.True(cluster.SchemaUsageGranted);
        Assert.True(cluster.TableDmlGranted);
        Assert.True(cluster.DefaultPrivilegesSet);
        Assert.DoesNotContain(Password, string.Join("\n", steps.Select(static step => step.Detail)));
    }

    [Fact]
    public async Task VerifyPassesForCorrectlyProvisionedAndGrantedDatabase()
    {
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster cluster = ProvisionedCluster(request);
        cluster.RuntimeConnect = true;
        cluster.SchemaUsageGranted = true;
        cluster.TableDmlGranted = true;

        SchoolDatabaseVerificationResult result = await SchoolDatabaseProvisioner
            .VerifyRuntimeAccessAsync(request, cluster, cluster);

        Assert.True(result.Passed, string.Join("\n", result.Checks.Select(static c => $"{c.Name}: {c.Passed} {c.Detail}")));
        Assert.Contains(result.Checks, check => check.Name == "runtime-cannot-create-table" && check.Passed);
        // Practical probe ran on the runtime session inside a rolled-back transaction.
        Assert.Contains(cluster.Executed, sql => sql.StartsWith("CREATE TABLE", StringComparison.Ordinal));
        Assert.False(cluster.ProbeTableCreated);
        Assert.Contains(cluster.Executed, sql => string.Equals(sql, "ROLLBACK", StringComparison.Ordinal));
    }

    [Fact]
    public async Task VerifyFailsWhenRuntimeCanCreateTables()
    {
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster cluster = ProvisionedCluster(request);
        cluster.RuntimeConnect = true;
        cluster.SchemaUsageGranted = true;
        cluster.TableDmlGranted = true;
        cluster.RuntimeCanCreate = true;

        SchoolDatabaseVerificationResult result = await SchoolDatabaseProvisioner
            .VerifyRuntimeAccessAsync(request, cluster, cluster);

        Assert.False(result.Passed);
        Assert.Contains(
            result.Checks,
            check => check.Name == "runtime-cannot-create-table" && !check.Passed);
        Assert.Contains(
            result.Checks,
            check => check.Name == "runtime-schema-usage-without-create" && !check.Passed);
    }

    [Fact]
    public async Task VerifyFailsWhenPublicStillHasConnectOrRuntimeConnectMissing()
    {
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster cluster = ProvisionedCluster(request);
        cluster.PublicConnect = true;
        cluster.RuntimeConnect = false;
        cluster.SchemaUsageGranted = true;
        cluster.TableDmlGranted = true;

        SchoolDatabaseVerificationResult result = await SchoolDatabaseProvisioner
            .VerifyRuntimeAccessAsync(request, cluster, cluster);

        Assert.False(result.Passed);
        Assert.Contains(result.Checks, check => check.Name == "public-connect-revoked" && !check.Passed);
        Assert.Contains(result.Checks, check => check.Name == "runtime-connect-granted" && !check.Passed);
    }

    [Fact]
    public async Task VerifyFailsWhenSessionIsNotTheRuntimeRole()
    {
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster cluster = ProvisionedCluster(request);
        cluster.RuntimeConnect = true;
        cluster.SchemaUsageGranted = true;
        cluster.TableDmlGranted = true;
        cluster.CurrentUserName = "pencil2_school_other_app";
        cluster.CurrentUserSuperuser = true;

        SchoolDatabaseVerificationResult result = await SchoolDatabaseProvisioner
            .VerifyRuntimeAccessAsync(request, cluster, cluster);

        Assert.False(result.Passed);
        Assert.Contains(result.Checks, check => check.Name == "runtime-identity" && !check.Passed);
        Assert.Contains(result.Checks, check => check.Name == "runtime-not-privileged" && !check.Passed);
    }
}
