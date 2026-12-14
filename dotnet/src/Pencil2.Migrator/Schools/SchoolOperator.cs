using Npgsql;
using Pencil2.Migrator.Schools.Database;
using Pencil2.Migrator.Schools.Registry;

namespace Pencil2.Migrator.Schools;

internal sealed partial class SchoolOperator(SchoolManifest school, SchoolEnvironment environment)
{
    private const string Cluster = "local-synthetic";

    private string Target => new NpgsqlConnectionStringBuilder(environment.Maintenance)
    {
        Database = school.DatabaseName, Pooling = false, Options = $"-c role={school.OwnerRole}",
    }.ConnectionString;

    private string Runtime => new NpgsqlConnectionStringBuilder(Target)
    {
        Username = school.RuntimeRole, Password = environment.RuntimePassword, Options = null,
    }.ConnectionString;

    private SchoolDatabaseProvisionRequest Resources => new(
        school.TenantId, Cluster, school.DatabaseName, school.OwnerRole, school.RuntimeRole,
        school.OperationId.ToString("N"), environment.RuntimePassword, runtimeConnectionLimit: 5);

    internal static async Task<string> ExecuteAsync(string action, SchoolManifest request, SchoolEnvironment settings,
        CancellationToken ct, Action<SchoolProvisioningStep>? checkpoint = null)
    {
        var worker = new SchoolOperator(request, settings);
        // This lock spans the commits on both sides and CREATE DATABASE, which
        // cannot run in a transaction. Use a dedicated non-pooled connection.
        await using var gate = SchoolConnections.Create(new NpgsqlConnectionStringBuilder(settings.Registry)
        {
            Pooling = false,
        }.ConnectionString);
        await gate.OpenAsync(ct).ConfigureAwait(false);
        if (gate.PostgreSqlVersion.Major != 19) { throw new InvalidOperationException(); }
        await using var take = gate.CreateCommand();
        take.CommandText = "SELECT pg_advisory_lock(hashtextextended($1, 51000))";
        take.Parameters.AddWithValue(request.TenantId.ToString("N"));
        await take.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (action == "provision")
        {
            // Protect the base migration and its extension as a single bootstrap.
            // Once installed, provisioning must not run DDL alongside reservations.
            await using var bootstrap = gate.CreateCommand();
            bootstrap.CommandText = "SELECT pg_advisory_lock(134546, 51001)";
            await bootstrap.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            bootstrap.CommandText = """
                SELECT to_regclass('registry.provisioning_steps') IS NOT NULL
                   AND to_regclass('registry.fleet_progress') IS NOT NULL
                """;
            if (await bootstrap.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true)
            {
                await SchoolRegistrySchema.MigrateAsync(gate, ct).ConfigureAwait(false);
            }
            bootstrap.CommandText = "SELECT pg_advisory_unlock(134546, 51001)";
            await bootstrap.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        return await worker.RunLockedAsync(action, gate, checkpoint, ct).ConfigureAwait(false);
    }

    private async Task CreateDatabaseAsync(CancellationToken ct)
    {
        await SchoolDatabaseProvisioner.ProvisionAsync(Resources, _ =>
            Task.FromResult<ISchoolDatabaseSqlExecutor>(new NpgsqlSchoolDatabaseSqlExecutor(environment.Maintenance)),
            ct).ConfigureAwait(false);
    }

    private async Task GrantAsync(CancellationToken ct)
    {
        await using var admin = new NpgsqlSchoolDatabaseSqlExecutor(environment.Maintenance);
        await using var target = new NpgsqlSchoolDatabaseSqlExecutor(Target);
        await SchoolDatabaseProvisioner.GrantRuntimeAccessAfterSchemaAsync(
            Resources, admin, target, Setup.SchoolReadinessVerifier.CompiledMigrationIds.Order(StringComparer.Ordinal).Last(), ct).ConfigureAwait(false);
    }

    private async Task VerifyRuntimeAsync(CancellationToken ct)
    {
        await using var admin = new NpgsqlSchoolDatabaseSqlExecutor(environment.Maintenance);
        await using var runtime = new NpgsqlSchoolDatabaseSqlExecutor(Runtime);
        var checks = await SchoolDatabaseProvisioner.VerifyRuntimeAccessAsync(
            Resources, admin, runtime, ct).ConfigureAwait(false);
        if (!checks.Passed) { throw new InvalidOperationException("Runtime role verification failed."); }
        await using var connection = SchoolConnections.Create(Runtime);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var check = connection.CreateCommand();
        check.CommandText = """
            SELECT current_database() = $1 AND current_user = $2
                AND (SELECT tenant_id FROM school_identity.identity) = $3
                AND (SELECT relowner::regrole::text FROM pg_class WHERE oid = 'public.users'::regclass) = $4
                AND NOT has_table_privilege(current_user, 'school_identity.identity', 'UPDATE')
                AND NOT has_table_privilege(current_user, 'public."__EFMigrationsHistory"', 'DELETE')
            """;
        check.Parameters.AddWithValue(school.DatabaseName);
        check.Parameters.AddWithValue(school.RuntimeRole);
        check.Parameters.AddWithValue(school.TenantId);
        check.Parameters.AddWithValue(school.OwnerRole);
        if (await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true)
        {
            throw new InvalidOperationException("Invalid school identity or runtime privileges.");
        }
    }
}
