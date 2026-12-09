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
/// </summary>
public sealed class PostgresTestEnvironment : IAsyncDisposable
{
    public const string ConnectionStringEnvVar = "PENCIL2_TEST_POSTGRES_CS";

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

    /// <summary>
    /// Creates a fresh temporary PostgreSQL database initialized with <c>LC_COLLATE = 'C'</c>,
    /// <c>LC_CTYPE = 'C'</c>, and <c>TEMPLATE template0</c>, applies the EF model via
    /// <see cref="Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade.EnsureCreatedAsync"/>,
    /// and returns <c>null</c> if <c>PENCIL2_TEST_POSTGRES_CS</c> is not configured.
    /// </summary>
    public static async Task<PostgresTestEnvironment?> TryCreateAsync(
        TimeProvider? clock = null,
        Func<ICurrentUser>? currentUserAccessor = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null,
        CancellationToken ct = default)
    {
        string? baseConnectionString = GetBaseConnectionString();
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
                await db.Database.EnsureCreatedAsync(ct);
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
