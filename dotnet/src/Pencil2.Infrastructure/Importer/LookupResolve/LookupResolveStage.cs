// Step 2b: the importer resolve stage (contract C5). Runs after lookups/sections/
// aliases load, before child rows: catalog load from the source connection, alias
// migration + section backfill through the target, per-row in-place resolution
// (exact → alias → normalized auto-apply; fuzzy never auto-applies), unresolved
// buffering with a status-preserving flush, and the mapping report.
using System.Data.Common;
using System.Globalization;
using System.Text;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

public interface ILookupResolveStage
{
    Task OnLookupsLoadedAsync(
        DbConnection source, IImportTarget target, bool dryRun, CancellationToken ct = default);
    Task OnTableCopiedAsync(
        DbConnection source, string table, IImportTarget target, bool dryRun, CancellationToken ct = default);
    LookupRowOutcome ResolveRow(string table, IDictionary<string, object?> row);
    /// <summary>
    /// Task 20: writes buffered unresolved rows through the target's transaction
    /// before the import commits. CompleteAsync keeps the sink path for direct callers.
    /// </summary>
    Task FlushUnresolvedAsync(IImportTarget target, CancellationToken ct = default);
    Task CompleteAsync(string? reportDirectory, bool dryRun, CancellationToken ct = default);
    IReadOnlyList<MappingReportEntry> MappingEntries { get; }
    IReadOnlyList<string> ReviewedList { get; }
    /// <summary>Rows the section backfill re-wrote after an earlier quarantine (C3d).</summary>
    IReadOnlyList<string> SectionBackfillRecoveredRowKeys { get; }
    long UnresolvedBuffered { get; }
    long QuarantinedRows { get; }
    bool IsCatalogLoaded { get; }
}

/// <summary>Row verdict: keep (possibly mutated) or refuse with a provenance reject.</summary>
public sealed record LookupRowOutcome(bool Keep, ImportReject? Reject);

public sealed class LookupResolveStage : ILookupResolveStage
{
    public const int MaxMappingEntries = 200_000;

    /// <summary>
    /// Hard bound on the unresolved snapshot held in memory (M37). Exceeding it
    /// aborts the import loudly instead of growing without limit.
    /// </summary>
    public const int MaxUnresolvedRows = 200_000;

    private LookupResolvePolicy _policy;
    private readonly IUnresolvedReferenceSink _sink;
    private LookupValueResolver _resolver;
    private bool _catalogLoaded;
    private readonly List<MappingReportEntry> _entries = [];
    private readonly List<string> _reviewedList = [];
    private readonly Dictionary<(string EntityType, long EntityRowId, string ColumnName), UnresolvedReferenceRow> _buffer = [];
    private long _quarantinedRows;
    private AliasMigrationResult? _aliasMigration;
    private int _aliasLevels, _aliasSubjects, _aliasTeachers, _aliasSections, _aliasRollover;
    private readonly List<string> _aliasReviewedSubjects = [];
    private readonly HashSet<string> _claimedSectionKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _nameMigrated = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _nameRemaining = [];
    private readonly List<string> _nameDropped = [];
    private readonly List<string> _nameNotes = [];
    private SubjectUsageMap? _usage;

    public LookupResolveStage(LookupResolvePolicy policy, IUnresolvedReferenceSink sink)
    {
        _policy = policy;
        _sink = sink;
        _resolver = new LookupValueResolver(new LookupCatalog(), _policy);
    }

    public IReadOnlyList<MappingReportEntry> MappingEntries => _entries;
    public IReadOnlyList<string> ReviewedList => _reviewedList;
    public long UnresolvedBuffered => _buffer.Count;
    public IReadOnlyList<UnresolvedReferenceRow> BufferedUnresolved => _buffer.Values.ToList();
    public long QuarantinedRows => _quarantinedRows;
    public bool IsCatalogLoaded => _catalogLoaded;

    public AliasMigrationResult? AliasMigration => _aliasMigration;
    public SectionLevelBackfillResult? SectionBackfill { get; private set; }

    /// <summary>Rows the section backfill re-wrote after an earlier quarantine (C3d).</summary>
    public IReadOnlyList<string> SectionBackfillRecoveredRowKeys { get; private set; } = [];

    /// <summary>
    /// Test seam (also serves the Attadbir feed): replace the loaded catalog.
    /// ResolveRow before any catalog resolves everything to the reviewed list.
    /// </summary>
    public void UseCatalog(LookupCatalog catalog)
    {
        _resolver = new LookupValueResolver(catalog, _policy);
        _catalogLoaded = true;
    }

