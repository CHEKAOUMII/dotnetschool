using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Executes the trusted-dataset copy independently on the trial and
/// destination databases. The source is only read; the destination writes
/// and the operation marker commit in one destination transaction, so a
/// failure preserves both datasets. The destination schema is created by
/// the lifecycle worker (see <see cref="DatasetSchemaSql"/>); a missing
/// schema fails closed as unavailable.
/// </summary>
internal sealed class NpgsqlTrialDatasetAdapter : ITrialDatasetAdapter
{
    internal const string SourceChangedFailure = "source_changed";
    internal const string DestinationChangedFailure = "destination_changed";
    internal const string OperationConflictFailure = "operation_conflict";

    internal const string DatasetSchemaSql =
        """
        create schema if not exists director_trial;
        create table if not exists director_trial.dataset_entries(
            scope text not null,
            natural_key text not null,
            payload_hash text not null,
            payload_json text not null,
            revision bigint not null default 1,
            origin_operation_id uuid null,
            primary key(scope, natural_key));
        create table if not exists director_trial.dataset_state(
            id integer primary key,
            version bigint not null);
        insert into director_trial.dataset_state(id, version)
        values(1, 0) on conflict(id) do nothing;
        create table if not exists director_trial.merge_operations(
            operation_id uuid primary key,
            plan_fingerprint text not null,
            inserted_count integer not null,
            skipped_existing_count integer not null,
            destination_version_after bigint not null,
            applied_at timestamptz not null);
        """;

    public async Task<TrialDatasetSnapshot> DescribeAsync(
        TrialDatasetLocation location, CancellationToken ct)
    {
        if (location.SchoolDirector.HasValue)
        {
            return await SchoolWorkDataset.DescribeAsync(location, ct).ConfigureAwait(false);
        }

        NpgsqlDataSource dataSource = RequireDataSource(location);
        try
        {
            await using NpgsqlConnection connection =
                await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction transaction =
                await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
                    .ConfigureAwait(false);
            IReadOnlyList<TrialDatasetRow> rows =
                await ReadEntriesAsync(connection, transaction, null, null, ct).ConfigureAwait(false);
            IReadOnlyList<TrialDatasetEntryMeta> entries = rows
                .Select(row => new TrialDatasetEntryMeta(
                    row.Scope, row.NaturalKey, row.PayloadHash, row.Revision))
                .ToArray();
            long version = await ReadStateVersionAsync(connection, transaction, ct)
                .ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new TrialDatasetSnapshot(location.LocationId, version, entries);
        }
        catch (NpgsqlException ex)
        {
            throw new TrialDatasetUnavailableException(
                "Trusted trial dataset is unavailable.", ex);
        }
    }

    public async Task<TrialMergeOperationMarkerState> ProbeOperationAsync(
        TrialDatasetLocation destination,
        Guid operationId,
        string expectedPlanFingerprint,
        CancellationToken ct)
    {
        if (destination.SchoolDirector.HasValue)
        {
            return await SchoolWorkDataset.ProbeOperationAsync(
                destination, operationId, expectedPlanFingerprint, ct).ConfigureAwait(false);
        }

        NpgsqlDataSource dataSource = RequireDataSource(destination);
        try
        {
            await using NpgsqlConnection connection =
                await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction transaction =
                await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct).ConfigureAwait(false);
            (string Fingerprint, int Inserted, int Skipped, long VersionAfter)? marker =
                await ReadMarkerAsync(connection, transaction, operationId, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            if (marker is null)
            {
                return TrialMergeOperationMarkerState.Absent;
            }

            return string.Equals(marker.Value.Fingerprint, expectedPlanFingerprint, StringComparison.Ordinal)
                ? TrialMergeOperationMarkerState.Applied
                : TrialMergeOperationMarkerState.Conflict;
        }
        catch (NpgsqlException ex)
        {
            throw new TrialDatasetUnavailableException(
                "Trusted trial destination is unavailable.", ex);
        }
    }

