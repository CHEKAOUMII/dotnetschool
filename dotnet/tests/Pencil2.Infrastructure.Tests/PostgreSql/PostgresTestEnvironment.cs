using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

/// <summary>
/// Manages an isolated temporary PostgreSQL database for live integration tests.
/// When <see cref="ConnectionStringEnvVar"/> (<c>PENCIL2_TEST_POSTGRES_CS</c>) is unset
/// or empty, <see cref="TryCreateAsync"/> returns <c>null</c> so live tests exit cleanly
/// on developer machines without PostgreSQL (avoiding <c>xUnit1004</c> skipped-test warnings).
/// In required mode (<see cref="RequirePostgreSqlTestsEnvVar"/> set to <c>1</c> or <c>true</c>,
/// as in the CI <c>postgres19</c> job) a missing connection string or a server that is not
/// PostgreSQL 19 instead fails explicitly, so a green suite always means the synthetic
/// PostgreSQL 19 provider semantics were actually exercised (DB-04).
/// </summary>
public sealed class PostgresTestEnvironment : IAsyncDisposable
{
    public const string ConnectionStringEnvVar = "PENCIL2_TEST_POSTGRES_CS";

    /// <summary>
    /// Set to <c>1</c> or <c>true</c> to make live PostgreSQL tests required: absent
    /// <see cref="ConnectionStringEnvVar"/> or a non-19 server major fails explicitly.
    /// </summary>
    public const string RequirePostgreSqlTestsEnvVar = "PENCIL2_REQUIRE_POSTGRES_TESTS";

    public const int ExpectedPostgreSqlMajorVersion = 19;

    private readonly string _adminConnectionString;
    private bool _disposed;

    private PostgresTestEnvironment(
        string databaseName,
        string connectionString,
        string adminConnectionString,
        Pencil2DbContextFactory factory)
    {
        DatabaseName = databaseName;
        ConnectionString = connectionString;
        _adminConnectionString = adminConnectionString;
        Factory = factory;
    }

    public string DatabaseName { get; }

    public string ConnectionString { get; }

    public Pencil2DbContextFactory Factory { get; }

    public static string? GetBaseConnectionString()
    {
        string? raw = Environment.GetEnvironmentVariable(ConnectionStringEnvVar);
        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    public static bool IsConfigured => GetBaseConnectionString() is not null;

    public static bool IsRequiredMode =>
        IsRequiredFlag(Environment.GetEnvironmentVariable(RequirePostgreSqlTestsEnvVar));

    public static bool IsRequiredFlag(string? raw)
    {
        string? trimmed = raw?.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal)
            || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the configured base connection string. Returns <c>null</c> when absent
    /// in optional mode; throws in required mode so CI cannot pass without a database.
    /// </summary>
    public static string? ResolveBaseConnectionString(string? raw, bool required)
    {
        string? trimmed = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        if (trimmed is null && required)
        {
            throw new InvalidOperationException(
                $"PostgreSQL tests are required ({RequirePostgreSqlTestsEnvVar}=1), but {ConnectionStringEnvVar} is not set. "
                + $"Point {ConnectionStringEnvVar} at a disposable synthetic PostgreSQL 19 server "
                + "(for example the CI postgres:19.0-alpine container), or unset "
                + $"{RequirePostgreSqlTestsEnvVar} to run without live PostgreSQL tests.");
        }

        return trimmed;
    }

    public static int MajorVersionOf(int serverVersionNum) => serverVersionNum / 10000;

    public static void RequirePostgreSql19(int serverVersionNum)
    {
        int major = MajorVersionOf(serverVersionNum);
        if (major != ExpectedPostgreSqlMajorVersion)
        {
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Required synthetic PostgreSQL verification expects PostgreSQL 19 (server_version_num 190000-199999), but the server reported server_version_num={serverVersionNum} (major {major}). Use a disposable postgres:19 server for {ConnectionStringEnvVar}."));
        }
    }

    /// <summary>
    /// Creates a fresh temporary PostgreSQL database initialized with <c>LC_COLLATE = 'C'</c>,
    /// <c>LC_CTYPE = 'C'</c>, and <c>TEMPLATE template0</c>, applies the EF model via
    /// <see cref="Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade.EnsureCreatedAsync"/>,
    /// and returns <c>null</c> if <c>PENCIL2_TEST_POSTGRES_CS</c> is not configured.
    /// In required mode (<see cref="IsRequiredMode"/>) a missing connection string or a
    /// server that is not PostgreSQL 19 throws instead of returning <c>null</c>.
    /// </summary>
    public static Task<PostgresTestEnvironment?> TryCreateAsync(
        TimeProvider? clock = null,
        Func<ICurrentUser>? currentUserAccessor = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null,
        CancellationToken ct = default) =>
        CreateAsync(clock, currentUserAccessor, snapshotAccessor, IsRequiredMode, useMigrations: false, targetMigration: null, ct);

    /// <summary>
    /// Like <see cref="TryCreateAsync"/>, but provisions the schema through the real
    /// PostgreSQL EF migrations assembly (<c>Pencil2.Infrastructure.PostgreSql</c>)
    /// instead of <c>EnsureCreatedAsync</c>: migrates an empty database to
    /// <paramref name="targetMigration"/>, or to the latest known migration when
    /// <paramref name="targetMigration"/> is <c>null</c>. Unlike the
    /// <c>EnsureCreated</c> path this creates the <c>__EFMigrationsHistory</c> table,
    /// so migration-backed tests can assert applied/pending history and physical
    /// catalog objects exactly as a deployed upgrade would leave them.
    /// </summary>
    public static Task<PostgresTestEnvironment?> TryCreateMigratedAsync(
        TimeProvider? clock = null,
        Func<ICurrentUser>? currentUserAccessor = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null,
        string? targetMigration = null,
        CancellationToken ct = default) =>
        CreateAsync(clock, currentUserAccessor, snapshotAccessor, IsRequiredMode, useMigrations: true, targetMigration, ct);

    /// <summary>
    /// Like <see cref="TryCreateAsync"/> but always required, regardless of
    /// <see cref="RequirePostgreSqlTestsEnvVar"/>: throws when the connection string is
    /// absent or the server is not PostgreSQL 19.
    /// </summary>
    public static async Task<PostgresTestEnvironment> CreateRequiredAsync(
        TimeProvider? clock = null,
        Func<ICurrentUser>? currentUserAccessor = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null,
        CancellationToken ct = default)
    {
        PostgresTestEnvironment? env = await CreateAsync(
            clock,
            currentUserAccessor,
            snapshotAccessor,
            required: true,
            useMigrations: false,
            targetMigration: null,
            ct);
        return env ?? throw new InvalidOperationException(
            "The required PostgreSQL test environment was not created.");
    }

    private static async Task<PostgresTestEnvironment?> CreateAsync(
        TimeProvider? clock,
        Func<ICurrentUser>? currentUserAccessor,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor,
        bool required,
        bool useMigrations,
        string? targetMigration,
        CancellationToken ct)
    {
        string? baseConnectionString = ResolveBaseConnectionString(
            Environment.GetEnvironmentVariable(ConnectionStringEnvVar),
            required);
        if (baseConnectionString is null)
        {
            return null;
        }

        string databaseName = $"pencil2_test_{Guid.NewGuid():N}";

        var baseBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString)
        {
            Database = string.IsNullOrWhiteSpace(baseBuilder.Database) ? "postgres" : baseBuilder.Database,
            Pooling = false,
        };
        var testBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString)
        {
            Database = databaseName,
        };