    public async Task OnLookupsLoadedAsync(
        DbConnection source, IImportTarget target, bool dryRun, CancellationToken ct = default)
    {
        // C4: the legacy subject_aliases table is global (no cycle_code). Derive the
        // per-cycle map from actual grades/assignments usage instead of shipping an
        // empty policy map, which made every alias inert and dropped alias-only grades.
        await EnsureUsageAsync(source, ct).ConfigureAwait(false);

        LookupCatalogLoadResult loaded = await SqliteLookupCatalogLoader.LoadAsync(source, _policy, ct).ConfigureAwait(false);
        UseCatalog(loaded.Catalog);
        foreach (string subject in loaded.ReviewedSubjectAliases)
        {
            AddReviewed($"subject-alias unused: {subject}");
        }

        foreach (string note in loaded.Notes)
        {
            AddReviewed($"catalog: {note}");
        }

        AliasSectionMigrationResult sections = await AliasMigrationService.MigrateSectionAliasesAsync(
            source, new ImportTargetAliasWriter(target, dryRun), _policy, _claimedSectionKeys, ct).ConfigureAwait(false);
        _aliasSections += sections.SectionAliases;
        foreach (MappingReportEntry entry in sections.Entries)
        {
            AddEntry(entry);
        }

        RefreshAliasMigration();
    }

    /// <summary>
    /// Explicit policy entries win (including an explicit empty list, meaning
    /// "reviewed and unused"); the analyzer fills every key the policy omitted.
    /// </summary>
    internal static LookupResolvePolicy MergeSubjectUsage(LookupResolvePolicy policy, SubjectUsageMap usage)
    {
        var merged = new Dictionary<string, IReadOnlyList<string>>(policy.SubjectAliasCycles, StringComparer.Ordinal);
        foreach (var (key, cycles) in usage.CyclesByNormalized)
        {
            if (!merged.ContainsKey(key))
            {
                merged[key] = cycles;
            }
        }

        return policy with { SubjectAliasCycles = merged };
    }

    /// <summary>
    /// Post-copy hook (order-independent): level/subject/teacher migrations run
    /// right after their own legacy copy lands; section backfill plans + applies
    /// after the sections copy. Dry-run computes and reports, never writes.
    /// </summary>
    public async Task OnTableCopiedAsync(
        DbConnection source, string table, IImportTarget target, bool dryRun, CancellationToken ct = default)
    {
        if (string.Equals(table, "level_aliases", StringComparison.Ordinal)
            || string.Equals(table, "subject_aliases", StringComparison.Ordinal)
            || string.Equals(table, "teacher_aliases", StringComparison.Ordinal))
        {
            // subject_aliases is copied before OnLookupsLoadedAsync fires, so the
            // usage-derived cycle map must be ready here or the migration would
            // still treat every legacy global alias as unused.
            if (string.Equals(table, "subject_aliases", StringComparison.Ordinal))
            {
                await EnsureUsageAsync(source, ct).ConfigureAwait(false);
            }

            AliasTableMigrationResult migrated = await AliasMigrationService.MigrateTableAsync(
                source, table, new ImportTargetAliasWriter(target, dryRun), _policy, ct).ConfigureAwait(false);
            _aliasLevels += migrated.LevelAliases;
            _aliasSubjects += migrated.SubjectAliases;
            _aliasTeachers += migrated.TeacherAliases;
            _aliasRollover += migrated.TeacherRollover;
            foreach (MappingReportEntry entry in migrated.Entries)
            {
                AddEntry(entry);
            }

            foreach (string subject in migrated.ReviewedSubjectAliases)
            {
                _aliasReviewedSubjects.Add(subject);
                AddReviewed($"subject-alias unused: {subject}");
            }

            RefreshAliasMigration();
            return;
        }

        if (string.Equals(table, "name_aliases", StringComparison.Ordinal))
        {
            AliasRetirementMigrationResult retirement = await AliasMigrationService.MigrateRetirementAsync(
                source, new ImportTargetAliasWriter(target, dryRun), _policy, _claimedSectionKeys, ct)
                .ConfigureAwait(false);
            foreach (MappingReportEntry entry in retirement.Entries)
            {
                AddEntry(entry);
            }

            MergeNamePlan(retirement.NameAliasPlan);
            RefreshAliasMigration();
            return;
        }

        if (string.Equals(table, "sections", StringComparison.Ordinal))
        {
            SectionBackfill = await SectionLevelBackfillService.PlanAsync(source, _policy, ct).ConfigureAwait(false);
            foreach (MappingReportEntry entry in SectionBackfill.Entries)
            {
                AddEntry(entry);
            }

            if (!dryRun)
            {
                ImportBatchResult write = await new TargetSectionsLevelWriter(target)
                    .ApplyAsync(SectionBackfill, ct).ConfigureAwait(false);
                SectionBackfillRecoveredRowKeys = write.RecoveredRowKeys;
            }
        }
    }

