using System.Reflection;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class SemesterPartitionTests
{
    private const string SchoolYear = "2026/2027";
    private const string Cycle = CycleCodes.Qualifiant;
    private const string Section = "2BACSPF-1";

    public static TheoryData<string?, int?> TermTexts()
    {
        var texts = new TheoryData<string?, int?>();
        texts.Add("1", 1);
        texts.Add("2", 2);
        texts.Add("1.0", 1);
        texts.Add("2.00", 2);
        texts.Add(" 1 ", 1);
        texts.Add("\t2\n", 2);
        texts.Add("01", 1);
        texts.Add("+2", 2);
        texts.Add("1e0", 1);
        texts.Add("2E0", 2);
        texts.Add("1.", 1);
        texts.Add(null, null);
        texts.Add("", null);
        texts.Add("   ", null);
        texts.Add("0", null);
        texts.Add("3", null);
        texts.Add("1.5", null);
        texts.Add("abc", null);
        texts.Add("1,0", null);
        texts.Add("NaN", null);
        texts.Add("Infinity", null);
        texts.Add("-1", null);
        texts.Add("١", null);
        return texts;
    }

    [Theory]
    [MemberData(nameof(TermTexts))]
    public void InvariantNumericTextKeepsOnlyTermsOneAndTwo(string? text, int? term) =>
        Assert.Equal(term, StudentGradeIdentity.TrySemester(text));

    [Fact]
    public void LegacyTermTextPartitionsAveragesAndDropsOtherText()
    {
        GradeRecord[] grades =
        [
            Mark("EXAM_1", 16, "1.0"),
            Mark("EXAM_2", 12, " 1 "),
            Mark("EXAM_1", 10, "2.0"),
            Mark("EXAM_2", 14, "+2"),
            Mark("EXAM_3", 20, "3"),
            Mark("EXAM_3", 0, null),
            Mark("EXAM_4", 0, "   "),
            Mark("EXAM_4", 0, "abc"),
        ];

        StudentAveragesResult averages =
            StudentAverages.ComputeStudentAverages(grades, branch: null, AverageContext());
        TermSubjectAverages first =
            StudentAverages.ComputeTermSubjectAverages(grades, 1, branch: null, AverageContext());
        TermSubjectAverages second =
            StudentAverages.ComputeTermSubjectAverages(grades, 2, branch: null, AverageContext());
        IReadOnlyDictionary<string, double> annual =
            StudentAverages.ComputeAnnualSubjectAverages(grades, branch: null, AverageContext());

        Assert.Equal(14, averages.Term1);
        Assert.Equal(12, averages.Term2);
        Assert.Equal(13, averages.General);
        Assert.False(averages.Incomplete);
        Assert.Equal(14, Assert.Single(first.Values).Value);
        Assert.Equal(12, Assert.Single(second.Values).Value);
        Assert.Equal(13, Assert.Single(annual).Value);
    }

    [Fact]
    public async Task PreviewAndOfficialResultsKeepTheSameLegacyTermAveragesAndRanks()
    {
        GradeRecord[] grades =
        [
            CohortMark("S1", "EXAM_1", 16, " 1 ", 1),
            CohortMark("S2", "EXAM_1", 12, "1.0", 2),
            CohortMark("S2", "EXAM_2", 20, "9", 3),
            CohortMark("S2", "EXAM_1", 8, "2.0", 4),
        ];
        Student[] students =
        [
            Roster("S1", "أحمد"),
            Roster("S2", "سلمى"),
        ];
        ClassResultsCalculationService service = Service(students, grades);

        ClassResultsOutput preview = await service.ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle, Section));
        ClassCohortResultsOutput official = await service.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, Cycle, "1", Section));

        ComputedStudentResult previewHigh = preview.Rows.Single(row => row.StudentCode == "S1");
        ComputedStudentResult previewLow = preview.Rows.Single(row => row.StudentCode == "S2");
        ComputedCohortStudentResult officialHigh = official.Rows.Single(row => row.Student.StudentCode == "S1");
        ComputedCohortStudentResult officialLow = official.Rows.Single(row => row.Student.StudentCode == "S2");

        Assert.Equal(16, previewHigh.Term1Average);
        Assert.Null(previewHigh.Term2Average);
        Assert.Equal(12, previewLow.Term1Average);
        Assert.Equal(8, previewLow.Term2Average);
        Assert.Equal(previewHigh.Term1Average, officialHigh.Student.Term1Average);
        Assert.Equal(previewLow.Term1Average, officialLow.Student.Term1Average);
        Assert.Equal(previewLow.Term2Average, officialLow.Student.Term2Average);
        Assert.Equal(1, officialHigh.ClassRank);
        Assert.Equal(2, officialLow.ClassRank);
        Assert.False(officialHigh.IsClassTie);
        Assert.Equal(2, officialHigh.ClassCohortSize);
        Assert.True(officialHigh.IsEligibleForOfficialDecision);
        Assert.True(officialLow.IsEligibleForOfficialDecision);
        Assert.False(preview.OfficialExportBlocked);
        Assert.False(official.OfficialExportBlocked);
    }

    [Fact]
    public async Task TermOneIssuanceHashOmitsGradesOutsideTermOne()
    {
        GradeRecord termOne = CohortMark("S1", "EXAM_1", 16, " 1 ", 1);
        GradeRecord[] withOtherTerms =
        [
            termOne,
            CohortMark("S1", "EXAM_1", 8, "2.0", 2),
            CohortMark("S1", "EXAM_2", 20, "9", 3),
        ];
        Student[] students = [Roster("S1", "أحمد")];

        ComputedCohortStudentResult termOneOnly = await Cohort(students, [termOne], "1");
        ComputedCohortStudentResult fullTermOne = await Cohort(students, withOtherTerms, "1");
        ComputedCohortStudentResult fullTermTwo = await Cohort(students, withOtherTerms, "2");
        ClassResultsOutput preview = await Service(students, withOtherTerms).ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle, Section));

        Assert.Equal(16, termOneOnly.Student.Term1Average);
        Assert.Equal(16, fullTermOne.Student.Term1Average);
        Assert.Equal(8, fullTermOne.Student.Term2Average);
        Assert.Equal(termOneOnly.Student.InputSnapshotHash, fullTermOne.Student.InputSnapshotHash);
        Assert.NotEqual(fullTermOne.Student.InputSnapshotHash, fullTermTwo.Student.InputSnapshotHash);
        Assert.Equal(fullTermTwo.Student.InputSnapshotHash, Assert.Single(preview.Rows).InputSnapshotHash);
    }

    private static async Task<ComputedCohortStudentResult> Cohort(
        IReadOnlyList<Student> students, IReadOnlyList<GradeRecord> grades, string termCode)
    {
        ClassCohortResultsOutput output = await Service(students, grades).ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, Cycle, termCode, Section));
        return Assert.Single(output.Rows);
    }

    private static ClassResultsCalculationService Service(
        IReadOnlyList<Student> students, IReadOnlyList<GradeRecord> grades)
    {
        var studentRepo = DispatchProxy.Create<IStudentRepository, StudentRepoProxy>();
        ((StudentRepoProxy)studentRepo).Students = students;
        return new ClassResultsCalculationService(
            new GradeStore(grades),
            new RuleStore(QualifiantRules()),
            studentRepo,
            new SectionLevels(students),
            new FixedClock());
    }

    private static GradeRecord Mark(string assessment, double grade, string? semester) => new()
    {
        SchoolYear = "2025/2026",
        CycleCode = "C",
        StudentCode = "M1",
        Subject = "الرياضيات",
        SubjectCode = "MATH",
        Assessment = assessment,
        Grade = grade,
        Semester = semester,
    };

    private static GradingContextInput AverageContext() => new()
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
        },
    };

    private static GradeRecord CohortMark(
        string studentCode, string assessment, double grade, string semester, int id) => new()
    {
        Id = id,
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        StudentCode = studentCode,
        Section = Section,
        Subject = "الرياضيات",
        Assessment = assessment,
        Grade = grade,
        Semester = semester,
    };

    private static Student Roster(string code, string name) => new()
    {
        Id = code == "S1" ? 1 : 2,
        Code = code,
        FullName = name,
        Section = Section,
        Level = "2BAC",
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        Status = StudentStatus.Active,
    };

    private static RuleSetPayload QualifiantRules() => new()
    {
        RuleSet = new StageRuleSet
        {
            Id = 10,
            Revision = 2,
            SchoolYear = SchoolYear,
            Status = RuleSetStatuses.Active,
        },
        CalculationPolicy = CalculationPolicy.Legacy(10, 2, Cycle),
        Coefficients =
        [
            new CoefficientRuleRow
            {
                RuleSetId = 10,
                CycleCode = Cycle,
                LevelCode = "*",
                StreamCode = "*",
                SubjectCode = "MATH",
                Coefficient = 3,
                Source = RuleSource.Official,
            },
        ],
    };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class SectionLevels(IReadOnlyList<Student> students) : ISectionLevelProvider
    {
        public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Dictionary<string, string> map = students
                .Where(student => !string.IsNullOrWhiteSpace(student.Section))
                .GroupBy(student => student.Section!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Level, StringComparer.OrdinalIgnoreCase);
            return Task.FromResult<IReadOnlyDictionary<string, string>>(map);
        }
    }

    private sealed class RuleStore(RuleSetPayload payload) : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(payload);

        public Task<RuleSetPayload?> GetForCalculationAsync(
            string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(payload);

        public Task<RuleSetPayload?> GetForPreviewAsync(
            string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(payload);
    }

    private sealed class GradeStore(IReadOnlyList<GradeRecord> rows) : IGradeStore
    {
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new GradePage { Total = rows.Count, Rows = rows });

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(rows.Where(row => row.StudentCode == studentCode).ToList());

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(rows);

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    public class StudentRepoProxy : DispatchProxy
    {
        public IReadOnlyList<Student> Students { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IStudentRepository.ListByYearAsync) => Task.FromResult(Students),
            _ => throw new NotSupportedException(),
        };
    }
}
