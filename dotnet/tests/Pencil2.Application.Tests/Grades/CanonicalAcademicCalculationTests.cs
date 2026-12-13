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

public sealed class CanonicalAcademicCalculationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StudentAveragesKeepsDistinctAssessmentsRegardlessOfInputOrder(bool reverse)
    {
        GradeRecord exam1 = Grade("EXAM_1", 10);
        GradeRecord exam2 = Grade("EXAM_2", 18);
        GradeRecord[] grades = reverse ? [exam2, exam1] : [exam1, exam2];

        StudentAveragesResult result =
            StudentAverages.ComputeStudentAverages(grades, branch: null, Context());

        Assert.Equal(14, result.Term1);
        Assert.Equal(14, result.General);
        Assert.False(result.Incomplete);
    }

    [Fact]
    public void StudentAveragesUsesAssessmentIdentityForActivityWeightAndKeepsZero()
    {
        GradeRecord[] grades =
        [
            Grade("EXAM_1", 10),
            Grade("ACTIVITIES", 0),
        ];

        StudentAveragesResult result =
            StudentAverages.ComputeStudentAverages(grades, branch: null, Context(includeWeight: true));

        Assert.Equal(6, result.Term1);
        Assert.Equal(6, result.General);
        Assert.False(result.Incomplete);
    }

    [Fact]
    public void StudentAveragesGroupsLegacySubjectAliasesByCanonicalCode()
    {
        GradeRecord[] grades =
        [
            LegacyGrade("MATH", "EXAM_1", 10),
            LegacyGrade("الرياضيات", "EXAM_2", 14),
            LegacyGrade("MATHEMATIQUES", "EXAM_3", 18),
        ];

        StudentAveragesResult result =
            StudentAverages.ComputeStudentAverages(grades, branch: null, Context());
        IReadOnlyDictionary<string, double> annual =
            StudentAverages.ComputeAnnualSubjectAverages(grades, branch: null, Context());

        Assert.Equal(14, result.Term1);
        Assert.Equal(14, result.General);
        Assert.Equal(14, Assert.Single(annual).Value);
        Assert.Equal("الرياضيات", Assert.Single(annual).Key);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StudentAveragesPrefersStoredCanonicalDuplicateOverLegacyRow(bool reverse)
    {
        GradeRecord canonical = Grade("EXAM_1", 12);
        canonical.Id = 1;
        GradeRecord legacy = Grade("EXAM_1", 18);
        legacy.SubjectCode = null;
        legacy.Assessment = null;
        legacy.Subject = "الرياضيات (فرض 1)";
        legacy.Id = 100;
        legacy.UpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        GradeRecord[] grades = reverse ? [legacy, canonical] : [canonical, legacy];

        StudentAveragesResult result =
            StudentAverages.ComputeStudentAverages(grades, branch: null, Context());

        Assert.Equal(12, result.Term1);
        Assert.Equal(12, result.General);
    }

    [Fact]
    public void StudentAveragesKeepsDistinctUnrecognizedLegacyAssessmentLabels()
    {
        GradeRecord[] grades =
        [
            new GradeRecord { Subject = "الرياضيات (فرض 5)", Semester = "1", Grade = 10 },
            new GradeRecord { Subject = "الرياضيات (فرض 999999999999999999999)", Semester = "1", Grade = 18 },
        ];

        StudentAveragesResult result =
            StudentAverages.ComputeStudentAverages(grades, branch: null, Context());

        Assert.Equal(14, result.Term1);
    }

    [Fact]
    public void StudentAveragesFailsOfficialExportWhenActivityWeightIsMissing()
    {
        GradeRecord[] grades =
        [
            Grade("EXAM_1", 10),
            Grade("ACTIVITIES", 0),
        ];

        StudentAveragesResult result =
            StudentAverages.ComputeStudentAverages(grades, branch: null, Context());

        Assert.Null(result.Term1);
        Assert.True(result.Incomplete);
        Assert.True(result.Metadata.OfficialExportBlocked);
        Assert.Equal(StageRuleErrorCodes.MissingRule, result.Metadata.Code);
    }

    [Fact]
    public async Task StudentCardQueryPreservesAssessmentsAcrossLegacySubjectLabels()
    {
        GradeRecord[] grades =
        [
            LegacyGrade("MATH", "EXAM_1", 10),
            LegacyGrade("الرياضيات", "EXAM_2", 14),
            LegacyGrade("MATHEMATIQUES", "EXAM_3", 18),
        ];
        var query = new StudentCardQuery(
            Actor(), grades: new GradeStore(grades), rules: new RuleStore(), clock: new FixedClock());

        StudentCardDto card = await query.BuildAsync(StudentDto(), "2025/2026");

        Assert.Equal(3, card.Kpis.GradeCount);
        Assert.Equal(14, card.Kpis.GeneralAverage);
        StudentCardSubject subject = Assert.Single(card.Subjects);
        Assert.Equal("الرياضيات", subject.Subject);
        Assert.Equal(14, subject.Average);
        Assert.Equal([10, 14, 18],
            subject.Semesters.SelectMany(semester => semester.Chips).Select(chip => chip.Grade));
    }

    [Fact]
    public async Task StudentProfileQueryUsesAssessmentIdentityForDisplayAndActivityWeight()
    {
        GradeRecord[] grades =
        [
            LegacyGrade("MATH", "EXAM_1", 10),
            LegacyGrade("الرياضيات", "ACTIVITIES", 0),
        ];
        var students = DispatchProxy.Create<IStudentRepository, StudentRepositoryProxy>();
        ((StudentRepositoryProxy)students).Rows = [Student()];
        var query = new StudentProfileQuery(
            Actor(), students, new GradeStore(grades), rules: new RuleStore(), clock: new FixedClock());

        StudentProfileDto profile = await query.BuildAsync("M1", "2025/2026");

        Assert.True(profile.GradesAvailable);
        Assert.Equal(6, profile.Averages!.Term1);
        StudentCardSubject subject = Assert.Single(profile.Subjects);
        Assert.Equal("الرياضيات", subject.Subject);
        Assert.Equal(6, profile.SubjectAverages[subject.Subject]);
        StudentCardGradeChip[] chips = subject.Semesters.SelectMany(semester => semester.Chips).ToArray();
        Assert.Equal([10, 0], chips.Select(chip => chip.Grade));
        Assert.Equal([false, true], chips.Select(chip => chip.IsActivity));
    }

    private static GradingContextInput Context(bool includeWeight = false)
    {
        List<SubjectWeightRuleRow> weights = includeWeight
            ?
            [
                new SubjectWeightRuleRow
                {
                    RuleSetId = 1,
                    CycleCode = "C",
                    SubjectCode = "MATH",
                    ExamWeightBps = 6000,
                    ActivityWeightBps = 4000,
                    Source = RuleSource.Official,
                },
            ]
            : [];

        return new GradingContextInput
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
                    new CoefficientRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = "C",
                        LevelCode = "*",
                        StreamCode = "*",
                        SubjectCode = "MATH",
                        Coefficient = 1,
                        Source = RuleSource.Official,
                    },
                ],
                Weights = weights,
            },
        };
    }

    private static GradeRecord Grade(string assessment, double grade) => new()
    {
        SchoolYear = "2025/2026",
        CycleCode = "C",
        StudentCode = "M1",
        Subject = "الرياضيات",
        SubjectCode = "MATH",
        Assessment = assessment,
        Grade = grade,
        Semester = "1",
    };

    private static GradeRecord LegacyGrade(string subject, string assessment, double grade)
    {
        GradeRecord row = Grade(assessment, grade);
        row.Subject = subject;
        row.SubjectCode = null;
        return row;
    }

    private static StubActorProvider Actor() =>
        new(new ActorContext(7, "C", new HashSet<string> { Roles.Directeur }));

    private static StudentDto StudentDto() =>
        new(1, "M1", "أحمد", null, "2015-03-10", string.Empty, "m", "S1",
            "الأولى", string.Empty, "2025/2026", "active", "new", "C");

    private static Student Student() => new()
    {
        Id = 1,
        Code = "M1",
        FullName = "أحمد",
        BirthDate = new DateOnly(2015, 3, 10),
        SchoolYear = "2025/2026",
        CycleCode = "C",
        Section = "S1",
        Level = "الأولى",
        Status = StudentStatus.Active,
    };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(2025, 10, 1, 0, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class RuleStore : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(Payload());

        public Task<RuleSetPayload?> GetForCalculationAsync(
            string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(Payload());

        private static RuleSetPayload Payload() => new()
        {
            RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
            CalculationPolicy = CalculationPolicy.Legacy(1, 1, "C"),
            Coefficients =
            [
                new CoefficientRuleRow
                {
                    RuleSetId = 1,
                    CycleCode = "C",
                    LevelCode = "*",
                    StreamCode = "*",
                    SubjectCode = "MATH",
                    Coefficient = 1,
                    Source = RuleSource.Official,
                },
            ],
            Weights =
            [
                new SubjectWeightRuleRow
                {
                    RuleSetId = 1,
                    CycleCode = "C",
                    SubjectCode = "MATH",
                    ExamWeightBps = 6000,
                    ActivityWeightBps = 4000,
                    Source = RuleSource.Official,
                },
            ],
        };
    }

    private sealed class GradeStore(IReadOnlyList<GradeRecord> rows) : IGradeStore
    {
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(rows
                .Where(row => row.StudentCode == studentCode
                    && row.SchoolYear == schoolYear
                    && row.CycleCode == cycleCode)
                .ToArray());

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(rows.ToArray());

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(
            int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    public class StudentRepositoryProxy : DispatchProxy
    {
        public IReadOnlyList<Student> Rows { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                nameof(IStudentRepository.GetByCodeAsync) => Task.FromResult(Rows.SingleOrDefault(row =>
                    row.Code == (string)args![0]!
                    && row.SchoolYear == (string)args[1]!
                    && row.CycleCode == (string)args[2]!)),
                nameof(IStudentRepository.ListEnrollmentsByCodeAsync) =>
                    Task.FromResult<IReadOnlyList<Student>>(Rows
                        .Where(row => row.Code == (string)args![0]! && row.CycleCode == (string)args[1]!)
                        .ToArray()),
                _ => throw new NotSupportedException(),
            };
    }
}
