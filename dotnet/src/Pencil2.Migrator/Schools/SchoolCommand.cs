using System.Text.Json;
using Npgsql;

namespace Pencil2.Migrator.Schools;

internal static class SchoolCommand
{
    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        CancellationToken ct = default)
    {
        if (args is not [var action, "--manifest", var path]
            || action is not ("plan" or "provision" or "resume" or "verify" or "suspend" or "reactivate" or "reissue" or "fleet-plan"))
        {
            await error.WriteLineAsync("SCHOOL_INVALID_COMMAND").ConfigureAwait(false);
            return 2;
        }

        SchoolManifest request;
        SchoolManifest[] targets;
        try
        {
            if (new FileInfo(path).Length > 32768) { throw new InvalidDataException(); }
            string json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            if (action == "fleet-plan")
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Array) { throw new InvalidDataException(); }
                targets = document.RootElement.EnumerateArray().Select(item => SchoolManifest.Parse(item.GetRawText())).ToArray();
                if (targets.Length == 0) { throw new InvalidDataException(); }
                request = targets[0];
            }
            else
            {
                request = SchoolManifest.Parse(json);
                targets = [request];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or JsonException or InvalidDataException or NotSupportedException)
        {
            await error.WriteLineAsync("SCHOOL_INVALID_MANIFEST").ConfigureAwait(false);
            return 2;
        }

        if (action == "plan")
        {
            // No environment lookup, directory creation, migration or database access.
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                request.TenantId, request.OperationId, request.Code, request.Kind, request.DatabaseName,
                request.RuntimeRole, request.OwnerRole, request.Year, dryRun = true,
                steps = Registry.SchoolProvisioningSteps.Ordered.Select(step => step.ToString()),
            })).ConfigureAwait(false);
            return 0;
        }

        try
        {
            SchoolEnvironment settings = SchoolEnvironment.Read();
            if (action == "fleet-plan")
            {
                var report = await Fleet.SchoolFleetOperator.PlanAsync(settings, targets, ct).ConfigureAwait(false);
                await output.WriteLineAsync(JsonSerializer.Serialize(report)).ConfigureAwait(false);
                return report.Succeeded ? 0 : 1;
            }
            string outcome = await SchoolOperator.ExecuteAsync(action, request, settings, ct)
                .ConfigureAwait(false);
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                request.TenantId, request.OperationId, action, outcome,
            })).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Driver and IO exception messages can contain the original credentials.
            string code = ex switch
            {
                PostgresException pg => "PG_" + pg.SqlState,
                NpgsqlException => "DATABASE_UNAVAILABLE",
                IOException => "STORAGE_UNAVAILABLE",
                _ => "SCHOOL_OPERATION_REFUSED",
            };
            await error.WriteLineAsync(JsonSerializer.Serialize(new
            {
                request.TenantId, request.OperationId, action, code,
            })).ConfigureAwait(false);
            return 1;
        }
    }
}

internal sealed class SchoolEnvironment
{
    internal required string Registry { get; init; }
    internal required string Maintenance { get; init; }
    internal required string RuntimePassword { get; init; }
    internal required string Storage { get; init; }

    internal static SchoolEnvironment Read()
    {
        static string Require(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException();

        var registry = new NpgsqlConnectionStringBuilder(Require("PENCIL2_SCHOOL_REGISTRY")) { Pooling = false };
        var admin = new NpgsqlConnectionStringBuilder(Require("PENCIL2_SCHOOL_MAINTENANCE")) { Pooling = false };
        string storage = Require("PENCIL2_SCHOOL_STORAGE");
        string password = Require("PENCIL2_SCHOOL_RUNTIME_PASSWORD");
        if (Require("PENCIL2_SCHOOL_MODE") != "Synthetic" ||
            admin.Host != "127.0.0.1" || registry.Host != admin.Host || admin.Port != registry.Port ||
            admin.Database != "postgres" || registry.Database?.StartsWith("p2_test_registry_", StringComparison.Ordinal) != true ||
            !Path.IsPathFullyQualified(storage) || !Directory.Exists(storage) || password.Length < 24)
        {
            throw new InvalidOperationException();
        }

        return new SchoolEnvironment
        {
            Registry = registry.ConnectionString, Maintenance = admin.ConnectionString,
            RuntimePassword = password, Storage = storage,
        };
    }
}
