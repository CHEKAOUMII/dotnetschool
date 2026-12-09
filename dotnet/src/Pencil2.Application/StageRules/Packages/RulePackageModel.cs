// Pencil2 — offline academic-rules package model (ticket 10).
// The codec returns normalized keys and read-only collection wrappers. Manually
// constructed models may still refer to mutable collections.
namespace Pencil2.Application.StageRules.Packages;

/// <summary>Row/section provenance kinds; mirrors the official/custom override split.</summary>
public static class RulePackageSourceKinds
{
    public const string Official = "official";
    public const string Custom = "custom";
}

/// <summary>Inclusive effective range (ISO dates) of the packaged policy.</summary>
public sealed record RulePackageApplicability(DateOnly EffectiveFrom, DateOnly EffectiveTo);

/// <summary>Package provenance: imported official values vs local corrections, with memo.</summary>
public sealed record RulePackageSource(string Kind, string MemoRef, string? Note);

/// <summary>Mention/comment band. Min inclusive, Max exclusive; the band whose Max equals the scale maximum is inclusive at the top.</summary>
public sealed record RulePackageBand(string Key, string Label, double Min, double Max);

/// <summary>Pass threshold, scale maximum and the two band scales. Parameterizes grading; never carries algorithms.</summary>
public sealed record RulePackageGrading(
    double PassMark,
    double ScaleMax,
    IReadOnlyList<RulePackageBand> MentionBands,
    IReadOnlyList<RulePackageBand> CommentBands)
{
    public RulePackageGrading ForCycle(string? cycle)
    {
        double maximum = Domain.Grading.GradeValues.MaximumForCycle(cycle);
        if (maximum == ScaleMax)
        {
            return this;
        }

        double factor = maximum / ScaleMax;
        RulePackageBand ScaleBand(RulePackageBand band) => band with { Min = band.Min * factor, Max = band.Max * factor };
        return new RulePackageGrading(PassMark * factor, maximum,
            MentionBands.Select(ScaleBand).ToArray(), CommentBands.Select(ScaleBand).ToArray());
    }
}

/// <summary>Coefficient rule; '*' allowed for level/stream, subject must be a catalog code.</summary>
public sealed record RulePackageCoefficient(
    string LevelCode, string StreamCode, string SubjectCode, int Coefficient, string Source);

/// <summary>Exam-count rule; '*' allowed for level, subject must be a catalog code.</summary>
public sealed record RulePackageExamCount(string LevelCode, string SubjectCode, int ExamCount, string Source);

/// <summary>Subject weight row in basis points; '*' allowed for level, exam + activity = 10000.</summary>
public sealed record RulePackageSubjectWeight(
    string LevelCode, string SubjectCode, int ExamWeightBps, int ActivityWeightBps, string Source);

/// <summary>
/// Optional LOCAL analytical absence-risk parameters (RiskConfig axis B). These are
/// local policy for risk indication, not asserted ministry/official grading rules, and
/// are validated separately from the official grading policy. When absent the runtime
/// documented defaults (RiskConfig.Default) apply; a package never silently injects them.
/// </summary>
public sealed record RulePackageAbsenceRisk(
    double RiskHours,
    double CriticalHours,
    double SaturationHours,
    double RateGain,
    double AbsenceWeight,
    double DisciplineWeight,
    double DisciplineGain);

/// <summary>Package values; only a successful codec parse establishes normalization and validation.</summary>
public sealed record RulePackage(
    int SchemaVersion,
    string Algorithm,
    string SchoolYear,
    string CycleCode,
    RulePackageApplicability Applicability,
    RulePackageSource Source,
    RulePackageGrading Grading,
    IReadOnlyList<RulePackageCoefficient> Coefficients,
    IReadOnlyList<RulePackageExamCount> ExamCounts,
    IReadOnlyList<RulePackageSubjectWeight> Weights,
    RulePackageAbsenceRisk? AbsenceRisk);
