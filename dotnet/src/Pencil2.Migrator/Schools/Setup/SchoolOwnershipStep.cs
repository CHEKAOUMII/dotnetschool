using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Setup;

/// <summary>
/// Writes and reads the fixed tenant identity of one school database:
/// the singleton row <c>school_identity.identity.tenant_id</c> created by
/// PostgreSQL migration <c>0008_SchoolIdentity</c>. The row is immutable
/// once written (database triggers refuse UPDATE/DELETE/TRUNCATE), so this
/// component only ever inserts it when absent and refuses — without any
/// repair attempt — when it belongs to another tenant. The cross-check
/// against the registry destination happens here: the physical database of
/// the connection must equal the planned name before the row is touched,
/// and step 7 re-verifies the same facts with the runtime role.
/// </summary>
public static class SchoolTenantIdentity
{
    // Transaction-scoped advisory lock serializing concurrent provisioning
    // resumes for the identity row. Distinct from the registry lock pair
    // (134546, 3001) in Pencil2.Infrastructure.PostgreSql.Registry.
    private const int AdvisoryLockClassId = 20261214;
    private const int IdentityLockObjectId = 4004;
    private const int ConfigStateLockObjectId = 4005;

    /// <summary>
    /// Opens the provisioning connection and ensures the tenant identity.
    /// Prefer the connection overload inside a caller-owned flow.
    /// </summary>
    public static async Task<SchoolTenantIdentityResult> EnsureAsync(
        string provisioningConnectionString,
        Guid tenantId,
        string? expectedDatabaseName,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provisioningConnectionString);
        string normalized = PostgresConnectionStringHelper.BuildConnectionString(provisioningConnectionString);
        await using NpgsqlConnection connection = SchoolConnections.Create(normalized);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return await EnsureAsync(connection, tenantId, expectedDatabaseName, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ensures the singleton tenant row on an already-open provisioning
    /// connection, inside one transaction guarded by an advisory lock so
    /// two parallel resumes cannot race the insert. A foreign identity is
    /// reported as <see cref="SchoolTenantIdentityOutcome.Conflict"/> and
    /// the transaction rolls back; the stored row is never modified.
    /// </summary>
    public static async Task<SchoolTenantIdentityResult> EnsureAsync(
        NpgsqlConnection connection,
        Guid tenantId,
        string? expectedDatabaseName,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        if (connection.State != System.Data.ConnectionState.Open)
        {
            throw new InvalidOperationException("SchoolTenantIdentity requires an open provisioning connection.");
        }

        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct)
            .ConfigureAwait(false);
        try
        {
            await using NpgsqlCommand lockCommand = new(
                "SELECT pg_advisory_xact_lock(@class_id, @object_id);",
                connection,
                transaction);
            lockCommand.Parameters.Add(new NpgsqlParameter("class_id", NpgsqlDbType.Integer) { Value = AdvisoryLockClassId });
            lockCommand.Parameters.Add(new NpgsqlParameter("object_id", NpgsqlDbType.Integer) { Value = IdentityLockObjectId });
            await lockCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            string? actualDatabase = await ScalarStringAsync(
                connection, transaction,
                "SELECT current_database();", ct).ConfigureAwait(false);

            bool identityTablePresent = await ScalarBoolAsync(
                connection, transaction,
                "SELECT to_regclass('school_identity.identity') IS NOT NULL;", ct).ConfigureAwait(false);
            if (!identityTablePresent)
            {
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
                return new SchoolTenantIdentityResult(
                    Succeeded: false,
                    Outcome: SchoolTenantIdentityOutcome.IdentityTableMissing,
                    Detail: $"{SchoolSetupErrorCodes.IdentityTableMissing}: school_identity.identity does not exist; run the schema step (3) first.",
                    ErrorCode: SchoolSetupErrorCodes.IdentityTableMissing);
            }

            List<Guid> existing = await ReadIdentityIdsAsync(connection, transaction, ct).ConfigureAwait(false);
            SchoolOwnershipRules.Decision decision = SchoolOwnershipRules.Decide(
                actualDatabase,
                expectedDatabaseName,
                existing,
                tenantId);
            switch (decision)
            {
                case SchoolOwnershipRules.Decision.DatabaseMismatch:
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    return new SchoolTenantIdentityResult(
                        Succeeded: false,
                        Outcome: SchoolTenantIdentityOutcome.DatabaseMismatch,
                        Detail: $"{SchoolSetupErrorCodes.DatabaseMismatch}: The provisioning connection did not land on the planned database; refusing to write a tenant identity.",
                        ErrorCode: SchoolSetupErrorCodes.DatabaseMismatch);
                case SchoolOwnershipRules.Decision.Conflict:
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    return new SchoolTenantIdentityResult(
                        Succeeded: false,
                        Outcome: SchoolTenantIdentityOutcome.Conflict,
                        Detail: $"{SchoolSetupErrorCodes.OwnershipConflict}: The database already carries a different tenant identity; refusing to overwrite it. Quarantine this destination for operator review.",
                        ErrorCode: SchoolSetupErrorCodes.OwnershipConflict);
                case SchoolOwnershipRules.Decision.AlreadyPresent:
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return new SchoolTenantIdentityResult(
                        Succeeded: true,
                        Outcome: SchoolTenantIdentityOutcome.AlreadyPresent,
                        Detail: "The database already carries the planned tenant identity (resume).",
                        ErrorCode: null);
            }

            await using NpgsqlCommand insert = new(
                "INSERT INTO school_identity.identity (tenant_id) VALUES (@tenant_id);",
                connection,
                transaction);
            insert.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new SchoolTenantIdentityResult(
                Succeeded: true,
                Outcome: SchoolTenantIdentityOutcome.Inserted,
                Detail: "Tenant identity written to the school database.",
                ErrorCode: null);
        }
        catch (PostgresException pg) when (pg.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // A concurrent resume won the insert between the read and the
            // write (the advisory lock should prevent this; the unique
            // singleton index is the backstop). Re-read outside the aborted
            // transaction and report the stored owner honestly.
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The transaction is already aborted; the re-read below decides.
            }

            List<Guid> afterRace = await ReadIdentityIdsAsync(connection, transaction: null, ct).ConfigureAwait(false);
            SchoolOwnershipRules.Decision decision = SchoolOwnershipRules.Decide(
                actualDatabaseName: null,
                expectedDatabaseName: null,
                afterRace,
                tenantId);
            return decision == SchoolOwnershipRules.Decision.AlreadyPresent
                ? new SchoolTenantIdentityResult(
                    Succeeded: true,
                    Outcome: SchoolTenantIdentityOutcome.AlreadyPresent,
                    Detail: "A concurrent provisioning resume wrote the same tenant identity.",
                    ErrorCode: null)
                : new SchoolTenantIdentityResult(
                    Succeeded: false,
                    Outcome: SchoolTenantIdentityOutcome.Conflict,
                    Detail: $"{SchoolSetupErrorCodes.OwnershipConflict}: A concurrent write stored a different tenant identity; refusing to overwrite it.",
                    ErrorCode: SchoolSetupErrorCodes.OwnershipConflict);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Abandoned with the transaction; cancellation must surface.
            }

