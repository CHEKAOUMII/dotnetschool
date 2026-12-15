using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Pencil2.Application.SettingsMin;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// School work travels between two router-verified databases only. Identity, office bindings,
/// audit history, server state, upload staging and temporary documents stay in their own tenant.
/// </summary>
internal static partial class SchoolWorkDataset
{
    internal const string Scope = "SchoolWork";

    // Include completed import provenance and permanent document records. Never discover
    // business tables by wildcard: installing a new table must not opt its contents into export.
    private static readonly string[] Tables = """
        absences absence_days class_session_status correspondence school_holidays school_years
        class_council_decisions exam_paper_receipts exam_paper_receipt_events grade_import_batches
        grade_import_changes grades settings import_batches calculation_issuances subject_coefficients
        cycles cycle_profiles cycle_profile_assignments education_levels education_subjects exam_count_rules
        fet_section_mappings level_aliases rule_change_log stage_rule_sets sections section_aliases
        stream_master subject_aliases subject_weight_rules teacher_aliases teacher_teaching_assignments
        unresolved_reference student_orientation student_profile_data student_risk_snapshot work_certificates
        school_file_letters students student_files student_movements student_massar_transfers
        compensation_tracking inspectors staff_attendance support_sessions system_tags teachers
        teacher_cycle_affiliations teacher_service_history teacher_profile_details teacher_qualifications
        timetable_data rule_cycle_policies
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static readonly string[] Settings =
    [
        AllowedSettingsKeys.CurrentSchoolYear, AllowedSettingsKeys.SchoolYear, AllowedSettingsKeys.Levels,
        AllowedSettingsKeys.LevelsMapping, AllowedSettingsKeys.LevelAgePolicies, AllowedSettingsKeys.SchoolInfo,
    ];

    private sealed record Key(string Table, string[] Fields, string[] Target);
    private sealed class Relation(string name)
    {
        internal string Name { get; } = name;
        internal List<Key> Keys { get; } = [];
        internal List<Key> References { get; } = [];
        internal List<string> IdentityFields { get; } = [];
    }

    private sealed record Row(TrialDatasetEntryMeta Entry, string? Json);
    private sealed record Snapshot(TrialDatasetSnapshot Metadata, long User, List<Relation> Order,
        Dictionary<string, List<Row>> Rows);

    internal static async Task<TrialDatasetSnapshot> DescribeAsync(TrialDatasetLocation location, CancellationToken ct)
    {
        try
        {
            await using var db = await location.DataSource!.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct).ConfigureAwait(false);
            var snapshot = await ReadAsync(location, db, tx, includeContent: false, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return snapshot.Metadata;
        }
        catch (NpgsqlException ex)
        {
            throw new TrialDatasetUnavailableException("School data unavailable.", ex);
        }
    }

    // An ID collision cannot cause a child to attach to a different person. Mark descendants
    // as conflicts as well, so the director sees exactly what will remain in the trial.
    internal static void CheckDependencies(IReadOnlyList<TrialDatasetEntryMeta> source,
        IReadOnlyList<TrialDatasetEntryMeta> destination, List<TrialDatasetEntryMeta> inserts,
        List<TrialMergeConflict> conflicts)
    {
        if (!source.Any(x => x.Scope == Scope))
        {
            return;
        }

        var occupied = destination.SelectMany(x => x.Keys).ToHashSet(StringComparer.Ordinal);
        var blocked = conflicts.Where(x => x.Scope == Scope).Select(x => x.NaturalKey).ToHashSet(StringComparer.Ordinal);
        var pending = new Queue<TrialDatasetEntryMeta>(source.Where(x => blocked.Contains(x.NaturalKey)));
        // An identical intermediate row may still refer to a different ancestor in the
        // destination. Walk through it, but count only new rows as additional conflicts.
        var candidates = inserts.Select(x => x.NaturalKey).ToHashSet(StringComparer.Ordinal);
        var children = source.Where(x => x.Scope == Scope).SelectMany(item => item.References.Select(key => (key, item)))
            .ToLookup(pair => pair.key, pair => pair.item, StringComparer.Ordinal);
        void Block(TrialDatasetEntryMeta entry, string reason)
        {
            if (blocked.Add(entry.NaturalKey))
            {
                if (candidates.Contains(entry.NaturalKey))
                {
                    conflicts.Add(new TrialMergeConflict(Scope, entry.NaturalKey, reason, entry.PayloadHash, null));
                }
                pending.Enqueue(entry);
            }
        }

        foreach (var entry in inserts.Where(x => x.Keys.Any(occupied.Contains)))
        {
            Block(entry, "DuplicateBusinessKey");
        }

        while (pending.TryDequeue(out var parent))
        {
            foreach (var child in parent.Keys.SelectMany(key => children[key]))
            {
                Block(child, "ParentConflict");
            }
        }

        inserts.RemoveAll(x => blocked.Contains(x.NaturalKey));
    }

    private static async Task<Snapshot> ReadAsync(TrialDatasetLocation location, NpgsqlConnection db,
        NpgsqlTransaction tx, bool includeContent, CancellationToken ct)
    {
        await using var actor = new NpgsqlCommand("""
            SELECT id FROM public.users WHERE director_account_id=@director AND role='directeur'
              AND is_personally_managed_director AND NOT disabled
            """, db, tx);
        actor.Parameters.AddWithValue("director", location.SchoolDirector!.Value);
        long user;
        await using (var reader = await actor.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new TrialDatasetUnavailableException("Director not linked.");
            }

            user = reader.GetInt64(0);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new TrialDatasetUnavailableException("Ambiguous director link.");
            }
        }

        var order = await ReadSchemaAsync(db, tx, ct).ConfigureAwait(false);
        var entries = new List<TrialDatasetEntryMeta>();
        var rows = new Dictionary<string, List<Row>>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var table in order)
        {
            string filter = table.Name == "settings" ? " WHERE r.key=ANY(@settings)" : "";
            await using var query = new NpgsqlCommand($"SELECT to_jsonb(r)::text FROM public.{table.Name} AS r{filter}", db, tx);
            if (filter.Length != 0)
            {
                query.Parameters.AddWithValue("settings", Settings);
            }

            List<Row> group = [];
            rows.Add(table.Name, group);
            await using var reader = await query.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                string json = reader.GetString(0);
                bytes += Encoding.UTF8.GetByteCount(json);
                if (entries.Count >= 500_000 || bytes > 256L * 1024 * 1024)
                {
                    throw new TrialDatasetUnavailableException("School snapshot limit reached.");
                }

                using var document = JsonDocument.Parse(json);
                var value = document.RootElement;
                string[] keys = KeyHashes(value, table.Keys);
                string naturalKey = table.Name + "/" + keys[0];
                var entry = new TrialDatasetEntryMeta(Scope, naturalKey, Hash(json), 1)
                {
                    Keys = keys,
                    References = KeyHashes(value, table.References),
                };
                entries.Add(entry);
                if (includeContent)
                {
                    group.Add(new Row(entry, json));
                }
            }
        }

        return new Snapshot(new TrialDatasetSnapshot(location.LocationId, 0, entries), user, order, rows);
    }

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string[] KeyHashes(JsonElement row, List<Key> keys)
    {
        var hashes = new List<string>(keys.Count);
        foreach (var key in keys)
        {
            var token = new StringBuilder(key.Table);
            bool complete = true;
            for (int i = 0; i < key.Fields.Length; i++)
            {
                var field = row.GetProperty(key.Fields[i]);
                if (field.ValueKind == JsonValueKind.Null)
                {
                    complete = false;
                    break;
                }

                token.Append('\0').Append(key.Target[i]).Append('=').Append(field.GetRawText());
            }

            if (complete)
            {
                hashes.Add(Hash(token.ToString()));
            }
        }

        return hashes.ToArray();
    }

    private static async Task<List<Relation>> ReadSchemaAsync(NpgsqlConnection db, NpgsqlTransaction tx,
        CancellationToken ct)
    {
        // Use PostgreSQL's own composite key order. Ignore expression/partial indexes here;
        // PostgreSQL still checks them during the atomic insert, with no overwrite on failure.
        await using var query = new NpgsqlCommand("""
            WITH rel AS (SELECT oid,relname FROM pg_class
                WHERE relnamespace='public'::regnamespace AND relkind='r' AND relname::text=ANY(@names))
            SELECT r.relname, CASE WHEN i.indisprimary THEN 0 ELSE 1 END, r.relname,
                ARRAY(SELECT a.attname::text FROM unnest(i.indkey) WITH ORDINALITY k(n,ord)
                  JOIN pg_attribute a ON a.attrelid=r.oid AND a.attnum=k.n
                  WHERE k.ord<=i.indnkeyatts ORDER BY k.ord), NULL::text[]
              FROM rel r JOIN pg_index i ON i.indrelid=r.oid
              WHERE i.indisunique AND i.indisvalid AND i.indpred IS NULL AND i.indexprs IS NULL
            UNION ALL
            SELECT r.relname, 2, p.relname,
              ARRAY(SELECT a.attname::text FROM unnest(c.conkey) WITH ORDINALITY k(n,ord)
                JOIN pg_attribute a ON a.attrelid=r.oid AND a.attnum=k.n ORDER BY k.ord),
              ARRAY(SELECT a.attname::text FROM unnest(c.confkey) WITH ORDINALITY k(n,ord)
                JOIN pg_attribute a ON a.attrelid=p.oid AND a.attnum=k.n ORDER BY k.ord)
              FROM rel r JOIN pg_constraint c ON c.conrelid=r.oid AND c.contype='f'
              JOIN rel p ON p.oid=c.confrelid
            UNION ALL
            SELECT r.relname, 3, r.relname, ARRAY[a.attname::text], NULL::text[]
              FROM rel r JOIN pg_attribute a ON a.attrelid=r.oid
              WHERE a.attnum>0 AND NOT a.attisdropped AND
                pg_get_serial_sequence('public.'||quote_ident(r.relname),a.attname) IS NOT NULL
            ORDER BY 1,2,3,4
            """, db, tx);
        query.Parameters.AddWithValue("names", Tables);
        var tables = new Dictionary<string, Relation>(StringComparer.Ordinal);
        await using var reader = await query.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            string name = reader.GetString(0);
            int type = reader.GetInt32(1);
            if (type == 0)
            {
                tables.Add(name, new Relation(name));
            }

            if (!tables.TryGetValue(name, out var table))
            {
                throw new TrialDatasetUnavailableException("No primary key.");
            }

            string[] fields = reader.GetFieldValue<string[]>(3);
            if (type == 3)
            {
                table.IdentityFields.Add(fields[0]);
            }
            else if (type == 2)
            {
                table.References.Add(new Key(reader.GetString(2), fields, reader.GetFieldValue<string[]>(4)));
            }
            else
            {
                table.Keys.Add(new Key(name, fields, fields));
            }
        }

        var order = new List<Relation>();
        while (tables.Count != 0)
        {
            var next = tables.Values.FirstOrDefault(t => t.References.All(k => k.Table == t.Name || !tables.ContainsKey(k.Table)));
            if (next is null)
            {
                throw new TrialDatasetUnavailableException("Cyclic table dependencies.");
            }

            order.Add(next);
            tables.Remove(next.Name);
        }

        return order.Count == Tables.Length ? order : throw new TrialDatasetUnavailableException("Incomplete school schema.");
    }
}
