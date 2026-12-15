using Npgsql;
using Pencil2.Migrator.Schools.Registry;

namespace Pencil2.Migrator.Schools.Fleet;

internal static class SchoolFleetOperator
{
    internal static async Task<SchoolFleetRunResult> PlanAsync(SchoolEnvironment settings,
        IReadOnlyList<SchoolManifest> manifests, CancellationToken ct)
    {
        var registry = new SchoolRegistry(settings.Registry);
        List<SchoolFleetTarget> targets = [];
        foreach (SchoolManifest manifest in manifests)
        {
            SchoolTenantSnapshot? tenant = await registry.GetTenantAsync(manifest.TenantId, ct).ConfigureAwait(false);
            if (tenant is null || tenant.TenantKind != manifest.Kind || tenant.ClusterId != "local-synthetic" ||
                tenant.DatabaseName != manifest.DatabaseName || tenant.LoginCodeNormalized != manifest.Code ||
                tenant.Status is not ("Active" or "Suspended" or "Maintenance"))
            {
                throw new InvalidOperationException("Fleet entry does not match a provisioned synthetic destination.");
            }
            var builder = new NpgsqlConnectionStringBuilder(settings.Maintenance)
            {
                Database = tenant.DatabaseName, Pooling = false,
            };
            targets.Add(new SchoolFleetTarget(tenant.TenantId, tenant.ClusterId, tenant.DatabaseName,
                builder.ConnectionString));
        }

        return await SchoolFleetMigrationRunner.RunAsync(new SchoolFleetRunOptions(
            Guid.NewGuid(), targets, SchoolFleetCompatibilityFactory.ForCurrentBuild(),
            DryRun: true, ContinueAfterFailure: true, AllowMigrationFromBelowServingRange: true), ct)
            .ConfigureAwait(false);
    }
}

// Record only stable identifiers, schema versions and codes. The optional
// diagnostic detail can originate in an external verifier and is never persisted.
internal sealed class SchoolFleetRegistryProgress(string registry) : ISchoolFleetProgressStore
{
    public async Task RecordAsync(SchoolFleetProgressEntry entry, CancellationToken ct = default)
    {
        await using var connection = SchoolConnections.Create(registry);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO registry.fleet_progress
                (run_id, tenant_id, batch_index, step, actual_head, failure_code, recorded_at_utc)
            VALUES ($1, $2, $3, $4, $5, $6, $7)
            """;
        command.Parameters.AddWithValue(entry.RunId);
        command.Parameters.AddWithValue(entry.TenantId);
        command.Parameters.AddWithValue(entry.BatchIndex);
        command.Parameters.AddWithValue(entry.Step.ToString());
        command.Parameters.AddWithValue((object?)entry.ActualHeadMigrationId ?? DBNull.Value);
        command.Parameters.AddWithValue((object?)entry.FailureCode ?? DBNull.Value);
        command.Parameters.AddWithValue(entry.RecordedAtUtc);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
