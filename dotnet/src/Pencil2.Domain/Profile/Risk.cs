// Port of js/student-risk.js + js/bm-scoring.js data contracts (M5).
// Behavior spec: .kiro/مؤشر_الخطر_دليل_الحساب.md + .kiro/specs/student-profile-bm-scoring/.
// Pure data types; computation lives in Pencil2.Application.Profile.

namespace Pencil2.Domain.Profile;

/// <summary>Risk level: 0 = عادي, 1 = خطر, 2 = حرج. Matches JS LEVEL.</summary>
public enum RiskLevel
{
    Normal = 0,
    Risk = 1,
    Critical = 2
}

public static class RiskLevelLabels
{
    public static readonly string[] Ar = ["عادي", "خطر", "حرج"];

    public static string Label(RiskLevel level) => Ar[(int)level];
}

/// <summary>Risk configuration; D-SP7 axis weights are proposed defaults pending owner confirmation.</summary>
public sealed record RiskConfig
{
    public static readonly RiskConfig Default = new();

    // Layer-2 axis weights; must sum to 1.
    public double WeightA { get; init; } = 0.25;
    public double WeightB { get; init; } = 0.25;
    public double WeightC { get; init; } = 0.15;
    public double WeightD { get; init; } = 0.15;
    public double WeightE { get; init; } = 0.10;
    public double WeightF { get; init; } = 0.10;

    // Composite cut-offs: 0-30 normal, 31-60 risk, 61-100 critical.
    public double CompositeRiskFrom { get; init; } = 31;
    public double CompositeCriticalFrom { get; init; } = 61;

    // Academic (axis A).
    public double AvgRisk { get; init; } = 10;
    public double AvgCritical { get; init; } = 5;
    public double SubjPassMark { get; init; } = 10;
    public double SubjPctRisk { get; init; } = 30;
    public double SubjPctCritical { get; init; } = 70;

    // Absence (axis B).
    public double RiskHours { get; init; } = 8;
    public double CriticalHours { get; init; } = 24;
    public double SaturationHours { get; init; } = 24;
    public double RateGain { get; init; } = 5;
    public double AbsenceWeight { get; init; } = 0.6;
    public double DisciplineWeight { get; init; } = 0.4;
    public double DisciplineGain { get; init; } = 20;

    // Social (axis C).
    public int SocialCatalogSize { get; init; } = 10;
    public double FarDistanceKm { get; init; } = 10;
    public int SocialRiskFrom { get; init; } = 1;
    public int SocialCriticalFrom { get; init; } = 3;

    // Economic (axis D).
    public int EconomicCatalogSize { get; init; } = 6;

    // Health (axis E).
    public int HealthCatalogSize { get; init; } = 8;
    public int PsychSymptomsForProblem { get; init; } = 2;
    public int LearningDisordersForProblem { get; init; } = 1;
}

public sealed record RiskSocialInputs
{
    public IReadOnlyList<string> Risks { get; init; } = [];
    public string? FamilyStatus { get; init; }
    public double? DistanceKm { get; init; }
}

public sealed record RiskEconomicInputs
{
    public string? Status { get; init; }
    public IReadOnlyList<string> SupportPrograms { get; init; } = [];
    public IReadOnlyList<string> UnmetNeeds { get; init; } = [];
    public string? IncomeSource { get; init; }
}

public sealed record RiskHealthInputs
{
    public string? HealthGen { get; init; }
    public string? Disability { get; init; }
    public IReadOnlyList<string> LearningDisorders { get; init; } = [];
    public IReadOnlyList<string> PsychSymptoms { get; init; } = [];
    public IReadOnlyList<string> Substances { get; init; } = [];
    public string? Treatment { get; init; }
    public string? PsychSupport { get; init; }
    public string? PsychReferral { get; init; }
}

public sealed record RiskGuidanceInputs(bool Applicable, double? AlignmentScore, string? Stream);

public sealed record RiskAgeInputs(
    int? Age,
    int? ExpectedAge,
    int? AgeGap,
    Students.CompulsorySchoolingStatus CompulsoryStatus,
    bool HistoryAvailable,
    int CurrentLevelRepetitions,
    int TotalObservedRepetitions,
    RiskLevel? EvaluatedLevel,
    string Detail);

/// <summary>Inputs to <c>computeStudentRisk</c>. Mirrors the JS inputs object.</summary>
public sealed record RiskInputs
{
    public double? GeneralAverage { get; init; }
    public IReadOnlyList<double> SubjectAverages { get; init; } = [];
    public double UnjustifiedHours { get; init; }
    public double JustifiedHours { get; init; }
    public double? ScheduledHours { get; init; }
    public double DisciplinePenalties { get; init; }
    public RiskSocialInputs Social { get; init; } = new();
    public RiskEconomicInputs Economic { get; init; } = new();
    public RiskHealthInputs Health { get; init; } = new();
    public RiskGuidanceInputs Guidance { get; init; } = new(false, null, null);
    public RiskAgeInputs? AgeOverLevel { get; init; }
}

public sealed record RiskCriterion(string Key, string Label, RiskLevel? Level, string Detail);

public sealed record RiskAxisScore(double Score, double Weight, RiskLevel? Level, string Detail);

public sealed record RiskLayer1(RiskLevel Level, string Label, IReadOnlyList<RiskCriterion> Criteria);

public sealed record RiskLayer2(
    double Composite,
    RiskLevel Level,
    string Label,
    RiskAxisScore A,
    RiskAxisScore B,
    RiskAxisScore C,
    RiskAxisScore D,
    RiskAxisScore E,
    RiskAxisScore F);

public sealed record RiskFinal(RiskLevel Level, string Label, double Score);

/// <summary>Full two-layer assessment. Final level = worst of the two layers.</summary>
public sealed record RiskAssessment(RiskLayer1 Layer1, RiskLayer2 Layer2, RiskFinal Final, string Recommendation);

/// <summary>BM scoring axes. Matches computeBmScore dispatch names.</summary>
public enum BmAxis
{
    Economic,
    Social,
    Health,
    Followup,
    Socioeconomic,
    Guidance
}

/// <summary>One BM axis score; null score/level when the tab has no data.</summary>
public sealed record BmScore(double? Score, string? Level, IReadOnlyDictionary<string, object?> SubScores);
