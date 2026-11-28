namespace Pencil2.Domain.Students;

public enum CompulsorySchoolingStatus
{
    Unknown = 0,
    WithinCompulsoryAge = 1,
    PastCompulsoryAge = 2,
}

public sealed record LevelAgePolicy
{
    /// <summary>
    /// Morocco Law 59.21, article 6, Official Bulletin 7485, establishes
    /// compulsory education from age 4 through age 16.
    /// This configurable value is a reporting cutoff, not a change to the law.
    /// </summary>
    public const int DefaultCompulsorySchoolingMaxAge = 16;
    public const int CompulsorySchoolingMinAge = 4;

    public int CompulsorySchoolingMaxAge { get; init; } = DefaultCompulsorySchoolingMaxAge;
    public int RiskGapYears { get; init; } = 2;
    public int CriticalGapYears { get; init; } = 3;
    public int RepetitionRiskCount { get; init; } = 2;
    public int RepetitionCriticalCount { get; init; } = 3;
    public int CurrentLevelCriticalRepetitions { get; init; } = 2;
    public IReadOnlyDictionary<string, int> ExpectedAgesByLevel { get; init; } = DefaultExpectedAges;

    public static readonly IReadOnlyDictionary<string, int> DefaultExpectedAges =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["1AP"] = 6, ["2AP"] = 7, ["3AP"] = 8, ["4AP"] = 9, ["5AP"] = 10, ["6AP"] = 11,
            ["1AC"] = 12, ["2AC"] = 13, ["3AC"] = 14,
            ["TC"] = 15, ["1BAC"] = 16, ["2BAC"] = 17,
        };

    public static LevelAgePolicy Default { get; } = new();

    public bool TryGetExpectedAge(string? canonicalLevelKey, out int expectedAge)
    {
        if (!string.IsNullOrWhiteSpace(canonicalLevelKey))
        {
            return ExpectedAgesByLevel.TryGetValue(canonicalLevelKey.Trim(), out expectedAge);
        }

        expectedAge = default;
        return false;
    }
}
