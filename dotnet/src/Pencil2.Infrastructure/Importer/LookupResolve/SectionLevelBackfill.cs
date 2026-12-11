// Step 2b: backfills sections.level_code via matchers — DATA ONLY (the NOT NULL
// + FK lands in step 3). Precedence: explicit policy map → section-code matcher
// (QualifiantLevels, consumed as-is, validated against the catalog) → level-label
// matcher. Coarse matcher fallbacks (tc/1bac/2bac/other) only apply when they
// literally exist in the catalog; the '*' sentinel is always rejected.
using System.Data;
using System.Data.Common;
using System.Globalization;
using Pencil2.Application.Levels;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

public sealed record SectionLevelUpdate(
    long SectionId, string SectionCode, string CycleCode, string SchoolYear, string LevelCode, string Rule);

public sealed record SectionLevelBackfillResult(
    IReadOnlyList<SectionLevelUpdate> Updates,
    IReadOnlyList<Dictionary<string, object?>> SourceRows,
    int AlreadySet,
    int Unmatched,
    IReadOnlyList<MappingReportEntry> Entries);

public interface ISectionLevelWriter
{
    Task<ImportBatchResult> ApplyAsync(SectionLevelBackfillResult plan, CancellationToken ct = default);
}

/// <summary>Import-time writer: backfilled rows flow through the target transaction.</summary>
public sealed class TargetSectionsLevelWriter : ISectionLevelWriter
{
    private readonly IImportTarget _target;

    public TargetSectionsLevelWriter(IImportTarget target) => _target = target;

    public async Task<ImportBatchResult> ApplyAsync(SectionLevelBackfillResult plan, CancellationToken ct = default)
    {
        if (plan.Updates.Count == 0)
        {
            return new ImportBatchResult(0, []);
        }

        Dictionary<long, SectionLevelUpdate> byId = plan.Updates.ToDictionary(u => u.SectionId);
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (Dictionary<string, object?> source in plan.SourceRows)
        {
            long? id = LookupSourceReader.CellInt64(source, "id");
            if (id is null || !byId.TryGetValue(id.Value, out SectionLevelUpdate? update))
            {
                continue;
            }

            var copy = new Dictionary<string, object?>(source, StringComparer.Ordinal)
            {
                ["level_code"] = update.LevelCode,
            };
            rows.Add(copy);
        }

        if (rows.Count == 0)
        {
            return new ImportBatchResult(0, []);
        }

        List<string> columns = rows[0].Keys.ToList();
        if (!columns.Contains("level_code", StringComparer.Ordinal))
        {
            columns.Add("level_code");
        }

        await _target.BeginTableAsync("sections", columns, ct).ConfigureAwait(false);
        ImportBatchResult written = await _target.WriteBatchAsync("sections", rows, ct).ConfigureAwait(false);
        await _target.CompleteTableAsync("sections", ct).ConfigureAwait(false);
        return written;
    }
}

/// <summary>
/// Direct writer (tests + tooling): NULL-gated UPDATEs, never overwriting a set value.
/// </summary>
public sealed class SqliteSectionLevelWriter : ISectionLevelWriter
{
    private readonly DbConnection _target;

    public SqliteSectionLevelWriter(DbConnection target) => _target = target;

    public async Task<ImportBatchResult> ApplyAsync(
        SectionLevelBackfillResult plan, CancellationToken ct = default)
    {
        foreach (SectionLevelUpdate update in plan.Updates)
        {
            await using DbCommand cmd = _target.CreateCommand();
            cmd.CommandText = "UPDATE sections SET level_code = @level WHERE id = @id AND level_code IS NULL;";
            DbParameter level = cmd.CreateParameter();
            level.ParameterName = "@level";
            level.DbType = DbType.String;
            level.Value = update.LevelCode;
            cmd.Parameters.Add(level);
            DbParameter id = cmd.CreateParameter();
            id.ParameterName = "@id";
            id.DbType = DbType.Int64;
            id.Value = update.SectionId;
            cmd.Parameters.Add(id);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return new ImportBatchResult(plan.Updates.Count, []);
    }
}

public sealed class SectionLevelBackfillService
{
    public static async Task<SectionLevelBackfillResult> PlanAsync(
        DbConnection source, LookupResolvePolicy policy, CancellationToken ct = default)
    {
        HashSet<string> tables = await LookupSourceReader.TableNamesAsync(source, ct).ConfigureAwait(false);
        var entries = new List<MappingReportEntry>();
        if (!tables.Contains("sections"))
        {
            entries.Add(new MappingReportEntry("sections", "*", null, "*", null,
                "backfill-note", null, null, "sections absent: no backfill planned"));
            return new SectionLevelBackfillResult([], [], 0, 0, entries);
        }

        // Catalog: per-cycle codes (upper → canonical) + label index (norm → codes).
        var codes = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var labels = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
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

                codes.GetOrAdd(cycle!).TryAdd(level!.Trim().ToUpperInvariant(), level!.Trim());
                string?[] names =
                [
                    LookupSourceReader.CellText(row, "label_ar"),
                    LookupSourceReader.CellText(row, "label_fr"),
                ];
                foreach (string? name in names)
                {
                    string normalized = LookupNormalizer.Normalize(name);
                    if (normalized.Length > 0)
                    {
                        labels.GetOrAdd(cycle!).GetOrAdd(normalized).Add(level!.Trim());
                    }
                }
            }
        }

