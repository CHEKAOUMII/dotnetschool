using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data.StageRules;

public sealed partial class EfRulePackageService
{
    private static async Task<RulePackageValidationContext> CatalogAsync(
        Pencil2DbContext db, string year, string cycle, CancellationToken ct)
    {
        if (!await db.Cycles.AsNoTracking().AnyAsync(row => row.Code == cycle && row.IsActive, ct))
        {
            throw new InvalidOperationException("The destination cycle is unavailable.");
        }

        List<string> levels = (await db.EducationLevels.AsNoTracking()
                .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
                .Select(row => row.LevelCode).ToListAsync(ct))
            .Where(level => EfReferenceDataService.IsCycleReferenceLevel(cycle, level))
            .ToList();
        List<string> streams = (await db.StreamMasters.AsNoTracking()
                .Where(row => row.CycleCode == cycle && row.IsActive && !row.IsWildcard)
                .Select(row => row.StreamCode).ToListAsync(ct))
            .Where(stream => ReferenceDataCycleLevels.StreamBelongsToLevel(cycle, null, stream))
            .ToList();
        List<string> subjects = await db.EducationSubjects.AsNoTracking()
            .Where(row => row.IsActive).Select(row => row.SubjectCode).ToListAsync(ct);
        List<(string LevelCode, string StreamCode)> contexts =
            await EfReferenceDataService.BuildRuleContextsAsync(db, cycle, ct);
        List<RulePackageLevelStreamAssociation> pairs = contexts
            .Where(pair => pair.StreamCode != RulePackageFormat.Wildcard)
            .Select(pair => new RulePackageLevelStreamAssociation(pair.LevelCode, pair.StreamCode)).ToList();
        return new RulePackageValidationContext(year, cycle, levels, streams, subjects, pairs);
    }

    private static async Task<(RulePackage? Package, bool Legacy)> ReadExportAsync(
        Pencil2DbContext db, RuleSet set, string cycle, CancellationToken ct)
    {
        RuleCyclePolicy? policy = await db.Set<RuleCyclePolicy>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.RuleSetId == set.Id && row.CycleCode == cycle, ct);
        if (policy is null)
        {
            return (null, true);
        }

        RulePackageGrading grading = JsonSerializer.Deserialize<RulePackageGrading>(policy.GradingJson)
            ?? throw new InvalidOperationException("The persisted rule policy is invalid.");
        var template = new RulePackage(RulePackageFormat.SupportedSchemaVersion, policy.Algorithm,
            set.SchoolYear, cycle,
            new RulePackageApplicability(DateOnly.ParseExact(policy.EffectiveFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateOnly.ParseExact(policy.EffectiveTo, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new RulePackageSource(policy.SourceKind, policy.MemoRef, policy.SourceNote), grading,
            [], [], [], null);
        return (await ReadRowsAsync(db, set.Id, cycle, template, ct), false);
    }

    private static async Task<(RulePackage Package, bool Legacy)> ReadPackageAsync(
        Pencil2DbContext db, RuleSet set, string cycle, RulePackage incoming, CancellationToken ct)
    {
        (RulePackage? package, bool legacy) = await ReadExportAsync(db, set, cycle, ct);
        return (package ?? await ReadRowsAsync(db, set.Id, cycle, incoming, ct), legacy);
    }

    private static async Task<RulePackage> ReadRowsAsync(
        Pencil2DbContext db, int id, string cycle, RulePackage template, CancellationToken ct)
    {
        List<CoefficientRule> coefficients = await db.CoefficientRules.AsNoTracking()
            .Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct);
        List<ExamCountRule> counts = await db.ExamCountRules.AsNoTracking()
            .Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct);
        List<SubjectWeightRule> weights = await db.SubjectWeightRules.AsNoTracking()
            .Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct);
        return template with
        {
            Coefficients = coefficients.Select(row => new RulePackageCoefficient(row.LevelCode,
                row.StreamCode, row.SubjectCode, row.Coefficient, SourceName(row.Source))).ToArray(),
            ExamCounts = counts.Select(row => new RulePackageExamCount(row.LevelCode,
                row.SubjectCode, row.ExamCount, SourceName(row.Source))).ToArray(),
            Weights = weights.Select(row => new RulePackageSubjectWeight(row.LevelCode, row.SubjectCode,
                row.ExamWeightBps, row.ActivityWeightBps, SourceName(row.Source))).ToArray(),
        };
    }

    private static string SourceName(RuleSource source) =>
        source == RuleSource.Custom ? RulePackageSourceKinds.Custom : RulePackageSourceKinds.Official;

    private async Task ReplaceCycleAsync(Pencil2DbContext db, RuleSet draft,
        RulePackage package, string reason, CancellationToken ct)
    {
        await TombstoneCycleAsync(db, draft.Id, package.CycleCode, ct);
        string actor = ActorName(_session.Current);
        db.CoefficientRules.AddRange(package.Coefficients.Select(row => new CoefficientRule
        {
            RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
            StreamCode = row.StreamCode, SubjectCode = row.SubjectCode, Coefficient = row.Coefficient,
            Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = reason,
        }));
        db.ExamCountRules.AddRange(package.ExamCounts.Select(row => new ExamCountRule
        {
            RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode,
            SubjectCode = row.SubjectCode, ExamCount = row.ExamCount,
            Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = reason,
        }));
        db.SubjectWeightRules.AddRange(package.Weights.Select(row => new SubjectWeightRule
        {
            RuleSetId = draft.Id, CycleCode = package.CycleCode, LevelCode = row.LevelCode, SubjectCode = row.SubjectCode,
            ExamWeightBps = row.ExamWeightBps, ActivityWeightBps = row.ActivityWeightBps,
            Source = RuleSourceExtensions.Parse(row.Source), UpdatedBy = actor, Reason = reason,
        }));
        db.Set<RuleCyclePolicy>().Add(new RuleCyclePolicy
        {
            RuleSetId = draft.Id, CycleCode = package.CycleCode, Algorithm = package.Algorithm,
            EffectiveFrom = package.Applicability.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            EffectiveTo = package.Applicability.EffectiveTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            SourceKind = package.Source.Kind, MemoRef = package.Source.MemoRef, SourceNote = package.Source.Note,
            GradingJson = JsonSerializer.Serialize(package.Grading),
        });
    }

    private static async Task TombstoneCycleAsync(Pencil2DbContext db, int id, string cycle, CancellationToken ct)
    {
        DateTime now = db.UtcNow;
        RulePackageCorrectionPlan.Current?.BindTombstoneTime(db, now);
        (await db.CoefficientRules.Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct))
            .ForEach(row => row.DeletedAt = now);
        (await db.ExamCountRules.Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct))
            .ForEach(row => row.DeletedAt = now);
        (await db.SubjectWeightRules.Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct))
            .ForEach(row => row.DeletedAt = now);
        (await db.Set<RuleCyclePolicy>().Where(row => row.RuleSetId == id && row.CycleCode == cycle).ToListAsync(ct))
            .ForEach(row => row.DeletedAt = now);
        await db.SaveChangesAsync(ct);
    }
}
