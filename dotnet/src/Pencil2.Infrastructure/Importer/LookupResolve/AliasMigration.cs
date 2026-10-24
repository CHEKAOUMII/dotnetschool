// Step 2b: policy-driven alias data migration. Legacy alias rows are
// re-normalized through C1 + version-stamped; legacy global subject rows map to
// cycles by usage (policy.SubjectAliasCycles — unused ones to the reviewed
// list); teacher aliases roll over; year-less section aliases are built;
// name_aliases retirement executes ONLY for types with confirmed homes and
// documents the rest. Collisions (one normalized alias, two canonicals) resolve
// by policy winners or go to the reviewed list — the migration never picks.
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

public sealed record LevelAliasRow(
    long? LegacyId, string CycleCode, string RawAlias, string NormalizedAlias,
    int NormalizerVersion, string LevelCode, string? Source);

public sealed record SubjectAliasRow(
    long? LegacyId, string? CycleCode, string RawAlias, string NormalizedAlias,
    int NormalizerVersion, string SubjectCode, string? Source);

public sealed record TeacherAliasRow(
    long? LegacyId, long TeacherId, string AliasName, string AliasNormalized,
    int NormalizerVersion, string? Source, string SchoolYear);

public sealed record SectionAliasRow(
    string CycleCode, string? RawAlias, string NormalizedAlias,
    int NormalizerVersion, string SectionCode, string? Source);

public interface IAliasWriter
{
    Task WriteLevelAliasesAsync(IReadOnlyList<LevelAliasRow> rows, CancellationToken ct = default);
    Task WriteSubjectAliasesAsync(IReadOnlyList<SubjectAliasRow> rows, CancellationToken ct = default);
    Task WriteTeacherAliasesAsync(IReadOnlyList<TeacherAliasRow> rows, CancellationToken ct = default);
    Task WriteSectionAliasesAsync(IReadOnlyList<SectionAliasRow> rows, CancellationToken ct = default);
}

/// <summary>Import-time writer: alias rows flow through the target transaction.</summary>
public sealed class ImportTargetAliasWriter : IAliasWriter
{
    private readonly IImportTarget _target;
    private readonly bool _dryRun;

    public ImportTargetAliasWriter(IImportTarget target, bool dryRun)
    {
        _target = target;
        _dryRun = dryRun;
    }

    public Task WriteLevelAliasesAsync(IReadOnlyList<LevelAliasRow> rows, CancellationToken ct = default) =>
        WriteAsync("level_aliases", rows.Select(r => new Dictionary<string, object?>
        {
            ["id"] = r.LegacyId,
            ["cycle_code"] = r.CycleCode,
            ["raw_alias"] = r.RawAlias,
            ["normalized_alias"] = r.NormalizedAlias,
            ["normalizer_version"] = r.NormalizerVersion,
            ["level_code"] = r.LevelCode,
            ["source"] = r.Source,
        }).ToList(), ct);

    public Task WriteSubjectAliasesAsync(IReadOnlyList<SubjectAliasRow> rows, CancellationToken ct = default) =>
        WriteAsync("subject_aliases", rows.Select(r => new Dictionary<string, object?>
        {
            ["id"] = r.LegacyId,
            ["cycle_code"] = r.CycleCode,
            ["raw_alias"] = r.RawAlias,
            ["normalized_alias"] = r.NormalizedAlias,
            ["normalizer_version"] = r.NormalizerVersion,
            ["subject_code"] = r.SubjectCode,
            ["source"] = r.Source,
        }).ToList(), ct);

    public Task WriteTeacherAliasesAsync(IReadOnlyList<TeacherAliasRow> rows, CancellationToken ct = default) =>
        WriteAsync("teacher_aliases", rows.Select(r => new Dictionary<string, object?>
        {
            ["id"] = r.LegacyId,
            ["teacher_id"] = r.TeacherId,
            ["alias_name"] = r.AliasName,
            ["alias_normalized"] = r.AliasNormalized,
            ["normalizer_version"] = r.NormalizerVersion,
            ["source"] = r.Source,
            ["school_year"] = r.SchoolYear,
        }).ToList(), ct);

    public Task WriteSectionAliasesAsync(IReadOnlyList<SectionAliasRow> rows, CancellationToken ct = default) =>
        WriteAsync("section_aliases", rows.Select(r => new Dictionary<string, object?>
        {
            ["cycle_code"] = r.CycleCode,
            ["raw_alias"] = r.RawAlias,
            ["normalized_alias"] = r.NormalizedAlias,
            ["normalizer_version"] = r.NormalizerVersion,
            ["section_code"] = r.SectionCode,
            ["source"] = r.Source,
        }).ToList(), ct);

