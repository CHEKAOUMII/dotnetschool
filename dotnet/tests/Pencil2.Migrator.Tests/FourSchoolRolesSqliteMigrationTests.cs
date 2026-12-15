using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Migrator;
using Xunit;

namespace Pencil2.Migrator.Tests;

public sealed class FourSchoolRolesSqliteMigrationTests
{
    private const string Stamp = "2026-01-15T08:00:00.000Z";

    [Fact]
    public async Task FreshDatabaseMigratesToHeadAndConstrainsRoles()
    {
        string path = NewTempPath();
        try
        {
            await MigrateToAsync(path, null);
            string head = await HeadAsync(path);
            Assert.True(head.EndsWith("_0038_TemporaryPasswordExpiry", StringComparison.Ordinal), head);

            await ExecuteAsync(
                path,
                $$"""
                INSERT INTO users (name, full_name, email, role, password_hash, disabled, must_change_password, last_login_at, revision, created_at)
                VALUES ('directrice', 'Directrice', NULL, 'directeur', 'hash', 0, 1, NULL, 0, '{{Stamp}}');
                """);
            await Assert.ThrowsAnyAsync<SqliteException>(() => ExecuteAsync(
                path,
                """
                INSERT INTO users (name, full_name, email, role, password_hash, disabled, must_change_password, last_login_at, revision, created_at)
                VALUES ('legacy', 'Legacy', NULL, 'admin', 'hash', 0, 0, NULL, 0, '2026-01-15T08:00:00.000Z');
                """));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task SeededUpgradeFrom0036MapsEveryLegacyRoleAndPreservesRows()
    {
        string path = NewTempPath();
        try
        {
            string previous = await MigrateToAsync(path, "_0036_GradeRecordConcurrencyToken");
            await SeedLegacyUsersAsync(path);
            string beforeCycles = await ScalarAsync<string>(
                path,
                "SELECT (SELECT count(*) FROM user_cycle_access) || ':' || (SELECT count(*) FROM page_role_access) || ':' || (SELECT count(*) FROM login_attempts);");

            string head = await MigrateToAsync(path, "_0037_FourSchoolRoles");
            Assert.True(head.EndsWith("_0037_FourSchoolRoles", StringComparison.Ordinal), head);
            Assert.Contains(previous, await HistoryAsync(path));

            IReadOnlyDictionary<long, UserRow> users = await ReadUsersAsync(path);
            Assert.Equal(13, users.Count);

            AssertUser(users[1], name: "boss.admin", fullName: "boss.admin", email: "Boss@Example.com", role: "directeur", disabled: false, mustChange: true, hash: "hash-1");
            AssertUser(users[2], name: "Principal.User", fullName: "Principal.User", email: null, role: "directeur", disabled: true, mustChange: false, hash: "hash-2");
            AssertUser(users[3], name: "director.one", fullName: "director.one", email: null, role: "directeur", disabled: false, mustChange: false, hash: "hash-3");
            AssertUser(users[4], name: "staff.one", fullName: "staff.one", email: null, role: "directeur", disabled: false, mustChange: false, hash: "hash-4");
            AssertUser(users[5], name: "censeur.one", fullName: "censeur.one", email: null, role: "censeur", disabled: true, mustChange: false, hash: "hash-5");
            AssertUser(users[6], name: "guardian.external", fullName: "guardian.external", email: null, role: "surveillant", disabled: false, mustChange: false, hash: "hash-6");
            AssertUser(users[7], name: "guardian.internal", fullName: "guardian.internal", email: null, role: "surveillant", disabled: false, mustChange: false, hash: "hash-7");
            AssertUser(users[8], name: "specialist.edu", fullName: "specialist.edu", email: null, role: "specialiste", disabled: false, mustChange: false, hash: "hash-8");
            AssertUser(users[9], name: "specialist.social", fullName: "specialist.social", email: null, role: "specialiste", disabled: true, mustChange: false, hash: "hash-9");
            AssertUser(users[10], name: "teacher.one", fullName: "teacher.one", email: null, role: "specialiste", disabled: true, mustChange: false, hash: "hash-10");
            AssertUser(users[11], name: "assistant.one", fullName: "assistant.one", email: null, role: "specialiste", disabled: true, mustChange: false, hash: "hash-11");
            AssertUser(users[12], name: "viewer.one", fullName: "viewer.one", email: null, role: "specialiste", disabled: true, mustChange: false, hash: "hash-12");
            AssertUser(users[13], name: "spaced.admin", fullName: "spaced.admin", email: null, role: "directeur", disabled: false, mustChange: false, hash: "hash-13");

            Assert.All(users.Values, user => Assert.Equal(0, user.Revision));
            Assert.Equal(Stamp, users[1].CreatedAt);
            Assert.Equal(
                beforeCycles,
                await ScalarAsync<string>(
                    path,
                    "SELECT (SELECT count(*) FROM user_cycle_access) || ':' || (SELECT count(*) FROM page_role_access) || ':' || (SELECT count(*) FROM login_attempts);"));
            Assert.Equal(0L, await ScalarAsync<long>(path, "SELECT count(*) FROM pragma_foreign_key_check;"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task UnknownRoleUpgradeFrom0036FailsAndLeavesDatabaseUnchanged()
    {
        string path = NewTempPath();
        try
        {
            string previous = await MigrateToAsync(path, "_0036_GradeRecordConcurrencyToken");
            await ExecuteAsync(
                path,
                $$"""
                INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, last_login_at, created_at) VALUES
                    (1, 'boss', NULL, 'admin', 'hash-1', 0, 0, NULL, '{{Stamp}}'),
                    (2, 'hidden', NULL, 'developer', 'hash-2', 0, 0, NULL, '{{Stamp}}');
                """);

            await Assert.ThrowsAnyAsync<Exception>(() => MigrateToAsync(path, "_0037_FourSchoolRoles"));

            Assert.Equal(previous, (await HistoryAsync(path))[ ^1]);
            Assert.DoesNotContain(await HistoryAsync(path), id => id.EndsWith("_0037_FourSchoolRoles", StringComparison.Ordinal));
            Assert.Equal(0L, await ScalarAsync<long>(
                path,
                "SELECT count(*) FROM pragma_table_info('users') WHERE name = 'full_name';"));
            Assert.Equal("developer", await ScalarAsync<string>(path, "SELECT role FROM users WHERE id = 2;"));
            Assert.Equal("admin", await ScalarAsync<string>(path, "SELECT role FROM users WHERE id = 1;"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task IdentifierCollisionUpgradeFrom0036FailsAndLeavesDatabaseUnchanged()
    {
        string path = NewTempPath();
        try
        {
            string previous = await MigrateToAsync(path, "_0036_GradeRecordConcurrencyToken");
            await ExecuteAsync(
                path,
                $$"""
                INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, last_login_at, created_at) VALUES
                    (1, 'boss', NULL, 'admin', 'hash-1', 0, 0, NULL, '{{Stamp}}'),
                    (2, 'other', ' BOSS ', 'supervisor', 'hash-2', 0, 0, NULL, '{{Stamp}}');
                """);

            await Assert.ThrowsAnyAsync<Exception>(() => MigrateToAsync(path, "_0037_FourSchoolRoles"));

            Assert.Equal(previous, (await HistoryAsync(path))[ ^1]);
            Assert.Equal(" BOSS ", await ScalarAsync<string>(path, "SELECT email FROM users WHERE id = 2;"));
            Assert.Equal("supervisor", await ScalarAsync<string>(path, "SELECT role FROM users WHERE id = 2;"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task PopulatedUpgradeWithoutActiveDirecteurFrom0036FailsAndLeavesDatabaseUnchanged()
    {
        string path = NewTempPath();
        try
        {
            string previous = await MigrateToAsync(path, "_0036_GradeRecordConcurrencyToken");
            await ExecuteAsync(
                path,
                $$"""
                INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, last_login_at, created_at) VALUES
                    (1, 'old.boss', NULL, 'admin', 'hash-1', 1, 0, NULL, '{{Stamp}}'),
                    (2, 'teacher.one', NULL, 'teacher', 'hash-2', 0, 0, NULL, '{{Stamp}}');
                """);

            await Assert.ThrowsAnyAsync<Exception>(() => MigrateToAsync(path, "_0037_FourSchoolRoles"));

            Assert.Equal(previous, (await HistoryAsync(path))[ ^1]);
            Assert.Equal("admin", await ScalarAsync<string>(path, "SELECT role FROM users WHERE id = 1;"));
            Assert.Equal(0L, await ScalarAsync<long>(path, "SELECT disabled FROM users WHERE id = 2;"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task EmptyUsersUpgradeFrom0036Succeeds()
    {
        string path = NewTempPath();
        try
        {
            await MigrateToAsync(path, "_0036_GradeRecordConcurrencyToken");
            string head = await MigrateToAsync(path, "_0037_FourSchoolRoles");
            Assert.True(head.EndsWith("_0037_FourSchoolRoles", StringComparison.Ordinal), head);
            Assert.Equal(1L, await ScalarAsync<long>(
                path,
                "SELECT count(*) FROM pragma_table_info('users') WHERE name = 'full_name';"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    private readonly record struct UserRow(
        string Name, string FullName, string? Email, string Role, bool Disabled,
        bool MustChange, string? PasswordHash, long Revision, string CreatedAt);

    private static void AssertUser(
        UserRow user, string name, string fullName, string? email, string role,
        bool disabled, bool mustChange, string hash)
    {
        Assert.Equal(name, user.Name);
        Assert.Equal(fullName, user.FullName);
        Assert.Equal(email, user.Email);
        Assert.Equal(role, user.Role);
        Assert.Equal(disabled, user.Disabled);
        Assert.Equal(mustChange, user.MustChange);
        Assert.Equal(hash, user.PasswordHash);
    }

    private static string NewTempPath() =>
        Path.Combine(Path.GetTempPath(), $"pencil2-roles-{Guid.NewGuid():N}.db");

    private static Pencil2DbContext CreateContext(string path)
    {
        SqliteSourceInspector.EnsureInitialized();
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={path}")
            .Options;
        return new Pencil2DbContext(options, TimeProvider.System, SystemCurrentUser.Instance);
    }

    /// <summary>Migrates and returns the migration id now at the head of history.</summary>
    private static async Task<string> MigrateToAsync(string path, string? suffix)
    {
        await using Pencil2DbContext context = CreateContext(path);
        IMigrator migrator = context.GetService<IMigrator>();
        if (suffix is null)
        {
            await migrator.MigrateAsync();
        }
        else
        {
            string target = Assert.Single(
                context.Database.GetMigrations(),
                id => id.EndsWith(suffix, StringComparison.Ordinal));
            await migrator.MigrateAsync(target);
        }

        SqliteConnection.ClearAllPools();
        return (await HistoryAsync(path))[ ^1];
    }

    private static async Task<string> HeadAsync(string path) => (await HistoryAsync(path))[ ^1];

    private static async Task<IReadOnlyList<string>> HistoryAsync(string path)
    {
        List<string> ids = [];
        await using SqliteConnection connection = await OpenAsync(path);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";""";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static async Task<IReadOnlyDictionary<long, UserRow>> ReadUsersAsync(string path)
    {
        Dictionary<long, UserRow> users = new();
        await using SqliteConnection connection = await OpenAsync(path);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, full_name, email, role, disabled, must_change_password, password_hash, revision, created_at
            FROM users ORDER BY id;
            """;
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            users[reader.GetInt64(0)] = new UserRow(
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4),
                reader.GetInt64(5) != 0,
                reader.GetInt64(6) != 0,
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetInt64(8),
                reader.GetString(9));
        }

        return users;
    }

    private static async Task SeedLegacyUsersAsync(string path)
    {
        await ExecuteAsync(
            path,
            $$"""
            INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('primary', 'primary', 1, 1, '{{Stamp}}', '{{Stamp}}');
            INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, last_login_at, created_at) VALUES
                (1, 'boss.admin', ' Boss@Example.com ', 'admin', 'hash-1', 0, 1, '{{Stamp}}', '{{Stamp}}'),
                (2, ' Principal.User ', NULL, 'principal', 'hash-2', 1, 0, NULL, '{{Stamp}}'),
                (3, 'director.one', NULL, 'director', 'hash-3', 0, 0, NULL, '{{Stamp}}'),
                (4, 'staff.one', NULL, 'staff', 'hash-4', 0, 0, NULL, '{{Stamp}}'),
                (5, 'censeur.one', NULL, 'supervisor', 'hash-5', 1, 0, NULL, '{{Stamp}}'),
                (6, 'guardian.external', NULL, 'external-guardian', 'hash-6', 0, 0, NULL, '{{Stamp}}'),
                (7, 'guardian.internal', NULL, 'internal-guardian', 'hash-7', 0, 0, NULL, '{{Stamp}}'),
                (8, 'specialist.edu', NULL, 'educational-specialist', 'hash-8', 0, 0, NULL, '{{Stamp}}'),
                (9, 'specialist.social', NULL, 'social-specialist', 'hash-9', 1, 0, NULL, '{{Stamp}}'),
                (10, 'teacher.one', NULL, 'teacher', 'hash-10', 0, 0, NULL, '{{Stamp}}'),
                (11, 'assistant.one', NULL, 'admin-assistant', 'hash-11', 0, 0, NULL, '{{Stamp}}'),
                (12, 'viewer.one', '   ', 'viewer', 'hash-12', 0, 0, NULL, '{{Stamp}}'),
                (13, char(9) || ' spaced.admin ' || char(160), NULL, char(9) || '  ADMIN ', 'hash-13', 0, 0, NULL, '{{Stamp}}');
            INSERT INTO login_attempts (user_id, attempts, locked_until_ms, updated_at_ms) VALUES (1, 2, 0, 42);
            INSERT INTO user_cycle_access (user_id, cycle_code) VALUES (1, 'primary'), (6, 'primary');
            INSERT INTO page_role_access (page_key, role, allowed) VALUES ('index', 'teacher', 1);
            """);
    }

    private static async Task<SqliteConnection> OpenAsync(string path)
    {
        SqliteSourceInspector.EnsureInitialized();
        SqliteConnection connection = new($"Data Source={path}");
        await connection.OpenAsync();
        return connection;
    }

    private static async Task ExecuteAsync(string path, string sql)
    {
        await using SqliteConnection connection = await OpenAsync(path);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(string path, string sql)
    {
        await using SqliteConnection connection = await OpenAsync(path);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync();
        return (T)Convert.ChangeType(value, typeof(T), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    private static void DeleteDatabase(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (string candidate in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
        {
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }
    }
}
