using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Domain.Tests.Students;

public sealed class StudentAgeRiskEvaluatorTests
{
    private static readonly DateOnly Reference = new(2024, 12, 31);

    [Fact]
    public void AgeGapAndCompulsoryStatusAreIndependent()
    {
        StudentAgeEvaluation within = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.Active, new DateOnly(2009, 1, 1), Reference, "1AC",
            [], true, LevelAgePolicy.Default, "2024/2025");
        StudentAgeEvaluation past = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.Active, new DateOnly(2007, 1, 1), Reference, "2BAC",
            [], true, LevelAgePolicy.Default, "2024/2025");

        Assert.Equal(15, within.Age);
        Assert.Equal(3, within.AgeGap);
        Assert.Equal(RiskLevel.Critical, within.FinalRiskLevel);
        Assert.Equal(CompulsorySchoolingStatus.WithinCompulsoryAge, within.CompulsoryStatus);
        Assert.Equal(17, past.Age);
        Assert.Equal(RiskLevel.Normal, past.FinalRiskLevel);
        Assert.Equal(CompulsorySchoolingStatus.PastCompulsoryAge, past.CompulsoryStatus);
    }

    [Fact]
    public void StatutoryCompulsoryRangeStartsAtFour()
    {
        StudentAgeEvaluation young = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.Active, new DateOnly(2021, 1, 1), Reference, "1AP",
            [], true, LevelAgePolicy.Default, "2024/2025");

        Assert.Equal(3, young.Age);
        Assert.Equal(CompulsorySchoolingStatus.Unknown, young.CompulsoryStatus);
    }

    [Fact]
    public void RepetitionStillEvaluatesWithoutBirthDateAndAcrossStreams()
    {
        PriorEnrollmentRecord[] prior =
        [
            new("2023/2024", "1BAC", StudentStatus.Active),
            new("2023/2024", "1BAC", StudentStatus.Active),
            new("2022/2023", "1BAC", StudentStatus.Active),
            new("2021/2022", "1AC", StudentStatus.Active),
            new("2023/2024", "1BAC", StudentStatus.NotEnrolled),
        ];

        StudentAgeEvaluation evaluation = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.Active, null, Reference, "1BAC", prior, true,
            LevelAgePolicy.Default, "2024/2025");

        Assert.Equal(CompulsorySchoolingStatus.Unknown, evaluation.CompulsoryStatus);
        Assert.Equal(2, evaluation.CurrentLevelRepetitions);
        Assert.Equal(2, evaluation.TotalObservedRepetitions);
        Assert.Equal(RiskLevel.Critical, evaluation.RepetitionRiskLevel);
        Assert.Equal(RiskLevel.Critical, evaluation.FinalRiskLevel);
    }

    [Fact]
    public void RepetitionUsesKnownHistoryWhenCurrentLevelAndBirthDateAreMissing()
    {
        PriorEnrollmentRecord[] prior =
        [
            new("2023/2024", "1AC", StudentStatus.Active),
            new("2022/2023", "1AC", StudentStatus.Active),
            new("2021/2022", "1AC", StudentStatus.Active),
        ];

        StudentAgeEvaluation evaluation = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.Active, null, Reference, null, prior, true,
            LevelAgePolicy.Default, "2024/2025");

        Assert.Null(evaluation.CanonicalLevelKey);
        Assert.Equal(0, evaluation.CurrentLevelRepetitions);
        Assert.Equal(2, evaluation.TotalObservedRepetitions);
        Assert.Equal(RiskLevel.Risk, evaluation.RepetitionRiskLevel);
        Assert.Equal(RiskLevel.Risk, evaluation.FinalRiskLevel);
    }

    [Fact]
    public void FutureBirthDatesAndUnavailableHistoryHaveSafeDenominators()
    {
        StudentAgeEvaluation invalid = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.Active, new DateOnly(2025, 1, 1), Reference, "1AC",
            [], true, LevelAgePolicy.Default, "2024/2025");
        StudentAgeEvaluation unavailable = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.Active, new DateOnly(2012, 1, 1), Reference, "1AC",
            [], false, LevelAgePolicy.Default, "2024/2025");

        Assert.False(invalid.HasValidBirthDate);
        Assert.Null(invalid.AgeGap);
        Assert.Null(unavailable.RepetitionRiskLevel);
        Assert.Equal(RiskLevel.Normal, unavailable.FinalRiskLevel);

        LevelAgeSummary summary = StudentAgeRiskEvaluator.Summarize(
            "1AC", LevelAgePolicy.Default, [invalid, unavailable]);

        Assert.Equal(2, summary.ActiveCount);
        Assert.Equal(1, summary.ValidAgeCount);
        Assert.Equal(1, summary.InvalidOrMissingBirthDateCount);
        Assert.Equal(2, summary.EvaluatedCount);
        Assert.Equal(12, summary.AverageAge);

        StudentAgeEvaluation inactive = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.NotEnrolled, new DateOnly(2012, 1, 1), Reference, "1AC",
            [], true, LevelAgePolicy.Default, "2024/2025");
        Assert.Null(inactive.FinalRiskLevel);
    }
}
