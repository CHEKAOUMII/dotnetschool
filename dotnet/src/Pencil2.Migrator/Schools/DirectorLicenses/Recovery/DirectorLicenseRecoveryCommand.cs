using System.Text.Json;
using Npgsql;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Recovery;

/// <summary>
/// CLI entry points for director-license recovery and signed external ledger
/// operations (wired in <c>Pencil2.Migrator/Program.cs</c>):
/// <list type="bullet">
/// <item><c>director-verify-restore</c>: verifies a restored PostgreSQL registry and mapped school databases against the signed external ledger (<see cref="DirectorLicensePostgresRestoreVerifier"/>).</item>
/// <item><c>director-export-ledger</c>: exports cutoffs and proven purges from a registry into the OpenSSL-compatible signed JSONL ledger.</item>
/// </list>
/// </summary>
public static class DirectorLicenseRecoveryCommand
{
    public const string CommandVerifyRestore = "director-verify-restore";
    public const string CommandExportLedger = "director-export-ledger";

    private const string Usage = """
        Usage:
          Pencil2.Migrator director-verify-restore --ledger <path> --public-key <pem-path> [--postgres-env <ENV>] [--tenant-id <guid>] [--school-postgres-env <guid>=<ENV>]... [--settle]
          Pencil2.Migrator director-export-ledger --ledger <path> --public-key <pem-path> --signing-key <pem-path> [--postgres-env <ENV>]
        --postgres-env defaults to PENCIL2_TARGET_POSTGRES_CS.
        --school-postgres-env maps a school tenant GUID to the environment variable holding its PostgreSQL connection string (repeatable; <ENV> shorthand allowed when --tenant-id is set).
        """;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static Task<int> RunAsync(string command, string[] args) =>
        RunAsync(command, args, Environment.GetEnvironmentVariable, Console.Out, Console.Error);

