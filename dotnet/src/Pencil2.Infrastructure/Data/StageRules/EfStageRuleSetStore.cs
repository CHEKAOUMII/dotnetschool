// Task 5: EF-backed IStageRuleSetStore. Loads the highest active rule set of a
// school year and projects its rows for one cycle into the resolver payload types
// (Pencil2.Domain.Grading), ordered by level/stream/subject for deterministic
// output. Soft-deleted rows are excluded by the model-wide global filter, and no
// revision filter is applied — consistent with RuleProvisioner's selection rule.

using Microsoft.EntityFrameworkCore;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data.Lookups;

namespace Pencil2.Infrastructure.Data.StageRules;

/// <inheritdoc />
public sealed class EfStageRuleSetStore : IStageRuleSetStore
{
    private readonly AmbientDbScope _db;

    public EfStageRuleSetStore(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    /// <summary>
    /// Returns null when the year has no active set; otherwise the set header plus
    /// its coefficients, exam counts and weights for <paramref name="cycleCode"/>.
    /// </summary>
    public async Task<RuleSetPayload?> GetActiveAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(schoolYear) || string.IsNullOrWhiteSpace(cycleCode))
        {
            return null;
        }

        string year = schoolYear.Trim();
        string cycle = cycleCode.Trim();

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        RuleSet? set = await db.RuleSets
            .AsNoTracking()
            .Where(row => row.SchoolYear == year && row.Status == RuleSetStatuses.Active)
            .OrderByDescending(row => row.Revision)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (set is null)
        {
            return null;
        }