    public async Task<TrialMergeExecutionResult> ExecuteAsync(
        TrialDatasetLocation source,
        TrialDatasetLocation destination,
        TrialMergeExecutionPlan plan,
        CancellationToken ct)
    {
        if (source.DataSource is null || destination.DataSource is null)
        {
            return TrialMergeExecutionResult.Failed(TrialMergeCodes.DatasetUnavailable);
        }

        if (source.SchoolDirector.HasValue || destination.SchoolDirector.HasValue)
        {
            return await SchoolWorkDataset.CopyAsync(source, destination, plan, ct).ConfigureAwait(false);
        }

        try
        {
            await using (NpgsqlConnection destProbe =
                await destination.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
            await using (NpgsqlTransaction probeTx =
                await destProbe.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct).ConfigureAwait(false))
            {
                (string Fingerprint, int Inserted, int Skipped, long VersionAfter)? marker =
                    await ReadMarkerAsync(destProbe, probeTx, plan.OperationId, ct).ConfigureAwait(false);
                if (marker is not null)
                {
                    return string.Equals(marker.Value.Fingerprint, plan.PlanFingerprint, StringComparison.Ordinal)
                        ? new TrialMergeExecutionResult(
                            true, true, marker.Value.Inserted, marker.Value.Skipped,
                            marker.Value.VersionAfter, null)
                        : TrialMergeExecutionResult.Failed(OperationConflictFailure);
                }
            }

            Dictionary<(string, string), TrialDatasetRow> sourceRows =
                await ReadSourceRowsAsync(source.DataSource, plan, ct).ConfigureAwait(false);
            if (sourceRows.Count != plan.Inserts.Count
                || plan.Inserts.Any(insert =>
                    !sourceRows.TryGetValue((insert.Scope, insert.NaturalKey), out TrialDatasetRow? row)
                    || !string.Equals(row.PayloadHash, insert.ExpectedSourceHash, StringComparison.Ordinal)))
            {
                return TrialMergeExecutionResult.Failed(SourceChangedFailure);
            }

            return await ApplyToDestinationAsync(
                destination.DataSource, plan, sourceRows, ct).ConfigureAwait(false);
        }
        catch (NpgsqlException)
        {
            return TrialMergeExecutionResult.Failed(TrialMergeCodes.DatasetUnavailable);
        }
    }