    internal static async Task<int> RunAsync(
        string command,
        string[] args,
        Func<string, string?> envReader,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(envReader);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Any(static a => string.Equals(a, "--help", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(a, "-h", StringComparison.OrdinalIgnoreCase)))
        {
            await stdout.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        string normalized = command.Trim().ToLowerInvariant();
        if (normalized is not (CommandVerifyRestore or CommandExportLedger))
        {
            await stderr.WriteLineAsync($"Unknown recovery command '{command}'.").ConfigureAwait(false);
            return 2;
        }

        if (!TryParseArgs(
                args,
                out Dictionary<string, string?> values,
                out List<string> rawSchoolEnvMappings,
                out HashSet<string> flags,
                out string? error))
        {
            await stderr.WriteLineAsync($"Error: {error}").ConfigureAwait(false);
            return 2;
        }

        if (!values.TryGetValue("--ledger", out string? ledgerPath) || string.IsNullOrWhiteSpace(ledgerPath))
        {
            await stderr.WriteLineAsync("Error: --ledger <path> is required.").ConfigureAwait(false);
            return 2;
        }

        if (!values.TryGetValue("--public-key", out string? publicKeyPath) || string.IsNullOrWhiteSpace(publicKeyPath))
        {
            await stderr.WriteLineAsync("Error: --public-key <pem-path> is required.").ConfigureAwait(false);
            return 2;
        }

        Guid? tenantFilter = null;
        if (values.TryGetValue("--tenant-id", out string? rawTenant) && !string.IsNullOrWhiteSpace(rawTenant))
        {
            if (!Guid.TryParse(rawTenant, out Guid parsedTenant) || parsedTenant == Guid.Empty)
            {
                await stderr.WriteLineAsync("Error: --tenant-id must be a non-empty GUID.").ConfigureAwait(false);
                return 2;
            }

            tenantFilter = parsedTenant;
        }

        if (normalized == CommandExportLedger)
        {
            if (rawSchoolEnvMappings.Count > 0 || tenantFilter is not null || flags.Contains("--settle"))
            {
                await stderr.WriteLineAsync(
                    "Error: --school-postgres-env, --tenant-id and --settle are only valid for director-verify-restore.")
                    .ConfigureAwait(false);
                return 2;
            }

            if (!values.TryGetValue("--signing-key", out string? signingKeyPath) || string.IsNullOrWhiteSpace(signingKeyPath))
            {
                await stderr.WriteLineAsync("Error: --signing-key <pem-path> is required for export.").ConfigureAwait(false);
                return 2;
            }

            string exportEnv = ResolvePostgresEnvName(values);
            string? exportCs = envReader(exportEnv);
            if (string.IsNullOrWhiteSpace(exportCs))
            {
                await stderr.WriteLineAsync($"Error: environment variable '{exportEnv}' is empty.").ConfigureAwait(false);
                return 2;
            }

            NpgsqlDataSource exportRegistry;
            try
            {
                exportRegistry = SchoolConnections.CreateDataSource(exportCs);
            }
            catch (ArgumentException)
            {
                await stderr.WriteLineAsync($"Error: environment variable '{exportEnv}' does not hold a valid PostgreSQL connection string.")
                    .ConfigureAwait(false);
                return 2;
            }

            await using (exportRegistry)
            {
                DirectorLicenseExternalLedger ledger = await DirectorLicensePostgresRestoreVerifier
                    .SyncFromRegistryAsync(exportRegistry, ledgerPath!, signingKeyPath!, publicKeyPath!, ct: ct)
                    .ConfigureAwait(false);
                await stdout.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    command = CommandExportLedger,
                    lastSequence = ledger.LastSequence,
                    lastFingerprint = ledger.LastFingerprint,
                    entryCount = ledger.Entries.Count,
                }, JsonOptions)).ConfigureAwait(false);
                return 0;
            }
        }

        if (values.ContainsKey("--signing-key"))
        {
            await stderr.WriteLineAsync("Error: --signing-key is only valid for director-export-ledger.").ConfigureAwait(false);
            return 2;
        }

        if (!TryParseSchoolEnvMappings(
                rawSchoolEnvMappings,
                tenantFilter,
                out Dictionary<Guid, string>? schoolEnvByTenant,
                out string? schoolParseError))
        {
            await stderr.WriteLineAsync($"Error: {schoolParseError}").ConfigureAwait(false);
            return 2;
        }

        string postgresEnv = ResolvePostgresEnvName(values);
        string? postgresCs = envReader(postgresEnv);
        if (string.IsNullOrWhiteSpace(postgresCs))
        {
            await stderr.WriteLineAsync($"Error: environment variable '{postgresEnv}' is empty.").ConfigureAwait(false);
            return 2;
        }

        NpgsqlDataSource registry;
        try
        {
            registry = SchoolConnections.CreateDataSource(postgresCs);
        }
        catch (ArgumentException)
        {
            await stderr.WriteLineAsync($"Error: environment variable '{postgresEnv}' does not hold a valid PostgreSQL connection string.")
                .ConfigureAwait(false);
            return 2;
        }

        var schoolDataSources = new Dictionary<Guid, NpgsqlDataSource>(schoolEnvByTenant!.Count);
        try
        {
            foreach ((Guid tenantId, string schoolEnvName) in schoolEnvByTenant)
            {
                string? schoolCs = envReader(schoolEnvName);
                if (string.IsNullOrWhiteSpace(schoolCs))
                {
                    await stderr.WriteLineAsync($"Error: environment variable '{schoolEnvName}' is empty.").ConfigureAwait(false);
                    return 2;
                }

                try
                {
                    schoolDataSources[tenantId] = SchoolConnections.CreateDataSource(schoolCs);
                }
                catch (ArgumentException)
                {
                    await stderr.WriteLineAsync(
                        $"Error: environment variable '{schoolEnvName}' does not hold a valid PostgreSQL connection string.")
                        .ConfigureAwait(false);
                    return 2;
                }
            }

            bool settle = flags.Contains("--settle");
            IReadOnlyDictionary<Guid, NpgsqlDataSource>? schoolMap =
                schoolDataSources.Count > 0 ? schoolDataSources : null;
            DirectorLicensePostgresRestoreReport report = settle
                ? await DirectorLicensePostgresRestoreVerifier.SettleRevocationsAndVerifyAsync(
                    registry, ledgerPath!, publicKeyPath!, tenantFilter, schoolMap, ct: ct).ConfigureAwait(false)
                : await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
                    registry, ledgerPath!, publicKeyPath!, tenantFilter, schoolMap, ct: ct).ConfigureAwait(false);

            await stdout.WriteLineAsync(JsonSerializer.Serialize(report, JsonOptions)).ConfigureAwait(false);
            return report.AllTenantsAllowed ? 0 : 1;
        }
        finally
        {
            foreach (NpgsqlDataSource ds in schoolDataSources.Values)
            {
                await ds.DisposeAsync().ConfigureAwait(false);
            }

            await registry.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string ResolvePostgresEnvName(Dictionary<string, string?> values) =>
        values.TryGetValue("--postgres-env", out string? envName) && !string.IsNullOrWhiteSpace(envName)
            ? envName.Trim()
            : "PENCIL2_TARGET_POSTGRES_CS";

    private static bool TryParseSchoolEnvMappings(
        List<string> rawMappings,
        Guid? tenantFilter,
        out Dictionary<Guid, string>? mappings,
        out string? error)
    {
        mappings = new Dictionary<Guid, string>();
        error = null;

        foreach (string raw in rawMappings)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "--school-postgres-env requires a non-empty mapping.";
                return false;
            }

            int eqIndex = raw.IndexOf('=');
            Guid tenantId;
            string envName;
            if (eqIndex >= 0)
            {
                string rawGuid = raw[..eqIndex].Trim();
                envName = raw[(eqIndex + 1)..].Trim();
                if (!Guid.TryParse(rawGuid, out tenantId) || tenantId == Guid.Empty)
                {
                    error = $"--school-postgres-env tenant identifier '{rawGuid}' must be a non-empty GUID (<tenant-guid>=<ENV>).";
                    return false;
                }
            }
            else
            {
                if (tenantFilter is null)
                {
                    error = "--school-postgres-env must use '<tenant-guid>=<ENV>' unless --tenant-id is specified.";
                    return false;
                }

                tenantId = tenantFilter.Value;
                envName = raw.Trim();
            }

            if (!IsValidEnvironmentVariableName(envName))
            {
                error = $"--school-postgres-env must reference an environment variable name (not a connection string) for tenant '{tenantId:D}'.";
                return false;
            }

            if (!mappings.TryAdd(tenantId, envName))
            {
                error = $"Duplicate --school-postgres-env mapping for tenant '{tenantId:D}'.";
                return false;
            }
        }

        return true;
    }

    private static bool IsValidEnvironmentVariableName(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && !value.Contains('=', StringComparison.Ordinal)
        && !value.Contains(';', StringComparison.Ordinal)
        && !value.Any(char.IsWhiteSpace);

    private static bool TryParseArgs(
        string[] args,
        out Dictionary<string, string?> values,
        out List<string> schoolEnvMappings,
        out HashSet<string> flags,
        out string? error)
    {
        values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        schoolEnvMappings = [];
        flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        error = null;

        for (int i = 0; i < args.Length; i++)
        {
            string token = args[i];
            if (string.Equals(token, "--settle", StringComparison.OrdinalIgnoreCase))
            {
                flags.Add("--settle");
                continue;
            }

            if (string.Equals(token, "--school-postgres-env", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = $"Option '{token}' requires a value.";
                    return false;
                }

                schoolEnvMappings.Add(args[++i]);
                continue;
            }

            if (token is "--postgres-env" or "--ledger" or "--public-key" or "--signing-key" or "--tenant-id")
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = $"Option '{token}' requires a value.";
                    return false;
                }

                if (values.ContainsKey(token))
                {
                    error = $"Duplicate option '{token}'.";
                    return false;
                }

                values[token] = args[++i];
                continue;
            }

            error = $"Unknown option '{token}'.";
            return false;
        }

        return true;
    }
}
