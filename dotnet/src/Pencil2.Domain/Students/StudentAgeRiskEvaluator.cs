using Pencil2.Domain.Profile;

namespace Pencil2.Domain.Students;

public sealed record PriorEnrollmentRecord(
    string SchoolYear,
    string? CanonicalLevelKey,
    StudentStatus Status);

public sealed record StudentAgeEvaluation(
    string? CanonicalLevelKey,
    int? Age,
    bool HasValidBirthDate,
    int? ExpectedAge,
    int? AgeGap,
    CompulsorySchoolingStatus CompulsoryStatus,
    bool HistoryAvailable,
    int CurrentLevelRepetitions,
    int TotalObservedRepetitions,
    RiskLevel? AgeGapRiskLevel,
    RiskLevel? RepetitionRiskLevel,
    RiskLevel? FinalRiskLevel,
    string ReasonText);

public sealed record LevelAgeSummary(
    string CanonicalLevelKey,
    int ActiveCount,
    int ValidAgeCount,
    int InvalidOrMissingBirthDateCount,
    int EvaluatedCount,
    int? ExpectedAge,
    double? AverageAge,
    int NormalCount,
    int RiskCount,
    int CriticalCount,
    int AtRiskWithinCompulsoryAgeCount,
    double RiskRatePercent);

public static class StudentAgeRiskEvaluator
{
    public static StudentAgeEvaluation Evaluate(
        StudentStatus status,
        DateOnly? birthDate,
        DateOnly referenceDate,
        string? canonicalLevelKey,
        IReadOnlyCollection<PriorEnrollmentRecord> priorEnrollments,
        bool historyAvailable,
        LevelAgePolicy policy,
        string targetSchoolYear)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(priorEnrollments);

        if (status != StudentStatus.Active)
        {
            return new(canonicalLevelKey, null, false, null, null,
                CompulsorySchoolingStatus.Unknown, historyAvailable, 0, 0,
                null, null, null, "غير معني: التلميذ غير متمدرس");
        }

        bool validBirthDate = birthDate.HasValue && birthDate.Value <= referenceDate;
        int? age = validBirthDate ? StudentAge.AgeAt(birthDate!.Value, referenceDate) : null;
        int? expectedAge = policy.TryGetExpectedAge(canonicalLevelKey, out int expected) ? expected : null;
        int? gap = age.HasValue && expectedAge.HasValue ? age.Value - expectedAge.Value : null;
        RiskLevel? ageRisk = gap.HasValue
            ? gap >= policy.CriticalGapYears ? RiskLevel.Critical
                : gap >= policy.RiskGapYears ? RiskLevel.Risk
                : RiskLevel.Normal
            : null;

        CompulsorySchoolingStatus compulsory = age switch
        {
            null => CompulsorySchoolingStatus.Unknown,
            int value when value < LevelAgePolicy.CompulsorySchoolingMinAge =>
                CompulsorySchoolingStatus.Unknown,
            int value when value <= policy.CompulsorySchoolingMaxAge => CompulsorySchoolingStatus.WithinCompulsoryAge,
            _ => CompulsorySchoolingStatus.PastCompulsoryAge,
        };

        bool targetYearAvailable = StudentAge.TryParseStartYear(targetSchoolYear, out int targetStartYear);
        IReadOnlyList<PriorEnrollmentRecord> eligible = priorEnrollments
            .Where(record => targetYearAvailable
                && record.Status == StudentStatus.Active
                && !string.IsNullOrWhiteSpace(record.CanonicalLevelKey)
                && StudentAge.TryParseStartYear(record.SchoolYear, out int year)
                && year < targetStartYear)
            .GroupBy(record => record.SchoolYear, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        int currentLevelRepetitions = string.IsNullOrWhiteSpace(canonicalLevelKey)
            ? 0
            : eligible.Count(record =>
                string.Equals(record.CanonicalLevelKey, canonicalLevelKey, StringComparison.OrdinalIgnoreCase));
        int repetitions = historyAvailable
            ? RepetitionCount(canonicalLevelKey, eligible)
            : 0;
        currentLevelRepetitions = historyAvailable ? currentLevelRepetitions : 0;
        RiskLevel? repetitionRisk = !historyAvailable
            ? null
            : repetitions >= policy.RepetitionCriticalCount
                || currentLevelRepetitions >= policy.CurrentLevelCriticalRepetitions
                ? RiskLevel.Critical
                : repetitions >= policy.RepetitionRiskCount
                    ? RiskLevel.Risk
                    : RiskLevel.Normal;
        RiskLevel? final = Worst(ageRisk, repetitionRisk);

        string reason = BuildReason(age, expectedAge, gap, ageRisk, repetitionRisk,
            currentLevelRepetitions, repetitions, historyAvailable);
        return new(canonicalLevelKey, age, validBirthDate, expectedAge, gap, compulsory,
            historyAvailable, currentLevelRepetitions, repetitions, ageRisk,
            repetitionRisk, final, reason);
    }