        string adminConnectionString = adminBuilder.ConnectionString;
        string testConnectionString = testBuilder.ConnectionString;

        if (required)
        {
            await RequirePostgreSql19Async(adminConnectionString, ct);
        }

        await CreateDatabaseAsync(adminConnectionString, databaseName, ct);

        try
        {
            Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(
                testConnectionString,
                clock,
                currentUserAccessor,
                snapshotAccessor);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                if (useMigrations)
                {
                    await db.Database.MigrateAsync(targetMigration, ct);
                }
                else
                {
                    await db.Database.EnsureCreatedAsync(ct);
                }
            }

            return new PostgresTestEnvironment(
                databaseName,
                testConnectionString,
                adminConnectionString,
                factory);
        }
        catch
        {
            await CleanupFailedProvisionAsync(testConnectionString, adminConnectionString, databaseName)
                ;
            throw;
        }
    }

    public Pencil2DbContextFactory CreateFactory(
        TimeProvider? clock = null,
        Func<ICurrentUser>? currentUserAccessor = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null,
        int? maxPoolSize = null,
        int? commandTimeoutSeconds = null) =>
        Pencil2DbContextFactory.CreatePostgreSql(
            ConnectionString,
            clock,
            currentUserAccessor,
            snapshotAccessor,
            maxPoolSize,
            commandTimeoutSeconds);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClearPoolForDatabase(ConnectionString);
        await DropDatabaseAsync(_adminConnectionString, DatabaseName, CancellationToken.None);
    }

    private static void ClearPoolForDatabase(string connectionString)
    {
        using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private static async Task CleanupFailedProvisionAsync(
        string testConnectionString,
        string adminConnectionString,
        string databaseName)
    {
        try
        {
            ClearPoolForDatabase(testConnectionString);
            await DropDatabaseAsync(adminConnectionString, databaseName, CancellationToken.None)
                ;
        }
        catch (Exception)
        {
            // Preserve the original provisioning failure.
        }
    }

    private static async Task RequirePostgreSql19Async(
        string adminConnectionString,
        CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct);

        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT current_setting('server_version_num')::integer";
        object? scalar = await command.ExecuteScalarAsync(ct);
        int serverVersionNum = Convert.ToInt32(
            scalar,
            System.Globalization.CultureInfo.InvariantCulture);
        RequirePostgreSql19(serverVersionNum);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database name is generated solely from Guid.NewGuid().ToString(\"N\").")]
    private static async Task CreateDatabaseAsync(
        string adminConnectionString,
        string databaseName,
        CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct);

        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText =
            $"CREATE DATABASE {databaseName} WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0;";
        await command.ExecuteNonQueryAsync(ct);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database name is generated solely from Guid.NewGuid().ToString(\"N\").")]
    private static async Task DropDatabaseAsync(
        string adminConnectionString,
        string databaseName,
        CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct);

        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE);";
        await command.ExecuteNonQueryAsync(ct);
    }
}