            throw;
        }
        catch (PostgresException pg)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The connection is unusable for further commands; report below.
            }

            bool missingTable = pg.SqlState == PostgresErrorCodes.UndefinedTable;
            return new SchoolTenantIdentityResult(
                Succeeded: false,
                Outcome: missingTable ? SchoolTenantIdentityOutcome.IdentityTableMissing : SchoolTenantIdentityOutcome.Failed,
                Detail: string.Create(
                    CultureInfo.InvariantCulture,
                    $"{(missingTable ? SchoolSetupErrorCodes.IdentityTableMissing : SchoolSetupErrorCodes.DatabaseFailed)}: PostgreSQL error {pg.SqlState} while fixing the tenant identity."),
                ErrorCode: missingTable ? SchoolSetupErrorCodes.IdentityTableMissing : SchoolSetupErrorCodes.DatabaseFailed);
        }
        catch (NpgsqlException npg)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The connection is unusable for further commands; report below.
            }

            return new SchoolTenantIdentityResult(
                Succeeded: false,
                Outcome: SchoolTenantIdentityOutcome.Failed,
                Detail: string.Create(
                    CultureInfo.InvariantCulture,
                    $"{SchoolSetupErrorCodes.ConnectionFailed}: PostgreSQL connection or execution failure ({npg.SqlState ?? "unknown"}) while fixing the tenant identity."),
                ErrorCode: SchoolSetupErrorCodes.ConnectionFailed);
        }
    }

    /// <summary>
    /// Reads the tenant ids stored in the identity table (0, 1, or more rows
    /// for conflict reporting). The table must exist. Runs on the caller's
    /// open connection and transaction when one is supplied.
    /// </summary>
    public static async Task<List<Guid>> ReadIdentityIdsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using NpgsqlCommand command = new(
            "SELECT tenant_id FROM school_identity.identity LIMIT 2;",
            connection,
            transaction);
        List<Guid> ids = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    /// <summary>Opens the provisioning connection and ensures the config-version singleton row.</summary>
    public static async Task<SchoolConfigStateResult> EnsureConfigStateAsync(
        string provisioningConnectionString,
        TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provisioningConnectionString);
        string normalized = PostgresConnectionStringHelper.BuildConnectionString(provisioningConnectionString);
        await using NpgsqlConnection connection = SchoolConnections.Create(normalized);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return await EnsureConfigStateAsync(connection, clock, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ensures the operational singleton row <c>server_config_state</c>
    /// (id 1, version 1) exactly once, inside an advisory-locked
    /// transaction. An existing row — at any version — is preserved and
    /// reported, never reset (wave-1 decision: the row is initialized at
    /// provisioning; the runtime version service owns later bumps).
    /// </summary>
    public static async Task<SchoolConfigStateResult> EnsureConfigStateAsync(
        NpgsqlConnection connection,
        TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != System.Data.ConnectionState.Open)
        {
            throw new InvalidOperationException("SchoolTenantIdentity requires an open provisioning connection.");
        }

        clock ??= TimeProvider.System;
        string updatedAtUtc = clock.GetUtcNow()
            .ToUniversalTime()
            .ToString("O", CultureInfo.InvariantCulture);

        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(ct)
            .ConfigureAwait(false);
        try
        {
            await using NpgsqlCommand lockCommand = new(
                "SELECT pg_advisory_xact_lock(@class_id, @object_id);",
                connection,
                transaction);
            lockCommand.Parameters.Add(new NpgsqlParameter("class_id", NpgsqlDbType.Integer) { Value = AdvisoryLockClassId });
            lockCommand.Parameters.Add(new NpgsqlParameter("object_id", NpgsqlDbType.Integer) { Value = ConfigStateLockObjectId });
            await lockCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            await using NpgsqlCommand insert = new(
                """
                INSERT INTO server_config_state (id, version, updated_at_utc)
                VALUES (1, 1, @updated_at_utc)
                ON CONFLICT (id) DO NOTHING;
                """,
                connection,
                transaction);
            insert.Parameters.Add(new NpgsqlParameter("updated_at_utc", NpgsqlDbType.Text) { Value = updatedAtUtc });
            int inserted = await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            long version;
            await using (NpgsqlCommand select = new(
                "SELECT version FROM server_config_state WHERE id = 1;",
                connection,
                transaction))
            {
                object? value = await select.ExecuteScalarAsync(ct).ConfigureAwait(false);
                version = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new SchoolConfigStateResult(
                Succeeded: true,
                Inserted: inserted == 1,
                Version: version,
                Detail: inserted == 1
                    ? "Config version singleton initialized at version 1."
                    : "Config version singleton already present; version preserved.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Abandoned with the transaction; cancellation must surface.
            }

            throw;
        }
        catch (PostgresException pg)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The connection is unusable for further commands; report below.
            }

            return new SchoolConfigStateResult(
                Succeeded: false,
                Inserted: false,
                Version: 0,
                Detail: string.Create(
                    CultureInfo.InvariantCulture,
                    $"{SchoolSetupErrorCodes.DatabaseFailed}: PostgreSQL error {pg.SqlState} while initializing server_config_state."));
        }
        catch (NpgsqlException npg)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The connection is unusable for further commands; report below.
            }

            return new SchoolConfigStateResult(
                Succeeded: false,
                Inserted: false,
                Version: 0,
                Detail: string.Create(
                    CultureInfo.InvariantCulture,
                    $"{SchoolSetupErrorCodes.ConnectionFailed}: PostgreSQL connection or execution failure ({npg.SqlState ?? "unknown"}) while initializing server_config_state."));
        }
    }

    private static async Task<string?> ScalarStringAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(sql, connection, transaction);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value as string;
    }

    private static async Task<bool> ScalarBoolAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(sql, connection, transaction);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is true;
    }
}

