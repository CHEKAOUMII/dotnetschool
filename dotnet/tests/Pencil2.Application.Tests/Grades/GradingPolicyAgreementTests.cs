using System.Reflection;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class GradingPolicyAgreementTests
{
    private const string SchoolYear = "2025/2026";
    private const string Cycle = "C";
    private const string StudentCode = "M1";
    private const string MathSubject = "الرياضيات";
    private const string ArabicSubject = "اللغة العربية";
    private const string TechSubject = "التكنولوجيا";

    [Fact]
    public async Task CardAndProfileAgreeOnDifferingSubjectCoverageAcrossSemesters()
    {
        GradeRecord[] grades =
        [
            Grade(MathSubject, 10, "1"),
            Grade(MathSubject, 14, "2"),
            Grade(ArabicSubject, 16, "2"),
        ];

        (StudentCardDto card, StudentProfileDto profile) = await RunBothAsync(grades, CompleteRules());

        Assert.False(card.Kpis.GeneralIncomplete);
        Assert.False(profile.Averages!.Incomplete);
        Assert.Equal(12.4, card.Kpis.GeneralAverage);
        Assert.Equal(12.4, profile.Averages.General);
        AssertSubjectAveragesAgree(card, profile, (MathSubject, 12.0), (ArabicSubject, 16.0));
    }

    [Fact]
    public async Task CardAndProfileAgreeWhenExamAndActivityCoverageDiffersAcrossTerms()
    {
        // Term 1 Math: exam 10 only -> 10.0.
        // Term 2 Math: exam 14 + activity 18 (75/25) -> 15.0.
        // Semester-first annual Math: (10 + 15) / 2 = 12.5 (pooled would have been 13.5).
        // Term 2 Arabic: 16.0. Coeffs Math=3, Arabic=2.
        // Term 1 general = 10.0, Term 2 general = (15*3 + 16*2)/5 = 15.4 -> Annual general = 12.7.
        GradeRecord[] grades =
        [
            Grade(MathSubject, 10, "1"),
            Grade(MathSubject, 14, "2"),
            Grade($"{MathSubject} ({SubjectAveraging.ActivityMarker})", 18, "2"),
            Grade(ArabicSubject, 16, "2"),
        ];

        (StudentCardDto card, StudentProfileDto profile) = await RunBothAsync(grades, CompleteRules());

        Assert.False(card.Kpis.GeneralIncomplete);
        Assert.False(profile.Averages!.Incomplete);
        Assert.Equal(12.7, card.Kpis.GeneralAverage);
        Assert.Equal(12.7, profile.Averages.General);
        AssertSubjectAveragesAgree(card, profile, (MathSubject, 12.5), (ArabicSubject, 16.0));

        // Chip and semester group display remains unchanged.
        StudentCardSubject mathCard = card.Subjects.Single(s => s.Subject == MathSubject);
        Assert.Equal(2, mathCard.Semesters.Count);
        Assert.True(mathCard.Semesters.All(s => s.ShowHeader));
        Assert.Equal(["فرض 1"], mathCard.Semesters[0].Chips.Select(c => c.Label));
        Assert.Equal(["فرض 1", "أنشطة مندمجة"], mathCard.Semesters[1].Chips.Select(c => c.Label));
        Assert.Equal([false, true], mathCard.Semesters[1].Chips.Select(c => c.IsActivity));
    }

    [Theory]
    [InlineData("1", 12.4, 10.0, 16.0)]
    [InlineData("2", 14.8, 14.0, 16.0)]
    public async Task CardAndProfileAgreeWhenOneSemesterIsMissing(
        string presentSemester, double expectedGeneral, double expectedMath, double expectedArabic)
    {
        double mathMark = presentSemester == "1" ? 10.0 : 14.0;
        GradeRecord[] grades =
        [
            Grade(MathSubject, mathMark, presentSemester),
            Grade(ArabicSubject, 16.0, presentSemester),
        ];

        (StudentCardDto card, StudentProfileDto profile) = await RunBothAsync(grades, CompleteRules());

        Assert.False(card.Kpis.GeneralIncomplete);
        Assert.False(profile.Averages!.Incomplete);
        Assert.Equal(expectedGeneral, card.Kpis.GeneralAverage);
        Assert.Equal(expectedGeneral, profile.Averages.General);
        AssertSubjectAveragesAgree(card, profile, (MathSubject, expectedMath), (ArabicSubject, expectedArabic));
    }

    [Fact]
    public async Task CardAndProfileAgreeOnZeroGradesWithoutDroppingThem()
    {
        GradeRecord[] twoTermWithZero =
        [
            Grade(MathSubject, 0, "1"),
            Grade(MathSubject, 14, "2"),
        ];

        (StudentCardDto cardTwo, StudentProfileDto profileTwo) = await RunBothAsync(twoTermWithZero, CompleteRules());

        Assert.False(cardTwo.Kpis.GeneralIncomplete);
        Assert.False(profileTwo.Averages!.Incomplete);
        Assert.Equal(7.0, cardTwo.Kpis.GeneralAverage);
        Assert.Equal(7.0, profileTwo.Averages.General);
        AssertSubjectAveragesAgree(cardTwo, profileTwo, (MathSubject, 7.0));

        GradeRecord[] singleTermZero = [Grade(MathSubject, 0, "1")];

        (StudentCardDto cardOne, StudentProfileDto profileOne) = await RunBothAsync(singleTermZero, CompleteRules());

        Assert.False(cardOne.Kpis.GeneralIncomplete);
        Assert.False(profileOne.Averages!.Incomplete);
        Assert.Equal(0.0, cardOne.Kpis.GeneralAverage);
        Assert.Equal(0.0, profileOne.Averages.General);
        AssertSubjectAveragesAgree(cardOne, profileOne, (MathSubject, 0.0));
    }

    [Fact]
    public async Task CardAndProfileAgreeAndBlockWhenRulesAreMissing()
    {
        GradeRecord[] grades =
        [
            Grade(MathSubject, 10, "1"),
            Grade(TechSubject, 12, "2"),
            Grade($"{TechSubject} ({SubjectAveraging.ActivityMarker})", 16, "2"),
        ];

        (StudentCardDto card, StudentProfileDto profile) = await RunBothAsync(grades, rules: null);

        Assert.True(card.Kpis.GeneralIncomplete);
        Assert.Null(card.Kpis.GeneralAverage);
        Assert.True(profile.Averages!.Incomplete);
        Assert.True(profile.Averages.Metadata.OfficialExportBlocked);
        Assert.Null(profile.Averages.General);

        // Single-sided exam subject resolves; exam+activity split without rules stays null on both.
        AssertSubjectAveragesAgree(card, profile, (MathSubject, 10.0), (TechSubject, null));
    }

    [Fact]
    public async Task CardAndProfileAgreeAndMarkIncompleteWhenSubjectWeightIsMissing()
    {
        RuleSetPayload rulesMissingTechWeight = new()
        {
            RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
            CalculationPolicy = CalculationPolicy.Legacy(1, 1, Cycle),
            Coefficients =
            [
                Coeff("MATH", 3),
                Coeff("TECHNOLOGY", 2),
            ],
            Weights =
            [
                new SubjectWeightRuleRow
                {
                    RuleSetId = 1, CycleCode = Cycle, SubjectCode = "MATH",
                    ExamWeightBps = 7500, ActivityWeightBps = 2500, Source = RuleSource.Official,
                },
            ],
        };

        GradeRecord[] singleTermSplit =
        [
            Grade(TechSubject, 12, "1"),
            Grade($"{TechSubject} ({SubjectAveraging.ActivityMarker})", 16, "1"),
        ];

        (StudentCardDto cardSingle, StudentProfileDto profileSingle) =
            await RunBothAsync(singleTermSplit, rulesMissingTechWeight);

        Assert.True(cardSingle.Kpis.GeneralIncomplete);
        Assert.Null(cardSingle.Kpis.GeneralAverage);
        Assert.True(profileSingle.Averages!.Incomplete);
        Assert.True(profileSingle.Averages.Metadata.OfficialExportBlocked);
        Assert.Equal(StageRuleErrorCodes.MissingRule, profileSingle.Averages.Metadata.Code);
        Assert.Null(profileSingle.Averages.General);
        AssertSubjectAveragesAgree(cardSingle, profileSingle, (TechSubject, null));

        GradeRecord[] term1CompleteTerm2Blocked =
        [
            Grade(MathSubject, 10, "1"),
            Grade(TechSubject, 12, "2"),
            Grade($"{TechSubject} ({SubjectAveraging.ActivityMarker})", 16, "2"),
        ];

        (StudentCardDto cardMixed, StudentProfileDto profileMixed) =
            await RunBothAsync(term1CompleteTerm2Blocked, rulesMissingTechWeight);

        Assert.True(cardMixed.Kpis.GeneralIncomplete);
        Assert.Equal(10.0, cardMixed.Kpis.GeneralAverage);
        Assert.True(profileMixed.Averages!.Incomplete);
        Assert.True(profileMixed.Averages.Metadata.OfficialExportBlocked);
        Assert.Equal(10.0, profileMixed.Averages.General);
        AssertSubjectAveragesAgree(cardMixed, profileMixed, (MathSubject, 10.0), (TechSubject, null));
    }

    [Fact]
    public async Task CardAndProfileAgreeAndMarkIncompleteWhenCoefficientIsMissing()
    {
        GradeRecord[] grades =
        [
            Grade(MathSubject, 10, "1"),
            Grade("مادة غير معرفة", 16, "2"),
        ];

        (StudentCardDto card, StudentProfileDto profile) = await RunBothAsync(grades, CompleteRules());

        Assert.True(card.Kpis.GeneralIncomplete);
        Assert.Equal(10.0, card.Kpis.GeneralAverage);
        Assert.True(profile.Averages!.Incomplete);
        Assert.True(profile.Averages.Metadata.OfficialExportBlocked);
        Assert.Equal(StageRuleErrorCodes.MissingRule, profile.Averages.Metadata.Code);
        Assert.Equal(10.0, profile.Averages.General);
    }

    private static async Task<(StudentCardDto Card, StudentProfileDto Profile)> RunBothAsync(
        IReadOnlyList<GradeRecord> grades, RuleSetPayload? rules)
    {
        var actor = new StubActorProvider(new ActorContext(1, Cycle, new HashSet<string> { Roles.Admin }));
        var clock = new FixedClock();
        var gradeStore = new FakeGradeStore(grades);
        var ruleStore = new FakeRuleSetStore(rules);
        var student = new Student
        {
            Id = 1,
            Code = StudentCode,
            FullName = "أحمد",
            Gender = "m",
            Section = "S1",
            Level = "الأولى",
            SchoolYear = SchoolYear,
            Status = StudentStatus.Active,
            RegistrationType = "new",
            CycleCode = Cycle,
            SchoolName = "S",
        };
        var studentRepoProxy = DispatchProxy.Create<IStudentRepository, StudentRepositoryProxy>();
        ((StudentRepositoryProxy)studentRepoProxy).Row = student;

        var cardQuery = new StudentCardQuery(actor, grades: gradeStore, rules: ruleStore, clock: clock);
        var profileQuery = new StudentProfileQuery(actor, studentRepoProxy, gradeStore, rules: ruleStore, clock: clock);

        StudentCardDto card = await cardQuery.BuildAsync(StudentMapper.ToDto(student), SchoolYear);
        StudentProfileDto profile = await profileQuery.BuildAsync(StudentCode, SchoolYear);
        return (card, profile);
    }

    private static void AssertSubjectAveragesAgree(
        StudentCardDto card,
        StudentProfileDto profile,
        params (string Subject, double? Expected)[] expected)
    {
        foreach ((string subject, double? value) in expected)
        {
            double? cardAvg = card.Subjects.Single(s => s.Subject == subject).Average;
            double? profileAvg = profile.Subjects.Single(s => s.Subject == subject).Average;
            Assert.Equal(value, cardAvg);
            Assert.Equal(value, profileAvg);
            if (value is { } v)
            {
                Assert.Equal(v, profile.SubjectAverages[subject]);
            }
            else
            {
                Assert.False(profile.SubjectAverages.ContainsKey(subject));
            }
        }
    }

    private static RuleSetPayload CompleteRules() => new()
    {
        RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
        CalculationPolicy = CalculationPolicy.Legacy(1, 1, Cycle),
        Coefficients =
        [
            Coeff("MATH", 3),
            Coeff("ARABIC", 2),
        ],
        Weights =
        [
            new SubjectWeightRuleRow
            {
                RuleSetId = 1, CycleCode = Cycle, SubjectCode = "MATH",
                ExamWeightBps = 7500, ActivityWeightBps = 2500, Source = RuleSource.Official,
            },
        ],
    };

    private static CoefficientRuleRow Coeff(string subjectCode, int coeff) => new()
    {
        RuleSetId = 1,
        CycleCode = Cycle,
        LevelCode = "*",
        StreamCode = "*",
        SubjectCode = subjectCode,
        Coefficient = coeff,
        Source = RuleSource.Official,
    };

    private static GradeRecord Grade(string subject, double value, string semester) => new()
    {
        StudentCode = StudentCode,
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        Subject = subject,
        Grade = value,
        Semester = semester,
    };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 1, 0, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    public class StudentRepositoryProxy : DispatchProxy
    {
        public Student? Row { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IStudentRepository.GetByCodeAsync) => Task.FromResult(Row),
            nameof(IStudentRepository.ListEnrollmentsByCodeAsync) =>
                Task.FromResult<IReadOnlyList<Student>>(Row is null ? [] : [Row]),
            _ => throw new NotSupportedException(),
        };
    }

    private sealed class FakeGradeStore(IReadOnlyList<GradeRecord> rows) : IGradeStore
    {
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(rows);

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(rows);

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeRuleSetStore(RuleSetPayload? payload) : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(payload);

        public Task<RuleSetPayload?> GetForCalculationAsync(
            string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult(payload);
    }
}
