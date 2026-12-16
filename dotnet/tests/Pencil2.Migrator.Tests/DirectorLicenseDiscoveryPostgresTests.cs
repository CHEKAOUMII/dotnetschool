using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Migrator.Schools.DirectorLicenses.Discovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Live PostgreSQL 19 proof for unit 17A, gated exactly like
/// <see cref="SchoolSetupPostgresTests"/>: skipped unless
/// <c>PENCIL2_TEST_POSTGRES_CS</c> is set (honored strictly when
/// <c>PENCIL2_REQUIRE_POSTGRES_TESTS=1</c>). Builds the pre-02 registry
/// schema plus synthetic school databases, runs the real read-only
/// discovery, and asserts row counts are unchanged afterwards.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class DirectorLicenseDiscoveryPostgresTests
{
    private static long _nextUserId;

    private static readonly DateTimeOffset Start = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = new(2027, 9, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RealDiscoveryClassifiesSyntheticRegistryAndLeavesRowsUnchanged()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        Guid tenantA = Guid.NewGuid();
        Guid tenantB = Guid.NewGuid();
        Guid tenantC = Guid.NewGuid();
        Guid tenantD = Guid.NewGuid();
        string adminConnectionString = AdminConnectionString(database.ConnectionString);
        string schoolDatabaseA = NewSchoolDatabaseName();
        string schoolDatabaseB = NewSchoolDatabaseName();
        string schoolDatabaseC = NewSchoolDatabaseName();
        string schoolDatabaseD = NewSchoolDatabaseName();
        string schoolA = ConnectionStringFor(adminConnectionString, schoolDatabaseA);
        string schoolB = ConnectionStringFor(adminConnectionString, schoolDatabaseB);
        string schoolC = ConnectionStringFor(adminConnectionString, schoolDatabaseC);
        string schoolD = ConnectionStringFor(adminConnectionString, schoolDatabaseD);

        try
        {
            await CreateDatabaseAsync(adminConnectionString, schoolDatabaseA);
            await CreateDatabaseAsync(adminConnectionString, schoolDatabaseB);
            await CreateDatabaseAsync(adminConnectionString, schoolDatabaseC);
            await CreateDatabaseAsync(adminConnectionString, schoolDatabaseD);

            await CreateUsersTableAsync(schoolA);
            await CreateUsersTableAsync(schoolB);
            await CreateUsersTableAsync(schoolC);
            await CreateUsersTableAsync(schoolD);
            await InsertUserAsync(schoolA, "director-a", "director-a@synthetic.test", "directeur", disabled: false);
            await InsertUserAsync(schoolA, "censeur-a", "censeur-a@synthetic.test", "censeur", disabled: false);
            await InsertUserAsync(schoolC, "director-c1", "director-c1@synthetic.test", "directeur", disabled: false);

            // Legacy stored role: still counts as a director after ADR 0004 mapping.
            await InsertUserAsync(schoolC, "principal-c2", "director-c2@synthetic.test", "principal", disabled: false);
            await InsertUserAsync(schoolD, "director-d", "director-d@synthetic.test", "directeur", disabled: true);

            await using (NpgsqlConnection registryConnection = new(database.ConnectionString))
            {
                await registryConnection.OpenAsync();
                await RegistrySchema.MigrateAsync(registryConnection);
            }

            await InsertTenantAsync(database.ConnectionString, tenantA, "DISC-A", schoolDatabaseA);
            await InsertTenantAsync(database.ConnectionString, tenantB, "DISC-B", schoolDatabaseB);
            await InsertTenantAsync(database.ConnectionString, tenantC, "DISC-C", schoolDatabaseC);
            await InsertTenantAsync(database.ConnectionString, tenantD, "DISC-D", schoolDatabaseD);

            await InsertSubscriptionAsync(database.ConnectionString, tenantA, "Active", Start, End);
            await InsertLedgerAsync(database.ConnectionString, tenantA, Start, End, "a");
            await InsertSubscriptionAsync(database.ConnectionString, tenantB, "Active", Start, End);
            await InsertSubscriptionAsync(database.ConnectionString, tenantD, "Active", Start, End);

            // Latest ledger period disagrees with the contract period.
            await InsertLedgerAsync(database.ConnectionString, tenantD, Start, End.AddDays(30), "b");

            (long Tenants, long Subscriptions, long Ledger) registryBefore =
                await ReadRegistryCountsAsync(database.ConnectionString);
            long usersBefore = await ReadUsersCountAsync(schoolA)
                + await ReadUsersCountAsync(schoolB)
                + await ReadUsersCountAsync(schoolC)
                + await ReadUsersCountAsync(schoolD);

            var schoolByTenant = new Dictionary<Guid, string>
            {
                [tenantA] = schoolA,
                [tenantB] = schoolB,
                [tenantC] = schoolC,
                [tenantD] = schoolD,
            };
            DirectorLicenseDiscoveryReport report = await DirectorLicensePostgresDiscovery
                .DiscoverAsync(database.ConnectionString, institution => schoolByTenant[institution.TenantId]);

            Assert.Equal(4, report.ClassifiedCount);
            Assert.Equal(4, report.Institutions.Select(static item => item.TenantId).Distinct().Count());
            Assert.Matches("^[0-9a-f]{64}$", report.SnapshotFingerprint);

            DirectorLicenseDiscoveryInstitution classifiedA =
                report.Institutions.Single(item => item.TenantId == tenantA);
            Assert.Equal(DirectorLicenseMatchState.ReadySingleDirector, classifiedA.MatchState);
            Assert.Equal(DirectorLicenseTreatmentDestination.LinkDirectorAndPreserveBalance, classifiedA.Destination);
            Assert.Equal(DirectorLicenseBalanceSource.InstitutionalSubscription, classifiedA.BalanceSource);
            Assert.Equal(1, classifiedA.DirectorCount);
            Assert.Equal(Start, classifiedA.PeriodStartUtc);
            Assert.Equal(End, classifiedA.PeriodEndUtc);
            Assert.Empty(classifiedA.Conflicts);

            DirectorLicenseDiscoveryInstitution classifiedB =
                report.Institutions.Single(item => item.TenantId == tenantB);
            Assert.Equal(DirectorLicenseMatchState.InstitutionalBalanceNoDirector, classifiedB.MatchState);
            Assert.Equal(0, classifiedB.DirectorCount);
            Assert.Contains(DirectorLicenseDiscoveryConflicts.NoDirector, classifiedB.Conflicts);

            DirectorLicenseDiscoveryInstitution classifiedC =
                report.Institutions.Single(item => item.TenantId == tenantC);
            Assert.Equal(DirectorLicenseMatchState.MultipleDirectors, classifiedC.MatchState);
            Assert.Equal(2, classifiedC.DirectorCount);

            DirectorLicenseDiscoveryInstitution classifiedD =
                report.Institutions.Single(item => item.TenantId == tenantD);
            Assert.Equal(DirectorLicenseMatchState.ConflictingDates, classifiedD.MatchState);
            Assert.Contains(DirectorLicenseDiscoveryConflicts.LedgerPeriodMismatch, classifiedD.Conflicts);
            Assert.Contains(DirectorLicenseDiscoveryNotes.DisabledDirectorPreserved, classifiedD.Notes);

            (long Tenants, long Subscriptions, long Ledger) registryAfter =
                await ReadRegistryCountsAsync(database.ConnectionString);
            long usersAfter = await ReadUsersCountAsync(schoolA)
                + await ReadUsersCountAsync(schoolB)
                + await ReadUsersCountAsync(schoolC)
                + await ReadUsersCountAsync(schoolD);
            Assert.Equal(registryBefore, registryAfter);
            Assert.Equal(usersBefore, usersAfter);
        }
        finally
        {
            await DropDatabaseQuietlyAsync(adminConnectionString, schoolDatabaseA);
            await DropDatabaseQuietlyAsync(adminConnectionString, schoolDatabaseB);
            await DropDatabaseQuietlyAsync(adminConnectionString, schoolDatabaseC);
            await DropDatabaseQuietlyAsync(adminConnectionString, schoolDatabaseD);
        }
    }

    private static string NewSchoolDatabaseName() =>
        "pencil2_disc_" + Guid.NewGuid().ToString("N");

    private static string AdminConnectionString(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres", Pooling = false }.ConnectionString;

    private static string ConnectionStringFor(string adminConnectionString, string databaseName) =>
        new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = databaseName, Pooling = false }.ConnectionString;

    private static async Task CreateDatabaseAsync(string adminConnectionString, string databaseName)
    {
        await using NpgsqlConnection connection = new(adminConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText =
            $"CREATE DATABASE \"{databaseName}\" WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0;";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task DropDatabaseQuietlyAsync(string adminConnectionString, string databaseName)
    {
        try
        {
            NpgsqlConnection.ClearAllPools();
            await using NpgsqlConnection connection = new(adminConnectionString);
            await connection.OpenAsync();
            await using NpgsqlCommand command = connection.CreateCommand();
            command.CommandText = $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE);";
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception)
        {
            // Test cleanup only; the fixture database disposal reports real failures.
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql, Action<NpgsqlCommand>? bind = null)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command);
        await command.ExecuteNonQueryAsync();
    }

    private static Task CreateUsersTableAsync(string connectionString) =>
        ExecuteAsync(
            connectionString,
            """
            CREATE TABLE public.users (
                id bigint PRIMARY KEY,
                name text NOT NULL,
                email text NULL,
                role text NOT NULL,
                disabled boolean NOT NULL DEFAULT false
            );
            """);

    private static async Task InsertUserAsync(
        string connectionString,
        string name,
        string email,
        string role,
        bool disabled)
    {
        long id = Interlocked.Increment(ref _nextUserId);
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO public.users (id, name, email, role, disabled)
            VALUES (@id, @name, @email, @role, @disabled);
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Bigint) { Value = id });
                command.Parameters.AddWithValue("name", name);
                command.Parameters.AddWithValue("email", email);
                command.Parameters.AddWithValue("role", role);
                command.Parameters.AddWithValue("disabled", disabled);
            });
    }

    private static Task InsertTenantAsync(
        string connectionString,
        Guid tenantId,
        string loginCode,
        string databaseName) =>
        ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref)
            VALUES
                (@tenant_id, @login_code, 'Trial', 'Synthetic discovery tenant', 'Active',
                 'local-synthetic', @database_name, 'synthetic-discovery');
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                command.Parameters.AddWithValue("login_code", loginCode);
                command.Parameters.AddWithValue("database_name", databaseName);
            });

    private static Task InsertSubscriptionAsync(
        string connectionString,
        Guid tenantId,
        string state,
        DateTimeOffset start,
        DateTimeOffset end) =>
        ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenant_subscriptions
                (tenant_id, stored_state, period_start_utc, period_end_utc)
            VALUES (@tenant_id, @state, @start, @end);
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                command.Parameters.AddWithValue("state", state);
                command.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.TimestampTz) { Value = start });
                command.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.TimestampTz) { Value = end });
            });

    private static Task InsertLedgerAsync(
        string connectionString,
        Guid tenantId,
        DateTimeOffset start,
        DateTimeOffset end,
        string fingerprintChar) =>
        ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.subscription_ledger
                (tenant_id, operation_id, kind, from_state, to_state,
                 period_start_utc, period_end_utc, revision_after, actor, reason,
                 occurred_at_utc, prev_fingerprint, entry_fingerprint)
            VALUES
                (@tenant_id, @operation_id, 'ContractEstablished', 'NotStarted', 'Active',
                 @start, @end, 1, 'synthetic-discovery', 'synthetic-discovery',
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

    private static async Task<(long Tenants, long Subscriptions, long Ledger)> ReadRegistryCountsAsync(
        string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT (SELECT count(*) FROM registry.tenants),
                   (SELECT count(*) FROM registry.tenant_subscriptions),
                   (SELECT count(*) FROM registry.subscription_ledger);
            """;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2));
    }

    private static async Task<long> ReadUsersCountAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM public.users;";
        object? value = await command.ExecuteScalarAsync();
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }
}
