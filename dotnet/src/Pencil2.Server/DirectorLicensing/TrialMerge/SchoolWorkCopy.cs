using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

internal static partial class SchoolWorkDataset
{
    internal static async Task<TrialMergeOperationMarkerState> ProbeOperationAsync(
        TrialDatasetLocation destination,
        Guid operationId,
        string expectedPlanFingerprint,
        CancellationToken ct)
    {
        if (destination.DataSource is null)
        {
            throw new TrialDatasetUnavailableException("School destination is unavailable.");
        }

        try
        {
            await using var output = await destination.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            string key = "director.merge." + operationId.ToString("N");
            await using var marker = new NpgsqlCommand("SELECT value FROM public.settings WHERE key=@key", output);
            marker.Parameters.AddWithValue("key", key);
            if (await marker.ExecuteScalarAsync(ct).ConfigureAwait(false) is string stored)
            {
                return string.Equals(stored, expectedPlanFingerprint, StringComparison.Ordinal)
                    ? TrialMergeOperationMarkerState.Applied
                    : TrialMergeOperationMarkerState.Conflict;
            }

            return TrialMergeOperationMarkerState.Absent;
        }
        catch (NpgsqlException ex)
        {
            throw new TrialDatasetUnavailableException("School destination marker probe failed.", ex);
        }
    }

