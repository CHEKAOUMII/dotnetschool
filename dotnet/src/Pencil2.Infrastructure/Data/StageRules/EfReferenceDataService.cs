// Task 6: EF implementation of IReferenceDataService. Owns the local-correction
// layer (source = 'custom') over the national official seed rows:
// - every write is role-gated first (RULE_EDIT_FORBIDDEN), then reason-gated
//   (REASON_REQUIRED), then validated by StageRuleEditing (single guard source)
//   plus catalog-existence checks (RULES_INPUT_INVALID);
// - writes clone and publish a new revision with its rule_change_log row in one transaction;
// - resets tombstone the custom row in the successor, retaining prior revisions.
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data.Lookups;

namespace Pencil2.Infrastructure.Data.StageRules;

public sealed partial class EfReferenceDataService : IReferenceDataService, IRuleCorrectionService
{
    private const string Wildcard = LookupSeedData.WildcardCode;
    private const string CustomSource = "custom";
    private const string OfficialSource = "official";

    /// <summary>Reference data holds Arabic labels, so the log JSON stays human-readable.</summary>
    private static readonly JsonSerializerOptions LogJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Dictionary<(string CycleCode, string LevelCode), string> SeedLevelLabels =
        LookupSeedData.Levels.ToDictionary(level => (level.CycleCode, level.LevelCode), level => level.LabelAr);

    private static readonly HashSet<(string CycleCode, string LevelCode)> SeedNonWildcardLevels =
        LookupSeedData.Levels
            .Where(level => !level.IsWildcard)
            .Select(level => (level.CycleCode, level.LevelCode))
            .ToHashSet();

    internal static bool IsCycleReferenceLevel(string? cycleCode, string? levelCode, bool allowWildcard = false)
    {
        if (string.IsNullOrWhiteSpace(cycleCode) || string.IsNullOrWhiteSpace(levelCode))
        {
            return false;
        }

        string cycle = cycleCode.Trim();
        string level = levelCode.Trim();
        if (allowWildcard && string.Equals(level, Wildcard, StringComparison.Ordinal))
        {
            return CycleCodes.IsKnown(cycle);
        }

        return SeedNonWildcardLevels.Contains((cycle, level))
            || ReferenceDataCycleLevels.BelongsToCycle(cycle, level);
    }

    private static readonly Dictionary<(string CycleCode, string StreamCode), string> SeedStreamLabels =
        LookupSeedData.Streams.ToDictionary(stream => (stream.CycleCode, stream.StreamCode), stream => stream.LabelAr);

    private static readonly Dictionary<string, string> SeedSubjectLabels =
        LookupSeedData.Subjects.ToDictionary(subject => subject.SubjectCode, subject => subject.LabelAr);

    private readonly AmbientDbScope _db;
    private readonly IActorProvider _actor;
    private readonly ICurrentUser _currentUser;
    private readonly IAcademicWriteGuard? _guard;

    public EfReferenceDataService(
        IDbContextFactory<Pencil2DbContext> factory,
        IActorProvider actor,
        ICurrentUser currentUser,
        AmbientDbScope? ambient = null,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(currentUser);
        _db = ambient ?? new AmbientDbScope(factory);
        _actor = actor;
        _currentUser = currentUser;
        _guard = guard;
    }

