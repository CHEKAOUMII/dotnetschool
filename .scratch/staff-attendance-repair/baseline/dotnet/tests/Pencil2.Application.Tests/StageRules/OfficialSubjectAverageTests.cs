// Fail-closed subject averaging: an exam/activity split with no weight rule must
// never be computed from the legacy 75/25 table on an official path.
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.StageRules;

public sealed class OfficialSubjectAverageTests
{
    private const string Collegial = "secondary_collegial";
    private const string Technology = "التكنولوجيا";

    [Fact]
    public void MissingWeightWithExamsAndActivitiesFailsClosed()
    {
        GradingContextInput context = Context(withTechnologyWeight: false);
        (string?, object?)[] grades =
        [
            ("التكنولوجيا (فرض 1)", 12.0),
            ("التكنولوجيا (الأنشطة المندمجة)", 16.0),
        ];

        SubjectAverageResult official = SubjectAveraging.ComputeOfficialSubjectAverage(Technology, grades, context);

        Assert.False(official.Ok);
        Assert.Null(official.Value);
        Assert.Equal(StageRuleErrorCodes.MissingRule, official.Code);
        // The provisional (display/parity) path still guesses 75/25 — which is why
        // official results must not use it.
        Assert.Equal(13.0, SubjectAveraging.ComputeSubjectAverage(Technology, grades, context), precision: 6);
    }

    [Fact]
    public void ResolvedWeightIsAppliedAndSingleSidedGradesNeedNoWeight()
    {
        GradingContextInput context = Context(withTechnologyWeight: true);

        SubjectAverageResult split = SubjectAveraging.ComputeOfficialSubjectAverage(
            Technology,
            [("التكنولوجيا (فرض 1)", 12.0), ("التكنولوجيا (الأنشطة المندمجة)", 16.0)],
            context);
        Assert.True(split.Ok);
        Assert.Equal(12.0 * 0.6 + 16.0 * 0.4, split.Value!.Value, precision: 6);

        SubjectAverageResult examsOnly = SubjectAveraging.ComputeOfficialSubjectAverage(
            Technology,
            [("التكنولوجيا (فرض 1)", 10.0), ("التكنولوجيا (فرض 2)", 14.0)],
            Context(withTechnologyWeight: false));
        Assert.True(examsOnly.Ok);
        Assert.Equal(12.0, examsOnly.Value!.Value, precision: 6);
    }

    [Fact]
    public void TermAverageIsIncompleteWhenASubjectSplitHasNoWeight()
    {
        GradingContextInput context = Context(withTechnologyWeight: false);
        GradeRecord[] grades =
        [
            Grade("الرياضيات (فرض 1)", 14.0),
            Grade("التكنولوجيا (فرض 1)", 12.0),
            Grade("التكنولوجيا (الأنشطة المندمجة)", 16.0),
        ];

        TermAverageResult term = StudentAverages.ComputeTermAverage(grades, branch: null, context);

        Assert.False(term.Ok);
        Assert.True(term.Incomplete);
        Assert.Null(term.Value);
        Assert.Equal(StageRuleErrorCodes.MissingRule, term.Code);
        Assert.True(term.Metadata!.OfficialExportBlocked);
        GradingContext gap = Assert.Single(term.MissingCoefficients!);
        Assert.Equal("TECHNOLOGY", gap.SubjectCode ?? SubjectCatalog.ResolveCode(gap.Subject));

        TermAverageResult complete = StudentAverages.ComputeTermAverage(
            grades, branch: null, Context(withTechnologyWeight: true));
        Assert.True(complete.Ok);
        Assert.False(complete.Incomplete);
        // (14×1 + (12×0.6 + 16×0.4)×1) / 2
        Assert.Equal(GradeValues.Round2((14.0 + 13.6) / 2), complete.Value);
    }

    private static GradeRecord Grade(string subject, double grade) => new()
    {
        SchoolYear = "2025/2026",
        CycleCode = Collegial,
        StudentCode = "S1",
        Subject = subject,
        Grade = grade,
        Semester = "1",
    };

    private static GradingContextInput Context(bool withTechnologyWeight)
    {
        var weights = new List<SubjectWeightRuleRow>
        {
            new()
            {
                RuleSetId = 1, CycleCode = Collegial, SubjectCode = "MATH",
                ExamWeightBps = 10000, ActivityWeightBps = 0, Source = RuleSource.Official,
            },
        };
        if (withTechnologyWeight)
        {
            weights.Add(new SubjectWeightRuleRow
            {
                RuleSetId = 1, CycleCode = Collegial, SubjectCode = "TECHNOLOGY",
                ExamWeightBps = 6000, ActivityWeightBps = 4000, Source = RuleSource.Custom,
            });
        }

        return new GradingContextInput
        {
            CycleCode = Collegial,
            SchoolYear = "2025/2026",
            LevelCode = "3APIC",
            StreamCode = "*",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                Coefficients =
                [
                    Coefficient("MATH"),
                    Coefficient("TECHNOLOGY"),
                ],
                Weights = weights,
            },
        };
    }

    private static CoefficientRuleRow Coefficient(string subject) => new()
    {
        RuleSetId = 1,
        CycleCode = Collegial,
        LevelCode = "3APIC",
        StreamCode = "*",
        SubjectCode = subject,
        Coefficient = 1,
        Source = RuleSource.Official,
    };
}
