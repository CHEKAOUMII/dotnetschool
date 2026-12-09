using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql;

namespace Pencil2.StagingVerify;

/// <summary>
/// Staging-only commands used by <c>deploy/postgresql/scripts/verify-staging.sh</c>.
/// Creates a synthetic plaintext fixture and applies the PostgreSQL baseline.
/// </summary>
internal static class Program
{
    private static readonly Regex PasswordRedaction = new(
        "Password=[^;\\s\"']*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            PrintUsage();
            return args.Length == 0 ? 2 : 0;
        }

        string command = args[0].Trim().ToLowerInvariant();
        try
        {
            return command switch
            {
                "apply-schema" => await ApplySchemaAsync().ConfigureAwait(false),
                "create-fixture" => await CreateFixtureAsync(args).ConfigureAwait(false),
                _ => Unknown(command),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"Staging command '{command}' failed: {ex.GetType().Name}: {Redact(ex.Message)}");
            return 1;
        }
    }

    private static async Task<int> ApplySchemaAsync()
    {
        string? connectionString = Environment.GetEnvironmentVariable("PENCIL2_TARGET_POSTGRES_CS");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("Error: PENCIL2_TARGET_POSTGRES_CS is empty.");
            return 2;
        }

        string normalized = PostgresConnectionStringHelper.BuildConnectionString(connectionString);
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseNpgsql(normalized, npgsql => npgsql.AddPostgreSqlMigrationsAssembly())
            .Options;

        await using (Pencil2DbContext context = new(options, TimeProvider.System, SystemCurrentUser.Instance))
        {
            await context.Database.MigrateAsync().ConfigureAwait(false);
        }

        await using NpgsqlConnection connection = new(normalized);
        await connection.OpenAsync().ConfigureAwait(false);
        long publicTables = await ScalarInt64Async(
            connection,
            """
            SELECT COUNT(*)
            FROM information_schema.tables
            WHERE table_schema = 'public'
              AND table_type = 'BASE TABLE';
            """).ConfigureAwait(false);
        long schoolYears = await ScalarInt64Async(
            connection,
            """
            SELECT COUNT(*)
            FROM information_schema.tables
            WHERE table_schema = 'public'
              AND table_name = 'school_years';
            """).ConfigureAwait(false);

        if (schoolYears != 1)
        {
            Console.Error.WriteLine("Error: school_years was not created by the PostgreSQL baseline migration.");
            return 1;
        }

        Console.Out.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"apply-schema ok publicTables={publicTables} schoolYears=present"));
        return 0;
    }

    private static async Task<int> CreateFixtureAsync(string[] args)
    {
        if (args.Length != 3
            || !string.Equals(args[1], "--sqlite", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(args[2]))
        {
            Console.Error.WriteLine("Error: create-fixture requires --sqlite <path>.");
            return 2;
        }

        string fullPath = Path.GetFullPath(args[2]);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        DeleteSqliteFiles(fullPath);

        SqliteConnectionStringBuilder builder = new()
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            Cache = SqliteCacheMode.Shared,
        };

        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(builder.ToString())
            .Options;

        DateTime stamped = new(2026, 1, 15, 8, 0, 0, DateTimeKind.Utc);
        await using (Pencil2DbContext db = new(options, TimeProvider.System, SystemCurrentUser.Instance))
        {
            await db.Database.EnsureCreatedAsync().ConfigureAwait(false);
            db.Cycles.Add(new Cycle
            {
                Code = "collegial",
                LabelAr = "الثانوي الإعدادي",
                LabelFr = "College synthetique",
                SortOrder = 1,
                IsActive = true,
                CreatedAt = stamped,
                UpdatedAt = stamped,
            });
            await db.SaveChangesAsync().ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);").ConfigureAwait(false);
        }

        SqliteConnection.ClearAllPools();
        Console.Out.WriteLine($"create-fixture ok cycles=1 path={fullPath}");
        return 0;
    }

    private static async Task<long> ScalarInt64Async(NpgsqlConnection connection, string sql)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static void DeleteSqliteFiles(string path)
    {
        SqliteConnection.ClearAllPools();
        DeleteIfExists(path);
        DeleteIfExists(path + "-wal");
        DeleteIfExists(path + "-shm");
        DeleteIfExists(path + "-journal");
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string Redact(string message) => PasswordRedaction.Replace(message, "Password=***");

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Unknown command '{command}'.");
        PrintUsage();
        return 2;
    }

    private static bool IsHelp(string arg) =>
        string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase);

    private static void PrintUsage()
    {
        Console.Out.WriteLine(
            """
            Pencil2.StagingVerify — synthetic PostgreSQL staging helpers (no production data)

            Usage:
              Pencil2.StagingVerify apply-schema
              Pencil2.StagingVerify create-fixture --sqlite <path>

            Environment:
              PENCIL2_TARGET_POSTGRES_CS   Admin connection string for apply-schema
            """);
    }
}