    // The marker is a private settings key, excluded both from user settings writes and from
    // the copy. It commits alongside all destination rows even if the HTTP reply is lost.
    internal static async Task<TrialMergeExecutionResult> CopyAsync(TrialDatasetLocation source,
        TrialDatasetLocation destination, TrialMergeExecutionPlan plan, CancellationToken ct)
    {
        if (source.SchoolDirector is not Guid director || director == Guid.Empty ||
            destination.SchoolDirector != director || source.LocationId == destination.LocationId ||
            source.DataSource is null || destination.DataSource is null || plan.CanCommit is null)
        {
            return TrialMergeExecutionResult.Failed(TrialMergeCodes.DatasetUnavailable);
        }

        try
        {
            await using var input = await source.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var output = await destination.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var read = await input.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using var write = await output.BeginTransactionAsync(ct).ConfigureAwait(false);
            await LockAsync(input, read, writable: false, ct).ConfigureAwait(false);
            await LockAsync(output, write, writable: true, ct).ConfigureAwait(false);
            string key = "director.merge." + plan.OperationId.ToString("N");
            await using var marker = new NpgsqlCommand("SELECT value FROM public.settings WHERE key=@key", output, write);
            marker.Parameters.AddWithValue("key", key);
            if (await marker.ExecuteScalarAsync(ct).ConfigureAwait(false) is string stored)
            {
                return stored == plan.PlanFingerprint
                    ? new TrialMergeExecutionResult(true, true, plan.Inserts.Count, 0, 1, null)
                    : TrialMergeExecutionResult.Failed(NpgsqlTrialDatasetAdapter.OperationConflictFailure);
            }

            var from = await ReadAsync(source, input, read, includeContent: true, ct).ConfigureAwait(false);
            var to = await ReadAsync(destination, output, write, includeContent: false, ct).ConfigureAwait(false);
            var comparison = TrialMergeAnalysis.Analyze(from.Metadata, to.Metadata, [Scope]);
            if (comparison.SourceFingerprint != plan.SourceFingerprint)
            {
                return TrialMergeExecutionResult.Failed(NpgsqlTrialDatasetAdapter.SourceChangedFailure);
            }

            var approved = plan.Inserts.ToDictionary(x => x.NaturalKey, StringComparer.Ordinal);
            if (comparison.DestinationFingerprint != plan.DestinationFingerprint ||
                approved.Count != comparison.Plan.Inserts.Count || comparison.Plan.Inserts.Any(x =>
                    !approved.TryGetValue(x.NaturalKey, out var entry) ||
                    entry.Scope != Scope || x.PayloadHash != entry.ExpectedSourceHash))
            {
                return TrialMergeExecutionResult.Failed(NpgsqlTrialDatasetAdapter.DestinationChangedFailure);
            }

            int inserted = 0;
            foreach (var table in to.Order)
            {
                var rows = from.Rows[table.Name].Where(row => approved.ContainsKey(row.Entry.NaturalKey))
                    .Select(row => MapActor(row.Json!, from.User, to.User)).ToList();
                if (rows.Count == 0)
                {
                    continue;
                }

                // Keep self-referencing document chains together in a single statement.
                var groups = rows.Chunk(table.References.Any(k => k.Table == table.Name) ? rows.Count : 256);
                foreach (string[] batch in groups)
                {
                    await using var insert = new NpgsqlCommand($"""
                        INSERT INTO public.{table.Name} OVERRIDING SYSTEM VALUE
                        SELECT * FROM jsonb_populate_recordset(NULL::public.{table.Name}, @rows)
                        """, output, write);
                    insert.Parameters.AddWithValue("rows", NpgsqlDbType.Jsonb, "[" + string.Join(',', batch) + "]");
                    inserted += await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                foreach (string field in table.IdentityFields)
                {
                    await AdvanceSequenceAsync(output, write, table.Name, field, ct).ConfigureAwait(false);
                }
            }

            if (inserted != approved.Count)
            {
                return TrialMergeExecutionResult.Failed(NpgsqlTrialDatasetAdapter.DestinationChangedFailure);
            }

            await using var remember = new NpgsqlCommand(
                "INSERT INTO public.settings(key,value) VALUES (@key,@hash)", output, write);
            remember.Parameters.AddWithValue("key", key);
            remember.Parameters.AddWithValue("hash", plan.PlanFingerprint);
            await remember.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (!await plan.CanCommit(ct).ConfigureAwait(false))
            {
                return TrialMergeExecutionResult.Failed(NpgsqlTrialDatasetAdapter.DestinationChangedFailure);
            }

            await write.CommitAsync(ct).ConfigureAwait(false);
            return new TrialMergeExecutionResult(true, false, inserted, 0, 1, null);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UniqueViolation
            or PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.CheckViolation)
        {
            return TrialMergeExecutionResult.Failed(NpgsqlTrialDatasetAdapter.DestinationChangedFailure);
        }
        catch (NpgsqlException ex)
        {
            throw new TrialDatasetUnavailableException("School work copy failed.", ex);
        }
    }

    private static async Task LockAsync(NpgsqlConnection db, NpgsqlTransaction tx, bool writable, CancellationToken ct)
    {
        string names = string.Join(',', Tables.Append("users").Order(StringComparer.Ordinal).Select(x => "public." + x));
        string mode = writable ? "SHARE ROW EXCLUSIVE" : "SHARE";
        await using var cmd = new NpgsqlCommand($"SET LOCAL lock_timeout='4s'; LOCK TABLE {names} IN {mode} MODE", db, tx);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // Runtime credentials have USAGE on sequences, never ALTER or UPDATE. Consume missing
    // values in a bounded batch, never reset a sequence or move it backwards on replay.
    private static async Task AdvanceSequenceAsync(NpgsqlConnection db, NpgsqlTransaction tx, string table,
        string field, CancellationToken ct)
    {
        string quoted = "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        await using var cmd = new NpgsqlCommand($"""
            SELECT pg_get_serial_sequence(@table,@field),
                max({quoted})::bigint-nextval(pg_get_serial_sequence(@table,@field)::regclass)
            FROM public.{table}
            """, db, tx);
        cmd.Parameters.AddWithValue("table", "public." + table);
        cmd.Parameters.AddWithValue("field", field);
        long gap;
        string sequence;
        await using (var result = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            await result.ReadAsync(ct).ConfigureAwait(false);
            sequence = result.GetString(0);
            gap = result.GetInt64(1);
        }

        if (gap <= 0)
        {
            return;
        }

        if (gap > 2_000_000)
        {
            throw new TrialDatasetUnavailableException("Sequence requires manual reconciliation.");
        }

        await using var advance = new NpgsqlCommand(
            "SELECT max(nextval(@sequence::regclass)) FROM generate_series(1::bigint,@gap)", db, tx);
        advance.Parameters.AddWithValue("sequence", sequence);
        advance.Parameters.AddWithValue("gap", gap);
        await advance.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    private static string MapActor(string json, long sourceId, long targetId)
    {
        if (!json.Contains("user_id\"", StringComparison.Ordinal))
        {
            return json;
        }

        var row = JsonNode.Parse(json)!.AsObject();
        foreach (string field in row.Select(p => p.Key).Where(k => k.EndsWith("user_id", StringComparison.Ordinal)).ToArray())
        {
            if (row[field] is not JsonValue value)
            {
                continue;
            }

            bool text = value.GetValueKind() == JsonValueKind.String;
            if (!long.TryParse(value.ToString(), CultureInfo.InvariantCulture, out long id) || id != sourceId)
            {
                throw new TrialDatasetUnavailableException("Unmapped local actor.");
            }

            row[field] = text ? JsonValue.Create(targetId.ToString(CultureInfo.InvariantCulture)) : JsonValue.Create(targetId);
        }

        return row.ToJsonString();
    }
}
