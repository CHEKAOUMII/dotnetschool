using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class RoundingBoundaryContractTests
{
    [Fact]
    public void WeightedTermAtExactDecimalMidpointKeepsBinaryResult()
    {
        // (10.00 * 3 + 10.02 * 1) / 4 is exactly 10.005 in decimal, where
        // exact-decimal half-up would give 10.01. The binary weighted sum
        // is 10.004999..., so the current contract produces 10.00.
        TermAverageResult term = StudentAverages.ComputeTermAverage(
            [Grade("MATH", "الرياضيات", 10.00), Grade("ARABIC", "اللغة العربية", 10.02)],
            branch: null,
            Context());

        Assert.True(term.Ok);
        Assert.False(term.Incomplete);
        Assert.Equal(10.00, term.Value);
    }

    [Fact]
    public void AnnualCombinationOfRoundedTermsKeepsBinaryResult()
    {
        // (10.00 + 10.01) / 2 is exactly 10.005 in decimal; the binary mean
        // of the already-rounded terms is below the midpoint, giving 10.00.
        Assert.Equal(
            10.00,
            StudentAverages.ComputeSemesterFirstAnnualAverage(10.00, 10.01));
    }

    private static GradingContextInput Context() => new()
    {
        CycleCode = "C",
        SchoolYear = "2025/2026",
        LevelCode = "*",
        StreamCode = "*",
        RuleSet = new RuleSetPayload
        {
            RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
            Coefficients =
            [
                Coefficient("MATH", coefficient: 3),
                Coefficient("ARABIC", coefficient: 1),
            ],
        },
    };

    private static CoefficientRuleRow Coefficient(string subjectCode, int coefficient) => new()
    {
        RuleSetId = 1,
        CycleCode = "C",
        LevelCode = "*",
        StreamCode = "*",
        SubjectCode = subjectCode,
        Coefficient = coefficient,
        Source = RuleSource.Official,
    };

    private static GradeRecord Grade(string subjectCode, string subject, double grade) => new()
    {
        SchoolYear = "2025/2026",
        CycleCode = "C",
        StudentCode = "M1",
        Subject = subject,
        SubjectCode = subjectCode,
        Assessment = "EXAM_1",
        Grade = grade,
        Semester = "1",
    };
}
