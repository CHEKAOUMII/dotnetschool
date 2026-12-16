using System.Globalization;
using System.Runtime.CompilerServices;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts.Tenancy;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// D1 cutover-write-closure tests (V21/V25): verifies that legacy
/// <see cref="PlatformAdminService"/> fails closed with
/// <see cref="LegacySubscriptionFrozenException"/> once a tenant moves past
/// Legacy/Shadow (including idempotent replays and trigger-level 42501
/// translation), and serializes cleanly against cutover under PostgreSQL 19.
/// </summary>
public sealed class DirectorLicensePlatformAdminCutoverTests(DisposableCluster cluster)
    : IClassFixture<DisposableCluster>
{
    private static readonly DateTimeOffset PeriodStart = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2027, 9, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GraceEnd = new(2027, 10, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RetentionEnd = new(2027, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task V25PlatformAdminFailsClosedBeforeStoreAccessWhenLegacyWriteIsFrozen()
    {
        await using var unusedSource = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=5432;Database=synthetic_unused_platform_admin;Username=synthetic_app;Password=synthetic-test-password");
        var store = new RegistrySubscriptionStore(unusedSource);
        bool frozen = true;
        var service = new PlatformAdminService(
            store,
            ledgerEnabled: false,
            clock: null,
            isLegacyWriteFrozen: (_, _) => Task.FromResult(frozen));

        ActorIdentityIsolated actor = PlatformOperator();
        Guid tenantId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();

        LegacySubscriptionFrozenException renewEx = await Assert.ThrowsAsync<LegacySubscriptionFrozenException>(() =>
            service.RenewAsync(actor, tenantId, operationId, PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "frozen renew"));
        Assert.Equal("subscription.renew", renewEx.Operation);

        LegacySubscriptionFrozenException extendEx = await Assert.ThrowsAsync<LegacySubscriptionFrozenException>(() =>
            service.ExtendAsync(actor, tenantId, operationId, PeriodStart, PeriodEnd.AddDays(30), GraceEnd.AddDays(30), RetentionEnd.AddDays(30), "frozen extend"));
        Assert.Equal("subscription.extend", extendEx.Operation);

        LegacySubscriptionFrozenException suspendEx = await Assert.ThrowsAsync<LegacySubscriptionFrozenException>(() =>
            service.SuspendSubscriptionAsync(actor, tenantId, operationId, "frozen suspend"));
        Assert.Equal("subscription.suspend", suspendEx.Operation);
    }

    [Fact]
    public async Task V25PlatformAdminRejectsUnknownAndFrozenEntitlementModesViaEvaluator()
    {
        await using var unusedSource = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=5432;Database=synthetic_unused_eval;Username=synthetic_app;Password=synthetic-test-password");
        var store = new RegistrySubscriptionStore(unusedSource);
        var evaluator = new StubEntitlementEvaluator(DirectorEntitlementMode.Personal);
        var service = new PlatformAdminService(store, ledgerEnabled: false, clock: null, evaluator);

        await Assert.ThrowsAsync<LegacySubscriptionFrozenException>(() =>
            service.RenewAsync(PlatformOperator(), Guid.NewGuid(), Guid.NewGuid(),
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "personal mode"));

        evaluator.Mode = DirectorEntitlementMode.Frozen;
        await Assert.ThrowsAsync<LegacySubscriptionFrozenException>(() =>
            service.ExtendAsync(PlatformOperator(), Guid.NewGuid(), Guid.NewGuid(),
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "frozen mode"));

        evaluator.Mode = DirectorEntitlementMode.Unknown;
        await Assert.ThrowsAsync<LegacySubscriptionFrozenException>(() =>
            service.SuspendSubscriptionAsync(PlatformOperator(), Guid.NewGuid(), Guid.NewGuid(), "unknown mode"));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V21V25PostgresCutoverClosesLegacyPlatformAdminWritesAndTranslatesTrigger42501()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplySchemasAsync(db.RegistryAdmin);

        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "D1CUT01");
        Guid directorId = await InsertDirectorAsync(db.RegistryAdmin);
        await using var adminSource = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var store = new RegistrySubscriptionStore(adminSource);

        var serviceWithEvaluator = new PlatformAdminService(
            store,
            ledgerEnabled: true,
            clock: null,
            isLegacyWriteFrozen: async (id, ct) =>
            {
                await using NpgsqlConnection conn = await adminSource.OpenConnectionAsync(ct);
                await using NpgsqlCommand cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT mode FROM director.entitlement_sources WHERE tenant_id = @tenant_id";
                cmd.Parameters.AddWithValue("tenant_id", id);
                string? mode = await cmd.ExecuteScalarAsync(ct) as string;
                return mode is not null && !string.Equals(mode, "Legacy", StringComparison.Ordinal)
                    && !string.Equals(mode, "Shadow", StringComparison.Ordinal);
            });

        // Legacy (no entitlement row yet) + Shadow allow legacy renewals and idempotent replay.
        Guid firstRenewOp = Guid.NewGuid();
        PlatformSubscriptionMutationResult first = await serviceWithEvaluator.RenewAsync(
            PlatformOperator(), tenantId, firstRenewOp,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "synthetic legacy seed");
        Assert.False(first.AlreadyApplied);

        await ExecuteAsync(db.RegistryAdmin, """
            INSERT INTO director.entitlement_sources (tenant_id, mode)
            VALUES (@tenant_id, 'Shadow')
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });

        Guid shadowExtendOp = Guid.NewGuid();
        PlatformSubscriptionMutationResult extended = await serviceWithEvaluator.ExtendAsync(
            PlatformOperator(), tenantId, shadowExtendOp,
            PeriodStart, PeriodEnd.AddMonths(1), GraceEnd.AddMonths(1), RetentionEnd.AddMonths(1), "synthetic shadow extend");
        Assert.False(extended.AlreadyApplied);

        // Cutover moves Shadow -> Personal.
        await ExecuteAsync(db.RegistryAdmin, """
            UPDATE director.entitlement_sources
            SET mode = 'Personal', migration_operation_id = gen_random_uuid()
            WHERE tenant_id = @tenant_id
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });

        // Both new writes and replay of earlier operationIds fail closed.
        await Assert.ThrowsAsync<LegacySubscriptionFrozenException>(() =>
            serviceWithEvaluator.RenewAsync(PlatformOperator(), tenantId, Guid.NewGuid(),
                PeriodStart, PeriodEnd.AddYears(1), GraceEnd.AddYears(1), RetentionEnd.AddYears(1), "blocked new renew"));
        await Assert.ThrowsAsync<LegacySubscriptionFrozenException>(() =>
            serviceWithEvaluator.RenewAsync(PlatformOperator(), tenantId, firstRenewOp,
                PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, "blocked replay"));

        // Even without the app-level check, 17-guards.sql DB trigger blocks with 42501 and PlatformAdminService translates it.
        var unguardedService = new PlatformAdminService(store, ledgerEnabled: true);
        LegacySubscriptionFrozenException triggerEx = await Assert.ThrowsAsync<LegacySubscriptionFrozenException>(() =>
            unguardedService.RenewAsync(PlatformOperator(), tenantId, Guid.NewGuid(),
                PeriodStart, PeriodEnd.AddYears(1), GraceEnd.AddYears(1), RetentionEnd.AddYears(1), "blocked by db trigger"));
        PostgresException pgEx = Assert.IsType<PostgresException>(triggerEx.InnerException);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, pgEx.SqlState);
    }

    private static ActorIdentityIsolated PlatformOperator() =>
        ActorIdentityIsolated.FromPlatformOperator(Guid.Parse("88888888-8888-4888-8888-888888888888"));

    private static async Task ApplySchemasAsync(string connectionString)
    {
        string migrationSql = ReadFile("dotnet", "src", "Pencil2.Server", "Tenancy", "Subscriptions", "subscription-registry-migration.sql.txt");
        string coreSql = ReadFile("dotnet", "src", "Pencil2.Server", "DirectorLicensing", "Schema", "00-core.sql");
        string guardsSql = ReadFile("dotnet", "src", "Pencil2.Server", "DirectorLicensing", "Schema", "17-guards.sql");
        await ExecuteAsync(connectionString, migrationSql + "\n" + coreSql + "\n" + guardsSql);
    }

    private static string ReadFile(params string[] segments)
    {
        DirectoryInfo? directory = new(Path.GetDirectoryName(ThisFilePath())!);
        while (directory is not null)
        {
            string candidate = Path.Combine(new[] { directory.FullName }.Concat(segments).ToArray());
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not find '{Path.Combine(segments)}'.");
    }

    private static string ThisFilePath([CallerFilePath] string path = "") => path;

    private static async Task<Guid> InsertTenantAsync(string connectionString, string prefix)
    {
        Guid tenantId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await ExecuteAsync(connectionString, """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref)
            VALUES (@tenant_id, @login_code, 'Trial', 'Synthetic D1 tenant', 'Active',
                    @cluster_id, @database_name, 'vault://synthetic-d1')
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = prefix + "-" + suffix },
            new NpgsqlParameter("cluster_id", NpgsqlDbType.Text) { Value = "d1-" + suffix.ToLowerInvariant() },
            new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = "d1_school_" + suffix.ToLowerInvariant() });
        return tenantId;
    }

    private static async Task<Guid> InsertDirectorAsync(string connectionString)
    {
        Guid directorId = Guid.NewGuid();
        await ExecuteAsync(connectionString, """
            INSERT INTO director.accounts (id, full_name, contact, verified_at, password_hash, status)
            VALUES (@id, 'Synthetic Director', @contact, @verified_at, 'synthetic-hash', 'Active')
            """,
            new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = directorId },
            new NpgsqlParameter("contact", NpgsqlDbType.Text) { Value = $"dir-{directorId:N}@synthetic.test" },
            new NpgsqlParameter("verified_at", NpgsqlDbType.TimestampTz) { Value = PeriodStart });
        return directorId;
    }

    private static async Task ExecuteAsync(string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (NpgsqlParameter p in parameters)
        {
            cmd.Parameters.Add(p);
        }

        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class StubEntitlementEvaluator(DirectorEntitlementMode mode) : ITenantEntitlementEvaluator
    {
        internal DirectorEntitlementMode Mode { get; set; } = mode;

        public Task<DirectorEntitlementDecision> EvaluateAsync(
            Guid tenantId,
            TenantOperationalState operational,
            bool isWrite,
            CancellationToken ct = default) =>
            EvaluateAsync(tenantId, operational, isWrite, context: null, ct);

        public Task<DirectorEntitlementDecision> EvaluateAsync(
            Guid tenantId,
            TenantOperationalState operational,
            bool isWrite,
            DirectorEntitlementEvaluationContext? context,
            CancellationToken ct = default) =>
            Task.FromResult(new DirectorEntitlementDecision(
                Mode: Mode,
                ModeRowPresent: true,
                GoverningSource: DirectorEntitlementSource.Personal,
                Allowed: false,
                IsWrite: isWrite,
                IsReadOnlyOutcome: false,
                IsGraceWarningRequired: false,
                ReasonCode: "Stubbed",
                Detail: "Stubbed entitlement mode.",
                LicenseKind: DirectorLicenseKind.Unknown,
                DirectorId: null,
                AssignmentId: null,
                AssignmentVersion: null,
                LegacyAllowed: null,
                LegacyReasonCode: null,
                PersonalAllowed: null,
                PersonalReasonCode: null,
                ShadowDiffers: false,
                GateEnabled: true,
                LegacyDecision: null));
    }
}
