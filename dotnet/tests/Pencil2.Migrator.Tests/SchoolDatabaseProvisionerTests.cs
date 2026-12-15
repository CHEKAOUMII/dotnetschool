using Pencil2.Migrator.Schools.Database;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Provisioning lifecycle against the stateful fake cluster (spec §3.2 steps 1–2,
/// O02): locked creation, provenance/owner proof before any change, resume after
/// CREATE DATABASE interruption, and PUBLIC revocation before the database opens.
/// Synthetic identifiers only.
/// </summary>
public sealed class SchoolDatabaseProvisionerTests
{
    private const string Password = "synthetic-runtime-password-42";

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

    private static Func<CancellationToken, Task<ISchoolDatabaseSqlExecutor>> Factory(
        SchoolDatabaseFakeCluster cluster) =>
        _ => Task.FromResult<ISchoolDatabaseSqlExecutor>(cluster);

    [Fact]
    public async Task FreshProvisionCreatesRolesAndDatabaseUnderLockAndRevokesPublicFirst()
    {
        var cluster = new SchoolDatabaseFakeCluster();
        SchoolDatabaseProvisionResult result = await SchoolDatabaseProvisioner.ProvisionAsync(Request(), Factory(cluster));

        Assert.True(result.DatabaseCreated);
        Assert.False(result.DatabaseResumed);
        Assert.Equal("pencil2_school_demo_a", result.DatabaseName);
        Assert.True(cluster.DatabaseExists);
        Assert.Equal("pencil2_school_demo_a_owner", cluster.DatabaseOwner);
        Assert.False(cluster.PublicConnect);
        Assert.Contains(TenantId.ToString("N"), cluster.DatabaseComment);
        Assert.Contains(TenantId.ToString("N"), cluster.Roles["pencil2_school_demo_a_owner"].Comment);
        Assert.Contains(TenantId.ToString("N"), cluster.Roles["pencil2_school_demo_a_app"].Comment);

        // Owner separation: NOLOGIN owner, LOGIN runtime with the policy limit.
        Assert.False(cluster.Roles["pencil2_school_demo_a_owner"].CanLogin);
        Assert.True(cluster.Roles["pencil2_school_demo_a_app"].CanLogin);
        Assert.Equal(40, cluster.Roles["pencil2_school_demo_a_app"].ConnectionLimit);
        Assert.True(cluster.Roles["pencil2_school_demo_a_app"].PasswordLiteralSeen);

        // Session lock bracketed the whole operation; CREATE DATABASE ran outside a
        // transaction (the fake rejects it inside one) and PUBLIC was revoked before
        // COMMENT/verify and before anything could open the school database.
        Assert.Contains("pg_advisory_lock", cluster.Executed[0]);
        Assert.Contains("pg_advisory_unlock", cluster.Executed[^1]);
        int createIndex = cluster.IndexOfExecuted("CREATE DATABASE");
        int revokeIndex = cluster.IndexOfExecuted("REVOKE ALL ON DATABASE");
        int commentIndex = cluster.IndexOfExecuted("COMMENT ON DATABASE");
        Assert.True(createIndex >= 0 && revokeIndex > createIndex && commentIndex > revokeIndex);
        Assert.Contains("LC_COLLATE 'C'", cluster.Executed[createIndex]);
        Assert.Contains("TEMPLATE template0", cluster.Executed[createIndex]);
        Assert.DoesNotContain(cluster.Executed, sql => sql.Contains("GRANT CONNECT", StringComparison.Ordinal));
        Assert.True(cluster.Disposed);
    }

    [Fact]
    public async Task RoleCreationIsCommentStampedInTheSameTransaction()
    {
        var cluster = new SchoolDatabaseFakeCluster();
        await SchoolDatabaseProvisioner.ProvisionAsync(Request(), Factory(cluster));

        int createIndex = cluster.IndexOfExecuted("CREATE ROLE \"pencil2_school_demo_a_owner\"");
        Assert.True(createIndex > 0);
        Assert.Equal("BEGIN", cluster.Executed[createIndex - 1]);
        Assert.Contains("COMMENT ON ROLE", cluster.Executed[createIndex + 1]);
        Assert.Equal("COMMIT", cluster.Executed[createIndex + 2]);
    }

    [Fact]
    public async Task SecondRunResumesWithoutRecreatingAnything()
    {
        var cluster = new SchoolDatabaseFakeCluster();
        SchoolDatabaseProvisionRequest request = Request();

        await SchoolDatabaseProvisioner.ProvisionAsync(request, Factory(cluster));
        int executedAfterFirstRun = cluster.Executed.Count;

        SchoolDatabaseProvisionResult second = await SchoolDatabaseProvisioner.ProvisionAsync(request, Factory(cluster));

        Assert.False(second.DatabaseCreated);
        Assert.True(second.DatabaseResumed);
        var secondRun = cluster.Executed.Skip(executedAfterFirstRun).ToList();
        Assert.DoesNotContain(secondRun, sql => sql.Contains("CREATE ROLE", StringComparison.Ordinal));
        Assert.DoesNotContain(secondRun, sql => sql.Contains("CREATE DATABASE", StringComparison.Ordinal));
        Assert.Contains(secondRun, sql => sql.Contains("REVOKE ALL ON DATABASE", StringComparison.Ordinal));
        Assert.Equal(2, cluster.Roles.Count);
    }

    [Fact]
    public async Task ResumeAfterCreateDatabaseInterruptionStampsAndRevokesWithoutRecreating()
    {
        // Process died after CREATE DATABASE committed but before COMMENT ON DATABASE:
        // database owned by our stamped owner role, no comment, PUBLIC still granted.
        var cluster = new SchoolDatabaseFakeCluster();
        SchoolDatabaseProvisionRequest request = Request();
        cluster.Roles[request.OwnerRoleName] = SchoolDatabaseFakeCluster.StampedOwnerRole(request);
        cluster.Roles[request.RuntimeRoleName] = SchoolDatabaseFakeCluster.StampedRuntimeRole(request);
        cluster.DatabaseExists = true;
        cluster.DatabaseOwner = request.OwnerRoleName;
        cluster.DatabaseComment = null;
        cluster.PublicConnect = true;

        SchoolDatabaseProvisionResult result = await SchoolDatabaseProvisioner
            .ProvisionAsync(request, Factory(cluster));

        Assert.False(result.DatabaseCreated);
        Assert.True(result.DatabaseResumed);
        Assert.DoesNotContain(cluster.Executed, sql => sql.Contains("CREATE DATABASE", StringComparison.Ordinal));
        Assert.Contains(cluster.Executed, sql => sql.Contains("REVOKE ALL ON DATABASE", StringComparison.Ordinal));
        Assert.Contains(cluster.Executed, sql => sql.Contains("COMMENT ON DATABASE", StringComparison.Ordinal));
        Assert.False(cluster.PublicConnect);
        Assert.Contains(TenantId.ToString("N"), cluster.DatabaseComment);
    }

    [Fact]
    public async Task ExistingDatabaseOwnedByAnotherRoleStopsBeforeAnyChangeO02()
    {
        var cluster = new SchoolDatabaseFakeCluster
        {
            DatabaseExists = true,
            DatabaseOwner = "pencil2_school_other_owner",
            PublicConnect = true,
        };

        SchoolDatabaseAmbiguousResourceException ex = await Assert.ThrowsAsync<SchoolDatabaseAmbiguousResourceException>(
            () => SchoolDatabaseProvisioner.ProvisionAsync(Request(), Factory(cluster)));

        Assert.Equal("SCHOOL_DB_AMBIGUOUS_O02", ex.Code);
        Assert.Equal("database", ex.ResourceKind);
        Assert.Equal("pencil2_school_demo_a", ex.ResourceName);
        Assert.DoesNotContain(Password, ex.Message);
        // Proof before change: only the lock bracket ran; no role/database was touched.
        Assert.DoesNotContain(cluster.Executed, sql =>
            sql.Contains("CREATE ROLE", StringComparison.Ordinal)
            || sql.Contains("CREATE DATABASE", StringComparison.Ordinal)
            || sql.Contains("REVOKE", StringComparison.Ordinal)
            || sql.Contains("COMMENT", StringComparison.Ordinal));
        Assert.Empty(cluster.Roles);
    }

    [Fact]
    public async Task ExistingDatabaseStampedForAnotherTenantStopsBeforeAnyChangeO02()
    {
        var cluster = new SchoolDatabaseFakeCluster
        {
            DatabaseExists = true,
            DatabaseOwner = "pencil2_school_demo_a_owner",
            DatabaseComment =
                "pencil2:v1 kind=school-database tenant=22222222222222222222222222222222 " +
                "cluster=cluster-test-1 database=pencil2_school_demo_a operation=op-other",
            PublicConnect = false,
        };
        cluster.Roles["pencil2_school_demo_a_owner"] =
            SchoolDatabaseFakeCluster.StampedOwnerRole(Request());

        SchoolDatabaseAmbiguousResourceException ex = await Assert.ThrowsAsync<SchoolDatabaseAmbiguousResourceException>(
            () => SchoolDatabaseProvisioner.ProvisionAsync(Request(), Factory(cluster)));

        Assert.Equal("database", ex.ResourceKind);
        Assert.DoesNotContain(cluster.Executed, sql => sql.Contains("CREATE", StringComparison.Ordinal));
        Assert.Single(cluster.Roles);
    }

    [Fact]
    public async Task ForeignRuntimeRoleStopsBeforeAnyChangeO02()
    {
        var cluster = new SchoolDatabaseFakeCluster();
        SchoolDatabaseProvisionRequest request = Request();
        cluster.Roles[request.RuntimeRoleName] = new SchoolDatabaseFakeCluster.FakeRole
        {
            CanLogin = true,
            ConnectionLimit = 40,
            Comment = null,
        };

        SchoolDatabaseAmbiguousResourceException ex = await Assert.ThrowsAsync<SchoolDatabaseAmbiguousResourceException>(
            () => SchoolDatabaseProvisioner.ProvisionAsync(request, Factory(cluster)));

        Assert.Equal("role", ex.ResourceKind);
        Assert.Equal(request.RuntimeRoleName, ex.ResourceName);
        Assert.DoesNotContain(cluster.Executed, sql =>
            sql.Contains("CREATE", StringComparison.Ordinal)
            || sql.Contains("COMMENT", StringComparison.Ordinal)
            || sql.Contains("REVOKE", StringComparison.Ordinal));
        Assert.False(cluster.DatabaseExists);
    }

    [Fact]
    public async Task DriftedRuntimeRoleAttributesStopBeforeAnyChangeO02()
    {
        var cluster = new SchoolDatabaseFakeCluster();
        SchoolDatabaseProvisionRequest request = Request();
        SchoolDatabaseFakeCluster.FakeRole drifted = SchoolDatabaseFakeCluster.StampedRuntimeRole(request);
        drifted.Superuser = true;
        cluster.Roles[request.RuntimeRoleName] = drifted;

        await Assert.ThrowsAsync<SchoolDatabaseAmbiguousResourceException>(
            () => SchoolDatabaseProvisioner.ProvisionAsync(request, Factory(cluster)));

        Assert.DoesNotContain(cluster.Executed, sql => sql.Contains("CREATE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PasswordNeverAppearsInResultsStepsPlanOrRequestText()
    {
        var cluster = new SchoolDatabaseFakeCluster();
        SchoolDatabaseProvisionRequest request = Request();

        SchoolDatabaseProvisionResult result = await SchoolDatabaseProvisioner.ProvisionAsync(request, Factory(cluster));
        SchoolDatabaseProvisionPlan plan = SchoolDatabaseProvisioner.Plan(request);

        // Send only the SCRAM verifier to PostgreSQL.
        Assert.Contains(cluster.Executed, sql =>
            sql.Contains("CREATE ROLE \"pencil2_school_demo_a_app\"", StringComparison.Ordinal)
            && sql.Contains("SCRAM-SHA-256$", StringComparison.Ordinal));
        Assert.DoesNotContain(cluster.Executed, sql => sql.Contains(Password, StringComparison.Ordinal));
        Assert.DoesNotContain("SCRAM-SHA-256$", plan.Render(), StringComparison.Ordinal);
        Assert.DoesNotContain(Password, request.ToString());
        Assert.DoesNotContain(Password, result.ToString());
        Assert.DoesNotContain(Password, string.Join("\n", result.Steps.Select(static step => step.Detail)));
        Assert.DoesNotContain(Password, plan.Render());
        Assert.Contains("PASSWORD '***'", plan.Render());
        Assert.Contains("RuntimeRolePassword=***", request.ToString());
    }

    [Fact]
    public async Task PlanIsRedactedOrderedAndTouchesNoSession()
    {
        SchoolDatabaseProvisionPlan plan = SchoolDatabaseProvisioner.Plan(Request());

        Assert.Equal(SchoolDatabaseStep.ValidateRequest, plan.Steps[0].Step);
        Assert.Equal(SchoolDatabaseStep.AcquireAdvisoryLock, plan.Steps[1].Step);
        Assert.Equal(SchoolDatabaseStep.ReleaseAdvisoryLock, plan.Steps[^1].Step);
        string rendered = plan.Render();
        Assert.Contains("REVOKE ALL ON DATABASE \"pencil2_school_demo_a\" FROM PUBLIC", rendered);
        Assert.Contains("TEMPLATE template0", rendered);
        Assert.Contains("CREATE DATABASE \"pencil2_school_demo_a\" OWNER \"pencil2_school_demo_a_owner\"", rendered);
    }

    [Fact]
    public async Task StandaloneRevokeRunsBeforeOpening()
    {
        var cluster = new SchoolDatabaseFakeCluster
        {
            DatabaseExists = true,
            DatabaseOwner = "pencil2_school_demo_a_owner",
            PublicConnect = true,
        };

        SchoolDatabaseStepResult step = await SchoolDatabaseProvisioner
            .RevokePublicConnectBeforeOpeningAsync(Request(), cluster);

        Assert.Equal(SchoolDatabaseStep.RevokePublicDatabasePrivileges, step.Step);
        Assert.False(cluster.PublicConnect);
    }

    [Fact]
    public async Task CreateDatabaseFailureReportsResumeStepWithoutLeakingSql()
    {
        var cluster = new SchoolDatabaseFakeCluster
        {
            ExecuteFault = sql => sql.StartsWith("CREATE DATABASE", StringComparison.Ordinal)
                ? new SchoolDatabaseSqlException("42501")
                : null,
        };

        SchoolDatabaseProvisionException ex = await Assert.ThrowsAsync<SchoolDatabaseProvisionException>(
            () => SchoolDatabaseProvisioner.ProvisionAsync(Request(), Factory(cluster)));

        Assert.Equal(SchoolDatabaseStep.EnsureDatabase, ex.Step);
        Assert.Equal("42501", ex.SqlState);
        Assert.DoesNotContain(Password, ex.Message);
        Assert.Contains("pg_advisory_unlock", cluster.Executed[^1]);
    }

    [Fact]
    public async Task InvalidRequestIsRejectedBeforeFactoryIsCalled()
    {
        bool factoryCalled = false;
        var bad = new SchoolDatabaseProvisionRequest(
            Guid.Empty,
            "cluster-test-1",
            "pencil2_school_demo_a",
            "pencil2_school_demo_a_owner",
            "pencil2_school_demo_a_app",
            "op-synthetic-001",
            Password);

        await Assert.ThrowsAsync<SchoolDatabaseValidationException>(
            () => SchoolDatabaseProvisioner.ProvisionAsync(
                bad,
                ct =>
                {
                    factoryCalled = true;
                    throw new InvalidOperationException("must not be called");
                }));

        Assert.False(factoryCalled);
    }
}