        return await LoadPayloadAsync(db, set, cycle, null, ct).ConfigureAwait(false);
    }

    public async Task<RuleSetPayload?> GetForCalculationAsync(
        string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(schoolYear) || string.IsNullOrWhiteSpace(cycleCode)
            || SchoolYearCalendar.FromDate(referenceDate) != schoolYear.Trim())
        {
            return null;
        }

        string year = schoolYear.Trim();
        string cycle = cycleCode.Trim();
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        List<RuleSet> sets = await db.RuleSets.AsNoTracking()
            .Where(row => row.SchoolYear == year
                && (row.Status == RuleSetStatuses.Active || row.Status == RuleSetStatuses.Closed))
            .OrderByDescending(row => row.Revision).ToListAsync(ct).ConfigureAwait(false);
        foreach (RuleSet set in sets)
        {
            RuleCyclePolicy? stored = await db.Set<RuleCyclePolicy>().AsNoTracking()
                .SingleOrDefaultAsync(row => row.RuleSetId == set.Id && row.CycleCode == cycle, ct)
                .ConfigureAwait(false);
            if (stored is null)
            {
                if (set.Status == RuleSetStatuses.Active || (set == sets[0] && sets.All(s => s.Status == RuleSetStatuses.Closed)))
                {
                    return await LoadPayloadAsync(db, set, cycle,
                        CalculationPolicy.Legacy(set.Id, set.Revision, cycle) with { ReferenceDate = referenceDate }, ct).ConfigureAwait(false);
                }
                continue;
            }

            var record = new PersistedPolicyRecord(set.Id, set.Revision, year, cycle, stored.Algorithm,
                stored.EffectiveFrom, stored.EffectiveTo, stored.SourceKind, stored.MemoRef,
                stored.SourceNote, stored.GradingJson);
            CalculationPolicy? policy = PersistedCalculationPolicy.Parse(record);
            if (policy is null)
            {
                return null;
            }
            if (policy.EffectiveFrom <= referenceDate && referenceDate <= policy.EffectiveTo)
            {
                return await LoadPayloadAsync(db, set, cycle, policy with { ReferenceDate = referenceDate }, ct).ConfigureAwait(false);
            }
        }

        return null;
    }

    public async Task<RuleSetPayload?> GetForPreviewAsync(
        string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default)
    {
        RuleSetPayload? rules = await GetForCalculationAsync(schoolYear, cycleCode, referenceDate, ct).ConfigureAwait(false);
        const string referenceYear = "2025/2026";
        if (rules is not null || schoolYear?.Trim() != referenceYear || cycleCode?.Trim() != CycleCodes.Collegial
            || SchoolYearCalendar.FromDate(referenceDate) != referenceYear)
        {
            return rules;
        }

        await using DbContextLease lease = _db.Lease();
        bool hasRecordedRules = await lease.Context.RuleSets.IgnoreQueryFilters()
            .AnyAsync(set => set.SchoolYear == referenceYear, ct).ConfigureAwait(false);
        return hasRecordedRules ? null : CreateCollegialReferencePreview();
    }

    private static RuleSetPayload? CreateCollegialReferencePreview()
    {
        // This seed version contains the 2025/2026 bulletin coefficients and
        // legacy collegial weights. A later snapshot needs its own provenance check.
        if (ReferenceDataLoader.SeedVersion != 3)
        {
            return null;
        }

        const string cycle = CycleCodes.Collegial;
        ReferenceDataSnapshot reference = ReferenceDataLoader.Load();
        return new RuleSetPayload
        {
            ReferencePreviewLabel = "معاينة بالمعاملات المرجعية والأوزان التقديرية للإعدادي 2025/2026",
            Coefficients = reference.Coefficients.Where(row => row.CycleCode == cycle)
                .Select(row => new CoefficientRuleRow
                {
                    CycleCode = cycle, LevelCode = row.LevelCode, StreamCode = row.StreamCode,
                    SubjectCode = row.SubjectCode, Coefficient = row.Coefficient,
                }).ToArray(),
            Weights = reference.Weights.Where(row => row.CycleCode == cycle)
                .Select(row => new SubjectWeightRuleRow
                {
                    CycleCode = cycle, LevelCode = row.LevelCode, SubjectCode = row.SubjectCode,
                    ExamWeightBps = row.ExamWeightBps, ActivityWeightBps = row.ActivityWeightBps,
                }).ToArray(),
        };
    }

    private static async Task<RuleSetPayload> LoadPayloadAsync(Pencil2DbContext db, RuleSet set,
        string cycle, CalculationPolicy? policy, CancellationToken ct)
    {
        int ruleSetId = set.Id;
        List<CoefficientRule> coefficients = await db.CoefficientRules
            .AsNoTracking()
            .Where(row => row.RuleSetId == ruleSetId && row.CycleCode == cycle)
            .OrderBy(row => row.LevelCode)
            .ThenBy(row => row.StreamCode)
            .ThenBy(row => row.SubjectCode)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        List<ExamCountRule> examCounts = await db.ExamCountRules
            .AsNoTracking()
            .Where(row => row.RuleSetId == ruleSetId && row.CycleCode == cycle)
            .OrderBy(row => row.LevelCode)
            .ThenBy(row => row.SubjectCode)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        List<SubjectWeightRule> weights = await db.SubjectWeightRules
            .AsNoTracking()
            .Where(row => row.RuleSetId == ruleSetId && row.CycleCode == cycle)
            .OrderBy(row => row.LevelCode)
            .ThenBy(row => row.SubjectCode)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return new RuleSetPayload
        {
            RuleSet = MapRuleSet(set),
            Coefficients = coefficients.Select(MapCoefficient).ToList(),
            ExamCounts = examCounts.Select(MapExamCount).ToList(),
            Weights = weights.Select(MapWeight).ToList(),
            CalculationPolicy = policy,
        };
    }

    private static StageRuleSet MapRuleSet(RuleSet set) => new()
    {
        Id = set.Id,
        SchoolYear = set.SchoolYear,
        Revision = set.Revision,
        Status = set.Status,
        CreatedBy = set.CreatedBy,
        Reason = set.Reason,
    };

    private static CoefficientRuleRow MapCoefficient(CoefficientRule row) => new()
    {
        Id = row.Id,
        RuleSetId = row.RuleSetId,
        CycleCode = row.CycleCode,
        LevelCode = row.LevelCode,
        StreamCode = row.StreamCode,
        SubjectCode = row.SubjectCode,
        Coefficient = row.Coefficient,
        Source = row.Source,
        UpdatedBy = row.UpdatedBy,
        Reason = row.Reason,
    };

    private static ExamCountRuleRow MapExamCount(ExamCountRule row) => new()
    {
        Id = row.Id,
        RuleSetId = row.RuleSetId,
        CycleCode = row.CycleCode,
        LevelCode = row.LevelCode,
        SubjectCode = row.SubjectCode,
        ExamCount = row.ExamCount,
        Source = row.Source,
        UpdatedBy = row.UpdatedBy,
        Reason = row.Reason,
    };

    private static SubjectWeightRuleRow MapWeight(SubjectWeightRule row) => new()
    {
        Id = row.Id,
        RuleSetId = row.RuleSetId,
        CycleCode = row.CycleCode,
        LevelCode = row.LevelCode,
        SubjectCode = row.SubjectCode,
        ExamWeightBps = row.ExamWeightBps,
        ActivityWeightBps = row.ActivityWeightBps,
        Source = row.Source,
        UpdatedBy = row.UpdatedBy,
        Reason = row.Reason,
    };
}