    private static async Task<TrialMergeExecutionResult> ApplyToDestinationAsync(
        NpgsqlDataSource destinationDataSource,
        TrialMergeExecutionPlan plan,
        Dictionary<(string, string), TrialDatasetRow> sourceRows,
        CancellationToken ct)
    {
        await using NpgsqlConnection connection =
            await destinationDataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
                .ConfigureAwait(false);

        (string? fingerprint, int inserted, int skipped, long versionAfter)? marker =
            await ReadMarkerAsync(connection, transaction, plan.OperationId, ct).ConfigureAwait(false);
        if (marker is not null)
        {
            return string.Equals(marker.Value.fingerprint, plan.PlanFingerprint, StringComparison.Ordinal)
                ? new TrialMergeExecutionResult(
                    true, true, marker.Value.inserted, marker.Value.skipped,
                    marker.Value.versionAfter, null)
                : TrialMergeExecutionResult.Failed(OperationConflictFailure);
        }

        string[] scopes = plan.Inserts.Select(insert => insert.Scope).ToArray();
        string[] keys = plan.Inserts.Select(insert => insert.NaturalKey).ToArray();
        IReadOnlyList<TrialDatasetRow> existing =
            await ReadEntriesByKeysAsync(connection, transaction, scopes, keys, ct)
                .ConfigureAwait(false);
        Dictionary<(string, string), TrialDatasetRow> existingByKey = existing.ToDictionary(
            row => (row.Scope, row.NaturalKey));
        List<TrialDatasetRow> toInsert = [];
        int skippedExisting = 0;
        foreach (TrialDatasetInsert insert in plan.Inserts)
        {
            TrialDatasetRow sourceRow = sourceRows[(insert.Scope, insert.NaturalKey)];
            if (existingByKey.TryGetValue((insert.Scope, insert.NaturalKey), out TrialDatasetRow? current))
            {
                if (!string.Equals(current.PayloadHash, sourceRow.PayloadHash, StringComparison.Ordinal))
                {
                    return TrialMergeExecutionResult.Failed(DestinationChangedFailure);
                }

                skippedExisting++;
            }
            else
            {
                toInsert.Add(sourceRow);
            }
        }

        long currentVersion = await ReadStateVersionForUpdateAsync(connection, transaction, ct)
            .ConfigureAwait(false);
        foreach (TrialDatasetRow row in toInsert)
        {
            await using NpgsqlCommand command = new(
                """
                insert into director_trial.dataset_entries(
                    scope, natural_key, payload_hash, payload_json, revision, origin_operation_id)
                values(@scope, @natural_key, @payload_hash, @payload_json, @revision, @operation_id)
                """,
                connection,
                transaction);
            command.Parameters.AddWithValue("scope", row.Scope);
            command.Parameters.AddWithValue("natural_key", row.NaturalKey);
            command.Parameters.AddWithValue("payload_hash", row.PayloadHash);
            command.Parameters.AddWithValue("payload_json", row.PayloadJson);
            command.Parameters.AddWithValue("revision", row.Revision);
            command.Parameters.AddWithValue("operation_id", plan.OperationId);
            _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        long versionAfter = currentVersion;
        if (toInsert.Count > 0)
        {
            versionAfter = currentVersion + 1;
            await using NpgsqlCommand update = new(
                "update director_trial.dataset_state set version = @version where id = 1",
                connection,
                transaction);
            update.Parameters.AddWithValue("version", versionAfter);
            if (await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
            {
                throw new TrialDatasetUnavailableException(
                    "Destination dataset state row is missing.");
            }
        }

        await using (NpgsqlCommand markerCommand = new(
                         """
                         insert into director_trial.merge_operations(
                             operation_id, plan_fingerprint, inserted_count,
                             skipped_existing_count, destination_version_after, applied_at)
                         values(@operation_id, @plan_fingerprint, @inserted_count,
                             @skipped_existing_count, @destination_version_after, @applied_at)
                         """,
                         connection,
                         transaction))
        {
            markerCommand.Parameters.AddWithValue("operation_id", plan.OperationId);
            markerCommand.Parameters.AddWithValue("plan_fingerprint", plan.PlanFingerprint);
            markerCommand.Parameters.AddWithValue("inserted_count", toInsert.Count);
            markerCommand.Parameters.AddWithValue("skipped_existing_count", skippedExisting);
            markerCommand.Parameters.AddWithValue("destination_version_after", versionAfter);
            markerCommand.Parameters.AddWithValue("applied_at", DateTimeOffset.UtcNow);
            _ = await markerCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new TrialMergeExecutionResult(
            true, false, toInsert.Count, skippedExisting, versionAfter, null);
    }

    private static async Task<Dictionary<(string, string), TrialDatasetRow>> ReadSourceRowsAsync(
        NpgsqlDataSource sourceDataSource,
        TrialMergeExecutionPlan plan,
        CancellationToken ct)
    {
        await using NpgsqlConnection connection =
            await sourceDataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
                .ConfigureAwait(false);
        string[] scopes = plan.Inserts.Select(insert => insert.Scope).ToArray();
        string[] keys = plan.Inserts.Select(insert => insert.NaturalKey).ToArray();
        IReadOnlyList<TrialDatasetRow> rows =
            await ReadEntriesByKeysAsync(connection, transaction, scopes, keys, ct)
                .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return rows.ToDictionary(row => (row.Scope, row.NaturalKey));
    }

    private static async Task<IReadOnlyList<TrialDatasetRow>> ReadEntriesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string[]? scopes,
        string[]? keys,
        CancellationToken ct)
    {
        if (scopes is null || keys is null)
        {
            await using NpgsqlCommand command = new(
                """
                select scope, natural_key, payload_hash, payload_json, revision
                from director_trial.dataset_entries order by scope, natural_key
                """,
                connection,
                transaction);
            return await ReadRowsAsync(command, ct).ConfigureAwait(false);
        }

        return await ReadEntriesByKeysAsync(connection, transaction, scopes, keys, ct)
            .ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<TrialDatasetRow>> ReadEntriesByKeysAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string[] scopes,
        string[] keys,
        CancellationToken ct)
    {
        if (scopes.Length == 0)
        {
            return [];
        }

        await using NpgsqlCommand command = new(
            """
            select e.scope, e.natural_key, e.payload_hash, e.payload_json, e.revision
            from director_trial.dataset_entries e
            join unnest(@scopes, @keys) as wanted(scope, natural_key)
              on e.scope = wanted.scope and e.natural_key = wanted.natural_key
            """,
            connection,
            transaction);
        command.Parameters.Add(new NpgsqlParameter("scopes", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = scopes,
        });
        command.Parameters.Add(new NpgsqlParameter("keys", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = keys,
        });
        return await ReadRowsAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<List<TrialDatasetRow>> ReadRowsAsync(
        NpgsqlCommand command, CancellationToken ct)
    {
        List<TrialDatasetRow> rows = [];
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new TrialDatasetRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetFieldValue<long>(4)));
        }

        return rows;
    }

    private static async Task<long> ReadStateVersionAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            "select version from director_trial.dataset_state where id = 1",
            connection,
            transaction);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is long version
            ? version
            : throw new TrialDatasetUnavailableException("Destination dataset state row is missing.");
    }

    private static async Task<long> ReadStateVersionForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            "select version from director_trial.dataset_state where id = 1 for update",
            connection,
            transaction);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is long version
            ? version
            : throw new TrialDatasetUnavailableException("Destination dataset state row is missing.");
    }

    private static async Task<(string Fingerprint, int Inserted, int Skipped, long VersionAfter)?>
        ReadMarkerAsync(
            NpgsqlConnection connection,
            NpgsqlTransaction transaction,
            Guid operationId,
            CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            select plan_fingerprint, inserted_count, skipped_existing_count, destination_version_after
            from director_trial.merge_operations where operation_id = @operation_id
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("operation_id", operationId);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? (reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetFieldValue<long>(3))
            : null;
    }

    private static NpgsqlDataSource RequireDataSource(TrialDatasetLocation location) =>
        location.DataSource
        ?? throw new TrialDatasetUnavailableException("Dataset location is unavailable.");

    private sealed record TrialDatasetRow(
        string Scope,
        string NaturalKey,
        string PayloadHash,
        string PayloadJson,
        long Revision);
}