    private async Task WriteAsync(
        string table, List<Dictionary<string, object?>> rows, CancellationToken ct)
    {
        if (rows.Count == 0 || _dryRun)
        {
            return;
        }

        List<string> columns = rows[0].Keys.ToList();
        await _target.BeginTableAsync(table, columns, ct).ConfigureAwait(false);
        await _target.WriteBatchAsync(table, rows, ct).ConfigureAwait(false);
        await _target.CompleteTableAsync(table, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Post-commit writer over the EF target (worklist accept). Defensive column
/// intersection + DO NOTHING on the §4 UNIQUE scopes (idempotent re-accept).
/// </summary>
public sealed class EfAliasWriter : IAliasWriter
{
    private readonly AmbientDbScope _db;
    private readonly TimeProvider _clock;

    public EfAliasWriter(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _clock = clock ?? TimeProvider.System;
    }

    public Task WriteLevelAliasesAsync(IReadOnlyList<LevelAliasRow> rows, CancellationToken ct = default) =>
        InsertAsync("level_aliases", ["cycle_code", "normalized_alias"], rows.Select(r =>
            new Dictionary<string, object?>
            {
                ["cycle_code"] = r.CycleCode,
                ["raw_alias"] = r.RawAlias,
                ["normalized_alias"] = r.NormalizedAlias,
                ["normalizer_version"] = r.NormalizerVersion,
                ["level_code"] = r.LevelCode,
                ["source"] = r.Source,
            }).ToList(), ct);

    public Task WriteSubjectAliasesAsync(IReadOnlyList<SubjectAliasRow> rows, CancellationToken ct = default) =>
        InsertAsync("subject_aliases", ["cycle_code", "normalized_alias"], rows.Select(r =>
            new Dictionary<string, object?>
            {
                ["cycle_code"] = r.CycleCode,
                ["raw_alias"] = r.RawAlias,
                ["normalized_alias"] = r.NormalizedAlias,
                ["normalizer_version"] = r.NormalizerVersion,
                ["subject_code"] = r.SubjectCode,
                ["source"] = r.Source,
            }).ToList(), ct);

    public Task WriteTeacherAliasesAsync(IReadOnlyList<TeacherAliasRow> rows, CancellationToken ct = default) =>
        InsertAsync("teacher_aliases", ["teacher_id", "school_year", "alias_normalized"], rows.Select(r =>
            new Dictionary<string, object?>
            {
                ["teacher_id"] = r.TeacherId,
                ["alias_name"] = r.AliasName,
                ["alias_normalized"] = r.AliasNormalized,
                ["normalizer_version"] = r.NormalizerVersion,
                ["source"] = r.Source,
                ["school_year"] = r.SchoolYear,
            }).ToList(), ct);

    public Task WriteSectionAliasesAsync(IReadOnlyList<SectionAliasRow> rows, CancellationToken ct = default) =>
        InsertAsync("section_aliases", ["cycle_code", "normalized_alias"], rows.Select(r =>
            new Dictionary<string, object?>
            {
                ["cycle_code"] = r.CycleCode,
                ["raw_alias"] = r.RawAlias,
                ["normalized_alias"] = r.NormalizedAlias,
                ["normalizer_version"] = r.NormalizerVersion,
                ["section_code"] = r.SectionCode,
                ["source"] = r.Source,
            }).ToList(), ct);

    private async Task InsertAsync(
        string table, string[] conflictTarget, List<Dictionary<string, object?>> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        DbConnection connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        if (!await TableExistsAsync(connection, table, ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"Alias table '{table}' does not exist in the target database; worklist accept needs the step-2a tables.");
        }

        HashSet<string> existing = await ColumnNamesAsync(connection, table, ct).ConfigureAwait(false);
        if (!conflictTarget.All(existing.Contains))
        {
            throw new InvalidOperationException(
                $"Alias table '{table}' lacks the expected UNIQUE columns; refusing a blind insert.");
        }

        string now = UtcTextValueConverter.ToText(_clock.GetUtcNow().UtcDateTime);
        foreach (Dictionary<string, object?> row in rows)
        {
            List<string> columns = row.Keys.Where(existing.Contains).ToList();
            List<object?> values = columns.Select(c => row[c]).ToList();
            if (existing.Contains("created_at"))
            {
                columns.Add("created_at");
                values.Add(now);
            }

            if (existing.Contains("updated_at"))
            {
                columns.Add("updated_at");
                values.Add(now);
            }

            if (columns.Count == 0)
            {
                // M: a row whose columns are all unknown to the target table
                // would otherwise emit `INSERT INTO "t" () VALUES ()`.
                continue;
            }

            await using DbCommand cmd = connection.CreateCommand();
            // The alias unique indexes are partial (deleted_at IS NULL), so the
            // conflict target must carry the same predicate to match them.
            string conflictFilter = existing.Contains("deleted_at")
                ? " WHERE deleted_at IS NULL"
                : string.Empty;
            cmd.CommandText = $"INSERT INTO {Q(table)} ({string.Join(", ", columns.Select(Q))}) " +
                $"VALUES ({string.Join(", ", columns.Select((_, i) => "$p" + i.ToString(CultureInfo.InvariantCulture)))}) " +
                $"ON CONFLICT ({string.Join(", ", conflictTarget.Select(Q))}){conflictFilter} DO NOTHING;";
            for (int i = 0; i < columns.Count; i++)
            {
                DbParameter parameter = cmd.CreateParameter();
                parameter.ParameterName = "$p" + i.ToString(CultureInfo.InvariantCulture);
                parameter.Value = values[i] ?? DBNull.Value;
                cmd.Parameters.Add(parameter);
            }

            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static string Q(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static async Task<bool> TableExistsAsync(DbConnection connection, string table, CancellationToken ct)
    {
        await using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $t;";
        DbParameter parameter = cmd.CreateParameter();
        parameter.ParameterName = "$t";
        parameter.Value = table;
        cmd.Parameters.Add(parameter);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0;
    }

    private static async Task<HashSet<string>> ColumnNamesAsync(DbConnection connection, string table, CancellationToken ct)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        await using DbCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({Q(table)});";
        await using DbDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            names.Add(reader.GetString(1));
        }

        return names;
    }
}

public sealed record NameAliasRetirementPlan(
    IReadOnlyDictionary<string, int> MigratedByType,
    IReadOnlyList<string> RemainingTypes,
    IReadOnlyList<string> DroppedTypes,
    IReadOnlyList<string> Notes);

public sealed record AliasMigrationResult(
    int LevelAliases,
    int SubjectAliases,
    int TeacherAliases,
    int SectionAliases,
    int TeacherRollover,
    IReadOnlyList<string> ReviewedSubjectAliases,
    NameAliasRetirementPlan NameAliasPlan,
    IReadOnlyList<MappingReportEntry> Entries);

public sealed record AliasTableMigrationResult(
    int LevelAliases,
    int SubjectAliases,
    int TeacherAliases,
    int TeacherRollover,
    IReadOnlyList<string> ReviewedSubjectAliases,
    IReadOnlyList<MappingReportEntry> Entries);

public sealed record AliasGlobalsMigrationResult(
    int SectionAliases,
    NameAliasRetirementPlan NameAliasPlan,
    IReadOnlyList<MappingReportEntry> Entries);

public sealed record AliasSectionMigrationResult(
    int SectionAliases,
    IReadOnlyList<MappingReportEntry> Entries);

public sealed record AliasRetirementMigrationResult(
    NameAliasRetirementPlan NameAliasPlan,
    IReadOnlyList<MappingReportEntry> Entries);

public sealed class AliasMigrationService
{
    private sealed record Candidate(
        long? Id, string Raw, string Canonical, string? Source, string Scope, string Key);

    public static async Task<AliasMigrationResult> MigrateAsync(
        DbConnection source, IAliasWriter writer, LookupResolvePolicy policy,
        CancellationToken ct = default)
    {
        AliasValidityIndexes indexes = await BuildIndexesAsync(source, ct).ConfigureAwait(false);
        var entries = new List<MappingReportEntry>();
        var reviewedSubjects = new List<string>();

        int levels = await MigrateLevelAliasesAsync(
            source, indexes.Tables, writer, policy, indexes.Levels, entries, ct).ConfigureAwait(false);
        int subjects = await MigrateSubjectAliasesAsync(
            source, indexes.Tables, writer, policy, indexes.Subjects, reviewedSubjects, entries, ct).ConfigureAwait(false);
        (int teachers, int rollover) = await MigrateTeacherAliasesAsync(
            source, indexes.Tables, writer, policy, entries, ct).ConfigureAwait(false);
        var claimedSectionKeys = new HashSet<string>(StringComparer.Ordinal);
        int sections = await MigrateSectionAliasesAsync(
            source, indexes.Tables, writer, policy, indexes.Sections, entries, ct, claimedSectionKeys).ConfigureAwait(false);
        NameAliasRetirementPlan plan = await RetireNameAliasesAsync(
            source, indexes.Tables, writer, policy, indexes.SectionById, entries, ct, claimedSectionKeys).ConfigureAwait(false);

        return new AliasMigrationResult(
            levels, subjects, teachers, sections, rollover, reviewedSubjects, plan, entries);
    }

    /// <summary>
    /// Per-table subset for the importer's post-copy hook (order-independent:
    /// each migration runs right after its own legacy copy lands, so legacy rows
    /// can never overwrite migrated rows). Unknown tables yield an empty result.
    /// </summary>
    public static async Task<AliasTableMigrationResult> MigrateTableAsync(
        DbConnection source, string table, IAliasWriter writer, LookupResolvePolicy policy,
        CancellationToken ct = default)
    {
        AliasValidityIndexes indexes = await BuildIndexesAsync(source, ct).ConfigureAwait(false);
        var entries = new List<MappingReportEntry>();
        var reviewedSubjects = new List<string>();
        int levels = 0, subjects = 0, teachers = 0, rollover = 0;
        if (string.Equals(table, "level_aliases", StringComparison.Ordinal))
        {
            levels = await MigrateLevelAliasesAsync(
                source, indexes.Tables, writer, policy, indexes.Levels, entries, ct).ConfigureAwait(false);
        }
        else if (string.Equals(table, "subject_aliases", StringComparison.Ordinal))
        {
            subjects = await MigrateSubjectAliasesAsync(
                source, indexes.Tables, writer, policy, indexes.Subjects, reviewedSubjects, entries, ct)
                .ConfigureAwait(false);
        }
        else if (string.Equals(table, "teacher_aliases", StringComparison.Ordinal))
        {
            (teachers, rollover) = await MigrateTeacherAliasesAsync(
                source, indexes.Tables, writer, policy, entries, ct).ConfigureAwait(false);
        }

        return new AliasTableMigrationResult(levels, subjects, teachers, rollover, reviewedSubjects, entries);
    }

    /// <summary>
    /// Order-free subset for the resolve-stage hook: year-less section aliases
    /// (target-only table, pure INSERTs) + name_aliases retirement (home-table
    /// INSERTs with fresh ids, deduped against legacy teacher rows).
    /// </summary>
    public static async Task<AliasGlobalsMigrationResult> MigrateGlobalsAsync(
        DbConnection source, IAliasWriter writer, LookupResolvePolicy policy,
        CancellationToken ct = default)
    {
        var claimedSectionKeys = new HashSet<string>(StringComparer.Ordinal);
        AliasSectionMigrationResult sections = await MigrateSectionAliasesAsync(
            source, writer, policy, claimedSectionKeys, ct).ConfigureAwait(false);
        AliasRetirementMigrationResult retirement = await MigrateRetirementAsync(
            source, writer, policy, claimedSectionKeys, ct).ConfigureAwait(false);
        return new AliasGlobalsMigrationResult(
            sections.SectionAliases, retirement.NameAliasPlan,
            sections.Entries.Concat(retirement.Entries).ToList());
    }

    /// <summary>
    /// Year-less section aliases only (target-only table: safe at any hook point).
    /// Claims (cycle, normalized) keys so retirement cannot duplicate them.
    /// </summary>
    public static async Task<AliasSectionMigrationResult> MigrateSectionAliasesAsync(
        DbConnection source, IAliasWriter writer, LookupResolvePolicy policy,
        HashSet<string> claimedSectionKeys, CancellationToken ct = default)
    {
        AliasValidityIndexes indexes = await BuildIndexesAsync(source, ct).ConfigureAwait(false);
        var entries = new List<MappingReportEntry>();
        int sections = await MigrateSectionAliasesAsync(
            source, indexes.Tables, writer, policy, indexes.Sections, entries, ct, claimedSectionKeys)
            .ConfigureAwait(false);
        return new AliasSectionMigrationResult(sections, entries);
    }

    /// <summary>
    /// name_aliases retirement only. In the importer this runs at the
    /// name_aliases post-copy hook (ordered after teacher_aliases), so fresh-id
    /// home-table INSERTs can never be overwritten by the legacy copy.
    /// </summary>
    public static async Task<AliasRetirementMigrationResult> MigrateRetirementAsync(
        DbConnection source, IAliasWriter writer, LookupResolvePolicy policy,
        HashSet<string> claimedSectionKeys, CancellationToken ct = default)
    {
        AliasValidityIndexes indexes = await BuildIndexesAsync(source, ct).ConfigureAwait(false);
        var entries = new List<MappingReportEntry>();
        NameAliasRetirementPlan plan = await RetireNameAliasesAsync(
            source, indexes.Tables, writer, policy, indexes.SectionById, entries, ct, claimedSectionKeys)
            .ConfigureAwait(false);
        return new AliasRetirementMigrationResult(plan, entries);
    }

    private sealed record AliasValidityIndexes(
        HashSet<string> Tables,
        HashSet<string> Levels,
        HashSet<string> Subjects,
        HashSet<string> Sections,
        Dictionary<long, (string Code, string Cycle)> SectionById);

    private static async Task<AliasValidityIndexes> BuildIndexesAsync(DbConnection source, CancellationToken ct)
    {
        HashSet<string> tables = await LookupSourceReader.TableNamesAsync(source, ct).ConfigureAwait(false);
        var levels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var subjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sectionById = new Dictionary<long, (string Code, string Cycle)>();
        if (tables.Contains("education_levels"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "education_levels", ct).ConfigureAwait(false))
            {
                string? level = LookupSourceReader.CellText(row, "level_code");
                string? cycle = LookupSourceReader.CellText(row, "cycle_code");
                if (!string.IsNullOrWhiteSpace(level) && !string.IsNullOrWhiteSpace(cycle))
                {
                    levels.Add(cycle + "\0" + level);
                }
            }
        }

        if (tables.Contains("education_subjects"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "education_subjects", ct).ConfigureAwait(false))
            {
                string? code = LookupSourceReader.CellText(row, "subject_code");
                if (!string.IsNullOrWhiteSpace(code))
                {
                    subjects.Add(code!);
                }
            }
        }

        if (tables.Contains("sections"))
        {
            foreach (Dictionary<string, object?> row in await ReadAsync(source, "sections", ct).ConfigureAwait(false))
            {
                string? code = LookupSourceReader.CellText(row, "section_code");
                string? cycle = LookupSourceReader.CellText(row, "cycle_code");
                long? id = LookupSourceReader.CellInt64(row, "id");
                if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(cycle))
                {
                    sections.Add(cycle + "\0" + code);
                    if (id is not null)
                    {
                        sectionById[id.Value] = (code!, cycle!);
                    }
                }
            }
        }

        return new AliasValidityIndexes(tables, levels, subjects, sections, sectionById);
    }

    private static Task<List<Dictionary<string, object?>>> ReadAsync(
        DbConnection source, string table, CancellationToken ct) =>
        LookupSourceReader.ReadAllAsync(source, table, ct);

    private static string ReKey(string? raw, string? stored)
    {
        string key = LookupNormalizer.Normalize(raw);
        return key.Length > 0 ? key : LookupNormalizer.Normalize(stored);
    }

    private static MappingReportEntry Summary(string table, int written, string note) =>
        new(table, "*", null, "*", written.ToString(CultureInfo.InvariantCulture),
            "alias-migrated", null, null, note);

    private static async Task<int> MigrateLevelAliasesAsync(
        DbConnection source, HashSet<string> tables, IAliasWriter writer, LookupResolvePolicy policy,
        HashSet<string> levelIndex, List<MappingReportEntry> entries, CancellationToken ct)
    {
        if (!tables.Contains("level_aliases"))
        {
            return 0;
        }

        var groups = new Dictionary<string, List<Candidate>>(StringComparer.Ordinal);
        int dangling = 0, skipped = 0;
        foreach (Dictionary<string, object?> row in await ReadAsync(source, "level_aliases", ct).ConfigureAwait(false))
        {
            string? cycle = LookupSourceReader.CellText(row, "cycle_code");
            string? raw = LookupSourceReader.CellText(row, "raw_alias");
            string key = ReKey(raw, LookupSourceReader.CellText(row, "normalized_alias"));
            string? level = LookupSourceReader.CellText(row, "level_code");
            if (key.Length == 0 || string.IsNullOrWhiteSpace(cycle) || string.IsNullOrWhiteSpace(level))
            {
                skipped++;
                continue;
            }

            if (!levelIndex.Contains(cycle + "\0" + level))
            {
                dangling++;
                if (dangling <= 50)
                {
                    entries.Add(new MappingReportEntry("level_aliases", "*", null, raw ?? string.Empty,
                        null, "alias-dangling", null, null, $"target '{level}' ({cycle}) unknown"));
                }

                continue;
            }

            groups.GetOrAdd(cycle + "\0" + key).Add(new Candidate(
                LookupSourceReader.CellInt64(row, "id"), raw ?? string.Empty, level!,
                LookupSourceReader.CellText(row, "source"), cycle!, key));
        }

        var writes = new List<LevelAliasRow>();
        int collisions = 0;
        foreach (var (groupKey, group) in groups)
        {
            List<string> distinct = group.Select(c => c.Canonical).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinct.Count == 1)
            {
                Candidate first = group[0];
                writes.Add(new LevelAliasRow(first.Id, first.Scope, first.Raw, first.Key,
                    LookupNormalizer.Version, distinct[0], first.Source));
                continue;
            }

            if (policy.LevelAliasCollisions.TryGetValue(groupKey, out string? winner)
                && distinct.Contains(winner, StringComparer.OrdinalIgnoreCase))
            {
                Candidate first = group.First(c => string.Equals(c.Canonical, winner, StringComparison.OrdinalIgnoreCase));
                writes.Add(new LevelAliasRow(first.Id, first.Scope, first.Raw, first.Key,
                    LookupNormalizer.Version, winner, first.Source));
                entries.Add(new MappingReportEntry("level_aliases", "*", null, first.Key, winner,
                    "alias-collision-policy", null, null, "candidates: " + string.Join(", ", distinct)));
                continue;
            }

            collisions++;
            entries.Add(new MappingReportEntry("level_aliases", "*", null, group[0].Key, null,
                "alias-collision-review", null, null,
                $"candidates: {string.Join(", ", distinct)}; legacy rows left at version 0"));
        }

        await writer.WriteLevelAliasesAsync(writes, ct).ConfigureAwait(false);
        entries.Add(Summary("level_aliases", writes.Count,
            $"{groups.Count} groups, {collisions} collisions to review, {dangling} dangling, {skipped} skipped"));
        return writes.Count;
    }