/// <summary>
/// Step 4 — fix ownership (spec §3.2 row 4): write the tenant identity
/// inside the school database, invoke the injected grant applier (owned by
/// the grants component — this step never issues GRANTs itself), and create
/// the tenant file roots under the operator storage root. Retry contract:
/// the identity insert is insert-once, directories are created
/// idempotently, and the grant applier is expected to be idempotent; a
/// foreign identity stops the step before any directory or grant work for
/// the planned tenant is claimed as success.
/// </summary>
public static class SchoolOwnershipStep
{
    /// <summary>Runs step 4 for <paramref name="plan"/> on its provisioning connection.</summary>
    public static async Task<SchoolOwnershipStepResult> FixAsync(
        SchoolSetupPlan plan,
        ISchoolGrantApplier? grantApplier,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        List<string> errors = [];
        List<string> warnings = [];

        List<string> planErrors = [.. plan.Validate()];
        if (planErrors.Count > 0)
        {
            errors.AddRange(planErrors.Select(static error => $"{SchoolSetupErrorCodes.PlanInvalid}: {error}"));
            return new SchoolOwnershipStepResult(
                Succeeded: false,
                Identity: new SchoolTenantIdentityResult(
                    Succeeded: false,
                    Outcome: SchoolTenantIdentityOutcome.Failed,
                    Detail: errors[0],
                    ErrorCode: SchoolSetupErrorCodes.PlanInvalid),
                DirectoriesEnsured: [],
                GrantsSupplied: grantApplier is not null,
                GrantsSucceeded: false,
                Errors: errors,
                Warnings: warnings);
        }

        SchoolTenantIdentityResult identity;
        try
        {
            identity = await SchoolTenantIdentity
                .EnsureAsync(plan.ProvisioningConnectionString, plan.TenantId, plan.ExpectedDatabaseName, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException or InvalidOperationException or TimeoutException)
        {
            identity = new SchoolTenantIdentityResult(
                Succeeded: false,
                Outcome: SchoolTenantIdentityOutcome.Failed,
                Detail: $"{SchoolSetupErrorCodes.ConnectionFailed}: {ex.GetType().Name} while opening the provisioning connection.",
                ErrorCode: SchoolSetupErrorCodes.ConnectionFailed);
        }

        if (!identity.Succeeded)
        {
            errors.Add(identity.Detail ?? $"{SchoolSetupErrorCodes.DatabaseFailed}: Tenant identity was not fixed.");
            return new SchoolOwnershipStepResult(
                Succeeded: false,
                Identity: identity,
                DirectoriesEnsured: [],
                GrantsSupplied: grantApplier is not null,
                GrantsSucceeded: false,
                Errors: errors,
                Warnings: warnings);
        }

        IReadOnlyList<string> directories;
        try
        {
            directories = new SchoolFileLayout(plan.StorageRoot).EnsureTenantDirectories(plan.TenantId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            errors.Add($"{SchoolSetupErrorCodes.DatabaseFailed}: Tenant file directories could not be created ({ex.GetType().Name}).");
            return new SchoolOwnershipStepResult(
                Succeeded: false,
                Identity: identity,
                DirectoriesEnsured: [],
                GrantsSupplied: grantApplier is not null,
                GrantsSucceeded: false,
                Errors: errors,
                Warnings: warnings);
        }

        bool grantsSupplied = grantApplier is not null;
        bool grantsSucceeded = false;
        if (grantApplier is not null)
        {
            SchoolGrantResult grants = await grantApplier.ApplyAsync(plan, ct).ConfigureAwait(false);
            grantsSucceeded = grants.Succeeded && grants.Errors.Count == 0;
            if (!grantsSucceeded)
            {
                errors.AddRange(grants.Errors.Count > 0
                    ? grants.Errors
                    : [$"{SchoolSetupErrorCodes.DatabaseFailed}: Grant applier reported failure without detail."]);
            }
        }
        else
        {
            warnings.Add("No grant applier was supplied; database grants remain the responsibility of the grants component (steps 1-2) and must be verified before activation.");
        }

        return new SchoolOwnershipStepResult(
            Succeeded: errors.Count == 0,
            Identity: identity,
            DirectoriesEnsured: directories,
            GrantsSupplied: grantsSupplied,
            GrantsSucceeded: grantsSucceeded,
            Errors: errors,
            Warnings: warnings);
    }
}
