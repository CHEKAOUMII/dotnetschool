// Wave-11 coordinator integration (agent-4 P1-1, landed with the audit_log
// carve-out patch + VerifyRuntimeAccessAsync checks + fake-cluster flags).
// Target project: dotnet/tests/Pencil2.Migrator.Tests (same fake-cluster pattern
// as SchoolDatabaseGrantAndVerifyTests.cs).
using Pencil2.Migrator.Schools.Database;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Wave-11 P1-1: per-school runtime grants must carve the academic audit log
/// back out of the broad public-table DML (parity with initdb/01 and
/// harden-postgresql.sh), and practical verification must prove it.
/// Synthetic identifiers only.
/// </summary>
public sealed class Wave11PostgresGrantMatrixTests
{
    private const string Password = "synthetic-runtime-password-42";
    private const string HeadMigration = "20261214140000_0010_TemporaryPasswordExpiry";
    private static readonly Guid TenantId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static SchoolDatabaseProvisionRequest Request() =>
        new(TenantId, "cluster-test-1", "pencil2_school_demo_a",
            "pencil2_school_demo_a_owner", "pencil2_school_demo_a_app",
            "op-synthetic-011", Password);

    private static SchoolDatabaseFakeCluster ProvisionedCluster(SchoolDatabaseProvisionRequest request)
    {
        var cluster = new SchoolDatabaseFakeCluster
        {
            DatabaseExists = true,
            DatabaseOwner = request.OwnerRoleName,
            DatabaseComment =
                "pencil2:v1 kind=school-database tenant=22222222222222222222222222222222 " +
                "cluster=cluster-test-1 database=pencil2_school_demo_a operation=op-synthetic-011",
            PublicConnect = false,
            AppliedHeadMigration = HeadMigration,
            CurrentUserName = request.RuntimeRoleName,
            FirstPublicTable = "users",
        };
        cluster.Roles[request.OwnerRoleName] = SchoolDatabaseFakeCluster.StampedOwnerRole(request);
        cluster.Roles[request.RuntimeRoleName] = SchoolDatabaseFakeCluster.StampedRuntimeRole(request);
        return cluster;
    }

    [Fact]
    public async Task GrantIncludesAuditLogCarveOut()
    {
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster cluster = ProvisionedCluster(request);

        await SchoolDatabaseProvisioner.GrantRuntimeAccessAfterSchemaAsync(
            request, cluster, cluster, HeadMigration);

        Assert.Contains(cluster.Executed, sql => sql.Contains(
            "REVOKE UPDATE, DELETE ON public.\"audit_log\"", StringComparison.Ordinal));
        // Order matters: carve-out must come AFTER the broad ALL TABLES grant.
        int broad = cluster.Executed.FindIndex(sql =>
            sql.Contains("GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES", StringComparison.Ordinal));
        int carve = cluster.Executed.FindIndex(sql =>
            sql.Contains("REVOKE UPDATE, DELETE ON public.\"audit_log\"", StringComparison.Ordinal));
        Assert.True(broad >= 0 && carve > broad);
    }

    [Fact]
    public async Task VerifyFailsWhenRuntimeCanUpdateAuditLog()
    {
        // Coordinator integration: the fake cluster now answers audit_log
        // UPDATE/DELETE probes from AuditLogUpdateAllowed (default false,
        // cleared by the carve-out REVOKE when the grant step executes).
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster cluster = ProvisionedCluster(request);
        cluster.RuntimeConnect = true;
        cluster.SchemaUsageGranted = true;
        cluster.TableDmlGranted = true;
        cluster.AuditLogUpdateAllowed = true;

        SchoolDatabaseVerificationResult result = await SchoolDatabaseProvisioner
            .VerifyRuntimeAccessAsync(request, cluster, cluster);

        Assert.False(result.Passed);
        Assert.Contains(result.Checks,
            c => c.Name == "runtime-audit-log-append-only" && !c.Passed);
    }
}

// INTEGRATION HALF (real PostgreSQL 19 lab, coordinator-run only, synthetic data):
// provision a school DB via SchoolDatabaseProvisioner against a disposable lab,
// connect as the runtime role and assert:
//   has_table_privilege(role,'public.audit_log','INSERT') = true
//   has_table_privilege(role,'public.audit_log','UPDATE') = false
//   has_table_privilege(role,'public.audit_log','DELETE') = false
//   has_table_privilege(role,'public."__EFMigrationsHistory"','UPDATE') = false
//   has_table_privilege(role,'school_identity.identity','UPDATE') = false
//   has_table_privilege(role,'public.users','SELECT') = true
// Queries: see ../scripts/grant-audit-queries.sql (S2 in lab-scenarios-ar.md).