    private static async Task<int> MigrateSubjectAliasesAsync(
        DbConnection source, HashSet<string> tables, IAliasWriter writer, LookupResolvePolicy policy,
        HashSet<string> subjectIndex, List<string> reviewedSubjects, List<MappingReportEntry> entries,
        CancellationToken ct)
    {
        if (!tables.Contains("subject_aliases"))
        {
            return 0;
        }

        List<Dictionary<string, object?>> rows = await ReadAsync(source, "subject_aliases", ct).ConfigureAwait(false);
        bool scopedShape = LookupSourceReader.HasColumn(rows, "cycle_code");
        var groups = new Dictionary<string, List<Candidate>>(StringComparer.Ordinal);
        int nullCycle = 0, dangling = 0, skipped = 0;
        foreach (Dictionary<string, object?> row in rows)
        {
            string? raw = LookupSourceReader.CellText(row, "raw_alias");
            string key = ReKey(raw, LookupSourceReader.CellText(row, "normalized_alias"));
            string? subject = LookupSourceReader.CellText(row, "subject_code");
            if (key.Length == 0 || string.IsNullOrWhiteSpace(subject))
            {
                skipped++;
                continue;
            }

            if (!subjectIndex.Contains(subject!))
            {
                dangling++;
                reviewedSubjects.Add($"dangling: '{raw}' → {subject} (unknown code)");
                continue;
            }

            if (scopedShape)
            {
                string? cycle = LookupSourceReader.CellText(row, "cycle_code");
                if (string.IsNullOrWhiteSpace(cycle))
                {
                    nullCycle++;
                    reviewedSubjects.Add($"(legacy NULL-cycle) '{raw}' → {subject}");
                    continue;
                }

                groups.GetOrAdd(cycle + "\0" + key).Add(new Candidate(
                    LookupSourceReader.CellInt64(row, "id"), raw ?? string.Empty, subject!,
                    LookupSourceReader.CellText(row, "source"), cycle!, key));
                continue;
            }

            if (!policy.SubjectAliasCycles.TryGetValue(key, out IReadOnlyList<string>? cycles) || cycles.Count == 0)
            {
                reviewedSubjects.Add($"'{raw}' → {subject}");
                continue;
            }

            foreach (string cycle in cycles.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(cycle))
                {
                    continue;
                }

                groups.GetOrAdd(cycle + "\0" + key).Add(new Candidate(
                    LookupSourceReader.CellInt64(row, "id"), raw ?? string.Empty, subject!,
                    LookupSourceReader.CellText(row, "source"), cycle, key));
            }
        }

