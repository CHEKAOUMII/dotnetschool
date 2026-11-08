// Pencil2 — defaults matching current in-app behavior (ticket 10).
// These are reference defaults for parity checks and for callers that want to author a
// package starting from today's behavior. The codec never merges them into a package;
// anything missing from the input is rejected, not filled in.
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;

namespace Pencil2.Application.StageRules.Packages;

/// <summary>
/// Default policy parameters, identical to the current embedded constants
/// (StageThresholds, RiskConfig.Default). Upgrading to a packaged revision with these
/// values changes no arithmetic.
/// </summary>
public static class RulePackageDefaults
{
    /// <summary>Current pass mark (StageThresholds.PassMark = 10 on a 0-20 scale).</summary>
    public const double PassMark = StageThresholds.PassMark;

    /// <summary>Current scale maximum (StageThresholds.ScaleMax = 20).</summary>
    public const double ScaleMax = StageThresholds.ScaleMax;

    /// <summary>Current 5-band mention scale (StageThresholds.MentionBandsQualifiant).</summary>
    public static IReadOnlyList<RulePackageBand> MentionBands() =>
        StageThresholds.MentionBandsQualifiant
            .Select(static band => new RulePackageBand(band.Key, band.Label, band.Min, band.Max))
            .ToArray();

    /// <summary>Current 6-band class-report comment scale (StageThresholds.GradeCommentBandsQualifiant).</summary>
    public static IReadOnlyList<RulePackageBand> CommentBands() =>
        StageThresholds.GradeCommentBandsQualifiant
            .Select(static band => new RulePackageBand(band.Key, band.Label, band.Min, band.Max))
            .ToArray();

    /// <summary>Default grading parameters (pass mark, scale max, both band scales).</summary>
    public static RulePackageGrading Grading() =>
        new(PassMark, ScaleMax, MentionBands(), CommentBands());

    /// <summary>
    /// Current local absence-risk parameters (RiskConfig.Default axis B). These are local
    /// analytical policy, not asserted ministry/official grading rules; upgrading keeps
    /// them unchanged.
    /// </summary>
    public static RulePackageAbsenceRisk AbsenceRisk()
    {
        RiskConfig config = RiskConfig.Default;
        return new RulePackageAbsenceRisk(
            config.RiskHours,
            config.CriticalHours,
            config.SaturationHours,
            config.RateGain,
            config.AbsenceWeight,
            config.DisciplineWeight,
            config.DisciplineGain);
    }
}