    private async Task EnsureUsageAsync(DbConnection source, CancellationToken ct)
    {
        if (_usage is not null)
        {
            return;
        }

        _usage = await SubjectUsageAnalyzer.AnalyzeAsync(source, ct).ConfigureAwait(false);
        _policy = MergeSubjectUsage(_policy, _usage);
        foreach (string note in _usage.Notes)
        {
            AddReviewed($"usage: {note}");
        }
    }

    private void MergeNamePlan(NameAliasRetirementPlan plan)
    {
        foreach (var (type, count) in plan.MigratedByType)
        {
            _nameMigrated[type] = _nameMigrated.GetValueOrDefault(type) + count;
        }

        foreach (string type in plan.RemainingTypes.Where(
            t => !_nameRemaining.Contains(t, StringComparer.OrdinalIgnoreCase)))
        {
            _nameRemaining.Add(type);
        }

        foreach (string type in plan.DroppedTypes.Where(
            t => !_nameDropped.Contains(t, StringComparer.OrdinalIgnoreCase)))
        {
            _nameDropped.Add(type);
        }

        foreach (string note in plan.Notes.Where(n => !_nameNotes.Contains(n, StringComparer.Ordinal)))
        {
            _nameNotes.Add(note);
            AddReviewed($"name_aliases: {note}");
        }

        foreach (string type in plan.RemainingTypes)
        {
            AddReviewed($"name_aliases staged (no confirmed home): {type}");
        }
    }

    private void RefreshAliasMigration() =>
        _aliasMigration = new AliasMigrationResult(
            _aliasLevels, _aliasSubjects, _aliasTeachers, _aliasSections, _aliasRollover,
            _aliasReviewedSubjects,
            new NameAliasRetirementPlan(_nameMigrated, _nameRemaining, _nameDropped, _nameNotes),
            _entries.Where(IsAliasTableEntry).ToList());

    private static bool IsAliasTableEntry(MappingReportEntry entry) =>
        string.Equals(entry.Table, "level_aliases", StringComparison.Ordinal)
        || string.Equals(entry.Table, "subject_aliases", StringComparison.Ordinal)
        || string.Equals(entry.Table, "teacher_aliases", StringComparison.Ordinal)
        || string.Equals(entry.Table, "section_aliases", StringComparison.Ordinal)
        || string.Equals(entry.Table, "name_aliases", StringComparison.Ordinal);

    public LookupRowOutcome ResolveRow(string table, IDictionary<string, object?> row)
    {
        if (!_catalogLoaded
            || LookupResolveTables.IsLookupPhase(table)
            || !LookupResolveTables.BoundColumns.TryGetValue(table, out IReadOnlyList<BoundColumn>? bounds))
        {
            return new LookupRowOutcome(true, null);
        }

        string? legacyKey = LegacyKey(row);
        long entityRowId = EntityRowId(table, row, legacyKey);
        ImportReject? refusal = null;
        bool quarantinedRow = false;

        // Cycle first: the remaining columns scope to the resolved cycle.
        string scopeCycle = string.Empty;
        BoundColumn? cycleBound = bounds.FirstOrDefault(
            b => string.Equals(b.Lookup, LookupKinds.Cycle, StringComparison.Ordinal));
        if (cycleBound is not null && TryFindKey(row, cycleBound.Column, out string? cycleKey))
        {
            scopeCycle = ResolveCell(
                table, row, cycleBound, cycleKey, string.Empty, legacyKey, entityRowId, ref refusal, ref quarantinedRow) ?? string.Empty;
        }

        foreach (BoundColumn bound in bounds)
        {
            if (string.Equals(bound.Lookup, LookupKinds.Cycle, StringComparison.Ordinal)
                || !TryFindKey(row, bound.Column, out string? key))
            {
                continue;
            }

            ResolveCell(table, row, bound, key, scopeCycle, legacyKey, entityRowId, ref refusal, ref quarantinedRow);
        }

        if (quarantinedRow)
        {
            _quarantinedRows++;
        }

        return refusal is null ? new LookupRowOutcome(true, null) : new LookupRowOutcome(false, refusal);
    }

    private string? ResolveCell(
        string table,
        IDictionary<string, object?> row,
        BoundColumn bound,
        string key,
        string scopeCycle,
        string? legacyKey,
        long entityRowId,
        ref ImportReject? refusal,
        ref bool quarantinedRow)
    {
        object? original = row[key];
        LookupResolution resolution = _resolver.Resolve(table, bound, original, row, scopeCycle);
        row[key] = resolution.ResolvedCode;
        Record(table, bound, original, resolution, legacyKey, entityRowId, ref refusal, ref quarantinedRow);
        return resolution.ResolvedCode;
    }

    public async Task FlushUnresolvedAsync(IImportTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_buffer.Count == 0)
        {
            return;
        }