        bool hasCatalog = codes.Count > 0;
        List<Dictionary<string, object?>> rows = await ReadAsync(source, "sections", ct).ConfigureAwait(false);
        var updates = new List<SectionLevelUpdate>();
        var unmatched = new List<string>();
        int alreadySet = 0;
        foreach (Dictionary<string, object?> row in rows)
        {
            long? id = LookupSourceReader.CellInt64(row, "id");
            string? code = LookupSourceReader.CellText(row, "section_code");
            string? cycle = LookupSourceReader.CellText(row, "cycle_code");
            string? year = LookupSourceReader.CellText(row, "school_year");
            if (id is null || string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(cycle))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(LookupSourceReader.CellText(row, "level_code")))
            {
                alreadySet++;
                continue;
            }

            string? resolved = null;
            string? rule = null;
            string? note = null;
            if (policy.SectionLevelMap.TryGetValue(code!, out string? mapped))
            {
                if (string.Equals(mapped?.Trim(), "*", StringComparison.Ordinal))
                {
                    note = "policy target '*' rejected (sentinel)";
                }
                else if (!hasCatalog || TryCanonical(codes, cycle!, mapped, out resolved))
                {
                    resolved ??= mapped!.Trim();
                    rule = "backfill:policy";
                }
                else
                {
                    note = $"policy target '{mapped}' unknown in cycle";
                }
            }

            if (resolved is null && hasCatalog)
            {
                (string candidate, _, _) = QualifiantLevels.MatchLevelFromSection(code);
                if (TryCanonical(codes, cycle!, candidate, out resolved))
                {
                    rule = "backfill:matcher";
                }
                else
                {
                    resolved = null;
                }
            }

            if (resolved is null && hasCatalog)
            {
                string?[] variants =
                [
                    LookupSourceReader.CellText(row, "raw_name"),
                    LookupSourceReader.CellText(row, "normalized_name"),
                ];
                foreach (string? variant in variants)
                {
                    string normalized = LookupNormalizer.Normalize(variant);
                    if (normalized.Length == 0 || !labels.TryGetValue(cycle!, out Dictionary<string, List<string>>? byNorm)
                        || !byNorm.TryGetValue(normalized, out List<string>? hit))
                    {
                        continue;
                    }

                    List<string> distinct = hit.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (distinct.Count == 1)
                    {
                        resolved = distinct[0];
                        rule = "backfill:label";
                        break;
                    }

                    note = "ambiguous label: " + string.Join(", ", distinct.Take(5));
                    break;
                }
            }

            if (resolved is null)
            {
                unmatched.Add($"{code} ({cycle}/{year}){(note is null ? string.Empty : ": " + note)}");
                continue;
            }

            updates.Add(new SectionLevelUpdate(id.Value, code!, cycle!, year ?? string.Empty, resolved, rule!));
            entries.Add(new MappingReportEntry("sections", "level_code",
                id.Value.ToString(CultureInfo.InvariantCulture), code!, resolved, rule!, null, null, null));
        }

        entries.Add(new MappingReportEntry("sections", "*", null, "*", null, "backfill-unmatched", null, null,
            $"{unmatched.Count} unmatched{(unmatched.Count == 0 ? string.Empty : ": " + string.Join("; ", unmatched.Take(10)))}"));
        return new SectionLevelBackfillResult(
            updates, rows, alreadySet, unmatched.Count, entries);
    }

    private static Task<List<Dictionary<string, object?>>> ReadAsync(
        DbConnection source, string table, CancellationToken ct) =>
        LookupSourceReader.ReadAllAsync(source, table, ct);

    private static bool TryCanonical(
        Dictionary<string, Dictionary<string, string>> codes, string cycle, string? candidate, out string canonical)
    {
        canonical = string.Empty;
        return !string.IsNullOrWhiteSpace(candidate)
            && !string.Equals(candidate!.Trim(), "*", StringComparison.Ordinal)
            && codes.TryGetValue(cycle, out Dictionary<string, string>? byUpper)
            && byUpper.TryGetValue(candidate!.Trim().ToUpperInvariant(), out canonical!);
    }
}