        var writes = new List<SubjectAliasRow>();
        var usedIds = new HashSet<long>();
        int collisions = 0;
        foreach (var (groupKey, group) in groups)
        {
            List<string> distinct = group.Select(c => c.Canonical).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinct.Count == 1)
            {
                Candidate first = group[0];
                writes.Add(new SubjectAliasRow(ClaimId(first.Id, usedIds), first.Scope, first.Raw, first.Key,
                    LookupNormalizer.Version, distinct[0], first.Source));
                continue;
            }

            if (policy.SubjectAliasCollisions.TryGetValue(groupKey, out string? winner)
                && distinct.Contains(winner, StringComparer.OrdinalIgnoreCase))
            {
                Candidate first = group.First(c => string.Equals(c.Canonical, winner, StringComparison.OrdinalIgnoreCase));
                writes.Add(new SubjectAliasRow(ClaimId(first.Id, usedIds), first.Scope, first.Raw, first.Key,
                    LookupNormalizer.Version, winner, first.Source));
                entries.Add(new MappingReportEntry("subject_aliases", "*", null, first.Key, winner,
                    "alias-collision-policy", null, null, "candidates: " + string.Join(", ", distinct)));
                continue;
            }

            collisions++;
            entries.Add(new MappingReportEntry("subject_aliases", "*", null, group[0].Key, null,
                "alias-collision-review", null, null, "candidates: " + string.Join(", ", distinct)));
        }

        await writer.WriteSubjectAliasesAsync(writes, ct).ConfigureAwait(false);
        entries.Add(Summary("subject_aliases", writes.Count,
            $"{groups.Count} groups, {collisions} collisions to review, {nullCycle} NULL-cycle, {dangling} dangling, {skipped} skipped"));
        return writes.Count;
    }

    private static long? ClaimId(long? id, HashSet<long> usedIds)
    {
        // One legacy id survives per migrated row (target PK upsert); extra
        // per-cycle rows take fresh ids.
        if (id is null || !usedIds.Add(id.Value))
        {
            return null;
        }

        return id;
    }

    private static async Task<(int Teachers, int Rollover)> MigrateTeacherAliasesAsync(
        DbConnection source, HashSet<string> tables, IAliasWriter writer,
        LookupResolvePolicy policy, List<MappingReportEntry> entries, CancellationToken ct)
    {
        if (!tables.Contains("teacher_aliases"))
        {
            return (0, 0);
        }

        List<Dictionary<string, object?>> rows = await ReadAsync(source, "teacher_aliases", ct).ConfigureAwait(false);
        var writes = new List<TeacherAliasRow>();
        var existing = new HashSet<string>(StringComparer.Ordinal);
        var firstName = new Dictionary<string, (string Name, string? Source)>(StringComparer.Ordinal);
        int skipped = 0;
        foreach (Dictionary<string, object?> row in rows)
        {
            long? teacherId = LookupSourceReader.CellInt64(row, "teacher_id");
            string? name = LookupSourceReader.CellText(row, "alias_name");
            string key = ReKey(name, LookupSourceReader.CellText(row, "alias_normalized"));
            string? year = LookupSourceReader.CellText(row, "school_year");
            if (teacherId is null || key.Length == 0 || string.IsNullOrWhiteSpace(year))
            {
                skipped++;
                continue;
            }

            writes.Add(new TeacherAliasRow(LookupSourceReader.CellInt64(row, "id"), teacherId.Value,
                name ?? string.Empty, key, LookupNormalizer.Version,
                LookupSourceReader.CellText(row, "source"), year!));
            existing.Add(teacherId.Value + "\0" + year + "\0" + key);
            firstName.TryAdd(teacherId.Value + "\0" + key,
                (name ?? string.Empty, LookupSourceReader.CellText(row, "source")));
        }

        int rollover = 0;
        if (policy.TeacherAliasRollover)
        {
            string? activeYear = rows.Select(r => LookupSourceReader.CellText(r, "school_year"))
                .Where(y => !string.IsNullOrWhiteSpace(y)).OrderBy(y => y, StringComparer.Ordinal).LastOrDefault();
            if (activeYear is not null)
            {
                var observed = new HashSet<long>(rows
                    .Where(r => string.Equals(LookupSourceReader.CellText(r, "school_year"), activeYear, StringComparison.Ordinal))
                    .Select(r => LookupSourceReader.CellInt64(r, "teacher_id"))
                    .Where(id => id is not null).Select(id => id!.Value));
                if (tables.Contains("teachers"))
                {
                    foreach (Dictionary<string, object?> teacher in await ReadAsync(source, "teachers", ct).ConfigureAwait(false))
                    {
                        if (string.Equals(LookupSourceReader.CellText(teacher, "school_year"), activeYear, StringComparison.Ordinal))
                        {
                            long? id = LookupSourceReader.CellInt64(teacher, "id");
                            if (id is not null)
                            {
                                observed.Add(id.Value);
                            }
                        }
                    }
                }

                var carried = new HashSet<string>(StringComparer.Ordinal);
                foreach (Dictionary<string, object?> row in rows)
                {
                    long? teacherId = LookupSourceReader.CellInt64(row, "teacher_id");
                    string? year = LookupSourceReader.CellText(row, "school_year");
                    string key = ReKey(LookupSourceReader.CellText(row, "alias_name"),
                        LookupSourceReader.CellText(row, "alias_normalized"));
                    if (teacherId is null || key.Length == 0 || year is null
                        || string.Compare(year, activeYear, StringComparison.Ordinal) >= 0
                        || !observed.Contains(teacherId.Value)
                        || !carried.Add(teacherId.Value + "\0" + key)
                        || existing.Contains(teacherId.Value + "\0" + activeYear + "\0" + key))
                    {
                        continue;
                    }

                    (string name, string? _) = firstName[teacherId.Value + "\0" + key];
                    writes.Add(new TeacherAliasRow(null, teacherId.Value, name, key,
                        LookupNormalizer.Version, "rollover", activeYear));
                    rollover++;
                }
            }
        }

        await writer.WriteTeacherAliasesAsync(writes, ct).ConfigureAwait(false);
        entries.Add(Summary("teacher_aliases", writes.Count,
            $"{rollover} rollover, {skipped} skipped"));
        return (writes.Count, rollover);
    }

    private static async Task<int> MigrateSectionAliasesAsync(
        DbConnection source, HashSet<string> tables, IAliasWriter writer, LookupResolvePolicy policy,
        HashSet<string> sectionIndex, List<MappingReportEntry> entries, CancellationToken ct,
        HashSet<string>? claimedKeys = null)
    {
        var groups = new Dictionary<string, List<Candidate>>(StringComparer.Ordinal);
        void Add(string cycle, string key, string code, string raw, string sourceName)
        {
            if (key.Length > 0)
            {
                groups.GetOrAdd(cycle + "\0" + key).Add(new Candidate(null, raw, code, sourceName, cycle, key));
            }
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

                string codeNorm = LookupNormalizer.Normalize(code);
                string?[] variants =
                [
                    LookupSourceReader.CellText(row, "raw_name"),
                    LookupSourceReader.CellText(row, "normalized_name"),
                ];
                foreach (string? variant in variants)
                {
                    string key = LookupNormalizer.Normalize(variant);
                    if (key.Length > 0 && !string.Equals(key, codeNorm, StringComparison.Ordinal))
                    {
                        Add(cycle!, key, code!, variant ?? string.Empty, "sections");
                    }
                }
            }
        }

        int badSeeds = 0;
        foreach (SectionAliasSeed seed in policy.SectionAliasSeeds)
        {
            string key = LookupNormalizer.Normalize(seed.RawAlias);
            if (key.Length == 0 || string.IsNullOrWhiteSpace(seed.CycleCode) || string.IsNullOrWhiteSpace(seed.SectionCode))
            {
                badSeeds++;
                continue;
            }

            if (!sectionIndex.Contains(seed.CycleCode + "\0" + seed.SectionCode))
            {
                badSeeds++;
                entries.Add(new MappingReportEntry("section_aliases", "*", null, seed.RawAlias, null,
                    "alias-seed-unknown-section", null, null, $"section '{seed.SectionCode}' ({seed.CycleCode}) unknown"));
                continue;
            }

            Add(seed.CycleCode, key, seed.SectionCode, seed.RawAlias, "policy");
        }

        var writes = new List<SectionAliasRow>();
        int collisions = 0;
        foreach (var (groupKey, group) in groups)
        {
            List<string> distinct = group.Select(c => c.Canonical).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinct.Count == 1)
            {
                Candidate first = group[0];
                writes.Add(new SectionAliasRow(first.Scope, first.Raw, first.Key,
                    LookupNormalizer.Version, distinct[0], first.Source));
                continue;
            }

            if (policy.SectionAliasCollisions.TryGetValue(groupKey, out string? winner)
                && distinct.Contains(winner, StringComparer.OrdinalIgnoreCase))
            {
                Candidate first = group.First(c => string.Equals(c.Canonical, winner, StringComparison.OrdinalIgnoreCase));
                writes.Add(new SectionAliasRow(first.Scope, first.Raw, first.Key,
                    LookupNormalizer.Version, winner, first.Source));
                entries.Add(new MappingReportEntry("section_aliases", "*", null, first.Key, winner,
                    "alias-collision-policy", null, null, "candidates: " + string.Join(", ", distinct)));
                continue;
            }

            collisions++;
            entries.Add(new MappingReportEntry("section_aliases", "*", null, group[0].Key, null,
                "alias-collision-review", null, null, "candidates: " + string.Join(", ", distinct)));
        }

        await writer.WriteSectionAliasesAsync(writes, ct).ConfigureAwait(false);
        if (claimedKeys is not null)
        {
            foreach (SectionAliasRow written in writes)
            {
                claimedKeys.Add(written.CycleCode + "\0" + written.NormalizedAlias);
            }
        }

        entries.Add(Summary("section_aliases", writes.Count,
            $"{groups.Count} groups, {collisions} collisions to review, {badSeeds} bad seeds"));
        return writes.Count;
    }

    private static async Task<NameAliasRetirementPlan> RetireNameAliasesAsync(
        DbConnection source, HashSet<string> tables, IAliasWriter writer, LookupResolvePolicy policy,
        Dictionary<long, (string Code, string Cycle)> sectionById, List<MappingReportEntry> entries,
        CancellationToken ct, HashSet<string>? claimedSectionKeys = null)
    {
        var migrated = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var remaining = new List<string>();
        var dropped = new List<string>();
        var notes = new List<string>();
        if (!tables.Contains("name_aliases"))
        {
            notes.Add("name_aliases absent: nothing to retire");
            return new NameAliasRetirementPlan(migrated, remaining, dropped, notes);
        }

        List<Dictionary<string, object?>> rows = await ReadAsync(source, "name_aliases", ct).ConfigureAwait(false);
        string? activeYear = null;
        var legacyTeacherKeys = new HashSet<string>(StringComparer.Ordinal);
        if (tables.Contains("teacher_aliases"))
        {
            List<Dictionary<string, object?>> legacy = await ReadAsync(source, "teacher_aliases", ct).ConfigureAwait(false);
            activeYear = legacy.Select(r => LookupSourceReader.CellText(r, "school_year"))
                .Where(y => !string.IsNullOrWhiteSpace(y)).OrderBy(y => y, StringComparer.Ordinal).LastOrDefault();
            foreach (Dictionary<string, object?> row in legacy)
            {
                long? legacyId = LookupSourceReader.CellInt64(row, "teacher_id");
                string? legacyYear = LookupSourceReader.CellText(row, "school_year");
                string legacyKey = ReKey(LookupSourceReader.CellText(row, "alias_name"),
                    LookupSourceReader.CellText(row, "alias_normalized"));
                if (legacyId is not null && legacyYear is not null && legacyKey.Length > 0)
                {
                    legacyTeacherKeys.Add($"{legacyId.Value}\0{legacyYear}\0{legacyKey}");
                }
            }
        }

        foreach (var group in rows.GroupBy(
            r => LookupSourceReader.CellText(r, "entity_type") ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            string type = group.Key;
            if (!policy.NameAliasHomes.TryGetValue(type, out string? home))
            {
                remaining.Add(type.Length > 0 ? type : "(blank)");
                continue;
            }

            if (string.Equals(home, "drop", StringComparison.OrdinalIgnoreCase))
            {
                dropped.Add(type);
                notes.Add($"type '{type}': explicit drop ({group.Count()} rows documented, not migrated)");
                continue;
            }

            if (string.Equals(home, "teacher_aliases", StringComparison.OrdinalIgnoreCase))
            {
                var writes = new List<TeacherAliasRow>();
                foreach (Dictionary<string, object?> row in group)
                {
                    long? teacherId = LookupSourceReader.CellInt64(row, "canonical_id");
                    string? year = LookupSourceReader.CellText(row, "school_year") ?? activeYear;
                    string? text = LookupSourceReader.CellText(row, "alias_text");
                    if (teacherId is null || string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(year))
                    {
                        notes.Add($"type '{type}': row skipped (teacher id/year/text incomplete)");
                        continue;
                    }

                    if (legacyTeacherKeys.Contains($"{teacherId.Value}\0{year}\0{LookupNormalizer.Normalize(text)}"))
                    {
                        notes.Add($"type '{type}': '{text}' already carried by teacher_aliases; skipped");
                        continue;
                    }

                    writes.Add(new TeacherAliasRow(null, teacherId.Value, text!, LookupNormalizer.Normalize(text),
                        LookupNormalizer.Version, LookupSourceReader.CellText(row, "source"), year!));
                }

                await writer.WriteTeacherAliasesAsync(writes, ct).ConfigureAwait(false);
                migrated[type] = writes.Count;
                continue;
            }

            if (string.Equals(home, "section_aliases", StringComparison.OrdinalIgnoreCase))
            {
                var writes = new List<SectionAliasRow>();
                foreach (Dictionary<string, object?> row in group)
                {
                    long? sectionId = LookupSourceReader.CellInt64(row, "canonical_id");
                    string? text = LookupSourceReader.CellText(row, "alias_text");
                    if (sectionId is null || string.IsNullOrWhiteSpace(text)
                        || !sectionById.TryGetValue(sectionId.Value, out (string Code, string Cycle) target))
                    {
                        notes.Add($"type '{type}': row skipped (canonical section id unknown)");
                        continue;
                    }

                    string sectionKey = target.Cycle + "\0" + LookupNormalizer.Normalize(text);
                    if (claimedSectionKeys is not null && !claimedSectionKeys.Add(sectionKey))
                    {
                        notes.Add($"type '{type}': '{text}' duplicates a built section alias; skipped");
                        continue;
                    }

                    writes.Add(new SectionAliasRow(target.Cycle, text!, LookupNormalizer.Normalize(text),
                        LookupNormalizer.Version, target.Code, LookupSourceReader.CellText(row, "source")));
                }

                await writer.WriteSectionAliasesAsync(writes, ct).ConfigureAwait(false);
                migrated[type] = writes.Count;
                continue;
            }

            remaining.Add(type);
            notes.Add($"type '{type}': home '{home}' unsupported (levels/subjects have no integer-key target); staged, not executed");
        }

        entries.Add(new MappingReportEntry("name_aliases", "*", null, "*", null, "alias-retirement", null, null,
            $"{migrated.Values.Sum()} migrated in {migrated.Count} types; {remaining.Count} staged; {dropped.Count} dropped"));
        return new NameAliasRetirementPlan(migrated, remaining, dropped, notes);
    }
}