    public static LevelAgeSummary Summarize(
        string canonicalLevelKey,
        LevelAgePolicy policy,
        IEnumerable<StudentAgeEvaluation> evaluations)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(evaluations);
        StudentAgeEvaluation[] rows = evaluations
            .Where(x => string.Equals(x.CanonicalLevelKey, canonicalLevelKey, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        int validAgeCount = rows.Count(x => x.HasValidBirthDate && x.Age.HasValue);
        int evaluatedCount = rows.Count(x => x.FinalRiskLevel.HasValue);
        int risk = rows.Count(x => x.FinalRiskLevel == RiskLevel.Risk);
        int critical = rows.Count(x => x.FinalRiskLevel == RiskLevel.Critical);
        double? average = validAgeCount == 0
            ? null
            : Math.Round(rows.Where(x => x.HasValidBirthDate && x.Age.HasValue)
                .Average(x => x.Age!.Value), 1, MidpointRounding.AwayFromZero);

        return new(
            canonicalLevelKey,
            rows.Length,
            validAgeCount,
            rows.Length - validAgeCount,
            evaluatedCount,
            policy.TryGetExpectedAge(canonicalLevelKey, out int expected) ? expected : null,
            average,
            rows.Count(x => x.FinalRiskLevel == RiskLevel.Normal),
            risk,
            critical,
            rows.Count(x => x.FinalRiskLevel is RiskLevel.Risk or RiskLevel.Critical
                && x.CompulsoryStatus == CompulsorySchoolingStatus.WithinCompulsoryAge),
            evaluatedCount == 0
                ? 0
                : Math.Round((risk + critical) * 100d / evaluatedCount, 1,
                    MidpointRounding.AwayFromZero));
    }

    private static int RepetitionCount(
        string? currentLevel,
        IReadOnlyCollection<PriorEnrollmentRecord> prior)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(currentLevel))
        {
            counts[currentLevel] = 1;
        }

        foreach (PriorEnrollmentRecord record in prior)
        {
            string key = record.CanonicalLevelKey!;
            counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        return counts.Values.Sum(count => Math.Max(0, count - 1));
    }

    private static RiskLevel? Worst(RiskLevel? left, RiskLevel? right) =>
        left.HasValue && right.HasValue
            ? (RiskLevel)Math.Max((int)left.Value, (int)right.Value)
            : left ?? right;

    private static string BuildReason(
        int? age,
        int? expected,
        int? gap,
        RiskLevel? ageRisk,
        RiskLevel? repetitionRisk,
        int currentRepetitions,
        int repetitions,
        bool historyAvailable)
    {
        var parts = new List<string>();
        if (gap.HasValue && expected.HasValue && age.HasValue)
        {
            string sign = gap.Value > 0 ? "+" : string.Empty;
            parts.Add($"{age} سنة مقابل {expected} للمستوى ({sign}{gap})");
        }
        else if (!age.HasValue)
        {
            parts.Add("تاريخ الازدياد غير صالح أو مفقود");
        }

        if (!historyAvailable)
        {
            parts.Add("سجل التكرار غير متاح");
        }
        else if (repetitionRisk.HasValue && repetitions > 0)
        {
            parts.Add($"تكرار المستوى الحالي {currentRepetitions}؛ إجمالي التكرار المرصود {repetitions}");
        }

        return string.Join(" · ", parts);
    }
}
