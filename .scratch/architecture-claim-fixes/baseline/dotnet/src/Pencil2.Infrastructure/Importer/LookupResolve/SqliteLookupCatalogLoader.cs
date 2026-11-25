// Step 2b: loads the resolve-time catalog from the SOURCE (read-only) connection.
// Missing tables/columns → empty indexes (fail closed, noted in the result).
// Legacy spellings are re-keyed through C1 so resolve behavior never depends on
// legacy normalization; dangling aliases (target code unknown) are skipped + noted.
using System.Data.Common;
using System.Globalization;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

public sealed record LookupCatalogLoadResult(
    LookupCatalog Catalog,
    IReadOnlyList<string> ReviewedSubjectAliases,
    IReadOnlyList<string> Notes);

/// <summary>Shared source-row helpers (loader, migration, backfill, usage analyzer).</summary>
internal static class LookupSourceReader
{
    public static async Task<HashSet<string>> TableNamesAsync(DbConnection source, CancellationToken ct)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using DbCommand cmd = source.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    public static async Task<List<Dictionary<string, object?>>> ReadAllAsync(
        DbConnection source, string table, CancellationToken ct)
    {
        var columns = new List<string>();
        await using (DbCommand pragma = source.CreateCommand())
        {
            pragma.CommandText = $"PRAGMA table_info({Quote(table)});";
            await using DbDataReader info = await pragma.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await info.ReadAsync(ct).ConfigureAwait(false))
            {
                columns.Add(info.GetString(1));
            }
        }

        var rows = new List<Dictionary<string, object?>>();
        if (columns.Count == 0)
        {
            return rows;
        }

