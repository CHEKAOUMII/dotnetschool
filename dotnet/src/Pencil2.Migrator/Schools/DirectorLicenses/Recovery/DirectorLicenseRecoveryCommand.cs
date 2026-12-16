using System.Text.Json;
using Npgsql;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Recovery;

/// <summary>
/// CLI entry points for director-license recovery and signed external ledger
/// operations (ready for <c>Pencil2.Migrator/Program.cs</c> wiring):
/// <list type="bullet">
/// <item><c>director-verify-restore</c>: verifies a restored PostgreSQL registry against the signed external ledger (<see cref="DirectorLicensePostgresRestoreVerifier"/>).</item>
/// <item><c>director-export-ledger</c>: exports cutoffs and proven purges from a registry into the OpenSSL-compatible signed JSONL ledger.</item>
/// </list>
/// </summary>
public static class DirectorLicenseRecoveryCommand
{
    public const string CommandVerifyRestore = "director-verify-restore";
    public const string CommandExportLedger = "director-export-ledger";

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

        if (!TryParseArgs(args, out Dictionary<string, string?> values, out HashSet<string> flags, out string? error))
        {
            await stderr.WriteLineAsync($"Error: {error}").ConfigureAwait(false);
            return 2;
        }

        string postgresEnv = values.TryGetValue("--postgres-env", out string? envName) && !string.IsNullOrWhiteSpace(envName)
            ? envName!
            : "PENCIL2_TARGET_POSTGRES_CS";
        string? postgresCs = envReader(postgresEnv);
        if (string.IsNullOrWhiteSpace(postgresCs))
        {
            await stderr.WriteLineAsync($"Error: environment variable '{postgresEnv}' is empty.").ConfigureAwait(false);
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

        string normalized = command.Trim().ToLowerInvariant();
        if (normalized == CommandExportLedger)
        {
            if (!values.TryGetValue("--signing-key", out string? signingKeyPath) || string.IsNullOrWhiteSpace(signingKeyPath))
            {
                await stderr.WriteLineAsync("Error: --signing-key <pem-path> is required for export.").ConfigureAwait(false);
                return 2;
            }

            await using NpgsqlDataSource registry = SchoolConnections.CreateDataSource(postgresCs);
            DirectorLicenseExternalLedger ledger = await DirectorLicensePostgresRestoreVerifier
                .SyncFromRegistryAsync(registry, ledgerPath!, signingKeyPath!, publicKeyPath!, ct: ct)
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

        if (normalized == CommandVerifyRestore)
        {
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

            bool settle = flags.Contains("--settle");
            await using NpgsqlDataSource registry = SchoolConnections.CreateDataSource(postgresCs);
            DirectorLicensePostgresRestoreReport report = settle
                ? await DirectorLicensePostgresRestoreVerifier.SettleRevocationsAndVerifyAsync(
                    registry, ledgerPath!, publicKeyPath!, tenantFilter, ct: ct).ConfigureAwait(false)
                : await DirectorLicensePostgresRestoreVerifier.VerifyAsync(
                    registry, ledgerPath!, publicKeyPath!, tenantFilter, ct: ct).ConfigureAwait(false);

            await stdout.WriteLineAsync(JsonSerializer.Serialize(report, JsonOptions)).ConfigureAwait(false);
            return report.AllTenantsAllowed ? 0 : 1;
        }

        await stderr.WriteLineAsync($"Unknown recovery command '{command}'.").ConfigureAwait(false);
        return 2;
    }

    private static bool TryParseArgs(
        string[] args,
        out Dictionary<string, string?> values,
        out HashSet<string> flags,
        out string? error)
    {
        values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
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

            if (token is "--postgres-env" or "--ledger" or "--public-key" or "--signing-key" or "--tenant-id")
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = $"Option '{token}' requires a value.";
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
