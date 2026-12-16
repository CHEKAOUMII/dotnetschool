using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Migrator.Schools;
using Pencil2.Migrator.Schools.DirectorLicenses.Discovery;

namespace Pencil2.Migrator;

internal static class DirectorRegistryCommand
{
    private static readonly JsonSerializerOptions ReportOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    internal static async Task<int> RunAsync(string command, string[] args)
    {
        if (args is not ["--postgres-env", var variable] || string.IsNullOrWhiteSpace(variable) ||
            variable.Contains('=') || command is not ("director-discover" or "director-apply-schema"))
        {
            return 2;
        }

        string? connectionString = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return 2;
        }

        try
        {
            if (command == "director-discover")
            {
                var report = await DirectorLicensePostgresDiscovery.DiscoverAsync(connectionString,
                    school => Environment.GetEnvironmentVariable($"PENCIL2_DISCOVERY_{school.TenantId:N}"))
                    .ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(report, ReportOptions));
                return 0;
            }

            var steps = LoadSteps();
            await using var connection = SchoolConnections.Create(connectionString);
            await connection.OpenAsync().ConfigureAwait(false);
            await RegistrySchema.MigrateAsync(connection).ConfigureAwait(false);
            await DirectorLicenseRegistrySchema.MigrateAsync(connection, steps).ConfigureAwait(false);
            Console.WriteLine($"Validated {steps.Count} director registry migrations.");
            return 0;
        }
        catch (Exception ex)
        {
            // Never echo failed connection strings, values, SQL detail or contact information.
            Console.Error.WriteLine($"{command} failed ({ex.GetType().Name}, {(ex as PostgresException)?.SqlState}).");
            return 1;
        }
    }

    internal static IReadOnlyList<DirectorLicenseFeatureMigration> LoadSteps()
    {
        const string prefix = "DirectorLicense.";
        var assembly = typeof(DirectorRegistryCommand).Assembly;
        var steps = new List<DirectorLicenseFeatureMigration>();
        foreach (string name in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
                     .Select(n => n[prefix.Length..])
                     .OrderBy(n => n switch { "00-core.sql" => 0, "17-guards.sql" => 2, _ => 1 })
                     .ThenBy(n => n, StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(prefix + name)!);
            // The first release already recorded immutable hashes for these
            // two scripts. Their idempotent replacements must be new steps,
            // including on registries upgraded in place from that release.
            string stepName = name switch
            {
                "SchoolSessions.sql" => "SchoolSessions.device-v2.sql",
                "17-guards.sql" => "17-guards.permissions-v2.sql",
                _ => name,
            };
            steps.Add(new(stepName, reader.ReadToEnd().ReplaceLineEndings("\n")));
        }

        if (steps.Count < 2 || steps[0].Name != "00-core.sql" || steps[^1].Name != "17-guards.permissions-v2.sql")
        {
            throw new InvalidOperationException("Director registry scripts are missing.");
        }

        return steps;
    }
}
