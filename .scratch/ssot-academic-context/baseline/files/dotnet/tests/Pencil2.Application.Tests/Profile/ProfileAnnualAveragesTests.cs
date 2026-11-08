using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class ProfileAnnualAveragesTests
{
    [Fact]
    public void AnnualAveragesUseSemesterMeansWhenSubjectCoverageDiffers()
    {
        GradeRecord[] grades =
        [
            Grade("الرياضيات", 10, "1"), Grade("الرياضيات", 10, "2"), Grade("اللغة العربية", 20, "1"),
        ];
        GradingContextInput context = new()
        {
            CycleCode = "C", SchoolYear = "2025/2026", RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                Coefficients =
                [
                    new CoefficientRuleRow { RuleSetId = 1, CycleCode = "C", LevelCode = "*", StreamCode = "*", SubjectCode = "MATH", Coefficient = 1, Source = RuleSource.Official },
                    new CoefficientRuleRow { RuleSetId = 1, CycleCode = "C", LevelCode = "*", StreamCode = "*", SubjectCode = "ARABIC", Coefficient = 1, Source = RuleSource.Official },
                ],
            },
        };
        StudentAveragesResult averages = StudentAverages.ComputeStudentAverages(grades, null, context);
        Assert.Equal(15, averages.Term1);
        Assert.Equal(10, averages.Term2);
        Assert.Equal(12.5, averages.General);
        var first = StudentAverages.ComputeTermSubjectAverages(grades, 1, null, context);
        var second = StudentAverages.ComputeTermSubjectAverages(grades, 2, null, context);
        Assert.Equal(10, first.Values["الرياضيات"]);
        Assert.Equal(10, second.Values["الرياضيات"]);
        Assert.Equal(20, first.Values["اللغة العربية"]);
        Assert.False(second.Values.ContainsKey("اللغة العربية"));
    }

    private static GradeRecord Grade(string subject, double value, string semester) => new()
    {
        StudentCode = "M1", SchoolYear = "2025/2026", CycleCode = "C", Subject = subject,
        Grade = value, Semester = semester,
    };
}