    private void RequireRuleWrite(string year, string? cycle)
    {
        if (_guard is null)
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearClosedReason, AcademicWriteGuardErrorCodes.YearClosed);
        }

        RuleCorrectionPlan? plan = RuleCorrectionPlan.Current;
        var intent = plan is null
            ? AcademicWriteIntent.ForYear(Capability.RuleEdit, year)
            : new AcademicWriteIntent(Capability.RuleEdit, year,
                Operation: RuleCorrection.Operation, RuleCorrection: plan.Operation);
        string actorCycle = _guard.Require(intent);
        if (!string.IsNullOrWhiteSpace(cycle) && !string.Equals(actorCycle, cycle.Trim(), StringComparison.Ordinal))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }
    }

    private bool CanEditRules
    {
        get
        {
            try
            {
                return AccessPolicy.IsAllowed(_actor.Current, Capability.RuleEdit);
            }
            catch (AuthorizationException)
            {
                // Preserve the pre-Task-12 contract: no session means no rule edits.
                return false;
            }
        }
    }

    // ---------------------------------------------------------------- catalogs

    public async Task<ReferenceDataCatalogs> GetCatalogsAsync(string cycleCode, CancellationToken ct = default)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        List<Cycle> cycleRows = await db.Cycles.AsNoTracking()
            .Where(row => row.IsActive)
            .ToListAsync(ct);
        List<ReferenceDataOption> cycles = cycleRows
            .OrderBy(row => row.SortOrder)
            .ThenBy(row => row.Code, StringComparer.Ordinal)
            .Select(row => new ReferenceDataOption(row.Code, row.LabelAr))
            .ToList();

        List<EducationLevel> levelRows = await db.EducationLevels.AsNoTracking()
            .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
            .ToListAsync(ct);
        List<ReferenceDataOption> levels = levelRows
            .Where(row => IsCycleReferenceLevel(cycle, row.LevelCode))
            .OrderBy(row => row.SortOrder)
            .ThenBy(row => row.LevelCode, StringComparer.Ordinal)
            .Select(row => new ReferenceDataOption(row.LevelCode, row.LabelAr))
            .ToList();

        List<StreamMaster> streamRows = await db.StreamMasters.AsNoTracking()
            .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
            .ToListAsync(ct);
        List<ReferenceDataOption> streams = streamRows
            .Where(row => ReferenceDataCycleLevels.StreamBelongsToLevel(cycle, null, row.StreamCode))
            .OrderBy(row => row.LabelAr, StringComparer.Ordinal)
            .ThenBy(row => row.StreamCode, StringComparer.Ordinal)
            .Select(row => new ReferenceDataOption(row.StreamCode, row.LabelAr))
            .ToList();

        List<EducationSubject> subjectRows = await db.EducationSubjects.AsNoTracking()
            .Where(row => row.IsActive)
            .ToListAsync(ct);
        List<ReferenceDataSubjectOption> subjects = subjectRows
            .OrderBy(row => row.SortOrder)
            .ThenBy(row => row.SubjectCode, StringComparer.Ordinal)
            .Select(row => new ReferenceDataSubjectOption(row.SubjectCode, row.LabelAr))
            .ToList();

        return new ReferenceDataCatalogs(cycles, levels, streams, subjects);
    }

    // ------------------------------------------------------------- read models

    public async Task<IReadOnlyList<CoefficientRuleView>> GetCoefficientsAsync(
        string schoolYear, string cycleCode, string? levelCode, string? streamCode, CancellationToken ct = default)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (!CycleCodes.IsKnown(cycle))
        {
            return Array.Empty<CoefficientRuleView>();
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Array.Empty<CoefficientRuleView>();
        }

        IQueryable<CoefficientRule> query = db.CoefficientRules.AsNoTracking()
            .Where(row => row.RuleSetId == set.Id && row.CycleCode == cycle);
        string level = (levelCode ?? string.Empty).Trim();
        if (level.Length > 0)
        {
            query = query.Where(row => row.LevelCode == level);
        }

        string stream = (streamCode ?? string.Empty).Trim();
        if (stream.Length > 0)
        {
            query = query.Where(row => row.StreamCode == stream);
        }

        List<CoefficientRule> rows = (await query.ToListAsync(ct))
            .Where(row => IsCycleReferenceLevel(cycle, row.LevelCode, allowWildcard: true))
            .ToList();
        Dictionary<string, string> labels = await LoadSubjectLabelsAsync(db, ct);

        var views = new List<CoefficientRuleView>();
        foreach (IGrouping<(string LevelCode, string StreamCode, string SubjectCode), CoefficientRule> group
                 in rows.GroupBy(row => (row.LevelCode, row.StreamCode, row.SubjectCode)))
        {
            CoefficientRule? official = group.FirstOrDefault(row => row.Source == RuleSource.Official);
            CoefficientRule? custom = group.FirstOrDefault(row => row.Source == RuleSource.Custom);
            CoefficientRule? effective = custom ?? official;
            views.Add(new CoefficientRuleView(
                cycle,
                group.Key.LevelCode,
                group.Key.StreamCode,
                group.Key.SubjectCode,
                LabelOf(labels, group.Key.SubjectCode),
                official?.Coefficient,
                custom?.Coefficient,
                effective?.Coefficient,
                effective is null ? null : SourceText(effective.Source),
                IsDrifted(official, custom)));
        }

        return views
            .OrderBy(view => view.LevelCode, StringComparer.Ordinal)
            .ThenBy(view => view.StreamCode, StringComparer.Ordinal)
            .ThenBy(view => view.SubjectCode, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<ExamCountRuleView>> GetExamCountsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (!CycleCodes.IsKnown(cycle))
        {
            return Array.Empty<ExamCountRuleView>();
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Array.Empty<ExamCountRuleView>();
        }

        List<ExamCountRule> rows = (await db.ExamCountRules.AsNoTracking()
                .Where(row => row.RuleSetId == set.Id && row.CycleCode == cycle)
                .ToListAsync(ct))
            .Where(row => IsCycleReferenceLevel(cycle, row.LevelCode, allowWildcard: true))
            .ToList();
        Dictionary<string, string> labels = await LoadSubjectLabelsAsync(db, ct);

        var views = new List<ExamCountRuleView>();
        foreach (IGrouping<(string LevelCode, string SubjectCode), ExamCountRule> group
                 in rows.GroupBy(row => (row.LevelCode, row.SubjectCode)))
        {
            ExamCountRule? official = group.FirstOrDefault(row => row.Source == RuleSource.Official);
            ExamCountRule? custom = group.FirstOrDefault(row => row.Source == RuleSource.Custom);
            ExamCountRule? effective = custom ?? official;
            views.Add(new ExamCountRuleView(
                cycle,
                group.Key.LevelCode,
                group.Key.SubjectCode,
                LabelOf(labels, group.Key.SubjectCode),
                official?.ExamCount,
                custom?.ExamCount,
                effective?.ExamCount,
                effective is null ? null : SourceText(effective.Source),
                IsDrifted(official, custom)));
        }

        return views
            .OrderBy(view => view.LevelCode, StringComparer.Ordinal)
            .ThenBy(view => view.SubjectCode, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<SubjectWeightRuleView>> GetWeightsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (!CycleCodes.IsKnown(cycle))
        {
            return Array.Empty<SubjectWeightRuleView>();
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Array.Empty<SubjectWeightRuleView>();
        }

        List<SubjectWeightRule> rows = (await db.SubjectWeightRules.AsNoTracking()
                .Where(row => row.RuleSetId == set.Id && row.CycleCode == cycle)
                .ToListAsync(ct))
            .Where(row => IsCycleReferenceLevel(cycle, row.LevelCode, allowWildcard: true))
            .ToList();
        Dictionary<string, string> labels = await LoadSubjectLabelsAsync(db, ct);

        var views = new List<SubjectWeightRuleView>();
        foreach (IGrouping<(string LevelCode, string SubjectCode), SubjectWeightRule> group
                 in rows.GroupBy(row => (row.LevelCode, row.SubjectCode)))
        {
            SubjectWeightRule? official = group.FirstOrDefault(row => row.Source == RuleSource.Official);
            SubjectWeightRule? custom = group.FirstOrDefault(row => row.Source == RuleSource.Custom);
            SubjectWeightRule? effective = custom ?? official;
            views.Add(new SubjectWeightRuleView(
                cycle,
                group.Key.LevelCode,
                group.Key.SubjectCode,
                LabelOf(labels, group.Key.SubjectCode),
                official?.ExamWeightBps,
                official?.ActivityWeightBps,
                custom?.ExamWeightBps,
                custom?.ActivityWeightBps,
                effective?.ExamWeightBps,
                effective?.ActivityWeightBps,
                effective is null ? null : SourceText(effective.Source),
                IsDrifted(official, custom)));
        }

        return views
            .OrderBy(view => view.LevelCode, StringComparer.Ordinal)
            .ThenBy(view => view.SubjectCode, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Gap list for one cycle, computed from the PERSISTED rules of the active set
    /// (official and custom alike), with the same fallbacks the resolver applies:
    /// - contexts: every active non-wildcard stream with its level (resolved by the
    ///   stream-code prefix, e.g. 2BAC for 2BACSVT), plus every active level that
    ///   has no stream of its own with stream '*' (the collegial levels);
    /// - "coefficient": no coefficient row matches the context at any of the four
    ///   resolver steps (exact, stream '*', level '*', both '*');
    /// - "weight": subjects with a coefficient in the context but no (cycle, subject)
    ///   weight row (TECHNOLOGY in the collegial cycle);
    /// - "exam_count": subjects with a coefficient in the context but no exam count
    ///   for the level or for level '*' (non-exam subjects such as CONDUCT excluded).
    /// A local correction therefore removes the gap it fills. Returns an empty list
    /// when the year has no active rule set or the cycle is unknown.
    /// </summary>
    public async Task<IReadOnlyList<MissingRuleView>> GetMissingRulesAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (!CycleCodes.IsKnown(cycle))
        {
            return Array.Empty<MissingRuleView>();
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Array.Empty<MissingRuleView>();
        }

        List<CoefficientRule> coefficients = await db.CoefficientRules.AsNoTracking()
            .Where(row => row.RuleSetId == set.Id && row.CycleCode == cycle)
            .ToListAsync(ct);
        HashSet<(string LevelCode, string SubjectCode)> weightKeys = (await db.SubjectWeightRules.AsNoTracking()
                .Where(row => row.RuleSetId == set.Id && row.CycleCode == cycle)
                .Select(row => new { row.LevelCode, row.SubjectCode })
                .ToListAsync(ct))
            .Select(row => (row.LevelCode, row.SubjectCode.ToUpperInvariant()))
            .ToHashSet();
        HashSet<(string LevelCode, string SubjectCode)> examCountKeys = (await db.ExamCountRules.AsNoTracking()
                .Where(row => row.RuleSetId == set.Id && row.CycleCode == cycle)
                .Select(row => new { row.LevelCode, row.SubjectCode })
                .ToListAsync(ct))
            .Select(row => (row.LevelCode, row.SubjectCode.ToUpperInvariant()))
            .ToHashSet();
        Dictionary<string, string> labels = await LoadSubjectLabelsAsync(db, ct);

        List<(string LevelCode, string StreamCode)> contexts = await BuildRuleContextsAsync(db, cycle, ct);
        var gaps = new List<MissingRuleView>();
        foreach ((string level, string stream) in contexts)
        {
            List<string> subjects = coefficients
                .Where(row => (row.LevelCode == level || row.LevelCode == Wildcard)
                    && (string.Equals(row.StreamCode, stream, StringComparison.OrdinalIgnoreCase)
                        || row.StreamCode == Wildcard))
                .Select(row => row.SubjectCode.ToUpperInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (subjects.Count == 0)
            {
                gaps.Add(new MissingRuleView(cycle, level, stream, MissingRuleKinds.Coefficient));
                continue;
            }

            List<string> withoutWeight = subjects
                .Where(subject => !weightKeys.Contains((level, subject))
                    && !weightKeys.Contains((Wildcard, subject)))
                .ToList();
            if (withoutWeight.Count > 0)
            {
                gaps.Add(new MissingRuleView(
                    cycle, level, stream, MissingRuleKinds.Weight, SubjectOptions(withoutWeight, labels)));
            }

            // Non-exam subjects (CONDUCT) have no exam count by nature: not a gap.
            List<string> withoutExamCount = subjects
                .Where(subject => !SubjectCatalog.IsNonExamSubject(subject)
                    && !examCountKeys.Contains((level, subject))
                    && !examCountKeys.Contains((Wildcard, subject)))
                .ToList();
            if (withoutExamCount.Count > 0)
            {
                gaps.Add(new MissingRuleView(
                    cycle, level, stream, MissingRuleKinds.ExamCount, SubjectOptions(withoutExamCount, labels)));
            }
        }

        return gaps
            .OrderBy(view => view.LevelCode, StringComparer.Ordinal)
            .ThenBy(view => view.StreamCode, StringComparer.Ordinal)
            .ThenBy(view => view.Kind, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The (level, stream) pairs a section of this cycle can resolve against: each
    /// active stream under the longest level code it starts with, then each level
    /// without a stream under '*'. Streams that match no level are skipped.
    /// </summary>
    internal static async Task<List<(string LevelCode, string StreamCode)>> BuildRuleContextsAsync(
        Pencil2DbContext db, string cycle, CancellationToken ct)
    {
        List<string> levels = (await db.EducationLevels.AsNoTracking()
                .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
                .Select(row => row.LevelCode)
                .ToListAsync(ct))
            .Where(level => IsCycleReferenceLevel(cycle, level))
            .ToList();
        List<string> streams = (await db.StreamMasters.AsNoTracking()
                .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
                .Select(row => row.StreamCode)
                .ToListAsync(ct))
            .Where(stream => ReferenceDataCycleLevels.StreamBelongsToLevel(cycle, null, stream))
            .ToList();

        List<string> byLength = levels
            .OrderByDescending(code => code.Length)
            .ThenBy(code => code, StringComparer.Ordinal)
            .ToList();
        var contexts = new List<(string LevelCode, string StreamCode)>();
        var levelsWithStreams = new HashSet<string>(StringComparer.Ordinal);
        foreach (string stream in streams)
        {
            string? level = byLength.FirstOrDefault(
                prefix => stream.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (level is null)
            {
                continue;
            }

            levelsWithStreams.Add(level);
            contexts.Add((level, stream));
        }

        foreach (string level in levels.Where(level => !levelsWithStreams.Contains(level)))
        {
            contexts.Add((level, Wildcard));
        }

        return contexts;
    }

    private static List<ReferenceDataSubjectOption> SubjectOptions(
        IEnumerable<string> subjectCodes, Dictionary<string, string> labels) =>
        subjectCodes
            .OrderBy(code => code, StringComparer.Ordinal)
            .Select(code => new ReferenceDataSubjectOption(code, LabelOf(labels, code)))
            .ToList();

    /// <summary>
    /// Official + custom labels for the cycle's levels and streams plus the subject
    /// catalog. A row is custom when its source is 'custom'; the official label comes
    /// from <see cref="LookupSeedData"/> because the custom write overwrote the stored
    /// label. '*' sentinel rows and inactive rows are not returned.
    /// </summary>
    public async Task<IReadOnlyList<LookupLabelView>> GetLabelsAsync(string cycleCode, CancellationToken ct = default)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (!CycleCodes.IsKnown(cycle))
        {
            return Array.Empty<LookupLabelView>();
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        List<EducationLevel> levels = (await db.EducationLevels.AsNoTracking()
                .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
                .OrderBy(row => row.SortOrder)
                .ThenBy(row => row.LevelCode)
                .ToListAsync(ct))
            .Where(level => IsCycleReferenceLevel(cycle, level.LevelCode))
            .ToList();
        List<StreamMaster> streams = (await db.StreamMasters.AsNoTracking()
                .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
                .OrderBy(row => row.LabelAr)
                .ThenBy(row => row.StreamCode)
                .ToListAsync(ct))
            .Where(stream => ReferenceDataCycleLevels.StreamBelongsToLevel(cycle, null, stream.StreamCode))
            .ToList();
        List<EducationSubject> subjects = await db.EducationSubjects.AsNoTracking()
            .Where(row => row.IsActive)
            .OrderBy(row => row.SortOrder)
            .ThenBy(row => row.SubjectCode)
            .ToListAsync(ct);

        var views = new List<LookupLabelView>();
        foreach (EducationLevel level in levels)
        {
            SeedLevelLabels.TryGetValue((level.CycleCode, level.LevelCode), out string? official);
            views.Add(LabelView(
                ReferenceDataTables.Levels, level.LevelCode, cycle, official ?? level.LabelAr, level.LabelAr, level.Source));
        }

        foreach (StreamMaster stream in streams)
        {
            SeedStreamLabels.TryGetValue((stream.CycleCode, stream.StreamCode), out string? official);
            views.Add(LabelView(
                ReferenceDataTables.Streams, stream.StreamCode, cycle, official ?? stream.LabelAr, stream.LabelAr, stream.Source));
        }

        foreach (EducationSubject subject in subjects)
        {
            SeedSubjectLabels.TryGetValue(subject.SubjectCode, out string? official);
            views.Add(LabelView(
                ReferenceDataTables.Subjects, subject.SubjectCode, null, official ?? subject.LabelAr, subject.LabelAr, subject.Source));
        }

        return views;
    }

    public async Task<IReadOnlyList<RuleChangeLogView>> GetChangeLogAsync(int limit = 200, CancellationToken ct = default)
    {
        if (limit <= 0)
        {
            return Array.Empty<RuleChangeLogView>();
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        List<RuleChangeLog> rows = await db.RuleChangeLogs.AsNoTracking()
            .OrderByDescending(row => row.ChangedAt)
            .ThenByDescending(row => row.Id)
            .Take(limit)
            .ToListAsync(ct);

        return rows
            .Select(row => new RuleChangeLogView(
                row.Id,
                row.ChangedAt,
                row.ChangedBy,
                row.TableName,
                row.RuleSetId,
                row.EntityKey,
                row.Action,
                row.OldValue,
                row.NewValue,
                row.Reason,
                row.MemoRef))
            .ToList();
    }

    // ------------------------------------------------------------ custom writes

    public async Task<RuleEditResult> UpsertCustomCoefficientAsync(
        string schoolYear, CoefficientEdit edit, string? reason, string? memoRef, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (!CanEditRules)
        {
            return Forbidden();
        }
        RequireRuleWrite(schoolYear, edit.CycleCode);

        string cycle = (edit.CycleCode ?? string.Empty).Trim();
        string level = NormalizeRuleCode(edit.LevelCode);
        string stream = NormalizeRuleCode(edit.StreamCode);
        string subject = NormalizeSubject(edit.SubjectCode);
        int coefficient = edit.Coefficient;
        RuleSaveRequest request = NewRequest(schoolYear, reason);
        request.Coefficients.Add(new CoefficientEdit
        {
            CycleCode = cycle,
            LevelCode = level,
            StreamCode = stream,
            SubjectCode = subject,
            Coefficient = coefficient,
        });

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Unavailable();
        }

        string? error = StageRuleEditing.Validate(request, ToPayloadRuleSet(set));
        if (error is not null)
        {
            return Fail(error);
        }

        if (!await CoefficientKeyExistsAsync(db, cycle, level, stream, subject, ct))
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        return await RuleRevisionPublisher.InTransactionAsync(db, async () =>
        {
            set = await RequireSameActiveSetAsync(db, set, ct);
            CoefficientRule? original = await db.CoefficientRules.AsNoTracking().FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id
                    && row.CycleCode == cycle
                    && row.LevelCode == level
                    && row.StreamCode == stream
                    && row.SubjectCode == subject
                    && row.Source == RuleSource.Custom,
                ct);
            CoefficientRule? official = await db.CoefficientRules.AsNoTracking().FirstOrDefaultAsync(row =>
                row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                && row.StreamCode == stream && row.SubjectCode == subject
                && row.Source == RuleSource.Official, ct);
            if (original?.Coefficient == coefficient
                || (original is null && official?.Coefficient == coefficient))
            {
                return Ok();
            }
            CoefficientRule? old = original ?? official;
            string? oldValue = old is null ? null : CoefficientJson(old);
            RuleSet previous = set;
            set = await RuleRevisionPublisher.CloneDraftAsync(db, previous, CurrentUserName, reason!, ct);
            CoefficientRule? custom = await db.CoefficientRules.FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                    && row.StreamCode == stream && row.SubjectCode == subject && row.Source == RuleSource.Custom, ct);
            if (custom is null)
            {
                custom = new CoefficientRule
                {
                    RuleSetId = set.Id,
                    CycleCode = cycle,
                    LevelCode = level,
                    StreamCode = stream,
                    SubjectCode = subject,
                    Coefficient = coefficient,
                    Source = RuleSource.Custom,
                };
                db.CoefficientRules.Add(custom);
            }
            else
            {
                custom.Coefficient = coefficient;
            }

            custom.UpdatedBy = CurrentUserName;
            custom.Reason = reason;
            db.RuleChangeLogs.Add(Log(
                db,
                ReferenceDataTables.Coefficients,
                set.Id,
                CoefficientKey(cycle, level, stream, subject),
                RuleChangeActions.UpsertCustom,
                oldValue,
                CoefficientJson(custom),
                reason,
                memoRef));
            await RuleRevisionPublisher.PublishAsync(db, set, previous, ct);
            return Ok();
        }, ct);
    }

    public async Task<RuleEditResult> UpsertCustomExamCountAsync(
        string schoolYear, ExamCountEdit edit, string? reason, string? memoRef, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (!CanEditRules)
        {
            return Forbidden();
        }
        RequireRuleWrite(schoolYear, edit.CycleCode);

        string cycle = (edit.CycleCode ?? string.Empty).Trim();
        string level = NormalizeRuleCode(edit.LevelCode);
        string subject = NormalizeSubject(edit.SubjectCode);
        int examCount = edit.ExamCount;
        RuleSaveRequest request = NewRequest(schoolYear, reason);
        request.ExamCounts.Add(new ExamCountEdit
        {
            CycleCode = cycle,
            LevelCode = level,
            SubjectCode = subject,
            ExamCount = examCount,
        });

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Unavailable();
        }

        string? error = StageRuleEditing.Validate(request, ToPayloadRuleSet(set));
        if (error is not null)
        {
            return Fail(error);
        }

        if (!await ExamCountKeyExistsAsync(db, cycle, level, subject, ct))
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        return await RuleRevisionPublisher.InTransactionAsync(db, async () =>
        {
            set = await RequireSameActiveSetAsync(db, set, ct);
            ExamCountRule? original = await db.ExamCountRules.AsNoTracking().FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id
                    && row.CycleCode == cycle
                    && row.LevelCode == level
                    && row.SubjectCode == subject
                    && row.Source == RuleSource.Custom,
                ct);
            ExamCountRule? official = await db.ExamCountRules.AsNoTracking().FirstOrDefaultAsync(row =>
                row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                && row.SubjectCode == subject && row.Source == RuleSource.Official, ct);
            if (original?.ExamCount == examCount
                || (original is null && official?.ExamCount == examCount))
            {
                return Ok();
            }
            ExamCountRule? old = original ?? official;
            string? oldValue = old is null ? null : ExamCountJson(old);
            RuleSet previous = set;
            set = await RuleRevisionPublisher.CloneDraftAsync(db, previous, CurrentUserName, reason!, ct);
            ExamCountRule? custom = await db.ExamCountRules.FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                    && row.SubjectCode == subject && row.Source == RuleSource.Custom, ct);
            if (custom is null)
            {
                custom = new ExamCountRule
                {
                    RuleSetId = set.Id,
                    CycleCode = cycle,
                    LevelCode = level,
                    SubjectCode = subject,
                    ExamCount = examCount,
                    Source = RuleSource.Custom,
                };
                db.ExamCountRules.Add(custom);
            }
            else
            {
                custom.ExamCount = examCount;
            }

            custom.UpdatedBy = CurrentUserName;
            custom.Reason = reason;
            db.RuleChangeLogs.Add(Log(
                db,
                ReferenceDataTables.ExamCounts,
                set.Id,
                ExamCountKey(cycle, level, subject),
                RuleChangeActions.UpsertCustom,
                oldValue,
                ExamCountJson(custom),
                reason,
                memoRef));
            await RuleRevisionPublisher.PublishAsync(db, set, previous, ct);
            return Ok();
        }, ct);
    }

    public async Task<RuleEditResult> UpsertCustomWeightAsync(
        string schoolYear, SubjectWeightEdit edit, string? reason, string? memoRef, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (!CanEditRules)
        {
            return Forbidden();
        }
        RequireRuleWrite(schoolYear, edit.CycleCode);

        string cycle = (edit.CycleCode ?? string.Empty).Trim();
        string level = NormalizeRuleCode(edit.LevelCode);
        string subject = NormalizeSubject(edit.SubjectCode);
        int examWeight = edit.ExamWeightBps;
        int activityWeight = edit.ActivityWeightBps;
        RuleSaveRequest request = NewRequest(schoolYear, reason);
        request.Weights.Add(new SubjectWeightEdit
        {
            CycleCode = cycle,
            LevelCode = level,
            SubjectCode = subject,
            ExamWeightBps = examWeight,
            ActivityWeightBps = activityWeight,
        });

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Unavailable();
        }

        string? error = StageRuleEditing.Validate(request, ToPayloadRuleSet(set));
        if (error is not null)
        {
            return Fail(error);
        }

        if (!await WeightKeyExistsAsync(db, cycle, level, subject, ct))
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        return await RuleRevisionPublisher.InTransactionAsync(db, async () =>
        {
            set = await RequireSameActiveSetAsync(db, set, ct);
            SubjectWeightRule? original = await db.SubjectWeightRules.AsNoTracking().FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id
                    && row.CycleCode == cycle
                    && row.LevelCode == level
                    && row.SubjectCode == subject
                    && row.Source == RuleSource.Custom,
                ct);
            SubjectWeightRule? official = await db.SubjectWeightRules.AsNoTracking().FirstOrDefaultAsync(row =>
                row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                && row.SubjectCode == subject && row.Source == RuleSource.Official, ct);
            SubjectWeightRule? old = original ?? official;
            if (old?.ExamWeightBps == examWeight
                && old.ActivityWeightBps == activityWeight)
            {
                return Ok();
            }
            string? oldValue = old is null ? null : WeightJson(old);
            RuleSet previous = set;
            set = await RuleRevisionPublisher.CloneDraftAsync(db, previous, CurrentUserName, reason!, ct);
            SubjectWeightRule? custom = await db.SubjectWeightRules.FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                    && row.SubjectCode == subject && row.Source == RuleSource.Custom, ct);
            if (custom is null)
            {
                custom = new SubjectWeightRule
                {
                    RuleSetId = set.Id,
                    CycleCode = cycle,
                    LevelCode = level,
                    SubjectCode = subject,
                    ExamWeightBps = examWeight,
                    ActivityWeightBps = activityWeight,
                    Source = RuleSource.Custom,
                };
                db.SubjectWeightRules.Add(custom);
            }
            else
            {
                custom.ExamWeightBps = examWeight;
                custom.ActivityWeightBps = activityWeight;
            }

            custom.UpdatedBy = CurrentUserName;
            custom.Reason = reason;
            db.RuleChangeLogs.Add(Log(
                db,
                ReferenceDataTables.Weights,
                set.Id,
                WeightKey(cycle, level, subject),
                RuleChangeActions.UpsertCustom,
                oldValue,
                WeightJson(custom),
                reason,
                memoRef));
            await RuleRevisionPublisher.PublishAsync(db, set, previous, ct);
            return Ok();
        }, ct);
    }

    // ---------------------------------------------------------------- resets

    public async Task<RuleEditResult> ResetCoefficientToOfficialAsync(
        string schoolYear, string cycleCode, string levelCode, string streamCode, string subjectCode,
        string? reason, string? memoRef, CancellationToken ct = default)
    {
        if (!CanEditRules)
        {
            return Forbidden();
        }
        RequireRuleWrite(schoolYear, cycleCode);

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Fail(StageRuleErrorCodes.ReasonRequired);
        }

        string cycle = (cycleCode ?? string.Empty).Trim();
        string level = NormalizeRuleCode(levelCode);
        string stream = NormalizeRuleCode(streamCode);
        string subject = NormalizeSubject(subjectCode);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Unavailable();
        }

        return await RuleRevisionPublisher.InTransactionAsync(db, async () =>
        {
            set = await RequireSameActiveSetAsync(db, set, ct);
            CoefficientRule? custom = await db.CoefficientRules.AsNoTracking().FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id
                    && row.CycleCode == cycle
                    && row.LevelCode == level
                    && row.StreamCode == stream
                    && row.SubjectCode == subject
                    && row.Source == RuleSource.Custom,
                ct);
            if (custom is null)
            {
                return Ok();
            }

            string oldValue = CoefficientJson(custom);
            CoefficientRule? official = await db.CoefficientRules.AsNoTracking().FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                    && row.StreamCode == stream && row.SubjectCode == subject && row.Source == RuleSource.Official, ct);
            string? newValue = official is null ? null : CoefficientJson(official);
            RuleSet previous = set;
            set = await RuleRevisionPublisher.CloneDraftAsync(db, previous, CurrentUserName, reason, ct);
            custom = await db.CoefficientRules.SingleAsync(
                row => row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                    && row.StreamCode == stream && row.SubjectCode == subject && row.Source == RuleSource.Custom, ct);
            custom.DeletedAt = RuleCorrectionPlan.Current?.ResetTime(db) ?? db.UtcNow;
            db.RuleChangeLogs.Add(Log(
                db,
                ReferenceDataTables.Coefficients,
                set.Id,
                CoefficientKey(cycle, level, stream, subject),
                RuleChangeActions.ResetOfficial,
                oldValue,
                newValue,
                reason,
                memoRef));
            await RuleRevisionPublisher.PublishAsync(db, set, previous, ct);
            return Ok();
        }, ct);
    }

    public async Task<RuleEditResult> ResetExamCountToOfficialAsync(
        string schoolYear, string cycleCode, string levelCode, string subjectCode,
        string? reason, string? memoRef, CancellationToken ct = default)
    {
        if (!CanEditRules)
        {
            return Forbidden();
        }
        RequireRuleWrite(schoolYear, cycleCode);

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Fail(StageRuleErrorCodes.ReasonRequired);
        }

        string cycle = (cycleCode ?? string.Empty).Trim();
        string level = NormalizeRuleCode(levelCode);
        string subject = NormalizeSubject(subjectCode);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Unavailable();
        }

        return await RuleRevisionPublisher.InTransactionAsync(db, async () =>
        {
            set = await RequireSameActiveSetAsync(db, set, ct);
            ExamCountRule? custom = await db.ExamCountRules.AsNoTracking().FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id
                    && row.CycleCode == cycle
                    && row.LevelCode == level
                    && row.SubjectCode == subject
                    && row.Source == RuleSource.Custom,
                ct);
            if (custom is null)
            {
                return Ok();
            }

            string oldValue = ExamCountJson(custom);
            ExamCountRule? official = await db.ExamCountRules.AsNoTracking().FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                    && row.SubjectCode == subject && row.Source == RuleSource.Official, ct);
            string? newValue = official is null ? null : ExamCountJson(official);
            RuleSet previous = set;
            set = await RuleRevisionPublisher.CloneDraftAsync(db, previous, CurrentUserName, reason, ct);
            custom = await db.ExamCountRules.SingleAsync(
                row => row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                    && row.SubjectCode == subject && row.Source == RuleSource.Custom, ct);
            custom.DeletedAt = RuleCorrectionPlan.Current?.ResetTime(db) ?? db.UtcNow;
            db.RuleChangeLogs.Add(Log(
                db,
                ReferenceDataTables.ExamCounts,
                set.Id,
                ExamCountKey(cycle, level, subject),
                RuleChangeActions.ResetOfficial,
                oldValue,
                newValue,
                reason,
                memoRef));
            await RuleRevisionPublisher.PublishAsync(db, set, previous, ct);
            return Ok();
        }, ct);
    }

    public async Task<RuleEditResult> ResetWeightToOfficialAsync(
        string schoolYear, string cycleCode, string levelCode, string subjectCode,
        string? reason, string? memoRef, CancellationToken ct = default)
    {
        if (!CanEditRules)
        {
            return Forbidden();
        }
        RequireRuleWrite(schoolYear, cycleCode);

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Fail(StageRuleErrorCodes.ReasonRequired);
        }

        string cycle = (cycleCode ?? string.Empty).Trim();
        string level = NormalizeRuleCode(levelCode);
        string subject = NormalizeSubject(subjectCode);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        RuleSet? set = await FindActiveSetAsync(db, schoolYear, ct);
        if (set is null)
        {
            return Unavailable();
        }

        return await RuleRevisionPublisher.InTransactionAsync(db, async () =>
        {
            set = await RequireSameActiveSetAsync(db, set, ct);
            SubjectWeightRule? custom = await db.SubjectWeightRules.AsNoTracking().FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id
                    && row.CycleCode == cycle
                    && row.LevelCode == level
                    && row.SubjectCode == subject
                    && row.Source == RuleSource.Custom,
                ct);
            if (custom is null)
            {
                return Ok();
            }

            string oldValue = WeightJson(custom);
            SubjectWeightRule? official = await db.SubjectWeightRules.AsNoTracking().FirstOrDefaultAsync(
                row => row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                    && row.SubjectCode == subject && row.Source == RuleSource.Official, ct);
            string? newValue = official is null ? null : WeightJson(official);
            RuleSet previous = set;
            set = await RuleRevisionPublisher.CloneDraftAsync(db, previous, CurrentUserName, reason, ct);
            custom = await db.SubjectWeightRules.SingleAsync(
                row => row.RuleSetId == set.Id && row.CycleCode == cycle && row.LevelCode == level
                    && row.SubjectCode == subject && row.Source == RuleSource.Custom, ct);
            custom.DeletedAt = RuleCorrectionPlan.Current?.ResetTime(db) ?? db.UtcNow;
            db.RuleChangeLogs.Add(Log(
                db,
                ReferenceDataTables.Weights,
                set.Id,
                WeightKey(cycle, level, subject),
                RuleChangeActions.ResetOfficial,
                oldValue,
                newValue,
                reason,
                memoRef));
            await RuleRevisionPublisher.PublishAsync(db, set, previous, ct);
            return Ok();
        }, ct);
    }

    // ---------------------------------------------------------------- labels

    public async Task<RuleEditResult> UpdateLabelAsync(
        string schoolYear, string tableName, string code, string? cycleCode, string labelAr,
        string? reason, string? memoRef, CancellationToken ct = default)
    {
        if (!CanEditRules)
        {
            return Forbidden();
        }
        RequireRuleWrite(schoolYear, cycleCode);

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Fail(StageRuleErrorCodes.ReasonRequired);
        }

        string label = (labelAr ?? string.Empty).Trim();
        string table = NormalizeCatalogTable(tableName);
        string catalogCode = (code ?? string.Empty).Trim();
        if (label.Length == 0 || table.Length == 0 || catalogCode.Length == 0)
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        await using IDbContextTransaction? transaction = _db.HasActiveUnit
            ? null
            : await db.Database.BeginTransactionAsync(ct);
        RuleEditResult result;
        switch (table)
        {
            case ReferenceDataTables.Levels:
                result = await UpdateLevelLabelAsync(db, cycleCode, catalogCode, label, reason, memoRef, ct);
                break;
            case ReferenceDataTables.Streams:
                result = await UpdateStreamLabelAsync(db, cycleCode, catalogCode, label, reason, memoRef, ct);
                break;
            default:
                result = await UpdateSubjectLabelAsync(db, catalogCode, label, reason, memoRef, ct);
                break;
        }

        if (!result.Ok)
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(ct);
            }

            return result;
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
        return Ok();
    }

    public async Task<RuleEditResult> ResetLabelAsync(
        string schoolYear, string tableName, string code, string? cycleCode,
        string? reason, string? memoRef, CancellationToken ct = default)
    {
        if (!CanEditRules)
        {
            return Forbidden();
        }
        RequireRuleWrite(schoolYear, cycleCode);

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Fail(StageRuleErrorCodes.ReasonRequired);
        }

        string table = NormalizeCatalogTable(tableName);
        string catalogCode = (code ?? string.Empty).Trim();
        if (table.Length == 0 || catalogCode.Length == 0)
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        await using IDbContextTransaction? transaction = _db.HasActiveUnit
            ? null
            : await db.Database.BeginTransactionAsync(ct);
        RuleEditResult result;
        switch (table)
        {
            case ReferenceDataTables.Levels:
                result = await ResetLevelLabelAsync(db, cycleCode, catalogCode, reason, memoRef, ct);
                break;
            case ReferenceDataTables.Streams:
                result = await ResetStreamLabelAsync(db, cycleCode, catalogCode, reason, memoRef, ct);
                break;
            default:
                result = await ResetSubjectLabelAsync(db, catalogCode, reason, memoRef, ct);
                break;
        }

        if (!result.Ok)
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(ct);
            }

            return result;
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
        return Ok();
    }

    private async Task<RuleEditResult> UpdateLevelLabelAsync(
        Pencil2DbContext db, string? cycleCode, string code, string label,
        string? reason, string? memoRef, CancellationToken ct)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (!IsCycleReferenceLevel(cycle, code))
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        EducationLevel? row = await db.EducationLevels.FirstOrDefaultAsync(
            level => level.CycleCode == cycle && level.LevelCode == code && !level.IsWildcard, ct);
        if (row is null)
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        string oldValue = LevelJson(row);
        row.LabelAr = label;
        row.LabelFr = null;
        row.Source = RuleSource.Custom;
        db.RuleChangeLogs.Add(Log(
            db,
            ReferenceDataTables.Levels,
            null,
            LevelKey(cycle, code),
            RuleChangeActions.LabelUpdate,
            oldValue,
            LevelJson(row),
            reason,
            memoRef));
        return Ok();
    }

    private async Task<RuleEditResult> ResetLevelLabelAsync(
        Pencil2DbContext db, string? cycleCode, string code, string? reason, string? memoRef, CancellationToken ct)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (!IsCycleReferenceLevel(cycle, code))
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        EducationLevel? row = await db.EducationLevels.FirstOrDefaultAsync(
            level => level.CycleCode == cycle && level.LevelCode == code && !level.IsWildcard, ct);
        if (row is null)
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        string oldValue = LevelJson(row);
        row.Source = null;
        row.LabelFr = null;
        if (SeedLevelLabels.TryGetValue((cycle, code), out string? official) && official is not null)
        {
            row.LabelAr = official;
        }

        db.RuleChangeLogs.Add(Log(
            db,
            ReferenceDataTables.Levels,
            null,
            LevelKey(cycle, code),
            RuleChangeActions.LabelReset,
            oldValue,
            LevelJson(row),
            reason,
            memoRef));
        return Ok();
    }

    private async Task<RuleEditResult> UpdateStreamLabelAsync(
        Pencil2DbContext db, string? cycleCode, string code, string label,
        string? reason, string? memoRef, CancellationToken ct)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        StreamMaster? row = await db.StreamMasters.FirstOrDefaultAsync(
            stream => stream.CycleCode == cycle && stream.StreamCode == code && !stream.IsWildcard, ct);
        if (row is null)
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        string oldValue = StreamJson(row);
        row.LabelAr = label;
        row.Source = RuleSource.Custom;
        db.RuleChangeLogs.Add(Log(
            db,
            ReferenceDataTables.Streams,
            null,
            StreamKey(cycle, code),
            RuleChangeActions.LabelUpdate,
            oldValue,
            StreamJson(row),
            reason,
            memoRef));
        return Ok();
    }

    private async Task<RuleEditResult> ResetStreamLabelAsync(
        Pencil2DbContext db, string? cycleCode, string code, string? reason, string? memoRef, CancellationToken ct)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        StreamMaster? row = await db.StreamMasters.FirstOrDefaultAsync(
            stream => stream.CycleCode == cycle && stream.StreamCode == code && !stream.IsWildcard, ct);
        if (row is null)
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        string oldValue = StreamJson(row);
        row.Source = null;
        if (SeedStreamLabels.TryGetValue((cycle, code), out string? official) && official is not null)
        {
            row.LabelAr = official;
        }

        db.RuleChangeLogs.Add(Log(
            db,
            ReferenceDataTables.Streams,
            null,
            StreamKey(cycle, code),
            RuleChangeActions.LabelReset,
            oldValue,
            StreamJson(row),
            reason,
            memoRef));
        return Ok();
    }

    private async Task<RuleEditResult> UpdateSubjectLabelAsync(
        Pencil2DbContext db, string code, string label, string? reason, string? memoRef, CancellationToken ct)
    {
        EducationSubject? row = await db.EducationSubjects.FirstOrDefaultAsync(
            subject => subject.SubjectCode == code, ct);
        if (row is null)
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        string oldValue = SubjectJson(row);
        row.LabelAr = label;
        row.LabelFr = null;
        row.Source = RuleSource.Custom;
        db.RuleChangeLogs.Add(Log(
            db,
            ReferenceDataTables.Subjects,
            null,
            SubjectKey(code),
            RuleChangeActions.LabelUpdate,
            oldValue,
            SubjectJson(row),
            reason,
            memoRef));
        return Ok();
    }

    private async Task<RuleEditResult> ResetSubjectLabelAsync(
        Pencil2DbContext db, string code, string? reason, string? memoRef, CancellationToken ct)
    {
        EducationSubject? row = await db.EducationSubjects.FirstOrDefaultAsync(
            subject => subject.SubjectCode == code, ct);
        if (row is null)
        {
            return Fail(StageRuleErrorCodes.RulesInputInvalid);
        }

        string oldValue = SubjectJson(row);
        row.Source = null;
        row.LabelFr = null;
        if (SeedSubjectLabels.TryGetValue(code, out string? official) && official is not null)
        {
            row.LabelAr = official;
        }

        db.RuleChangeLogs.Add(Log(
            db,
            ReferenceDataTables.Subjects,
            null,
            SubjectKey(code),
            RuleChangeActions.LabelReset,
            oldValue,
            SubjectJson(row),
            reason,
            memoRef));
        return Ok();
    }

    // --------------------------------------------------------------- helpers

    /// <summary>
    /// Drift definition (Task 6): a custom row and an official row exist for the same
    /// natural key AND the official row was updated after the custom one — i.e. a
    /// newer national seed arrived after the local correction was made.
    /// </summary>
    private static bool IsDrifted(CoefficientRule? official, CoefficientRule? custom) =>
        official is not null && custom is not null && official.UpdatedAt > custom.UpdatedAt;

    private static bool IsDrifted(ExamCountRule? official, ExamCountRule? custom) =>
        official is not null && custom is not null && official.UpdatedAt > custom.UpdatedAt;

    private static bool IsDrifted(SubjectWeightRule? official, SubjectWeightRule? custom) =>
        official is not null && custom is not null && official.UpdatedAt > custom.UpdatedAt;

    private static async Task<RuleSet> RequireSameActiveSetAsync(
        Pencil2DbContext db, RuleSet expected, CancellationToken ct)
    {
        RuleSet? active = await FindActiveSetAsync(db, expected.SchoolYear, ct);
        if (active is null || active.Id != expected.Id || active.Revision != expected.Revision)
        {
            throw new BusinessRuleException(
                StageRuleErrorCodes.GetMessage(StageRuleErrorCodes.InvalidRuleVersion),
                StageRuleErrorCodes.InvalidRuleVersion);
        }

        return active;
    }

    private static async Task<RuleSet?> FindActiveSetAsync(
        Pencil2DbContext db, string? schoolYear, CancellationToken ct)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        if (year.Length == 0)
        {
            return null;
        }

        return await db.RuleSets.AsNoTracking()
            .Where(row => row.SchoolYear == year && row.Status == RuleSetStatuses.Active)
            .OrderByDescending(row => row.Revision)
            .ThenByDescending(row => row.Id)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Adapts the EF header to the pure domain payload consumed by StageRuleEditing.Validate.</summary>
    private static StageRuleSet ToPayloadRuleSet(RuleSet set) => new()
    {
        Id = set.Id,
        SchoolYear = set.SchoolYear,
        Revision = set.Revision,
        Status = set.Status,
        CreatedBy = set.CreatedBy,
        Reason = set.Reason,
    };

    private static async Task<bool> CoefficientKeyExistsAsync(
        Pencil2DbContext db, string cycle, string level, string stream, string subject, CancellationToken ct) =>
        StreamBelongsToLevel(cycle, level, stream)
        && await LevelExistsAsync(db, cycle, level, ct)
        && await StreamExistsAsync(db, cycle, stream, ct)
        && await SubjectExistsAsync(db, subject, ct);

    private static async Task<bool> ExamCountKeyExistsAsync(
        Pencil2DbContext db, string cycle, string level, string subject, CancellationToken ct) =>
        await LevelExistsAsync(db, cycle, level, ct)
        && await SubjectExistsAsync(db, subject, ct);

    private static async Task<bool> WeightKeyExistsAsync(
        Pencil2DbContext db, string cycle, string level, string subject, CancellationToken ct) =>
        await LevelExistsAsync(db, cycle, level, ct)
        && await SubjectExistsAsync(db, subject, ct);

    /// <summary>
    /// Qualifiant stream codes carry their level prefix (TCS → TC, 2BACSP → 2BAC), so a
    /// concrete (level, stream) pair must agree; wildcards and other cycles are not checked.
    /// </summary>
    private static bool StreamBelongsToLevel(string cycle, string level, string stream) =>
        !string.Equals(cycle, CycleCodes.Qualifiant, StringComparison.Ordinal)
        || level == Wildcard
        || stream == Wildcard
        || stream.StartsWith(level, StringComparison.OrdinalIgnoreCase);

    private static Task<bool> LevelExistsAsync(
        Pencil2DbContext db, string cycle, string level, CancellationToken ct)
    {
        if (!IsCycleReferenceLevel(cycle, level, allowWildcard: true))
        {
            return Task.FromResult(false);
        }

        return level == Wildcard
            ? db.EducationLevels.AnyAsync(row => row.CycleCode == cycle && row.LevelCode == Wildcard, ct)
            : db.EducationLevels.AnyAsync(
                row => row.CycleCode == cycle && row.LevelCode == level && !row.IsWildcard, ct);
    }

    private static Task<bool> StreamExistsAsync(
        Pencil2DbContext db, string cycle, string stream, CancellationToken ct) =>
        stream == Wildcard
            ? db.StreamMasters.AnyAsync(row => row.CycleCode == cycle && row.StreamCode == Wildcard, ct)
            : db.StreamMasters.AnyAsync(
                row => row.CycleCode == cycle && row.StreamCode == stream && !row.IsWildcard, ct);

    private static Task<bool> SubjectExistsAsync(Pencil2DbContext db, string subject, CancellationToken ct) =>
        db.EducationSubjects.AnyAsync(row => row.SubjectCode == subject, ct);

    private static async Task<Dictionary<string, string>> LoadSubjectLabelsAsync(
        Pencil2DbContext db, CancellationToken ct)
    {
        List<EducationSubject> subjects = await db.EducationSubjects.AsNoTracking().ToListAsync(ct);
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (EducationSubject subject in subjects)
        {
            labels[subject.SubjectCode] = subject.LabelAr;
        }

        return labels;
    }

    private static string LabelOf(Dictionary<string, string> labels, string code) =>
        labels.TryGetValue(code, out string? label) ? label : code;

    /// <summary>Blank level/stream codes mean the '*' rule sentinel (cycle-wide rows).</summary>
    private static string NormalizeRuleCode(string? value)
    {
        string code = (value ?? string.Empty).Trim();
        return code.Length == 0 ? Wildcard : code;
    }

    private static string NormalizeSubject(string? value) =>
        (value ?? string.Empty).Trim().ToUpperInvariant();

    private static string NormalizeCatalogTable(string? tableName)
    {
        string table = (tableName ?? string.Empty).Trim().ToLowerInvariant();
        return ReferenceDataTables.IsCatalogTable(table) ? table : string.Empty;
    }

    private string CurrentUserName =>
        string.IsNullOrWhiteSpace(_currentUser.UserName) ? "system" : _currentUser.UserName;

    private static RuleSaveRequest NewRequest(string schoolYear, string? reason) => new()
    {
        SchoolYear = (schoolYear ?? string.Empty).Trim(),
        Reason = reason,
    };

    private static RuleEditResult Ok() => new(true);

    private static RuleEditResult Fail(string code) =>
        new(false, code, StageRuleErrorCodes.GetMessage(code));

    private static RuleEditResult Forbidden() => Fail(StageRuleErrorCodes.Forbidden);

    private static RuleEditResult Unavailable() => Fail(StageRuleErrorCodes.RulesUnavailable);

    private static string SourceText(RuleSource source) =>
        source == RuleSource.Custom ? CustomSource : OfficialSource;

    private static LookupLabelView LabelView(
        string tableName, string code, string? cycleCode, string officialLabel, string storedLabel, RuleSource? source)
    {
        bool isCustom = source == RuleSource.Custom;
        return new LookupLabelView(
            tableName, code, cycleCode, officialLabel, isCustom ? storedLabel : null, storedLabel, isCustom);
    }

    private RuleChangeLog Log(
        Pencil2DbContext db,
        string tableName,
        int? ruleSetId,
        string entityKey,
        string action,
        string? oldValue,
        string? newValue,
        string? reason,
        string? memoRef) => new()
        {
            // Same clock as the rule rows' updated_at (drift compares those stamps).
            ChangedAt = RuleCorrectionPlan.Current?.LogTime(db) ?? db.UtcNow,
            ChangedBy = CurrentUserName,
            TableName = tableName,
            RuleSetId = ruleSetId,
            EntityKey = entityKey,
            Action = action,
            OldValue = oldValue,
            NewValue = newValue,
            Reason = reason,
            MemoRef = memoRef,
        };

    private static string Json(SortedDictionary<string, object?> values) =>
        JsonSerializer.Serialize(values, LogJson);

    internal static string CoefficientKey(string cycle, string level, string stream, string subject) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = cycle,
            ["level_code"] = level,
            ["stream_code"] = stream,
            ["subject_code"] = subject,
        });

    internal static string ExamCountKey(string cycle, string level, string subject) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = cycle,
            ["level_code"] = level,
            ["subject_code"] = subject,
        });

    internal static string WeightKey(string cycle, string level, string subject) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = cycle,
            ["level_code"] = level,
            ["subject_code"] = subject,
        });

    private static string LevelKey(string cycle, string code) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = cycle,
            ["level_code"] = code,
        });

    private static string StreamKey(string cycle, string code) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = cycle,
            ["stream_code"] = code,
        });

    private static string SubjectKey(string code) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["subject_code"] = code,
        });

    internal static string CoefficientJson(CoefficientRule row) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["coefficient"] = row.Coefficient,
            ["cycle_code"] = row.CycleCode,
            ["level_code"] = row.LevelCode,
            ["source"] = SourceText(row.Source),
            ["stream_code"] = row.StreamCode,
            ["subject_code"] = row.SubjectCode,
        });

    internal static string ExamCountJson(ExamCountRule row) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = row.CycleCode,
            ["exam_count"] = row.ExamCount,
            ["level_code"] = row.LevelCode,
            ["source"] = SourceText(row.Source),
            ["subject_code"] = row.SubjectCode,
        });

    internal static string WeightJson(SubjectWeightRule row) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["activity_weight_bps"] = row.ActivityWeightBps,
            ["cycle_code"] = row.CycleCode,
            ["exam_weight_bps"] = row.ExamWeightBps,
            ["level_code"] = row.LevelCode,
            ["source"] = SourceText(row.Source),
            ["subject_code"] = row.SubjectCode,
        });

    private static string LevelJson(EducationLevel row) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = row.CycleCode,
            ["label_ar"] = row.LabelAr,
            ["level_code"] = row.LevelCode,
            ["source"] = row.Source is null ? null : SourceText(row.Source.Value),
        });

    private static string StreamJson(StreamMaster row) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = row.CycleCode,
            ["label_ar"] = row.LabelAr,
            ["source"] = row.Source is null ? null : SourceText(row.Source.Value),
            ["stream_code"] = row.StreamCode,
        });

    private static string SubjectJson(EducationSubject row) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["label_ar"] = row.LabelAr,
            ["source"] = row.Source is null ? null : SourceText(row.Source.Value),
            ["subject_code"] = row.SubjectCode,
        });
}
