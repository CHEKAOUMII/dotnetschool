using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Migrator.Schools.DirectorLicenses.Cutover;
using Pencil2.Migrator.Schools.DirectorLicenses.Discovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Synthetic PostgreSQL 19 scenarios for unit 17B (verification
/// V21/V22/V24/V25), gated exactly like
/// <see cref="DirectorLicenseDiscoveryPostgresTests"/>: skipped unless
/// <c>PENCIL2_TEST_POSTGRES_CS</c> is set (honored strictly when
/// <c>PENCIL2_REQUIRE_POSTGRES_TESTS=1</c>). Each test builds a throwaway
/// registry with the real schema plus the shared <c>director</c> core tables,
/// runs the real 17A matcher to produce the report the cutover consumes, and
/// drives <see cref="DirectorLicensePostgresCutover"/>. No live tenant is
/// ever touched.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class DirectorLicenseCutoverPostgresTests
{
    private static readonly DateTimeOffset Start = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = new(2027, 9, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 9, 15, 12, 0, 0, TimeSpan.Zero);

    // The shared director core tables of Schema/00-core.sql that 17B writes,
    // copied verbatim (subset) so the fixture does not depend on file layout.
    private const string DirectorCoreSql = """
        CREATE SCHEMA IF NOT EXISTS director;
        CREATE TABLE IF NOT EXISTS director.accounts (
            id uuid PRIMARY KEY,
            full_name text NOT NULL,
            contact text NOT NULL UNIQUE,
            verified_at timestamptz,
            password_hash text NOT NULL,
            security_version bigint NOT NULL DEFAULT 1,
            status text NOT NULL DEFAULT 'Pending',
            created_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE TABLE IF NOT EXISTS director.assignments (
            id uuid PRIMARY KEY,
            director_id uuid NOT NULL REFERENCES director.accounts(id),
            tenant_id uuid NOT NULL,
            local_user_id bigint,
            status text NOT NULL,
            version bigint NOT NULL DEFAULT 1,
            starts_at timestamptz,
            ends_at timestamptz,
            CHECK (ends_at IS NULL OR starts_at IS NULL OR ends_at >= starts_at)
        );
        CREATE UNIQUE INDEX IF NOT EXISTS assignments_one_school_leader
            ON director.assignments(tenant_id) WHERE status IN ('Active','Ending');
        CREATE INDEX IF NOT EXISTS assignments_person ON director.assignments(director_id, status);
        CREATE TABLE IF NOT EXISTS director.licenses (
            director_id uuid PRIMARY KEY REFERENCES director.accounts(id),
            kind text NOT NULL CHECK (kind IN ('Paid','Trial','Grant')),
            starts_at timestamptz NOT NULL,
            ends_at timestamptz NOT NULL,
            revision bigint NOT NULL DEFAULT 1,
            operation_id uuid NOT NULL UNIQUE,
            CHECK (ends_at > starts_at)
        );
        CREATE TABLE IF NOT EXISTS director.license_ledger (
            operation_id uuid PRIMARY KEY,
            director_id uuid NOT NULL REFERENCES director.accounts(id),
            request_id uuid UNIQUE,
            kind text NOT NULL,
            starts_at timestamptz NOT NULL,
            ends_at timestamptz NOT NULL,
            payment_ref text UNIQUE,
            created_at timestamptz NOT NULL DEFAULT now(),
            CHECK (ends_at > starts_at)
        );
        CREATE INDEX IF NOT EXISTS license_ledger_person ON director.license_ledger(director_id);
        CREATE TABLE IF NOT EXISTS director.entitlement_sources (
            tenant_id uuid PRIMARY KEY,
            mode text NOT NULL CHECK (mode IN ('Legacy','Shadow','Personal','Frozen')),
            revision bigint NOT NULL DEFAULT 1,
            migration_operation_id uuid UNIQUE,
            switched_at timestamptz
        );
        CREATE OR REPLACE FUNCTION director.reject_history_change()
        RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Director history is append-only' USING ERRCODE='42501';
        END;
        $$;
        DROP TRIGGER IF EXISTS immutable_ledger ON director.license_ledger;
        CREATE TRIGGER immutable_ledger BEFORE UPDATE OR DELETE OR TRUNCATE ON director.license_ledger
            FOR EACH STATEMENT EXECUTE FUNCTION director.reject_history_change();
        """;

    [Fact]
    public async Task ShadowThenPersonalPreservesPaidBalanceOnceSuspendedTenantStaysSuspendedNeighbourStaysLegacy()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();
        Guid directorA = Guid.NewGuid();
        await SetupRegistryAsync(database.ConnectionString);
        await InsertTenantAsync(database.ConnectionString, tenantA, "CUT-A", "Suspended");
        await InsertTenantAsync(database.ConnectionString, tenantB, "CUT-B", "Active");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, tenantA, Start, End, "a");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, tenantB, Start, End, "b");
        await InsertDirectorAccountAsync(database.ConnectionString, directorA, verified: true);

        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(tenantA, "Suspended", [Director("director-a")], Start, End),
            Institution(tenantB, "Active", [Director("director-b")], Start, End),
        ]);

        DirectorLicenseCutoverResult shadow = await CutoverAsync(database.ConnectionString,
            report, Request(Guid.NewGuid(), tenantA, report,
                DirectorLicenseEntitlementMode.Shadow, Mapping(directorA, 101)));
        Assert.Equal(DirectorLicenseCutoverOutcome.Applied, shadow.Outcome);
        Assert.Equal("Shadow", await ReadSourceModeAsync(database.ConnectionString, tenantA));
        Assert.Equal(0, await CountAsync(database.ConnectionString,
            "SELECT count(*) FROM director.licenses WHERE director_id = @director_id;", ("director_id", directorA)));
        Assert.Equal(0, await CountAsync(database.ConnectionString,
            "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id;", ("tenant_id", tenantA)));

        DirectorLicenseCutoverResult personal = await CutoverAsync(database.ConnectionString,
            report, Request(Guid.NewGuid(), tenantA, report,
                DirectorLicenseEntitlementMode.Personal, Mapping(directorA, 101)));
        Assert.Equal(DirectorLicenseCutoverOutcome.Applied, personal.Outcome);
        Assert.True(personal.LicensePreserved);
        Assert.True(personal.AssignmentLinked);
        Assert.Equal(Start, personal.PeriodStartUtc);
        Assert.Equal(End, personal.PeriodEndUtc);
        Assert.Equal("Personal", await ReadSourceModeAsync(database.ConnectionString, tenantA));
        Assert.Equal(
            "Paid",
            await ScalarTextAsync(database.ConnectionString,
                "SELECT kind FROM director.licenses WHERE director_id = @director_id;", ("director_id", directorA)));
        Assert.Equal(Start, await ScalarTimestampAsync(database.ConnectionString,
            "SELECT starts_at FROM director.licenses WHERE director_id = @director_id;", ("director_id", directorA)));
        Assert.Equal(End, await ScalarTimestampAsync(database.ConnectionString,
            "SELECT ends_at FROM director.licenses WHERE director_id = @director_id;", ("director_id", directorA)));
        Assert.Equal(1, await CountAsync(database.ConnectionString,
            "SELECT count(*) FROM director.license_ledger WHERE director_id = @director_id;", ("director_id", directorA)));
        Assert.Equal(
            DirectorLicenseCutoverAssignmentStatuses.Active,
            await ScalarTextAsync(database.ConnectionString,
                "SELECT status FROM director.assignments WHERE tenant_id = @tenant_id;", ("tenant_id", tenantA)));
        Assert.Equal(2, await CountAsync(database.ConnectionString,
            "SELECT count(*) FROM director.entitlement_rollovers WHERE tenant_id = @tenant_id;", ("tenant_id", tenantA)));

        // Operational suspension and the legacy contract row are untouched,
        // and the neighbour never left Legacy.
        Assert.Equal("Suspended", await ScalarTextAsync(database.ConnectionString,
            "SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id;", ("tenant_id", tenantA)));
        Assert.Equal(End, await ScalarTimestampAsync(database.ConnectionString,
            "SELECT period_end_utc FROM registry.tenant_subscriptions WHERE tenant_id = @tenant_id;", ("tenant_id", tenantA)));
        Assert.Null(await ReadSourceModeAsync(database.ConnectionString, tenantB));
    }

    [Fact]
    public async Task ReplaySameOperationIsIdempotentDoesNotDuplicateBalanceOrMarkers()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        Guid tenant = Guid.NewGuid();
        Guid director = Guid.NewGuid();
        await SetupRegistryAsync(database.ConnectionString);
        await InsertTenantAsync(database.ConnectionString, tenant, "CUT-REPLAY", "Active");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, tenant, Start, End, "a");
        await InsertDirectorAccountAsync(database.ConnectionString, director, verified: true);
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
            [Institution(tenant, "Active", [Director("director-a")], Start, End)]);

        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), tenant, report,
                    DirectorLicenseEntitlementMode.Shadow, Mapping(director, 7)))).Outcome);
        Guid personalOperation = Guid.NewGuid();
        DirectorLicenseCutoverRequest personalRequest = Request(personalOperation, tenant, report,
            DirectorLicenseEntitlementMode.Personal, Mapping(director, 7));
        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report, personalRequest)).Outcome);

        DirectorLicenseCutoverResult replay = await CutoverAsync(
            database.ConnectionString, report, personalRequest);
        Assert.Equal(DirectorLicenseCutoverOutcome.AlreadyApplied, replay.Outcome);
        Assert.Equal(DirectorLicenseEntitlementMode.Personal, replay.EffectiveModeAfter);
        Assert.Equal(1, await CountAsync(database.ConnectionString, "SELECT count(*) FROM director.licenses;"));
        Assert.Equal(1, await CountAsync(database.ConnectionString, "SELECT count(*) FROM director.license_ledger;"));
        Assert.Equal(1, await CountAsync(database.ConnectionString,
            "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id;", ("tenant_id", tenant)));
        Assert.Equal(2, await CountAsync(database.ConnectionString,
            "SELECT count(*) FROM director.entitlement_rollovers WHERE tenant_id = @tenant_id;", ("tenant_id", tenant)));
        Assert.Equal(End, await ScalarTimestampAsync(database.ConnectionString,
            "SELECT ends_at FROM director.licenses WHERE director_id = @director_id;", ("director_id", director)));

        DirectorLicenseCutoverResult reused = await CutoverAsync(database.ConnectionString, report,
            Request(personalOperation, tenant, report,
                DirectorLicenseEntitlementMode.Frozen, mapping: null));
        Assert.Equal(DirectorLicenseCutoverOutcome.Rejected, reused.Outcome);
        Assert.Contains(
            DirectorLicenseCutoverRejectReasons.OperationIdReusedWithDifferentInput, reused.Reasons);

        DirectorLicenseCutoverResult secondOperation = await CutoverAsync(database.ConnectionString, report,
            Request(Guid.NewGuid(), tenant, report,
                DirectorLicenseEntitlementMode.Personal, Mapping(director, 7)));
        Assert.Equal(DirectorLicenseCutoverOutcome.AlreadyApplied, secondOperation.Outcome);
        Assert.Equal(2, await CountAsync(database.ConnectionString,
            "SELECT count(*) FROM director.entitlement_rollovers WHERE tenant_id = @tenant_id;", ("tenant_id", tenant)));
    }

    [Fact]
    public async Task StaleReportLegacyChangeAfterDiscoveryRejectsWithoutWrites()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        Guid tenant = Guid.NewGuid();
        Guid director = Guid.NewGuid();
        await SetupRegistryAsync(database.ConnectionString);
        await InsertTenantAsync(database.ConnectionString, tenant, "CUT-STALE", "Active");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, tenant, Start, End, "a");
        await InsertDirectorAccountAsync(database.ConnectionString, director, verified: true);

        var snapshot = new List<DirectorLicenseLegacyInstitution>
        {
            Institution(tenant, "Active", [Director("director-a")], Start, End),
        };
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(snapshot);

        // A tampered fresh snapshot no longer matches the reviewed report.
        var tampered = new List<DirectorLicenseLegacyInstitution>
        {
            Institution(tenant, "Active", [Director("director-a")], Start, End.AddDays(1)),
        };
        DirectorLicenseCutoverResult freshStale = await CutoverAsync(
            database.ConnectionString, report, tampered,
            Request(Guid.NewGuid(), tenant, report,
                DirectorLicenseEntitlementMode.Shadow, Mapping(director, 9)));
        Assert.Equal(DirectorLicenseCutoverOutcome.Rejected, freshStale.Outcome);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.StaleSnapshotFingerprint, freshStale.Reasons);
        Assert.Null(await ReadSourceModeAsync(database.ConnectionString, tenant));

        // The registry itself moved after discovery: the in-transaction
        // re-read must refuse even though the report fingerprint is intact.
        await ExecuteAsync(database.ConnectionString,
            "UPDATE registry.tenant_subscriptions SET period_end_utc = @end WHERE tenant_id = @tenant_id;",
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = End.AddDays(30) });
                command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenant });
            });
        DirectorLicenseCutoverResult stale = await CutoverAsync(database.ConnectionString, report,
            Request(Guid.NewGuid(), tenant, report,
                DirectorLicenseEntitlementMode.Shadow, Mapping(director, 9)));
        Assert.Equal(DirectorLicenseCutoverOutcome.Rejected, stale.Outcome);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.StaleLegacyState, stale.Reasons);
        Assert.Null(await ReadSourceModeAsync(database.ConnectionString, tenant));
        Assert.Equal(0, await CountAsync(database.ConnectionString,
            "SELECT count(*) FROM director.entitlement_rollovers WHERE tenant_id = @tenant_id;", ("tenant_id", tenant)));
    }

    [Fact]
    public async Task FreezeAmbiguousBlocksLegacyWritesAfterGuardsAndNeighbourStillConverts()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        Guid ambiguous = Guid.NewGuid();
        Guid good = Guid.NewGuid();
        Guid legacyNeighbour = Guid.NewGuid();
        Guid goodDirector = Guid.NewGuid();
        await SetupRegistryAsync(database.ConnectionString);
        await InsertTenantAsync(database.ConnectionString, ambiguous, "CUT-AMB", "Active");
        await InsertTenantAsync(database.ConnectionString, good, "CUT-GOOD", "Active");
        await InsertTenantAsync(database.ConnectionString, legacyNeighbour, "CUT-LEG", "Active");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, ambiguous, Start, End, "a");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, good, Start, End, "b");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, legacyNeighbour, Start, End, "c");
        await InsertDirectorAccountAsync(database.ConnectionString, goodDirector, verified: true);

        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(ambiguous, "Active", [Director("amb-one"), Director("amb-two")], Start, End),
            Institution(good, "Active", [Director("good-director")], Start, End),
            Institution(legacyNeighbour, "Active", [Director("legacy-director")], Start, End),
        ]);

        DirectorLicenseCutoverResult conversion = await CutoverAsync(database.ConnectionString, report,
            Request(Guid.NewGuid(), ambiguous, report,
                DirectorLicenseEntitlementMode.Personal, Mapping(Guid.NewGuid(), 1)));
        Assert.Equal(DirectorLicenseCutoverOutcome.Rejected, conversion.Outcome);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.AmbiguousMatchState, conversion.Reasons);
        Assert.Null(await ReadSourceModeAsync(database.ConnectionString, ambiguous));

        await ExecuteAsync(database.ConnectionString, DirectorLicenseCutoverSchema.LegacyWriteGuardsSql);

        DirectorLicenseCutoverResult freeze = await CutoverAsync(database.ConnectionString, report,
            Request(Guid.NewGuid(), ambiguous, report,
                DirectorLicenseEntitlementMode.Frozen, mapping: null));
        Assert.Equal(DirectorLicenseCutoverOutcome.Applied, freeze.Outcome);
        Assert.Equal("Frozen", await ReadSourceModeAsync(database.ConnectionString, ambiguous));

        // The rollover marker itself is immutable.
        PostgresException markerTamper = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database.ConnectionString,
                "UPDATE director.entitlement_rollovers SET reason = 'tampered' WHERE tenant_id = @tenant_id;",
                command => command.Parameters.Add(
                    new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = ambiguous })));
        Assert.Equal("42501", markerTamper.SqlState);

        // Legacy renew/extend shapes are now rejected by the database for the
        // frozen tenant, while a still-Legacy neighbour keeps working.
        PostgresException renew = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database.ConnectionString,
                "UPDATE registry.tenant_subscriptions SET period_end_utc = @end WHERE tenant_id = @tenant_id;",
                command =>
                {
                    command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = End.AddDays(365) });
                    command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = ambiguous });
                }));
        Assert.Equal("42501", renew.SqlState);

        PostgresException ledgerInsert = await Assert.ThrowsAsync<PostgresException>(() =>
            ExecuteAsync(database.ConnectionString,
                """
                INSERT INTO registry.subscription_ledger
                    (tenant_id, operation_id, kind, from_state, to_state,
                     period_start_utc, period_end_utc, revision_after, actor, reason,
                     occurred_at_utc, prev_fingerprint, entry_fingerprint)
                VALUES
                    (@tenant_id, @operation_id, 'ContractRenewed', 'Active', 'Active',
                     @start, @end, 2, 'synthetic-cutover', 'synthetic-cutover',
                     @occurred, NULL, repeat('d', 64));
                """,
                command =>
                {
                    command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = ambiguous });
                    command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
                    command.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = Start });
                    command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = End.AddDays(365) });
                    command.Parameters.Add(new NpgsqlParameter("occurred", NpgsqlDbType.TimestampTz) { Value = Now });
                }));
        Assert.Equal("42501", ledgerInsert.SqlState);

        await ExecuteAsync(database.ConnectionString,
            "UPDATE registry.tenant_subscriptions SET period_end_utc = @end WHERE tenant_id = @tenant_id;",
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = End.AddDays(10) });
                command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = legacyNeighbour });
            });

        // Freezing the ambiguous tenant does not stop the neighbour.
        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), good, report,
                    DirectorLicenseEntitlementMode.Shadow, Mapping(goodDirector, 5)))).Outcome);
        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), good, report,
                    DirectorLicenseEntitlementMode.Personal, Mapping(goodDirector, 5)))).Outcome);
        Assert.Equal("Personal", await ReadSourceModeAsync(database.ConnectionString, good));
    }

    [Fact]
    public async Task TransitionMatrixDirectPersonalRejectedRollbackBeforeFinalAndFrozenTerminal()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        Guid tenant = Guid.NewGuid();
        Guid director = Guid.NewGuid();
        await SetupRegistryAsync(database.ConnectionString);
        await InsertTenantAsync(database.ConnectionString, tenant, "CUT-MATRIX", "Active");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, tenant, Start, End, "a");
        await InsertDirectorAccountAsync(database.ConnectionString, director, verified: true);
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
            [Institution(tenant, "Active", [Director("director-a")], Start, End)]);

        DirectorLicenseCutoverResult direct = await CutoverAsync(database.ConnectionString, report,
            Request(Guid.NewGuid(), tenant, report,
                DirectorLicenseEntitlementMode.Personal, Mapping(director, 3)));
        Assert.Equal(DirectorLicenseCutoverOutcome.Rejected, direct.Outcome);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.ShadowStepRequired, direct.Reasons);
        Assert.Null(await ReadSourceModeAsync(database.ConnectionString, tenant));

        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), tenant, report,
                    DirectorLicenseEntitlementMode.Shadow, Mapping(director, 3)))).Outcome);
        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), tenant, report,
                    DirectorLicenseEntitlementMode.Legacy, mapping: null))).Outcome);
        Assert.Equal("Legacy", await ReadSourceModeAsync(database.ConnectionString, tenant));

        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), tenant, report,
                    DirectorLicenseEntitlementMode.Shadow, Mapping(director, 3)))).Outcome);
        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), tenant, report,
                    DirectorLicenseEntitlementMode.Personal, Mapping(director, 3)))).Outcome);

        DirectorLicenseCutoverResult rollbackAfterFinal = await CutoverAsync(database.ConnectionString, report,
            Request(Guid.NewGuid(), tenant, report,
                DirectorLicenseEntitlementMode.Legacy, mapping: null));
        Assert.Equal(DirectorLicenseCutoverOutcome.Rejected, rollbackAfterFinal.Outcome);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.FinalCutoverCannotRegress, rollbackAfterFinal.Reasons);

        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), tenant, report,
                    DirectorLicenseEntitlementMode.Frozen, mapping: null))).Outcome);
        DirectorLicenseCutoverResult afterFreeze = await CutoverAsync(database.ConnectionString, report,
            Request(Guid.NewGuid(), tenant, report,
                DirectorLicenseEntitlementMode.Personal, Mapping(director, 3)));
        Assert.Equal(DirectorLicenseCutoverOutcome.Rejected, afterFreeze.Outcome);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.FrozenTenantTerminal, afterFreeze.Reasons);
        Assert.Equal("Frozen", await ReadSourceModeAsync(database.ConnectionString, tenant));
    }

    [Fact]
    public async Task ExistingTrialLicenseConflictsAndDisabledDirectorIsLinkedVerifiedNotActive()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        Guid trialTenant = Guid.NewGuid();
        Guid disabledTenant = Guid.NewGuid();
        Guid trialDirector = Guid.NewGuid();
        Guid disabledDirector = Guid.NewGuid();
        await SetupRegistryAsync(database.ConnectionString);
        await InsertTenantAsync(database.ConnectionString, trialTenant, "CUT-TRIAL", "Active");
        await InsertTenantAsync(database.ConnectionString, disabledTenant, "CUT-DISABLED", "Active");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, trialTenant, Start, End, "a");
        await InsertSubscriptionAndLedgerAsync(database.ConnectionString, disabledTenant, Start, End, "b");
        await InsertDirectorAccountAsync(database.ConnectionString, trialDirector, verified: true);
        await InsertDirectorAccountAsync(database.ConnectionString, disabledDirector, verified: true);
        await ExecuteAsync(database.ConnectionString,
            """
            INSERT INTO director.licenses (director_id, kind, starts_at, ends_at, revision, operation_id)
            VALUES (@director_id, 'Trial', @start, @end, 1, @operation_id);
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = trialDirector });
                command.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = Start });
                command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = Start.AddDays(30) });
                command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
            });

        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(trialTenant, "Active", [Director("trial-director")], Start, End),
            Institution(disabledTenant, "Active", [Director("disabled-director", disabled: true)], Start, End),
        ]);

        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), trialTenant, report,
                    DirectorLicenseEntitlementMode.Shadow, Mapping(trialDirector, 11)))).Outcome);
        DirectorLicenseCutoverResult conflict = await CutoverAsync(database.ConnectionString, report,
            Request(Guid.NewGuid(), trialTenant, report,
                DirectorLicenseEntitlementMode.Personal, Mapping(trialDirector, 11)));
        Assert.Equal(DirectorLicenseCutoverOutcome.Rejected, conflict.Outcome);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.ExistingPersonalLicenseConflict, conflict.Reasons);
        Assert.Equal("Shadow", await ReadSourceModeAsync(database.ConnectionString, trialTenant));
        Assert.Equal("Trial", await ScalarTextAsync(database.ConnectionString,
            "SELECT kind FROM director.licenses WHERE director_id = @director_id;", ("director_id", trialDirector)));
        Assert.Equal(0, await CountAsync(database.ConnectionString,
            "SELECT count(*) FROM director.license_ledger WHERE director_id = @director_id;", ("director_id", trialDirector)));

        Assert.Equal(DirectorLicenseCutoverOutcome.Applied,
            (await CutoverAsync(database.ConnectionString, report,
                Request(Guid.NewGuid(), disabledTenant, report,
                    DirectorLicenseEntitlementMode.Shadow, Mapping(disabledDirector, 12)))).Outcome);
        DirectorLicenseCutoverResult linked = await CutoverAsync(database.ConnectionString, report,
            Request(Guid.NewGuid(), disabledTenant, report,
                DirectorLicenseEntitlementMode.Personal, Mapping(disabledDirector, 12)));
        Assert.Equal(DirectorLicenseCutoverOutcome.Applied, linked.Outcome);
        Assert.True(linked.LicensePreserved);
        Assert.Equal(
            DirectorLicenseCutoverAssignmentStatuses.Verified,
            await ScalarTextAsync(database.ConnectionString,
                "SELECT status FROM director.assignments WHERE tenant_id = @tenant_id;", ("tenant_id", disabledTenant)));
    }

    private static async Task<DirectorLicenseCutoverResult> CutoverAsync(
        string connectionString,
        DirectorLicenseDiscoveryReport report,
        DirectorLicenseCutoverRequest request)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        return await DirectorLicensePostgresCutover.CutoverAsync(connection, report, request, Now);
    }

    private static async Task<DirectorLicenseCutoverResult> CutoverAsync(
        string connectionString,
        DirectorLicenseDiscoveryReport report,
        IReadOnlyList<DirectorLicenseLegacyInstitution> freshSnapshot,
        DirectorLicenseCutoverRequest request)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        return await DirectorLicensePostgresCutover.CutoverAsync(
            connection, report, freshSnapshot, request, Now);
    }

    private static DirectorLicenseCutoverRequest Request(
        Guid operationId,
        Guid tenantId,
        DirectorLicenseDiscoveryReport report,
        DirectorLicenseEntitlementMode target,
        DirectorLicenseCutoverMapping? mapping) =>
        new(operationId, tenantId, report.SnapshotFingerprint, mapping, target,
            "synthetic-owner", "synthetic-17b-fixture");

    private static DirectorLicenseCutoverMapping Mapping(Guid directorId, long localUserId) =>
        new(directorId, localUserId);

    private static DirectorLicenseLegacyDirector Director(string fingerprint, bool disabled = false) =>
        new(Fingerprint: fingerprint, Disabled: disabled);

    private static DirectorLicenseLegacyInstitution Institution(
        Guid tenantId,
        string tenantStatus,
        IReadOnlyList<DirectorLicenseLegacyDirector> directors,
        DateTimeOffset start,
        DateTimeOffset end) =>
        new()
        {
            TenantId = tenantId,
            TenantStatus = tenantStatus,
            TenantKind = "Production",
            ClusterId = "local-synthetic",
            DatabaseName = "synthetic-cutover-db",
            SubscriptionState = "Active",
            PeriodStartUtc = start,
            PeriodEndUtc = end,
            LedgerEntryCount = 1,
            LedgerLatestPeriodStartUtc = start,
            LedgerLatestPeriodEndUtc = end,
            Directors = directors,
            DirectorObservationProvided = true,
        };

    private static async Task SetupRegistryAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await RegistrySchema.MigrateAsync(connection);
        await ExecuteAsync(connectionString, DirectorCoreSql);
        await DirectorLicensePostgresCutover.EnsureCutoverSchemaAsync(connection);
    }

    private static async Task ExecuteAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? bind = null)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task InsertTenantAsync(
        string connectionString, Guid tenantId, string loginCode, string status) =>
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref)
            VALUES
                (@tenant_id, @login_code, 'Trial', 'Synthetic cutover tenant', @status,
                 'local-synthetic', @database_name, 'synthetic-cutover');
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                command.Parameters.AddWithValue("login_code", loginCode);
                command.Parameters.AddWithValue("status", status);
                command.Parameters.AddWithValue("database_name", "synthetic-cut-" + tenantId.ToString("N"));
            });

    private static async Task InsertSubscriptionAndLedgerAsync(
        string connectionString, Guid tenantId, DateTimeOffset start, DateTimeOffset end, string fingerprintChar)
    {
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenant_subscriptions
                (tenant_id, stored_state, period_start_utc, period_end_utc)
            VALUES (@tenant_id, 'Active', @start, @end);
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                command.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = start });
                command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = end });
            });
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.subscription_ledger
                (tenant_id, operation_id, kind, from_state, to_state,
                 period_start_utc, period_end_utc, revision_after, actor, reason,
                 occurred_at_utc, prev_fingerprint, entry_fingerprint)
            VALUES
                (@tenant_id, @operation_id, 'ContractEstablished', 'NotStarted', 'Active',
                 @start, @end, 1, 'synthetic-cutover', 'synthetic-cutover',
                 @occurred, NULL, repeat(@fingerprint_char, 64));
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = Guid.NewGuid() });
                command.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = start });
                command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = end });
                command.Parameters.Add(new NpgsqlParameter("occurred", NpgsqlDbType.TimestampTz) { Value = Start });
                command.Parameters.AddWithValue("fingerprint_char", fingerprintChar);
            });
    }

    private static async Task InsertDirectorAccountAsync(
        string connectionString, Guid directorId, bool verified) =>
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO director.accounts
                (id, full_name, contact, verified_at, password_hash, status)
            VALUES
                (@id, 'Synthetic Director', @contact, @verified_at, 'synthetic-hash', 'Active');
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = directorId });
                command.Parameters.AddWithValue("contact", $"director-{directorId:N}@synthetic.test");
                command.Parameters.Add(new NpgsqlParameter("verified_at", NpgsqlDbType.TimestampTz)
                {
                    Value = verified ? (object)Start : DBNull.Value,
                });
            });

    private static async Task<string?> ReadSourceModeAsync(string connectionString, Guid tenantId) =>
        await ScalarTextAsync(
            connectionString,
            "SELECT mode FROM director.entitlement_sources WHERE tenant_id = @tenant_id;",
            ("tenant_id", tenantId));

    private static async Task<long> CountAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        object? scalar = await command.ExecuteScalarAsync();
        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static async Task<string?> ScalarTextAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync() as string;
    }

    private static async Task<DateTimeOffset?> ScalarTimestampAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        object? scalar = await command.ExecuteScalarAsync();
        return scalar switch
        {
            DateTimeOffset value => value,
            DateTime utc => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)),
            _ => null,
        };
    }
}
