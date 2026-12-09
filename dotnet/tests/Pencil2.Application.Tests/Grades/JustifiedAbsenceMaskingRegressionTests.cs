using System.Reflection;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

/// <summary>
/// Regression: an explicit justified absence for canonical EXAM_1 must mask a
/// stale legacy Arabic "(فرض 1)" mark for the same assessment, so the subject
/// average comes only from EXAM_2 (10.00), never (12 + 10) / 2 = 11.00.
/// All fixtures are synthetic.
/// </summary>
public sealed class JustifiedAbsenceMaskingRegressionTests
{
    private const string SchoolYear = "2025/2026";
    private const string Cycle = CycleCodes.Collegial;
    private const string Section = "1APIC-1";

    [Fact]
    public void JustifiedAbsenceMasksStaleLegacyMarkInTermAverage()
    {
        GradeRecord[] grades = ArabicGrades("M1");

        StudentAveragesResult result =
            StudentAverages.ComputeStudentAverages(grades, branch: null, Context());
        TermAverageResult term = StudentAverages.ComputeTermAverage(grades, branch: null, Context());
        TermSubjectAverages subjects =
            StudentAverages.ComputeTermSubjectAverages(grades, semester: 1, branch: null, Context());

        Assert.Equal(10, result.Term1);
        Assert.Equal(10, result.General);
        Assert.False(result.Incomplete);
        Assert.Equal(10, term.Value);
        Assert.Equal(10, Assert.Single(subjects.Values).Value);
    }

    [Fact]
    public void JustifiedOnlySubjectProducesNoAverageInsteadOfZero()
    {
        GradeRecord[] grades =
        [
            Grade("M1", "اللغة العربية", "ARABIC", "EXAM_1", grade: null, GradeValues.JustifiedAbsence),
        ];

        StudentAveragesResult result =
            StudentAverages.ComputeStudentAverages(grades, branch: null, Context());
        TermSubjectAverages subjects =
            StudentAverages.ComputeTermSubjectAverages(grades, semester: 1, branch: null, Context());

        Assert.Null(result.Term1);
        Assert.Null(result.General);
        Assert.Empty(subjects.Values);
    }

    [Fact]
    public void GenuineZeroMarkStillCountsAlongsideJustifiedMasking()
    {
        GradeRecord[] grades =
        [
            Grade("M1", "اللغة العربية", "ARABIC", "EXAM_1", grade: 0),
            Grade("M1", "اللغة العربية", "ARABIC", "EXAM_2", grade: 10),
        ];

        StudentAveragesResult result =
            StudentAverages.ComputeStudentAverages(grades, branch: null, Context());

        Assert.Equal(5, result.Term1);
    }

    [Fact]
    public async Task GroupedDetailsQueryExposesMaskedBreakdownAndFullRoster()
    {
        ClassResultsCalculationService service = Service(ArabicGrades("M1"));
        var query = new ClassResultsQuery(
            SchoolYear, Cycle, ReferenceDate: new DateOnly(2026, 2, 15))
        {
            IncludeAssessmentDetails = true,
        };

        ClassResultsOutput output = await service.ComputeGradeGroupedResultsAsync(query);

        Assert.Null(output.StudentLookupException);
        Assert.Null(output.GradeReadException);
        Assert.True(output.RulesAvailable);

        ComputedStudentResult row = Assert.Single(output.Rows);
        Assert.Equal("M1", row.StudentCode);
        Assert.Equal(10, row.Term1Average);
        Assert.Equal("10.00", row.Term1Text);
        Assert.Equal(10, row.GeneralAverage);

        ClassResultAssessmentDetails details = row.AssessmentDetails!;
        Assert.NotNull(details);
        Assert.Equal(SchoolYear, details.Context.SchoolYear);
        Assert.Equal(Cycle, details.Context.CycleCode);
        Assert.Equal(Section, details.Context.Section);
        Assert.Equal("1APIC", details.Context.LevelCode);
        Assert.Equal(10, details.FirstTerm.Result.Value);
        Assert.True(details.FirstTerm.Result.Ok);
        Assert.Null(details.SecondTerm.Result.Value);
        Assert.Empty(details.SecondTerm.Subjects);

        ClassResultSubjectDetails subject = Assert.Single(details.FirstTerm.Subjects);
        Assert.Equal("ARABIC", subject.SubjectCode);
        Assert.Equal("اللغة العربية", subject.Subject);
        Assert.Equal(10, subject.Average);
        Assert.Null(subject.RuleError);
        Assert.Equal(2, subject.ExpectedExamCount);
        Assert.NotNull(subject.Coefficient);
        Assert.True(subject.Coefficient!.Ok);
        Assert.Equal(3, subject.Coefficient.Coefficient);
        Assert.NotNull(subject.Weights);
        Assert.True(subject.Weights!.IsAuthoritative);
        Assert.Equal(0.75, subject.Weights.ExamWeight);
        Assert.Equal(0.25, subject.Weights.ActivityWeight);

        Assert.Equal(2, subject.Assessments.Count);
        Assert.Contains(subject.Assessments,
            mark => mark.Assessment == "EXAM_1" && mark.IsJustifiedAbsence && mark.Mark is null);
        Assert.Contains(subject.Assessments,
            mark => mark.Assessment == "EXAM_2" && !mark.IsJustifiedAbsence && mark.Mark == 10);
        Assert.DoesNotContain(subject.Assessments, mark => mark.Mark == 12);

        // Roster includes the grade-less student M2 for diagnostic matching.
        Assert.Equal(2, output.ComparisonRoster.Count);
        MassarComparisonRosterStudent rosterOnly =
            output.ComparisonRoster.Single(student => student.StudentCode == "M2");
        Assert.Equal(Section, rosterOnly.Section);
        Assert.Equal("1APIC", rosterOnly.LevelCode);
        Assert.Contains(output.ComparisonRoster, student => student.StudentCode == "M1");
    }

