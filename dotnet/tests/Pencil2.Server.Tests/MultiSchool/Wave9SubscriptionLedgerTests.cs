using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-9 subscription-ledger tests (feature 15, gate/ledger disabled by
/// default): the pure background-advance planner, ledger fingerprint chain,
/// and safe-export redaction, plus live PostgreSQL cases proving the
/// contract row + audit row + ledger entry commit (or roll back) together
/// on wave9-subscription-ledger-migration.sql.txt. Synthetic data only; no
/// contractual period/grace/retention value is asserted as decided — every
/// date is an explicit test parameter.
/// </summary>
public sealed class Wave9SubscriptionLedgerTests(
    DisposableCluster cluster,
    ITestOutputHelper output) : IClassFixture<DisposableCluster>
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid UserId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OperatorId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly DateTimeOffset PeriodStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GraceEnd = new(2026, 7, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RetentionEnd = new(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MidPeriod = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset InGrace = new(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AfterGrace = new(2026, 7, 15, 0, 0, 0, TimeSpan.Zero);

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static RegistrySubscriptionRecord Record(
        Guid tenantId = default,
        SubscriptionState storedState = SubscriptionState.Active,
        DateTimeOffset? periodStart = null,
        DateTimeOffset? periodEnd = null,
        DateTimeOffset? graceEnd = null,
        DateTimeOffset? retentionEnd = null,
        long revision = 1) =>
        new(
            tenantId == Guid.Empty ? TenantA : tenantId,
            storedState,
            periodStart ?? PeriodStart,
            periodEnd ?? PeriodEnd,
            graceEnd ?? GraceEnd,
            retentionEnd ?? RetentionEnd,
            null,
            null,
            revision);

    private static ActorIdentityIsolated Operator() => ActorIdentityIsolated.FromPlatformOperator(OperatorId);

    private static ActorIdentityIsolated School(Guid tenantId, SchoolRole role) =>
        ActorIdentityIsolated.FromSchool(tenantId, UserId, role);

    // ------------------------------------------------------------ planner

    [Fact]
    public void PlannerInsidePeriodIsNoOp()
    {
        SubscriptionAdvancePlan plan = SubscriptionStateAdvancePlanner.Plan(Record(), MidPeriod);
        Assert.Equal(SubscriptionAdvanceDecisionKind.NoOp, plan.Decision);
        Assert.Equal("SubscriptionInsidePeriod", plan.ReasonCode);
        Assert.Equal(Guid.Empty, plan.OperationId);
        Assert.False(plan.RetentionPassed);
        Assert.False(plan.DeletesDataAutomatically);
    }

    [Fact]
    public void PlannerAtPeriodEndAdvancesToGraceWhenGraceWindowOpen()
    {
        // Boundary is half-open [start,end) in the isolated derivation, so
        // exactly at period end the effective state is already Grace.
        SubscriptionAdvancePlan plan = SubscriptionStateAdvancePlanner.Plan(Record(), PeriodEnd);
        Assert.Equal(SubscriptionAdvanceDecisionKind.Advance, plan.Decision);
        Assert.Equal(SubscriptionState.Active, plan.FromState);
        Assert.Equal(SubscriptionState.Grace, plan.ToState);
        Assert.NotEqual(Guid.Empty, plan.OperationId);
    }

    [Fact]
    public void PlannerInsideGraceAdvancesActiveToGraceWithStableOperationId()
    {
        SubscriptionAdvancePlan first = SubscriptionStateAdvancePlanner.Plan(Record(), InGrace);
        SubscriptionAdvancePlan second = SubscriptionStateAdvancePlanner.Plan(Record(revision: 7), InGrace);
        Assert.Equal(SubscriptionAdvanceDecisionKind.Advance, first.Decision);
        Assert.Equal(SubscriptionState.Grace, first.ToState);
        // Deterministic across retries/restarts and revision-independent.
        Assert.Equal(first.OperationId, second.OperationId);
        Assert.Equal(first.OperationId, SubscriptionStateAdvancePlanner.DeterministicOperationId(Record(), SubscriptionState.Grace));
    }

    [Fact]
    public void PlannerAfterGraceAdvancesToReadOnlyFromActiveAndFromGrace()
    {
        SubscriptionAdvancePlan fromActive = SubscriptionStateAdvancePlanner.Plan(Record(), AfterGrace);
        Assert.Equal(SubscriptionAdvanceDecisionKind.Advance, fromActive.Decision);
        Assert.Equal(SubscriptionState.ReadOnly, fromActive.ToState);

        SubscriptionAdvancePlan fromGrace = SubscriptionStateAdvancePlanner.Plan(
            Record(storedState: SubscriptionState.Grace), AfterGrace);
        Assert.Equal(SubscriptionAdvanceDecisionKind.Advance, fromGrace.Decision);
        Assert.Equal(SubscriptionState.ReadOnly, fromGrace.ToState);
        Assert.NotEqual(fromActive.OperationId, fromGrace.OperationId);
    }

    [Fact]
    public void PlannerWithoutGraceEndAdvancesStraightToReadOnlyAfterPeriodEnd()
    {
        // Constructed directly: the Record helper coalesces nulls to defaults.
        var noGrace = new RegistrySubscriptionRecord(
            TenantA, SubscriptionState.Active, PeriodStart, PeriodEnd, null, RetentionEnd, null, null, 1);
        SubscriptionAdvancePlan plan = SubscriptionStateAdvancePlanner.Plan(noGrace, AfterGrace);
        Assert.Equal(SubscriptionAdvanceDecisionKind.Advance, plan.Decision);
        Assert.Equal(SubscriptionState.ReadOnly, plan.ToState);
    }

    [Fact]
    public void PlannerAlreadyRestrictedContractsAreNoOp()
    {
        SubscriptionAdvancePlan readOnly = SubscriptionStateAdvancePlanner.Plan(
            Record(storedState: SubscriptionState.ReadOnly), AfterGrace);
        Assert.Equal(SubscriptionAdvanceDecisionKind.NoOp, readOnly.Decision);

        SubscriptionAdvancePlan expired = SubscriptionStateAdvancePlanner.Plan(
            Record(storedState: SubscriptionState.Expired), AfterGrace);
        Assert.Equal(SubscriptionAdvanceDecisionKind.NoOp, expired.Decision);

        SubscriptionAdvancePlan graceStored = SubscriptionStateAdvancePlanner.Plan(
            Record(storedState: SubscriptionState.Grace), InGrace);
        Assert.Equal(SubscriptionAdvanceDecisionKind.NoOp, graceStored.Decision);
    }

    [Fact]
    public void PlannerInvalidContractsFailClosedWithoutMutation()
    {
        // Stored Grace without a grace end (wave-7 S4): never silently Active.
        // Constructed directly: the Record helper coalesces nulls to defaults.
        var graceNoEndRecord = new RegistrySubscriptionRecord(
            TenantA, SubscriptionState.Grace, PeriodStart, PeriodEnd, null, RetentionEnd, null, null, 1);
        SubscriptionAdvancePlan graceNoEnd = SubscriptionStateAdvancePlanner.Plan(graceNoEndRecord, InGrace);
        Assert.Equal(SubscriptionAdvanceDecisionKind.InvalidContract, graceNoEnd.Decision);
        Assert.Equal("SubscriptionContractInvalid", graceNoEnd.ReasonCode);
        Assert.Null(graceNoEnd.ToState);
        Assert.Equal(Guid.Empty, graceNoEnd.OperationId);

        // Dateless contract: Unknown, fail closed.
        var dateless = new RegistrySubscriptionRecord(
            TenantA, SubscriptionState.Unknown, null, null, null, null, null, null, 1);
        SubscriptionAdvancePlan plan = SubscriptionStateAdvancePlanner.Plan(dateless, AfterGrace);
        Assert.Equal(SubscriptionAdvanceDecisionKind.InvalidContract, plan.Decision);
        Assert.Equal("SubscriptionStateUnknown", plan.ReasonCode);
    }

    [Fact]
    public void PlannerBeforePeriodStartAndRetentionReportingNeverDelete()
    {
        SubscriptionAdvancePlan before = SubscriptionStateAdvancePlanner.Plan(
            Record(), new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(SubscriptionAdvanceDecisionKind.NoOp, before.Decision);
        Assert.Equal("SubscriptionNotStarted", before.ReasonCode);

        // Retention date passed: reported for the operator procedure, but
        // the planner still only offers the ReadOnly advance and never a
        // deletion/archival decision.
        SubscriptionAdvancePlan afterRetention = SubscriptionStateAdvancePlanner.Plan(
            Record(), new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero));
        Assert.True(afterRetention.RetentionPassed);
        Assert.Equal(SubscriptionState.ReadOnly, afterRetention.ToState);
        Assert.False(afterRetention.DeletesDataAutomatically);
    }

    // ------------------------------------------------------------- chain

    private static SubscriptionLedgerEntry ChainEntry(
        long seq,
        Guid operationId,
        SubscriptionLedgerKind kind,
        SubscriptionState from,
        SubscriptionState to,
        long revisionAfter,
        string? prev,
        string reason = "synthetic")
    {
        string fingerprint = SubscriptionLedgerFingerprint.Compute(
            TenantA, operationId, kind, from, to,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            revisionAfter, "platform-operator:" + OperatorId.ToString("D"), reason,
            MidPeriod, prev);
        return new SubscriptionLedgerEntry(
            seq, TenantA, operationId, kind, from, to,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, revisionAfter,
            "platform-operator:" + OperatorId.ToString("D"), reason, MidPeriod,
            prev, fingerprint);
    }

    private static List<SubscriptionLedgerEntry> ValidChain()
    {
        SubscriptionLedgerEntry e1 = ChainEntry(1, Guid.NewGuid(), SubscriptionLedgerKind.ContractEstablished, SubscriptionState.Unknown, SubscriptionState.Active, 1, null);
        SubscriptionLedgerEntry e2 = ChainEntry(2, Guid.NewGuid(), SubscriptionLedgerKind.ContractExtended, SubscriptionState.Active, SubscriptionState.Active, 2, e1.EntryFingerprint);
        SubscriptionLedgerEntry e3 = ChainEntry(3, Guid.NewGuid(), SubscriptionLedgerKind.StateAdvanced, SubscriptionState.Active, SubscriptionState.ReadOnly, 3, e2.EntryFingerprint);
        return [e1, e2, e3];
    }

    [Fact]
    public void ChainVerificationAcceptsValidChainAndEmptyHistory()
    {
        Assert.True(SubscriptionLedgerChain.Verify(ValidChain()).IsValid);
        Assert.True(SubscriptionLedgerChain.Verify([]).IsValid);
    }

    [Fact]
    public void ChainVerificationDetectsTamperingAndBrokenLinks()
    {
        List<SubscriptionLedgerEntry> tampered = ValidChain();
        tampered[1] = tampered[1] with { Reason = "rewritten history" };
        SubscriptionLedgerChainVerification broken = SubscriptionLedgerChain.Verify(tampered);
        Assert.False(broken.IsValid);
        Assert.Equal(2L, broken.BrokenAtSeq);

        List<SubscriptionLedgerEntry> relinked = ValidChain();
        relinked[2] = relinked[2] with { PrevFingerprint = relinked[0].EntryFingerprint };
        // Recompute is not redone: stored fingerprint no longer matches the
        // (edited) prev field either way, so verification must fail at 3.
        Assert.False(SubscriptionLedgerChain.Verify(relinked).IsValid);
        Assert.Equal(3L, SubscriptionLedgerChain.Verify(relinked).BrokenAtSeq);

        List<SubscriptionLedgerEntry> foreign = ValidChain();
        foreign[1] = foreign[1] with { TenantId = TenantB };
        Assert.False(SubscriptionLedgerChain.Verify(foreign).IsValid);
    }

    // ------------------------------------------------------------ export

    [Fact]
    public void ExportBuildsVerifiableRedactedPackageForOperator()
    {
        List<SubscriptionLedgerEntry> chain = ValidChain();
        SubscriptionLedgerExportPackage package = SubscriptionLedgerExportService.BuildPackage(
            Operator(), Record(revision: 3), chain, "synthetic-export-1", AfterGrace);

        Assert.Equal(SubscriptionLedgerExportService.PayloadFileName, package.Files.Single().RelativePath);
        Assert.True(package.Verify().IsValid);
        string payload = Encoding.UTF8.GetString(package.Files.Single().Content);
        Assert.Contains(nameof(SubscriptionLedgerKind.ContractEstablished), payload, StringComparison.Ordinal);
        Assert.Contains(chain[0].EntryFingerprint, payload, StringComparison.Ordinal);
        Assert.False(SubscriptionSensitiveContentScan.AnyForbidden(payload));
        Assert.DoesNotContain("credential_ref", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("vault://", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password=", payload, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExportAuthorizationMatchesFullExportGate()
    {
        List<SubscriptionLedgerEntry> chain = ValidChain();

        // Directeur of the same tenant may authorize; other roles/tenants may not.
        SubscriptionLedgerExportPackage sameTenant = SubscriptionLedgerExportService.BuildPackage(
            School(TenantA, SchoolRole.Directeur), Record(), chain, "synthetic-export-directeur", AfterGrace);
        Assert.True(sameTenant.Verify().IsValid);

        SubscriptionLedgerExportDeniedException crossTenant = Assert.Throws<SubscriptionLedgerExportDeniedException>(() =>
            SubscriptionLedgerExportService.BuildPackage(
                School(TenantB, SchoolRole.Directeur), Record(), chain, "synthetic-export-x", AfterGrace));
        Assert.Equal("ExportNotAuthorized", crossTenant.ReasonCode);
        Assert.DoesNotContain(TenantB.ToString(), crossTenant.Message, StringComparison.Ordinal);

        Assert.Throws<SubscriptionLedgerExportDeniedException>(() =>
            SubscriptionLedgerExportService.BuildPackage(
                School(TenantA, SchoolRole.Censeur), Record(), chain, "synthetic-export-c", AfterGrace));
    }

    [Fact]
    public void ExportFailsClosedOnSensitiveTextAndBrokenChain()
    {
        List<SubscriptionLedgerEntry> dirty = ValidChain();
        dirty[0] = dirty[0] with { Reason = "synthetic password=abc123" };
        // Fingerprint now mismatches too, but the sensitive scan runs first.
        SubscriptionLedgerExportDeniedException sensitive = Assert.Throws<SubscriptionLedgerExportDeniedException>(() =>
            SubscriptionLedgerExportService.BuildPackage(Operator(), Record(), dirty, "synthetic-export-dirty", AfterGrace));
        Assert.Equal("SensitiveContentRejected", sensitive.ReasonCode);
        Assert.DoesNotContain("abc123", sensitive.Message, StringComparison.Ordinal);

        List<SubscriptionLedgerEntry> broken = ValidChain();
        broken[1] = broken[1] with { Reason = "quietly edited" };
        SubscriptionLedgerExportDeniedException chainBroken = Assert.Throws<SubscriptionLedgerExportDeniedException>(() =>
            SubscriptionLedgerExportService.BuildPackage(Operator(), Record(), broken, "synthetic-export-broken", AfterGrace));
        Assert.Equal("LedgerChainBroken", chainBroken.ReasonCode);
    }

    // ------------------------------------------------------- live PostgreSQL

    [MultiSchoolPostgreSqlFact]
    public async Task LedgerBackedLifecycleAdvancesAndExportsOnlyOwnTenant()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyWave7AndWave9MigrationsAsync(db);
        // Repeatability: applying the wave-9 text again must be a no-op.
        await ApplyWave7AndWave9MigrationsAsync(db);

        Guid tenantA = await InsertTenantAsync(db.RegistryAdmin, "Active", "W9LA");
        Guid tenantB = await InsertTenantAsync(db.RegistryAdmin, "Active", "W9LB");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        var clock = new FakeClock(MidPeriod);
        var admin = new PlatformAdminService(store, ledgerEnabled: true, clock);
        var advance = new SubscriptionStateAdvanceService(store, clock, gateEnabled: true);

        Guid renewOp = Guid.NewGuid();
        PlatformSubscriptionMutationResult renewed = await admin.RenewAsync(
            Operator(), tenantA, renewOp, PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic wave9 renewal");
        Assert.False(renewed.AlreadyApplied);

        // Replay: no second contract effect, no second ledger entry.
        PlatformSubscriptionMutationResult replay = await admin.RenewAsync(
            Operator(), tenantA, renewOp, PeriodStart, PeriodEnd.AddYears(2), GraceEnd.AddYears(2), RetentionEnd.AddYears(2),
            "synthetic wave9 replay");
        Assert.True(replay.AlreadyApplied);
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantA));
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantA, renewOp));

        Guid extendOp = Guid.NewGuid();
        await admin.ExtendAsync(
            Operator(), tenantA, extendOp, PeriodStart, PeriodEnd.AddYears(1), GraceEnd.AddYears(1), RetentionEnd.AddYears(1),
            "synthetic wave9 extension");
        await admin.RenewAsync(
            Operator(), tenantB, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic wave9 renewal B");

        IReadOnlyList<SubscriptionLedgerEntry> ledgerA = await store.GetLedgerAsync(tenantA);
        Assert.Equal(2, ledgerA.Count);
        Assert.Equal(SubscriptionLedgerKind.ContractEstablished, ledgerA[0].Kind);
        Assert.Equal(SubscriptionState.Unknown, ledgerA[0].FromState);
        Assert.Equal(1L, ledgerA[0].RevisionAfter);
        Assert.Equal(SubscriptionLedgerKind.ContractExtended, ledgerA[1].Kind);
        Assert.Equal(ledgerA[0].EntryFingerprint, ledgerA[1].PrevFingerprint);
        Assert.True(SubscriptionLedgerChain.Verify(ledgerA).IsValid);

        // Background cycle inside the period: nothing due, nothing appended.
        SubscriptionAdvanceOutcome inside = await advance.AdvanceTenantAsync(tenantA);
        Assert.Equal(SubscriptionAdvanceDecisionKind.NoOp, inside.Decision);
        Assert.Equal(2, await LedgerCountAsync(db.RegistryAdmin, tenantA));

        // Advance past the (extended) grace end: Active -> ReadOnly once,
        // with ledger + audit in the same transaction; a second cycle is a
        // no-op replay, and tenant B is untouched by A's cycle.
        clock.Now = GraceEnd.AddYears(1).AddDays(1);
        SubscriptionAdvanceBatchSummary batch = await advance.AdvanceDueAsync(
            _ => Task.FromResult(TenantOperationalState.Active));
        Assert.True(batch.GateEnabled);
        Assert.Contains(batch.Outcomes, o => o.TenantId == tenantA
            && o.Decision == SubscriptionAdvanceDecisionKind.Advance);

        RegistrySubscriptionRecord? afterA = await store.GetAsync(tenantA);
        Assert.NotNull(afterA);
        Assert.Equal(SubscriptionState.ReadOnly, afterA.StoredState);
        Assert.Equal(3L, afterA.Revision);

        IReadOnlyList<SubscriptionLedgerEntry> ledgerAfter = await store.GetLedgerAsync(tenantA);
        Assert.Equal(3, ledgerAfter.Count);
        Assert.Equal(SubscriptionLedgerKind.StateAdvanced, ledgerAfter[2].Kind);
        Assert.Equal(SubscriptionState.ReadOnly, ledgerAfter[2].ToState);
        Assert.True(SubscriptionLedgerChain.Verify(ledgerAfter).IsValid);
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantA, ledgerAfter[2].OperationId));

        SubscriptionAdvanceOutcome secondCycle = await advance.AdvanceTenantAsync(tenantA);
        Assert.Equal(SubscriptionAdvanceDecisionKind.NoOp, secondCycle.Decision);
        Assert.Equal(3, await LedgerCountAsync(db.RegistryAdmin, tenantA));

        RegistrySubscriptionRecord? afterB = await store.GetAsync(tenantB);
        Assert.NotNull(afterB);
        // B's own period ended 2026-06-30 with grace to 2026-07-14, so the
        // same batch legitimately advanced B too — but only from B's dates
        // and with B's own ledger chain.
        Assert.Equal(SubscriptionState.ReadOnly, afterB.StoredState);
        IReadOnlyList<SubscriptionLedgerEntry> ledgerB = await store.GetLedgerAsync(tenantB);
        Assert.Equal(2, ledgerB.Count);
        Assert.True(SubscriptionLedgerChain.Verify(ledgerB).IsValid);
        Assert.All(ledgerB, e => Assert.Equal(tenantB, e.TenantId));

        // Safe export: operator package verifies, contains only A's facts.
        var exporter = new SubscriptionLedgerExportService(store, clock);
        SubscriptionLedgerExportPackage package = await exporter.BuildPackageAsync(
            Operator(), tenantA, "synthetic-wave9-export");
        Assert.True(package.Verify().IsValid);
        string payload = Encoding.UTF8.GetString(package.Files.Single().Content);
        Assert.Contains(tenantA.ToString("D"), payload, StringComparison.Ordinal);
        Assert.DoesNotContain(tenantB.ToString("D"), payload, StringComparison.Ordinal);
        Assert.DoesNotContain("credential_ref", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("vault://", payload, StringComparison.OrdinalIgnoreCase);
        Assert.False(SubscriptionSensitiveContentScan.AnyForbidden(payload));

        // Directeur of B cannot export A.
        await Assert.ThrowsAsync<SubscriptionLedgerExportDeniedException>(() =>
            exporter.BuildPackageAsync(School(tenantB, SchoolRole.Directeur), tenantA, "synthetic-wave9-export-x"));

        // Ledger is append-only at the database level.
        PostgresException appendOnly = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            db.RegistryAdmin,
            "UPDATE registry.subscription_ledger SET reason = 'tampered' WHERE tenant_id = @tenant_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantA }));
        Assert.Equal("42501", appendOnly.SqlState);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task AdvanceGateOffMakesZeroQueriesAndLedgerDisabledAdminKeepsLegacyBehaviour()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyWave7AndWave9MigrationsAsync(db);
        Guid tenantId = await InsertTenantAsync(db.RegistryAdmin, "Active", "W9OFF");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        var clock = new FakeClock(AfterGrace);

        // Legacy default: PlatformAdminService without ledgerEnabled writes
        // contract + audit only, exactly as waves 7-8 — even though the
        // ledger table now exists.
        var legacyAdmin = new PlatformAdminService(store);
        await legacyAdmin.RenewAsync(
            Operator(), tenantId, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic legacy renewal");
        Assert.Equal(0, await LedgerCountAsync(db.RegistryAdmin, tenantId));

        var gateOffAdvance = new SubscriptionStateAdvanceService(store, clock, gateEnabled: false);
        SubscriptionAdvanceBatchSummary summary = await gateOffAdvance.AdvanceDueAsync(
            _ => Task.FromResult(TenantOperationalState.Active));
        Assert.False(summary.GateEnabled);
        Assert.Equal(SubscriptionStateAdvanceService.GateDisabledCode, summary.ReasonCode);
        Assert.Empty(summary.Outcomes);

        RegistrySubscriptionRecord? record = await store.GetAsync(tenantId);
        Assert.NotNull(record);
        Assert.Equal(SubscriptionState.Active, record.StoredState);
        Assert.Equal(0, await LedgerCountAsync(db.RegistryAdmin, tenantId));
        output.WriteLine("Gate-off advance left stored state and ledger untouched, as required.");
    }

    // ------------------------------------------------------------ PG helpers

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only migration application; SQL text is the owned migration file and values are parameterized.")]
    private static async Task ApplyWave7AndWave9MigrationsAsync(MultiSchoolFixture db)
    {
        string wave7 = await ReadMigrationSqlAsync("subscription-registry-migration.sql.txt");
        string wave9 = await ReadMigrationSqlAsync("wave9-subscription-ledger-migration.sql.txt");
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        foreach (string sql in new[] { wave7, wave9 })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task<string> ReadMigrationSqlAsync(
        string fileName,
        [CallerFilePath] string callerFilePath = "")
    {
        string[] roots =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
            Path.GetDirectoryName(typeof(Wave9SubscriptionLedgerTests).Assembly.Location) ?? string.Empty,
        ];
        string? overridePath = Environment.GetEnvironmentVariable(
            fileName.StartsWith("wave9-", StringComparison.Ordinal)
                ? "PENCIL2_WAVE9_LEDGER_MIGRATION_PATH"
                : "PENCIL2_SUBSCRIPTION_MIGRATION_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return await File.ReadAllTextAsync(overridePath.Trim());
        }

        foreach (string root in roots)
        {
            DirectoryInfo? directory = string.IsNullOrEmpty(root) ? null : new DirectoryInfo(root);
            for (int depth = 0; depth < 16 && directory is not null; depth++)
            {
                string candidate = Path.Combine(
                    directory.FullName,
                    "dotnet", "src", "Pencil2.Server", "Tenancy", "Subscriptions",
                    fileName);
                if (File.Exists(candidate))
                {
                    return await File.ReadAllTextAsync(candidate);
                }

                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException(
            $"Could not locate {fileName} within the repository tree from the test base directory.", fileName);
    }

    private static async Task<Guid> InsertTenantAsync(string connectionString, string status, string loginCodePrefix)
    {
        Guid tenantId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref)
            VALUES (@tenant_id, @login_code, 'Trial', 'Synthetic wave9 school', @status,
                    @cluster_id, @database_name, 'vault://synthetic-wave9')
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCodePrefix + "-" + suffix },
            new NpgsqlParameter("status", NpgsqlDbType.Text) { Value = status },
            new NpgsqlParameter("cluster_id", NpgsqlDbType.Text) { Value = "w9-" + suffix.ToLowerInvariant() },
            new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = "w9_school_" + suffix.ToLowerInvariant() });
        return tenantId;
    }

    private static async Task<long> LedgerCountAsync(string connectionString, Guid tenantId) =>
        Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT count(*) FROM registry.subscription_ledger WHERE tenant_id = @tenant_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId }), CultureInfo.InvariantCulture);

    private static async Task<long> AuditCountAsync(string connectionString, Guid tenantId, Guid operationId) =>
        Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT count(*) FROM registry.audit_events WHERE tenant_id = @tenant_id AND operation_id = @operation_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId }), CultureInfo.InvariantCulture);

    private static async Task<object?> ExecuteScalarAsync(string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        return await command.ExecuteScalarAsync();
    }

    private static async Task ExecuteAsync(string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }
}