        // The target writes on the import connection/transaction: either every
        // buffered row lands with the import or the whole run rolls back.
        foreach (UnresolvedReferenceRow[] chunk in _buffer.Values.Chunk(500))
        {
            await target.WriteUnresolvedAsync(chunk, ct).ConfigureAwait(false);
        }

        _buffer.Clear();
    }

    public async Task CompleteAsync(string? reportDirectory, bool dryRun, CancellationToken ct = default)
    {
        // H19: a dry run must not write unresolved rows to the live school database.
        // The buffer stays available for the dry-run report/tests.
        if (!dryRun)
        {
            foreach (UnresolvedReferenceRow[] chunk in _buffer.Values.Chunk(500))
            {
                await _sink.UpsertBatchAsync(chunk, ct).ConfigureAwait(false);
            }

            _buffer.Clear();
        }

        if (!string.IsNullOrEmpty(reportDirectory))
        {
            await MappingReportWriter.WriteAsync(reportDirectory!, _entries, _reviewedList, ct).ConfigureAwait(false);
        }
    }

    private void Record(
        string table, BoundColumn bound, object? original, LookupResolution resolution,
        string? legacyKey, long entityRowId, ref ImportReject? refusal, ref bool quarantinedRow)
    {
        string rawText = LookupSourceReader.ToText(original) ?? string.Empty;
        AddEntry(new MappingReportEntry(
            table, bound.Column, legacyKey, rawText, resolution.ResolvedCode, resolution.Rule,
            resolution.SuggestedCanonical, resolution.Score, resolution.Note));

        if (resolution.ResolvedCode is null
            && !string.Equals(resolution.Rule, LookupRules.EmptyToNull, StringComparison.Ordinal)
            && !string.Equals(resolution.Rule, LookupRules.ReviewedDrop, StringComparison.Ordinal))
        {
            var key = (table, entityRowId, bound.Column);
            if (!_buffer.ContainsKey(key) && _buffer.Count >= MaxUnresolvedRows)
            {
                throw new InvalidOperationException(
                    $"unresolved_reference buffer exceeded {MaxUnresolvedRows:N0} rows; " +
                    "refine the lookup policy or split the import.");
            }

            _buffer[key] = new UnresolvedReferenceRow(
                table, entityRowId, bound.Column, rawText, resolution.SuggestedCanonical,
                resolution.Score, UnresolvedStatus.Pending, null, null);
        }

        if (resolution.Quarantine || resolution.Reject)
        {
            string reason = resolution.Reject
                ? $"rejected by policy: {bound.Column} '{rawText}' unresolvable ({resolution.Rule})"
                : $"quarantined: {bound.Column} '{rawText}' unresolvable ({resolution.Rule})";
            refusal ??= LookupImportProvenance.ToReject(table, legacyKey, bound.Column, reason,
                new LookupProvenance(rawText, resolution.SuggestedCanonical, resolution.Score, resolution.Rule));
            quarantinedRow |= resolution.Quarantine;
        }
    }

    private void AddEntry(MappingReportEntry entry)
    {
        if (_entries.Count < MaxMappingEntries)
        {
            _entries.Add(entry);
        }
    }

    private void AddReviewed(string line)
    {
        if (!_reviewedList.Contains(line, StringComparer.Ordinal))
        {
            _reviewedList.Add(line);
        }
    }

    private static bool TryFindKey(IDictionary<string, object?> row, string column, out string key)
    {
        if (row.ContainsKey(column))
        {
            key = column;
            return true;
        }

        foreach (string existing in row.Keys)
        {
            if (string.Equals(existing, column, StringComparison.OrdinalIgnoreCase))
            {
                key = existing;
                return true;
            }
        }

        key = string.Empty;
        return false;
    }

    private static string? LegacyKey(IDictionary<string, object?> row) =>
        LookupSourceReader.CellText(row, "id")
        ?? LookupSourceReader.CellText(row, "code")
        ?? (row.Count > 0 ? LookupSourceReader.ToText(row.Values.First()) : null);

    /// <summary>
    /// Stable owner id: the legacy numeric id when present (the importer copies
    /// ids, so source id = target id), else an FNV-1a hash stable across re-runs.
    /// </summary>
    private static long EntityRowId(string table, IDictionary<string, object?> row, string? legacyKey)
    {
        long? id = LookupSourceReader.CellInt64(row, "id");
        if (id is not null)
        {
            return id.Value;
        }

        string basis = legacyKey is null
            ? table + "\0" + string.Join("\0", row.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key + "=" + LookupSourceReader.ToText(kv.Value)))
            : table + "\0" + legacyKey;
        ulong hash = 14695981039346656037UL;
        foreach (byte b in Encoding.UTF8.GetBytes(basis))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }

        return unchecked((long)hash);
    }
}