    [Fact]
    public async Task OrdinaryGroupedQueryStillMasksWithoutDetailsCost()
    {
        ClassResultsCalculationService service = Service(ArabicGrades("M1"));
        var query = new ClassResultsQuery(
            SchoolYear, Cycle, ReferenceDate: new DateOnly(2026, 2, 15));

        ClassResultsOutput output = await service.ComputeGradeGroupedResultsAsync(query);

        ComputedStudentResult row = Assert.Single(output.Rows);
        Assert.Equal(10, row.Term1Average);
        Assert.Equal(10, row.GeneralAverage);
        Assert.Null(row.AssessmentDetails);
        Assert.Empty(output.ComparisonRoster);
    }

    [Fact]
    public async Task CohortPrefilterAlsoMasksStaleLegacyMark()
    {
        ClassResultsCalculationService service = Service(ArabicGrades("M1"));
        var query = new ClassCohortResultsQuery(
            SchoolYear, Cycle, TermCode: "1", ReferenceDate: new DateOnly(2026, 2, 15));

        ClassCohortResultsOutput output = await service.ComputeCohortCouncilResultsAsync(query);

        ComputedCohortStudentResult row =
            output.Rows.Single(item => item.Student.StudentCode == "M1");
        Assert.Equal(10, row.Student.Term1Average);
        Assert.False(row.Term1Incomplete);
        Assert.True(row.HasTerm1Grades);
        // Entered-record count semantics are preserved (legacy 12 + EXAM_2 10).
        Assert.Equal(2, row.GradeCount);
        Assert.Null(row.Student.AssessmentDetails);
    }

    private static ClassResultsCalculationService Service(IReadOnlyList<GradeRecord> grades)
    {
        var students = DispatchProxy.Create<IStudentRepository, StudentRepositoryProxy>();
        ((StudentRepositoryProxy)students).Rows = [Student("M1"), Student("M2")];

        return new ClassResultsCalculationService(
            new GradeStoreFake(grades),
            new RuleStoreFake(Payload()),
            students,
            sectionLevels: null,
            clock: new FixedClock());
    }

    private static Student Student(string code) => new()
    {
        Id = code == "M1" ? 1 : 2,
        Code = code,
        FullName = $"Synthetic {code}",
        Section = Section,
        Level = "1APIC",
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        Status = StudentStatus.Active,
    };

    private static GradeRecord[] ArabicGrades(string studentCode) =>
    [
        Grade(studentCode, "اللغة العربية (فرض 1)", subjectCode: null, assessment: null, grade: 12),
        Grade(studentCode, "اللغة العربية", "ARABIC", "EXAM_1", grade: null, GradeValues.JustifiedAbsence),
        Grade(studentCode, "اللغة العربية", "ARABIC", "EXAM_2", grade: 10),
    ];

    private static GradeRecord Grade(
        string studentCode,
        string subject,
        string? subjectCode,
        string? assessment,
        double? grade,
        string? absence = null) => new()
    {
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        StudentCode = studentCode,
        Section = Section,
        Subject = subject,
        SubjectCode = subjectCode,
        Assessment = assessment,
        Grade = grade,
        Absence = absence,
        Semester = "1",
    };

    private static GradingContextInput Context() => new()
    {
        CycleCode = Cycle,
        SchoolYear = SchoolYear,
        Section = Section,
        LevelCode = "*",
        StreamCode = "*",
        RuleSet = Payload(),
    };

    private static RuleSetPayload Payload() => new()
    {
        RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
        CalculationPolicy = CalculationPolicy.Legacy(1, 1, Cycle),
        Coefficients =
        [
            new CoefficientRuleRow
            {
                RuleSetId = 1,
                CycleCode = Cycle,
                LevelCode = "*",
                StreamCode = "*",
                SubjectCode = "ARABIC",
                Coefficient = 3,
                Source = RuleSource.Official,
            },
        ],
        ExamCounts =
        [
            new ExamCountRuleRow
            {
                RuleSetId = 1,
                CycleCode = Cycle,
                LevelCode = "*",
                SubjectCode = "ARABIC",
                ExamCount = 2,
                Source = RuleSource.Official,
            },
        ],
        Weights =
        [
            new SubjectWeightRuleRow
            {
                RuleSetId = 1,
                CycleCode = Cycle,
                SubjectCode = "ARABIC",
                ExamWeightBps = 7500,
                ActivityWeightBps = 2500,
                Source = RuleSource.Official,
            },
        ],
    };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(2026, 2, 15, 0, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class RuleStoreFake(RuleSetPayload payload) : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(payload);

        public Task<RuleSetPayload?> GetForCalculationAsync(
            string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(payload);
    }

    private sealed class GradeStoreFake(IReadOnlyList<GradeRecord> rows) : IGradeStore
    {
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(rows
                .Where(row => row.StudentCode == studentCode
                    && row.SchoolYear == schoolYear
                    && row.CycleCode == cycleCode)
                .ToArray());

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(rows
                .Where(row => row.SchoolYear == schoolYear && row.CycleCode == cycleCode)
                .ToArray());

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    public class StudentRepositoryProxy : DispatchProxy
    {
        public IReadOnlyList<Student> Rows { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                nameof(IStudentRepository.ListByYearAsync) =>
                    Task.FromResult<IReadOnlyList<Student>>(Rows),
                _ => throw new NotSupportedException(targetMethod?.Name),
            };
    }
}
