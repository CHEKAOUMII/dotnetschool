using System.Diagnostics.CodeAnalysis;

namespace Pencil2.Migrator;

/// <summary>Parsed <c>apply-schema</c> arguments. This command never accepts a source database or a truncate flag.</summary>
internal sealed record ApplySchemaArguments(string PostgresEnvironment, bool DryRun, string? ReportOut)
{
    public const string DefaultPostgresEnvironment = "PENCIL2_TARGET_POSTGRES_CS";

    public static bool TryParse(
        ReadOnlySpan<string> args,
        [NotNullWhen(true)] out ApplySchemaArguments? parsed,
        [NotNullWhen(false)] out string? error)
    {
        parsed = null;
        error = null;
        string postgresEnvironment = DefaultPostgresEnvironment;
        bool dryRun = false;
        string? reportOut = null;
        bool sawDryRun = false;
        bool sawPostgresEnvironment = false;
        bool sawReportOut = false;

        for (int i = 0; i < args.Length; i++)
        {
            string current = args[i];
            if (IsDataTransferOption(current))
            {
                error = $"apply-schema does not accept '{current}'. It does not read a source database, copy rows, or truncate.";
                return false;
            }

            if (current.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                if (sawDryRun)
                {
                    error = "Option '--dry-run' was specified more than once.";
                    return false;
                }

                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = "Flag '--dry-run' does not take a value.";
                    return false;
                }

                sawDryRun = true;
                dryRun = true;
                continue;
            }

            if (current.Equals("--postgres-env", StringComparison.OrdinalIgnoreCase))
            {
                if (sawPostgresEnvironment)
                {
                    error = "Option '--postgres-env' was specified more than once.";
                    return false;
                }

                if (!TryReadValue(args, ref i, "--postgres-env", out string? value, out error))
                {
                    return false;
                }

                if (!IsEnvironmentName(value))
                {
                    error = "--postgres-env must name an environment variable.";
                    return false;
                }

                sawPostgresEnvironment = true;
                postgresEnvironment = value;
                continue;
            }

            if (current.Equals("--report-out", StringComparison.OrdinalIgnoreCase))
            {
                if (sawReportOut)
                {
                    error = "Option '--report-out' was specified more than once.";
                    return false;
                }

                if (!TryReadValue(args, ref i, "--report-out", out string? value, out error))
                {
                    return false;
                }

                sawReportOut = true;
                reportOut = value;
                continue;
            }

            error = $"Unknown or malformed option '{current}'.";
            return false;
        }

        parsed = new ApplySchemaArguments(postgresEnvironment, dryRun, reportOut);
        return true;
    }

    private static bool IsDataTransferOption(string current) =>
        current.Equals("--sqlite", StringComparison.OrdinalIgnoreCase)
        || current.Equals("--truncate-target", StringComparison.OrdinalIgnoreCase)
        || current.Equals("--apply-migrations", StringComparison.OrdinalIgnoreCase)
        || current.Equals("--batch-size", StringComparison.OrdinalIgnoreCase)
        || current.Equals("--passphrase-env", StringComparison.OrdinalIgnoreCase)
        || current.Equals("--desktop-key-base64-env", StringComparison.OrdinalIgnoreCase)
        || current.Equals("--raw-hex-key-env", StringComparison.OrdinalIgnoreCase);

    private static bool TryReadValue(
        ReadOnlySpan<string> args,
        ref int index,
        string option,
        [NotNullWhen(true)] out string? value,
        [NotNullWhen(false)] out string? error)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            value = null;
            error = $"Option '{option}' requires a value.";
            return false;
        }

        index++;
        value = args[index];
        if (string.IsNullOrWhiteSpace(value))
        {
            error = $"Option '{option}' requires a value.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsEnvironmentName(string value)
    {
        if (value.Length == 0 || !(char.IsAsciiLetter(value[0]) || value[0] == '_'))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            char ch = value[i];
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '_')
            {
                return false;
            }
        }

        return true;
    }
}