        await using DbCommand cmd = source.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", columns.Select(Quote))} FROM {Quote(table)} ORDER BY ROWID;";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (int i = 0; i < columns.Count; i++)
            {
                row[columns[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    public static string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public static bool HasColumn(IReadOnlyList<Dictionary<string, object?>> rows, string column) =>
        rows.Any(r => r.Keys.Any(k => string.Equals(k, column, StringComparison.OrdinalIgnoreCase)));

    public static string? CellText(IDictionary<string, object?> row, string column)
    {
        if (row.TryGetValue(column, out object? direct))
        {
            return ToText(direct);
        }

        foreach (var (key, value) in row)
        {
            if (string.Equals(key, column, StringComparison.OrdinalIgnoreCase))
            {
                return ToText(value);
            }
        }

        return null;
    }

    public static string? ToText(object? value) => value switch
    {
        null => null,
        string s => s,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    public static long? CellInt64(IDictionary<string, object?> row, string column)
    {
        string? text = CellText(row, column);
        return long.TryParse(text, CultureInfo.InvariantCulture, out long parsed) ? parsed : null;
    }
}

public static class SqliteLookupCatalogLoader
{
    /// <summary>Loads catalogs + aliases from an OPEN source connection.</summary>
    public static async Task<LookupCatalogLoadResult> LoadAsync(
        DbConnection source, LookupResolvePolicy policy, CancellationToken ct = default)
    {
        HashSet<string> tables = await LookupSourceReader.TableNamesAsync(source, ct).ConfigureAwait(false);
        LookupCatalog catalog = new();
        List<string> reviewedSubjects = [];
        List<string> notes = [];

        int cycles = await LoadCyclesAsync(source, tables, catalog, ct).ConfigureAwait(false);
        if (cycles == 0)
        {
            catalog.RegisterCycle(CycleCodes.Primary);
            catalog.RegisterCycle(CycleCodes.Collegial);
            catalog.RegisterCycle(CycleCodes.Qualifiant);
            notes.Add("no cycle master in source; fell back to the three known cycle codes");
        }

        if (tables.Contains("education_levels"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "education_levels", ct).ConfigureAwait(false))
            {
                string? level = LookupSourceReader.CellText(row, "level_code");
                string? cycle = LookupSourceReader.CellText(row, "cycle_code");
                if (string.IsNullOrWhiteSpace(level) || string.IsNullOrWhiteSpace(cycle))
                {
                    continue;
                }

                catalog.AddScopedCode(LookupKinds.Level, cycle!, level!);
                catalog.AddLabel(LookupKinds.Level, cycle!, LookupSourceReader.CellText(row, "label_ar"), level!);
                catalog.AddLabel(LookupKinds.Level, cycle!, LookupSourceReader.CellText(row, "label_fr"), level!);
            }
        }
        else
        {
            notes.Add("education_levels absent: level codes resolve to the reviewed list");
        }

        if (tables.Contains("education_subjects"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "education_subjects", ct).ConfigureAwait(false))
            {
                string? code = LookupSourceReader.CellText(row, "subject_code");
                if (string.IsNullOrWhiteSpace(code))
                {
                    continue;
                }

                catalog.AddGlobalCode(LookupKinds.Subject, code!);
                catalog.AddLabel(LookupKinds.Subject, string.Empty, LookupSourceReader.CellText(row, "label_ar"), code!);
                catalog.AddLabel(LookupKinds.Subject, string.Empty, LookupSourceReader.CellText(row, "label_fr"), code!);
                // Mirror global labels under every known cycle so the resolve-time
                // ambiguity pre-check (cycle-scoped) sees label collisions too.
                foreach (string cycle in catalog.KnownCycles)
                {
                    catalog.AddLabel(LookupKinds.Subject, cycle, LookupSourceReader.CellText(row, "label_ar"), code!);
                    catalog.AddLabel(LookupKinds.Subject, cycle, LookupSourceReader.CellText(row, "label_fr"), code!);
                }
            }
        }
        else
        {
            notes.Add("education_subjects absent: subject codes resolve to the reviewed list");
        }

        if (tables.Contains("sections"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "sections", ct).ConfigureAwait(false))
            {
                string? code = LookupSourceReader.CellText(row, "section_code");
                string? cycle = LookupSourceReader.CellText(row, "cycle_code");
                if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(cycle))
                {
                    continue;
                }

                catalog.AddScopedCode(LookupKinds.Section, cycle!, code!);
                string codeNorm = LookupNormalizer.Normalize(code);
                string?[] variants =
                [
                    LookupSourceReader.CellText(row, "raw_name"),
                    LookupSourceReader.CellText(row, "normalized_name"),
                ];
                foreach (string? variant in variants)
                {
                    string normalized = LookupNormalizer.Normalize(variant);
                    if (normalized.Length > 0 && !string.Equals(normalized, codeNorm, StringComparison.Ordinal))
                    {
                        catalog.AddAlias(LookupKinds.Section, cycle!, normalized, code!);
                    }
                }
            }
        }

        await LoadStreamsAsync(source, tables, catalog, notes, ct).ConfigureAwait(false);
        await LoadLevelAliasesAsync(source, tables, catalog, notes, ct).ConfigureAwait(false);
        await LoadSubjectAliasesAsync(source, tables, catalog, policy, reviewedSubjects, notes, ct).ConfigureAwait(false);
        await LoadTeacherAliasesAsync(source, tables, catalog, ct).ConfigureAwait(false);
        await LoadSectionAliasesAsync(source, tables, catalog, ct).ConfigureAwait(false);

        return new LookupCatalogLoadResult(catalog, reviewedSubjects, notes);
    }

    private static Task<List<Dictionary<string, object?>>> ReadAsync(
        DbConnection source, string table, CancellationToken ct) =>
        LookupSourceReader.ReadAllAsync(source, table, ct);

    private static async Task<int> LoadCyclesAsync(
        DbConnection source, HashSet<string> tables, LookupCatalog catalog, CancellationToken ct)
    {
        int count = 0;
        if (tables.Contains("institution_cycles"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "institution_cycles", ct).ConfigureAwait(false))
            {
                string? code = LookupSourceReader.CellText(row, "cycle_code") ?? LookupSourceReader.CellText(row, "code");
                if (!string.IsNullOrWhiteSpace(code))
                {
                    catalog.RegisterCycle(code!);
                    count++;
                }
            }
        }