/// <summary>
/// Computes the subject-usage map (normalized raw → cycles) from grades +
/// assignments so policy authors can fill SubjectAliasCycles. Empty/blank
/// spellings are skipped (empty-is-NULL); the '*' sentinel is never a subject.
/// </summary>
public sealed record SubjectUsageMap(
    IReadOnlyDictionary<string, IReadOnlyList<string>> CyclesByNormalized,
    IReadOnlyList<string> Notes);

public static class SubjectUsageAnalyzer
{
    public static async Task<SubjectUsageMap> AnalyzeAsync(DbConnection source, CancellationToken ct = default)
    {
        HashSet<string> tables = await LookupSourceReader.TableNamesAsync(source, ct).ConfigureAwait(false);
        var usage = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var notes = new List<string>();

        if (tables.Contains("grades"))
        {
            List<Dictionary<string, object?>> rows = await LookupSourceReader.ReadAllAsync(source, "grades", ct).ConfigureAwait(false);
            string subjectCol = LookupSourceReader.HasColumn(rows, "subject") ? "subject" : "subject_code";
            bool hasCycle = LookupSourceReader.HasColumn(rows, "cycle_code");
            Dictionary<long, string>? studentCycles = null;
            if (!hasCycle && tables.Contains("students"))
            {
                // Older legacy shapes have no grades.cycle_code. The owning student
                // still carries the cycle, so an alias-only grade is not orphaned.
                List<Dictionary<string, object?>> students =
                    await LookupSourceReader.ReadAllAsync(source, "students", ct).ConfigureAwait(false);
                if (LookupSourceReader.HasColumn(students, "cycle_code"))
                {
                    studentCycles = new Dictionary<long, string>();
                    foreach (Dictionary<string, object?> student in students)
                    {
                        long? id = LookupSourceReader.CellInt64(student, "id");
                        string? cycle = LookupSourceReader.CellText(student, "cycle_code");
                        if (id is not null && !string.IsNullOrWhiteSpace(cycle))
                        {
                            studentCycles[id.Value] = cycle!;
                        }
                    }

                    notes.Add("grades has no cycle_code: cycles derived from students.cycle_code");
                }
                else
                {
                    notes.Add("grades has no cycle_code: grade subjects unattributed");
                }
            }

            foreach (Dictionary<string, object?> row in rows)
            {
                string? cycle = hasCycle ? LookupSourceReader.CellText(row, "cycle_code") : null;
                if (!hasCycle && cycle is null && studentCycles is not null
                    && LookupSourceReader.CellInt64(row, "student_id") is long studentId
                    && studentCycles.TryGetValue(studentId, out string? fromStudent))
                {
                    cycle = fromStudent;
                }

                Observe(usage, LookupSourceReader.CellText(row, subjectCol), cycle);
            }
        }
        else
        {
            notes.Add("grades absent: usage from assignments only");
        }

        if (tables.Contains("teacher_teaching_assignments"))
        {
            foreach (Dictionary<string, object?> row in await LookupSourceReader.ReadAllAsync(
                source, "teacher_teaching_assignments", ct).ConfigureAwait(false))
            {
                Observe(usage, LookupSourceReader.CellText(row, "subject_code"),
                    LookupSourceReader.CellText(row, "cycle_code"));
            }
        }
        else
        {
            notes.Add("teacher_teaching_assignments absent: usage from grades only");
        }

        return new SubjectUsageMap(
            usage.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<string>)kv.Value.OrderBy(c => c, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal),
            notes);
    }

    private static void Observe(
        Dictionary<string, HashSet<string>> usage, string? raw, string? cycle)
    {
        string key = LookupNormalizer.Normalize(raw);
        if (key.Length == 0 || string.IsNullOrWhiteSpace(cycle)
            || string.Equals(raw!.Trim(), "*", StringComparison.Ordinal))
        {
            return;
        }

        if (!usage.TryGetValue(key, out HashSet<string>? cycles))
        {
            cycles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            usage[key] = cycles;
        }

        cycles.Add(cycle!.Trim());
    }
}
