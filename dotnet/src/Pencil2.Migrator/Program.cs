using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Npgsql;
using Pencil2.Migrator.Schools.DirectorLicenses.Recovery;

namespace Pencil2.Migrator;

internal static class Program
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "--sqlite",
        "--passphrase-env",
        "--desktop-key-base64-env",
        "--raw-hex-key-env",
        "--postgres-env",
        "--batch-size",
        "--report-out",
    };

    private static readonly HashSet<string> BooleanFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--truncate-target",
        "--apply-migrations",
    };

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || IsHelpArg(args[0]))
        {
            PrintUsage();
            return args.Length == 0 ? 1 : 0;
        }

        string command = args[0].Trim().ToLowerInvariant();
        if (command is DirectorLicenseRecoveryCommand.CommandVerifyRestore or DirectorLicenseRecoveryCommand.CommandExportLedger)
        {
            return await DirectorLicenseRecoveryCommand.RunAsync(command, args[1..]).ConfigureAwait(false);
        }

        if (command == "director-grant-features")
        {
            return await DirectorFeatureGrantsCommand.RunAsync(args[1..]).ConfigureAwait(false);
        }

        if (command == "director-provision")
        {
            return await DirectorProvisionCommand.RunAsync(args[1..]).ConfigureAwait(false);
        }

        if (command is "director-discover" or "director-apply-schema")
        {
            return await DirectorRegistryCommand.RunAsync(command, args[1..]).ConfigureAwait(false);
        }

        if (command == "school")
        {
            return await Schools.SchoolCommand.RunAsync(args[1..], Console.Out, Console.Error).ConfigureAwait(false);
        }

        if (command == "apply-schema")
        {
            return await RunApplySchemaAsync(args[1..]).ConfigureAwait(false);
        }

        if (command == "account-preflight")
        {
            return await RunAccountPreflightAsync(args[1..]).ConfigureAwait(false);
        }

        if (!TryParseOptions(args.AsSpan(1), out Dictionary<string, string?> options, out string? parseError))
        {
            await Console.Error.WriteLineAsync($"Error: {parseError}").ConfigureAwait(false);
            return 2;
        }

        string? sqlitePath = GetOption(options, "--sqlite");
        if (string.IsNullOrWhiteSpace(sqlitePath))
        {
            await Console.Error.WriteLineAsync("Error: --sqlite <path> is required.").ConfigureAwait(false);
            return 2;
        }

        if (!TryResolveKey(options, out string? keyMaterial, out SqliteKeyMode keyMode, out string? keyError))
        {
            await Console.Error.WriteLineAsync($"Error: {keyError}").ConfigureAwait(false);
            return 2;
        }

        string postgresEnv = GetOption(options, "--postgres-env") ?? "PENCIL2_TARGET_POSTGRES_CS";
        string? postgresCs = Environment.GetEnvironmentVariable(postgresEnv);

        string? reportOut = GetOption(options, "--report-out");
        if (!string.IsNullOrWhiteSpace(reportOut) && PathsOverlapSourceDatabase(sqlitePath, reportOut))
        {
            await Console.Error.WriteLineAsync(
                "Error: --report-out must not target the source SQLite database file or its -wal/-shm sidecars.")
                .ConfigureAwait(false);
            return 2;
        }

        bool truncateTarget = HasFlag(options, "--truncate-target");
        bool applyMigrations = HasFlag(options, "--apply-migrations");

        if (!TryParseBatchSize(options, out int batchSize, out string? batchError))
        {
            await Console.Error.WriteLineAsync($"Error: {batchError}").ConfigureAwait(false);
            return 2;
        }

        try
        {
            return command switch
            {
                "preflight" => await RunPreflightAsync(sqlitePath, keyMaterial, keyMode, reportOut).ConfigureAwait(false),
                "dry-run" => await RunMigrateAsync(
                    sqlitePath,
                    keyMaterial,
                    keyMode,
                    postgresCs,
                    dryRun: true,
                    truncateTarget,
                    applyMigrations,
                    batchSize,
                    reportOut).ConfigureAwait(false),
                "migrate" => await RunMigrateAsync(
                    sqlitePath,
                    keyMaterial,
                    keyMode,
                    postgresCs,
                    dryRun: false,
                    truncateTarget,
                    applyMigrations,
                    batchSize,
                    reportOut).ConfigureAwait(false),
                "reconcile" => await RunReconcileAsync(sqlitePath, keyMaterial, keyMode, postgresCs, reportOut).ConfigureAwait(false),
                _ => UnknownCommand(command),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Console.Error.WriteLineAsync($"Migration command '{command}' failed: {ex.GetType().Name}.")
                .ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> RunApplySchemaAsync(string[] args)
    {
        if (!ApplySchemaArguments.TryParse(args, out ApplySchemaArguments? parsed, out string? parseError))
        {
            await Console.Error.WriteLineAsync($"Error: {parseError}").ConfigureAwait(false);
            return 2;
        }

        string? postgresCs = Environment.GetEnvironmentVariable(parsed.PostgresEnvironment);
        if (string.IsNullOrWhiteSpace(postgresCs))
        {
            await Console.Error.WriteLineAsync(
                "Error: target PostgreSQL connection string environment variable is empty (set PENCIL2_TARGET_POSTGRES_CS or pass --postgres-env <NAME>).")
                .ConfigureAwait(false);
            return 2;
        }

        try
        {
            SchemaApplyResult result = await PostgresSchemaApplicator
                .ApplyAsync(postgresCs, parsed.DryRun)
                .ConfigureAwait(false);
            await WriteReportAsync(
                result,
                new
                {
                    Command = "apply-schema",
                    result.Succeeded,
                    result.WasDryRun,
                    result.ExpectedHeadMigrationId,
                    result.MigrationsApplied,
                    result.ChangedObjectCount,
                    result.AppliedMigrationIds,
                    result.PendingMigrationIds,
                    result.AppliedThisRunMigrationIds,
                    ErrorCount = result.Errors.Count,
                },
                parsed.ReportOut).ConfigureAwait(false);
            return result.Succeeded ? 0 : 1;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("Migration command 'apply-schema' failed: " + ex.GetType().Name + ".")
                .ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> RunAccountPreflightAsync(string[] args)
    {
        if (!AccountPreflightArguments.TryParse(args, out AccountPreflightArguments? parsed, out string? parseError))
        {
            await Console.Error.WriteLineAsync($"Error: {parseError}").ConfigureAwait(false);
            return 2;
        }

        string? postgresCs = Environment.GetEnvironmentVariable(parsed.PostgresEnvironment);
        if (string.IsNullOrWhiteSpace(postgresCs))
        {
            await Console.Error.WriteLineAsync(
                "Error: target PostgreSQL connection string environment variable is empty (set PENCIL2_TARGET_POSTGRES_CS or pass --postgres-env <NAME>).")
                .ConfigureAwait(false);
            return 2;
        }

        try
        {
            AccountPreflightResult result = await AccountPreflight
                .RunAsync(postgresCs)
                .ConfigureAwait(false);
            await WriteReportAsync(
                result,
                new
                {
                    Command = "account-preflight",
                    result.Passed,
                    result.UsersTablePresent,
                    result.HasRequiredAccountColumns,
                    result.AlreadyMigrated,
                    result.TotalUsers,
                    result.UnknownRoleUsers,
                    result.IdentifierCollisionPairs,
                    result.ResultingActiveDirecteurs,
                    result.RetiredPlaceholderUsers,
                    result.PageRoleAccessRows,
                    result.UserCycleAccessRows,
                    result.ServerSessionRows,
                    ProblemCount = result.Problems.Count,
                    WarningCount = result.Warnings.Count,
                },
                parsed.ReportOut).ConfigureAwait(false);
            return result.Passed ? 0 : 1;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("Migration command 'account-preflight' failed: " + ex.GetType().Name + ".")
                .ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> RunPreflightAsync(
        string sqlitePath,
        string? keyMaterial,
        SqliteKeyMode keyMode,
        string? reportOut)
    {
        IReadOnlyList<TableSchemaDescriptor> tables = SchemaTopologicalOrder.BuildForPencil2Model();
        PreflightCheckResult result = await SqliteSourceInspector
            .InspectAsync(sqlitePath, keyMaterial, keyMode, tables)
            .ConfigureAwait(false);

        await WriteReportAsync(
            result,
            new { Command = "preflight", result.Passed, result.IsSqlCipherEncrypted, result.ForeignKeyViolationCount, ErrorCount = result.Errors.Count },
            reportOut).ConfigureAwait(false);
        return result.Passed ? 0 : 1;
    }

    private static async Task<int> RunMigrateAsync(
        string sqlitePath,
        string? keyMaterial,
        SqliteKeyMode keyMode,
        string? postgresCs,
        bool dryRun,
        bool truncateTarget,
        bool applyMigrations,
        int batchSize,
        string? reportOut)
    {
        if (string.IsNullOrWhiteSpace(postgresCs))
        {
            await Console.Error.WriteLineAsync(
                "Error: target PostgreSQL connection string environment variable is empty (set PENCIL2_TARGET_POSTGRES_CS or pass --postgres-env <NAME>).")
                .ConfigureAwait(false);
            return 2;
        }

        SqliteToPostgresMigrator migrator = new();
        MigrationExecutionResult result = await migrator.MigrateAsync(
            new MigrationOptions(
                SqlitePath: sqlitePath,
                SqlitePassphrase: keyMaterial,
                PostgresConnectionString: postgresCs,
                DryRun: dryRun,
                TruncateTarget: truncateTarget,
                BatchSize: batchSize,
                KeyMode: keyMode,
                ApplyMigrations: applyMigrations))
            .ConfigureAwait(false);

        await WriteReportAsync(
            result,
            new
            {
                Command = dryRun ? "dry-run" : "migrate",
                result.Succeeded,
                result.WasDryRun,
                result.TablesCopied,
                result.TotalRowsCopied,
                result.SequencesSynchronized,
                Reconciliation100PercentMatch = result.Reconciliation?.Is100PercentMatch ?? false,
                ErrorCount = result.Errors.Count,
            },
            reportOut).ConfigureAwait(false);
        return result.Succeeded ? 0 : 1;
    }

    private static async Task<int> RunReconcileAsync(
        string sqlitePath,
        string? keyMaterial,
        SqliteKeyMode keyMode,
        string? postgresCs,
        string? reportOut)
    {
        if (string.IsNullOrWhiteSpace(postgresCs))
        {
            await Console.Error.WriteLineAsync(
                "Error: target PostgreSQL connection string environment variable is empty (set PENCIL2_TARGET_POSTGRES_CS or pass --postgres-env <NAME>).")
                .ConfigureAwait(false);
            return 2;
        }

        IReadOnlyList<TableSchemaDescriptor> schemaTables = SchemaTopologicalOrder.BuildForPencil2Model();
        List<ReconcileTableSpec> specs = schemaTables
            .Select(static t => new ReconcileTableSpec(
                TableName: t.TableName,
                OrderedColumns: t.Columns.Select(static c => c.ColumnName).ToArray(),
                PrimaryKeyColumns: t.PrimaryKeyColumns,
                ColumnClrTypes: t.Columns.ToDictionary(
                    static c => c.ColumnName,
                    static c => c.ClrType,
                    StringComparer.Ordinal)))
            .ToList();

        await using SqliteConnection source = await SqliteSourceInspector
            .OpenSourceConnectionAsync(sqlitePath, keyMaterial, keyMode)
            .ConfigureAwait(false);
        await using NpgsqlConnection target = new(postgresCs);
        await target.OpenAsync().ConfigureAwait(false);

        MigrationReconciler reconciler = new();
        ReconciliationReport report = await reconciler
            .ReconcileAsync(source, target, specs)
            .ConfigureAwait(false);

        await WriteReportAsync(
            report,
            new
            {
                Command = "reconcile",
                report.Is100PercentMatch,
                report.TablesChecked,
                report.MatchedTables,
                report.MismatchedTables,
                report.TotalSourceRows,
                report.TotalTargetRows,
            },
            reportOut).ConfigureAwait(false);
        return report.Is100PercentMatch ? 0 : 1;
    }

    private static async Task WriteReportAsync<TFull, TSummary>(TFull fullPayload, TSummary stdoutSummary, string? reportOut)
    {
        if (!string.IsNullOrWhiteSpace(reportOut))
        {
            string fullPath = Path.GetFullPath(reportOut);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(fullPayload, ReportJsonOptions);
            await File.WriteAllTextAsync(fullPath, json).ConfigureAwait(false);
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(stdoutSummary, ReportJsonOptions)).ConfigureAwait(false);
            return;
        }

        await Console.Out.WriteLineAsync(JsonSerializer.Serialize(fullPayload, ReportJsonOptions)).ConfigureAwait(false);
    }

    private static bool TryResolveKey(
        Dictionary<string, string?> options,
        out string? keyMaterial,
        out SqliteKeyMode keyMode,
        out string? error)
    {
        keyMaterial = null;
        keyMode = SqliteKeyMode.None;
        error = null;

        string? passphraseEnv = GetOption(options, "--passphrase-env");
        string? desktopKeyEnv = GetOption(options, "--desktop-key-base64-env");
        string? rawHexKeyEnv = GetOption(options, "--raw-hex-key-env");

        int specified = (passphraseEnv is not null ? 1 : 0)
            + (desktopKeyEnv is not null ? 1 : 0)
            + (rawHexKeyEnv is not null ? 1 : 0);

        if (specified > 1)
        {
            error = "Specify at most one key option (--desktop-key-base64-env, --passphrase-env, or --raw-hex-key-env).";
            return false;
        }

        if (desktopKeyEnv is not null)
        {
            keyMaterial = Environment.GetEnvironmentVariable(desktopKeyEnv);
            keyMode = SqliteKeyMode.DesktopRawKeyBase64;
            if (string.IsNullOrWhiteSpace(keyMaterial))
            {
                error = $"Environment variable '{desktopKeyEnv}' is empty.";
                return false;
            }
        }
        else if (rawHexKeyEnv is not null)
        {
            keyMaterial = Environment.GetEnvironmentVariable(rawHexKeyEnv);
            keyMode = SqliteKeyMode.PreDerivedHexKey;
            if (string.IsNullOrWhiteSpace(keyMaterial))
            {
                error = $"Environment variable '{rawHexKeyEnv}' is empty.";
                return false;
            }
        }
        else if (passphraseEnv is not null)
        {
            keyMaterial = Environment.GetEnvironmentVariable(passphraseEnv);
            keyMode = SqliteKeyMode.Passphrase;
            if (string.IsNullOrWhiteSpace(keyMaterial))
            {
                error = $"Environment variable '{passphraseEnv}' is empty.";
                return false;
            }
        }

        return true;
    }

    private static bool PathsOverlapSourceDatabase(string sqlitePath, string reportOut)
    {
        StringComparison cmp = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string srcFull = Path.GetFullPath(sqlitePath);
        string repFull = Path.GetFullPath(reportOut);

        return string.Equals(srcFull, repFull, cmp)
            || string.Equals(srcFull + "-wal", repFull, cmp)
            || string.Equals(srcFull + "-shm", repFull, cmp)
            || string.Equals(srcFull + "-journal", repFull, cmp);
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command '{command}'.");
        PrintUsage();
        return 2;
    }

    private static bool IsHelpArg(string arg) =>
        string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseOptions(
        ReadOnlySpan<string> args,
        out Dictionary<string, string?> result,
        out string? error)
    {
        result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        error = null;

        for (int i = 0; i < args.Length; i++)
        {
            string current = args[i];
            if (BooleanFlags.Contains(current))
            {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = $"Flag '{current}' does not take a value (unexpected argument '{args[i + 1]}').";
                    return false;
                }

                result[current] = "true";
                continue;
            }

            if (ValueOptions.Contains(current))
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = $"Option '{current}' requires a value.";
                    return false;
                }

                result[current] = args[i + 1];
                i++;
                continue;
            }

            error = $"Unknown or malformed option '{current}'.";
            return false;
        }

        return true;
    }

    private static bool TryParseBatchSize(Dictionary<string, string?> options, out int batchSize, out string? error)
    {
        batchSize = 500;
        error = null;
        if (!options.TryGetValue("--batch-size", out string? raw))
        {
            return true;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed <= 0)
        {
            error = "--batch-size must be a positive integer.";
            return false;
        }

        batchSize = parsed;
        return true;
    }

    private static string? GetOption(Dictionary<string, string?> options, string name) =>
        options.TryGetValue(name, out string? value) ? value : null;

    private static bool HasFlag(Dictionary<string, string?> options, string name) =>
        options.ContainsKey(name);

    private static void PrintUsage()
    {
        Console.Out.WriteLine(
            """
            Pencil2.Migrator — SQLite/SQLCipher migration and 100% reconciliation CLI for PostgreSQL 19 (ADR-0003)

            Usage:
              Pencil2.Migrator school <plan|provision|resume|verify|reissue|suspend|reactivate|fleet-plan> --manifest <synthetic.json>
              Pencil2.Migrator school adopt --manifest <synthetic.json> [--plan]   (read-only preview with --plan; resumable with the same operation id; optional explicit legacy databaseName+ownerRole in the manifest replace the derived destination names)
              Pencil2.Migrator preflight --sqlite <path> [key-option] [--report-out <file>]
              Pencil2.Migrator dry-run   --sqlite <path> [key-option] [--postgres-env <ENV>] [--truncate-target] [--batch-size <N>] [--report-out <file>]
              Pencil2.Migrator migrate   --sqlite <path> [key-option] [--postgres-env <ENV>] [--truncate-target] [--apply-migrations] [--batch-size <N>] [--report-out <file>]
              Pencil2.Migrator reconcile --sqlite <path> [key-option] [--postgres-env <ENV>] [--report-out <file>]
              Pencil2.Migrator apply-schema [--postgres-env <ENV>] [--dry-run] [--report-out <file>]
              Pencil2.Migrator account-preflight [--postgres-env <ENV>] [--report-out <file>]
              Pencil2.Migrator director-discover --postgres-env <ENV>
              Pencil2.Migrator director-apply-schema --postgres-env <ENV>
              Pencil2.Migrator director-grant-features --postgres-env <ENV>
              Pencil2.Migrator director-provision --help
              Pencil2.Migrator director-verify-restore --help
              Pencil2.Migrator director-export-ledger --help

            director-discover reads school connections from PENCIL2_DISCOVERY_<tenant GUID, N format>.
            A missing connection flags that school for review. Only director-apply-schema writes registry DDL.

            Key options (at most one; value read from environment variable):
              --desktop-key-base64-env <ENV>  Production desktop 32-byte raw key (Base64) via sqlite3_key
              --passphrase-env <ENV>          SQLCipher text passphrase via PRAGMA key
              --raw-hex-key-env <ENV>         Pre-derived 64/96-hex SQLCipher key via PRAGMA key = "x'...'"

            Environment variables:
              PENCIL2_TARGET_POSTGRES_CS      Migration-owner PostgreSQL connection string (override with --postgres-env)

            apply-schema compares EF migration history and applies pending PostgreSQL migrations.
            It does not read SQLite, copy rows, truncate, reset sequences, or clear operational tables.
            --dry-run reports pending migration IDs and writes nothing; the dry run alone does not validate account data.
            The dry-run command never applies migrations. migrate --apply-migrations does, even when every table already exists.
            account-preflight is strictly read-only: it reports aggregate four-role mapping counts,
            unknown roles, sign-in identifier collisions, resulting active Directeurs, retained
            page/cycle rows and session counts. It writes nothing and reports no identifier values.
            Run it before the 0007_FourSchoolRoles upgrade; a non-dry-run apply-schema repeats the
            same gate when 0007 is pending against a populated users table.
            """);
    }
}