        if (tables.Contains("cycles"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "cycles", ct).ConfigureAwait(false))
            {
                string? code = LookupSourceReader.CellText(row, "code") ?? LookupSourceReader.CellText(row, "cycle_code");
                if (!string.IsNullOrWhiteSpace(code))
                {
                    catalog.RegisterCycle(code!);
                    count++;
                }
            }
        }

        return count;
    }

    private static async Task LoadStreamsAsync(
        DbConnection source, HashSet<string> tables, LookupCatalog catalog, List<string> notes, CancellationToken ct)
    {
        if (tables.Contains("stream_master"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "stream_master", ct).ConfigureAwait(false))
            {
                string? cycle = LookupSourceReader.CellText(row, "cycle_code");
                string? stream = LookupSourceReader.CellText(row, "stream_code");
                if (!string.IsNullOrWhiteSpace(cycle) && !string.IsNullOrWhiteSpace(stream)
                    && !string.Equals(stream!.Trim(), "*", StringComparison.Ordinal))
                {
                    catalog.AddScopedCode(LookupKinds.Stream, cycle!, stream!);
                }
            }

            return;
        }

        // A7c bootstrap: observed (cycle, stream) values until the 2a seeds land.
        if (!tables.Contains("subject_coefficients"))
        {
            return;
        }

        int bootstrapped = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Dictionary<string, object?> row in await ReadAsync(source, "subject_coefficients", ct).ConfigureAwait(false))
        {
            string? cycle = LookupSourceReader.CellText(row, "cycle_code");
            string? stream = LookupSourceReader.CellText(row, "stream_code");
            if (string.IsNullOrWhiteSpace(cycle) || string.IsNullOrWhiteSpace(stream)
                || string.Equals(stream!.Trim(), "*", StringComparison.Ordinal)
                || !seen.Add(cycle + "\0" + stream))
            {
                continue;
            }

            catalog.AddScopedCode(LookupKinds.Stream, cycle!, stream!);
            bootstrapped++;
        }

        if (bootstrapped > 0)
        {
            notes.Add($"stream_master absent: bootstrapped {bootstrapped} observed stream codes from subject_coefficients");
        }
    }

    private static async Task LoadLevelAliasesAsync(
        DbConnection source, HashSet<string> tables, LookupCatalog catalog, List<string> notes, CancellationToken ct)
    {
        if (!tables.Contains("level_aliases"))
        {
            return;
        }

        foreach (Dictionary<string, object?> row in await ReadAsync(source, "level_aliases", ct).ConfigureAwait(false))
        {
            string? cycle = LookupSourceReader.CellText(row, "cycle_code");
            string? raw = LookupSourceReader.CellText(row, "raw_alias");
            string? stored = LookupSourceReader.CellText(row, "normalized_alias");
            string? level = LookupSourceReader.CellText(row, "level_code");
            string key = LookupNormalizer.Normalize(raw);
            if (key.Length == 0)
            {
                key = LookupNormalizer.Normalize(stored);
            }

            if (key.Length == 0 || string.IsNullOrWhiteSpace(cycle) || string.IsNullOrWhiteSpace(level))
            {
                continue;
            }

            if (!catalog.ScopedCodes(LookupKinds.Level, cycle!).Contains(level!))
            {
                notes.Add($"dangling level_aliases row skipped: '{raw}' → '{level}' ({cycle})");
                continue;
            }

            catalog.AddAlias(LookupKinds.Level, cycle!, key, level!);
        }
    }

    private static async Task LoadSubjectAliasesAsync(
        DbConnection source,
        HashSet<string> tables,
        LookupCatalog catalog,
        LookupResolvePolicy policy,
        List<string> reviewedSubjects,
        List<string> notes,
        CancellationToken ct)
    {
        if (!tables.Contains("subject_aliases"))
        {
            return;
        }

        List<Dictionary<string, object?>> rows = await ReadAsync(source, "subject_aliases", ct).ConfigureAwait(false);
        bool scopedShape = LookupSourceReader.HasColumn(rows, "cycle_code");
        int nullCycle = 0;
        foreach (Dictionary<string, object?> row in rows)
        {
            string? raw = LookupSourceReader.CellText(row, "raw_alias");
            string? stored = LookupSourceReader.CellText(row, "normalized_alias");
            string? subject = LookupSourceReader.CellText(row, "subject_code");
            string key = LookupNormalizer.Normalize(raw);
            if (key.Length == 0)
            {
                key = LookupNormalizer.Normalize(stored);
            }

            if (key.Length == 0 || string.IsNullOrWhiteSpace(subject))
            {
                continue;
            }

            if (!catalog.TryExactGlobal(LookupKinds.Subject, subject!, out _))
            {
                notes.Add($"dangling subject_aliases row skipped: '{raw}' → '{subject}'");
                continue;
            }

            if (scopedShape)
            {
                string? cycle = LookupSourceReader.CellText(row, "cycle_code");
                if (string.IsNullOrWhiteSpace(cycle))
                {
                    nullCycle++;
                    continue;
                }

                catalog.AddAlias(LookupKinds.Subject, cycle!, key, subject!);
                continue;
            }

            // Legacy global row → cycles by usage; unused ones to the reviewed list.
            if (!policy.SubjectAliasCycles.TryGetValue(key, out IReadOnlyList<string>? cycles) || cycles.Count == 0)
            {
                reviewedSubjects.Add($"'{raw}' → {subject}");
                continue;
            }

            foreach (string cycle in cycles.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(cycle))
                {
                    catalog.AddAlias(LookupKinds.Subject, cycle, key, subject!);
                }
            }
        }

        if (nullCycle > 0)
        {
            notes.Add($"{nullCycle} NULL-cycle subject_aliases rows skipped (legacy leftovers pending review)");
        }
    }

    private static async Task LoadTeacherAliasesAsync(
        DbConnection source, HashSet<string> tables, LookupCatalog catalog, CancellationToken ct)
    {
        if (tables.Contains("teacher_aliases"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "teacher_aliases", ct).ConfigureAwait(false))
            {
                long? teacherId = LookupSourceReader.CellInt64(row, "teacher_id");
                string? name = LookupSourceReader.CellText(row, "alias_name");
                string? stored = LookupSourceReader.CellText(row, "alias_normalized");
                string? year = LookupSourceReader.CellText(row, "school_year");
                string key = LookupNormalizer.Normalize(name);
                if (key.Length == 0)
                {
                    key = LookupNormalizer.Normalize(stored);
                }

                if (teacherId is null || key.Length == 0)
                {
                    continue;
                }

                catalog.AddAlias(
                    LookupKinds.Teacher, year ?? string.Empty, key,
                    teacherId.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        if (tables.Contains("teachers"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "teachers", ct).ConfigureAwait(false))
            {
                long? teacherId = LookupSourceReader.CellInt64(row, "id");
                if (teacherId is null)
                {
                    continue;
                }

                string canonical = teacherId.Value.ToString(CultureInfo.InvariantCulture);
                string? year = LookupSourceReader.CellText(row, "school_year");
                catalog.AddGlobalCode(LookupKinds.Teacher, canonical);
                catalog.AddLabel(LookupKinds.Teacher, year ?? string.Empty, LookupSourceReader.CellText(row, "full_name"), canonical);
                catalog.AddLabel(LookupKinds.Teacher, year ?? string.Empty, LookupSourceReader.CellText(row, "full_name_fr"), canonical);
            }
        }
    }

    private static async Task LoadSectionAliasesAsync(
        DbConnection source, HashSet<string> tables, LookupCatalog catalog, CancellationToken ct)
    {
        // Present in the source on re-import (target-only table otherwise).
        if (!tables.Contains("section_aliases"))
        {
            return;
        }

        foreach (Dictionary<string, object?> row in await ReadAsync(source, "section_aliases", ct).ConfigureAwait(false))
        {
            string? cycle = LookupSourceReader.CellText(row, "cycle_code");
            string? raw = LookupSourceReader.CellText(row, "raw_alias");
            string? stored = LookupSourceReader.CellText(row, "normalized_alias");
            string? code = LookupSourceReader.CellText(row, "section_code");
            string key = LookupNormalizer.Normalize(raw);
            if (key.Length == 0)
            {
                key = LookupNormalizer.Normalize(stored);
            }

            if (key.Length == 0 || string.IsNullOrWhiteSpace(cycle) || string.IsNullOrWhiteSpace(code))
            {
                continue;
            }

            catalog.AddAlias(LookupKinds.Section, cycle!, key, code!);
        }
    }
}
