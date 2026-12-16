using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Unit 01 baseline for the director personal account / personal licence
/// work (implementation plan P01, acceptance case V24): a synthetic
/// sample covering the appendix-11 states — a school with no active
/// Directeur, the same person identifier holding a Directeur account in
/// another school, a subscription balance recorded under the institution
/// (tenant) alone, and conflicting contract dates — is inventoried
/// through the existing read paths and left byte-for-byte unchanged.
/// The SQLite cases pin today's ordinary user administration (ADR 0004:
/// the last-Directeur guard still rejects demoting or
/// disabling the last active Directeur, and a school without one cannot
/// be fixed up through that screen); the PostgreSQL 19 case runs only
/// against the disposable loopback fixture and proves the repeatable
/// registry migration, the routing-only preflight and the tenant listing
/// leave row counts and fingerprints untouched. The read-only 17A
/// inventory command does not exist yet and is out of scope here; no
/// production data, shipped configuration or real backup is touched.
/// </summary>
public sealed class DirectorLicenseBaselineV24Tests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const string SharedName = "shared.director";
    private const string SharedEmail = "shared@synthetic.local";

    // ------------------------------------------------- routing classification

    [Fact]
    public void V24RegistryIdentityClassificationReportsConflictsWithoutSelectingASchool()
    {
        var resolver = new EnvironmentTenantCredentialResolver(
            [
                new TenantCredentialReferenceOptions
                {
                    ClusterId = "cluster-1",
                    CredentialRef = "ref-a",
                    CredentialVersion = 1,
                    EnvironmentVariable = "PENCIL2_TENANT_SECRET_A_V1",
                },
            ],
            _ => null);

        ProductionMultiSchoolComposition.RegistryRoutingFact Row(
            string tenant, string login, string database, string reference, string? schoolCode) =>
            new(tenant, login, "cluster-1", database, reference, 1, schoolCode);

        string first = Guid.NewGuid().ToString("D");
        string second = Guid.NewGuid().ToString("D");

        // One person identifier bound to two schools (duplicate login
        // code), and the same official school code registered twice:
        // both are identity conflicts, counted once per row, and no
        // default school is ever selected to resolve them.
        IReadOnlyList<CandidateMultiSchoolValidationIssue> duplicated = ProductionMultiSchoolComposition
            .ClassifyRegistryIdentity(
                [
                    Row(first, "DEMO-DUP", "school_one", "ref-a", "SCH-001"),
                    Row(second, "DEMO-DUP", "school_two", "ref-a", "SCH-001"),
                ],
                resolver);
        CandidateMultiSchoolValidationIssue conflict = Assert.Single(duplicated);
        Assert.Equal("MULTISCHOOL_REGISTRY_IDENTITY_CONFLICT", conflict.Code);
        Assert.Contains("No default school is selected", conflict.Message, StringComparison.Ordinal);

        // One credential triple aimed at two different databases is the
        // same class of conflict: the triple cannot serve both schools.
        IReadOnlyList<CandidateMultiSchoolValidationIssue> sharedCredential =
            ProductionMultiSchoolComposition.ClassifyRegistryIdentity(
                [
                    Row(first, "DEMO-ONE", "school_one", "ref-a", "SCH-001"),
                    Row(second, "DEMO-TWO", "school_two", "ref-a", "SCH-002"),
                ],
                resolver);
        Assert.Contains(sharedCredential, issue => issue.Code == "MULTISCHOOL_REGISTRY_IDENTITY_CONFLICT");

        // A routing row naming a credential triple this host has not
        // been configured with is unmapped, never silently re-pointed.
        IReadOnlyList<CandidateMultiSchoolValidationIssue> unmapped = ProductionMultiSchoolComposition
            .ClassifyRegistryIdentity(
                [Row(first, "DEMO-ONE", "school_one", "ref-unknown", "SCH-001")],
                resolver);
        CandidateMultiSchoolValidationIssue unmappedIssue = Assert.Single(unmapped);
        Assert.Equal("MULTISCHOOL_REGISTRY_CREDENTIAL_UNMAPPED", unmappedIssue.Code);
    }

    [Fact]
    public void V24RegistryIdentityClassificationEmptyRegistryIsValidAndOpensNoSchool()
    {
        IReadOnlyList<CandidateMultiSchoolValidationIssue> issues =
            ProductionMultiSchoolComposition.ClassifyRegistryIdentity([], credentials: null);

        Assert.Empty(issues);
    }

    // ------------------------------------------- SQLite school sample (ADR 0004)

    [Fact]
    public async Task V24SyntheticSchoolsWithoutAndWithDirecteurRejectedAdminMutationsLeaveRowsUnchanged()
    {
        // School A: no active Directeur (the shared identifier is a
        // Specialiste there; a disabled Directeur account is preserved
        // as-is). School B: the same identifier is the sole active
        // Directeur. Together they are the appendix-11 sample states
        // "school without a director" and "director in two schools".
        (string pathA, EfUserAdminStore storeA, long specialisteA) = await CreateSchoolAsync(
            seedA =>
            {
                SeedUser(seedA, SharedName, SharedEmail, Roles.Specialiste);
                SeedUser(seedA, "old.directeur", "old@synthetic.local", Roles.Directeur, disabled: true);
            },
            actorId: 1);
        (string pathB, EfUserAdminStore storeB, long directeurB) = await CreateSchoolAsync(
            seedB =>
            {
                SeedUser(seedB, SharedName, SharedEmail, Roles.Directeur);
                SeedUser(seedB, "sara", "sara@synthetic.local", Roles.Specialiste);
            },
            actorId: 1);

        try
        {
            IReadOnlyList<UserAdminDto> beforeA = await storeA.ListAsync();
            IReadOnlyList<UserAdminDto> beforeB = await storeB.ListAsync();

            Assert.Equal(0, beforeA.Count(user => !user.Disabled && user.Role == Roles.Directeur));
            Assert.Equal(1, beforeB.Count(user => !user.Disabled && user.Role == Roles.Directeur));
            Assert.Contains(beforeA, user => user.Name == SharedName && user.Email == SharedEmail);
            Assert.Contains(beforeB, user => user.Name == SharedName && user.Email == SharedEmail);
            Assert.Contains(beforeA, user => user.Name == "old.directeur" && user.Disabled);

            string fingerprintA = Fingerprint(beforeA);
            string fingerprintB = Fingerprint(beforeB);

            // Ordinary user administration (ADR 0004) still refuses to
            // demote the last active Directeur of school B...
            UserAdminDto directeur = beforeB.Single(user => user.Id == directeurB);
            UserAdminException demote = await Assert.ThrowsAsync<UserAdminException>(() =>
                storeB.SetRoleAsync(
                    directeurB,
                    new ChangeUserRoleRequest(Roles.Censeur, directeur.Revision),
                    directeurB));
            Assert.Equal(UserAdminException.LastDirecteurCode, demote.Code);

            // ...and school A, having no active Directeur, offers no
            // actor the ordinary screen would accept: its Specialiste
            // is forbidden from administering accounts at all. Filling
            // the vacancy is a platform procedure (ADR 0005), not a
            // local user-administration edit.
            AuthorizationException forbidden = await Assert.ThrowsAsync<AuthorizationException>(() =>
                storeA.CreateAsync(
                    new NewUserAccount("New Director", "new.directeur", Roles.Directeur, "new@synthetic.local"),
                    "synthetic-hash",
                    specialisteA));
            Assert.Equal(AuthorizationErrorCodes.Forbidden, forbidden.Code);

            // Every rejection left result and effect consistent: both
            // school samples are unchanged, row for row.
            Assert.Equal(fingerprintA, Fingerprint(await storeA.ListAsync()));
            Assert.Equal(fingerprintB, Fingerprint(await storeB.ListAsync()));
        }
        finally
        {
            ClearPool(pathA);
            ClearPool(pathB);
        }
    }

    private sealed class FixedUser(long id) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => "tester";
    }

    private static string NewDbPath() =>
        Path.Combine(Path.GetTempPath(), "pencil2-director-license-v24-" + Guid.NewGuid().ToString("N") + ".db");

    private static Pencil2DbContextFactory Factory(string dbPath, long actorId) =>
        new(dbPath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedUser(actorId));

    private static long SeedUser(
        Pencil2DbContext db, string name, string? email, string role, bool disabled = false)
    {
        var user = new UserAccount
        {
            Name = name,
            FullName = name,
            Email = email,
            Role = role,
            PasswordHash = "synthetic-hash",
            Disabled = disabled,
            MustChangePassword = false,
            Revision = 0,
        };
        db.Users.Add(user);
        db.SaveChanges();
        return user.Id;
    }

    private static async Task<(string DbPath, EfUserAdminStore Store, long FirstUserId)> CreateSchoolAsync(
        Action<Pencil2DbContext> seed, long actorId)
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath, actorId);
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            seed(db);
        }

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            long firstId = await db.Users.OrderBy(user => user.Id).Select(user => user.Id).FirstAsync();
            return (dbPath, new EfUserAdminStore(factory, TimeProvider.System), firstId);
        }
    }

    private static string Fingerprint(IReadOnlyList<UserAdminDto> users) =>
        string.Join(";", users
            .OrderBy(user => user.Id)
            .Select(user => string.Join(
                "|",
                user.Id.ToString(CultureInfo.InvariantCulture),
                user.Name,
                user.Email ?? string.Empty,
                user.Role,
                user.Disabled ? "1" : "0",
                user.Revision.ToString(CultureInfo.InvariantCulture))));

    private static void ClearPool(string dbPath)
    {
        using var connection = new SqliteConnection(SqliteConnectionFactory.BuildConnectionString(dbPath));
        SqliteConnection.ClearPool(connection);
        try
        {
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
        catch (IOException)
        {
            // Best-effort temp cleanup.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ------------------------------------------- PostgreSQL 19 registry sample

    [MultiSchoolPostgreSqlFact]
    public async Task V24PostgreSql19SyntheticRegistrySampleReadOnlyPathsLeaveCountsAndFingerprintsUnchanged()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection registry = await OpenAsync(db.RegistryAdmin);
        await RegistrySchema.MigrateAsync(registry);

        Guid schoolA = db.IdA;
        Guid schoolB = db.IdB;
        await RegisterTenantAsync(registry, schoolA, "DEMO-V24A", db.SchoolADatabaseName, "ref-a");
        await RegisterTenantAsync(registry, schoolB, "DEMO-V24B", db.SchoolBDatabaseName, "ref-b");

        // School A (fixture database) has no users at all: the
        // "school without a director" sample state. School B carries
        // the shared identifier as its sole active Directeur.
        await using (NpgsqlConnection schoolBConnection = await OpenAsync(db.AdminB))
        {
            await ExecuteAsync(schoolBConnection, """
                INSERT INTO users(id,name,full_name,email,role,password_hash,disabled,must_change_password,revision,created_at)
                VALUES (1,@name,@name,@email,@role,'synthetic-hash',false,false,0,'2026-12-15T10:00:00.000Z')
                """, command =>
            {
                command.Parameters.AddWithValue("name", SharedName);
                command.Parameters.AddWithValue("email", SharedEmail);
                command.Parameters.AddWithValue("role", Roles.Directeur);
            });
        }

        // Institution-named balance: the contract row is keyed by the
        // tenant alone, exactly as the legacy store records it.
        await ExecuteAsync(registry, """
            INSERT INTO registry.tenant_subscriptions
                (tenant_id, stored_state, period_start_utc, period_end_utc, last_renewal_operation_id)
            VALUES (@tenant_id,'Active','2026-01-01T00:00:00Z','2027-01-01T00:00:00Z','synthetic-op-v24-a')
            """, command => command.Parameters.AddWithValue("tenant_id", schoolA));

        // Conflicting dates are refused by the applied schema check,
        // not silently repaired: end must be after start.
        PostgresException conflictingDates = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(registry, """
            INSERT INTO registry.tenant_subscriptions
                (tenant_id, stored_state, period_start_utc, period_end_utc, last_renewal_operation_id)
            VALUES (@tenant_id,'Active','2027-01-01T00:00:00Z','2026-01-01T00:00:00Z','synthetic-op-v24-b')
            """, command => command.Parameters.AddWithValue("tenant_id", schoolB)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, conflictingDates.SqlState);

        Assert.Equal(2L, await ScalarLongAsync(registry, """
            SELECT count(DISTINCT tenant_id) FROM registry.routing WHERE tenant_id IN (@a,@b)
            """, command =>
            {
                command.Parameters.AddWithValue("a", schoolA);
                command.Parameters.AddWithValue("b", schoolB);
            }));
        Assert.Equal(0L, await ScalarLongAsync(db.AdminA, "SELECT count(*) FROM users"));
        Assert.Equal(1L, await ScalarLongAsync(db.AdminB, """
            SELECT count(*) FROM users WHERE name = @name AND role = @role AND NOT disabled
            """, command =>
            {
                command.Parameters.AddWithValue("name", SharedName);
                command.Parameters.AddWithValue("role", Roles.Directeur);
            }));

        string before = await FingerprintAsync(registry, db, schoolA, schoolB);

        // Existing read-only / idempotent paths over the sample: the
        // repeatable migration, the routing-only boot preflight and
        // the live tenant listing used by the staged purge.
        await RegistrySchema.MigrateAsync(registry);
        var runtime = new ProductionMultiSchoolRuntime(
            db.RegistryReader, new StubCredentials(), Path.GetTempPath());
        Assert.Empty(await ProductionMultiSchoolComposition.ValidateRegistryAsync(runtime, CancellationToken.None));
        await using NpgsqlDataSource readerSource = NpgsqlDataSource.Create(db.RegistryReader);
        Assert.Equal(
            new[] { schoolA, schoolB }.OrderBy(id => id).ToArray(),
            (await TenantHosting.ListTenantIdsAsync(readerSource)).OrderBy(id => id).ToArray());

        Assert.Equal(before, await FingerprintAsync(registry, db, schoolA, schoolB));
    }

    private sealed class StubCredentials : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            throw new InvalidOperationException("The read-only preflight must not resolve school credentials.");
    }

    private static async Task<string> FingerprintAsync(
        NpgsqlConnection registry, MultiSchoolFixture db, Guid schoolA, Guid schoolB)
    {
        string tenants = await ScalarStringAsync(registry, """
            SELECT string_agg(tenant_id::text || '|' || login_code_normalized || '|' || status || '|' || revision::text, ',' ORDER BY tenant_id)
            FROM registry.tenants WHERE tenant_id IN (@a,@b)
            """, command =>
            {
                command.Parameters.AddWithValue("a", schoolA);
                command.Parameters.AddWithValue("b", schoolB);
            });
        string subscriptions = await ScalarStringAsync(registry, """
            SELECT string_agg(tenant_id::text || '|' || stored_state || '|' || coalesce(period_start_utc::text,'') || '|' || coalesce(period_end_utc::text,'') || '|' || revision::text, ',' ORDER BY tenant_id)
            FROM registry.tenant_subscriptions WHERE tenant_id IN (@a,@b)
            """, command =>
            {
                command.Parameters.AddWithValue("a", schoolA);
                command.Parameters.AddWithValue("b", schoolB);
            });
        string usersA = await ScalarStringAsync(db.AdminA, """
            SELECT coalesce(string_agg(id::text || '|' || name || '|' || role || '|' || disabled::text || '|' || revision::text, ',' ORDER BY id),'')
            FROM users
            """);
        string usersB = await ScalarStringAsync(db.AdminB, """
            SELECT coalesce(string_agg(id::text || '|' || name || '|' || role || '|' || disabled::text || '|' || revision::text, ',' ORDER BY id),'')
            FROM users
            """);
        return string.Join("\n", tenants, subscriptions, usersA, usersB);
    }

    private static async Task RegisterTenantAsync(
        NpgsqlConnection registry, Guid tenantId, string loginCode, string databaseName, string reference)
    {
        await ExecuteAsync(registry, """
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@tenant_id,@code,'Demo',@code,'Active','synthetic',@database,@reference,1)
            """, command =>
            {
                command.Parameters.AddWithValue("tenant_id", tenantId);
                command.Parameters.AddWithValue("code", LoginCode.Normalize(loginCode));
                command.Parameters.AddWithValue("database", databaseName);
                command.Parameters.AddWithValue("reference", reference);
            });
    }

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarLongAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlConnection connection = await OpenAsync(connectionString);
        return await ScalarLongAsync(connection, sql, configure);
    }

    private static async Task<string> ScalarStringAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlConnection connection = await OpenAsync(connectionString);
        return await ScalarStringAsync(connection, sql, configure);
    }

    private static async Task<long> ScalarLongAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task<string> ScalarStringAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        object? scalar = await command.ExecuteScalarAsync();
        return scalar as string ?? string.Empty;
    }
}
