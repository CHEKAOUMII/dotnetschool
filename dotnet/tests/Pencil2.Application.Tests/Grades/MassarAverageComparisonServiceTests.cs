using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class MassarAverageComparisonServiceTests
{
    private const string SchoolYear = "2025/2026";
    private const string Cycle = CycleCodes.Collegial;
    private const string Section = "1APIC-1";
    private const string Level = "1APIC";

    [Theory]
    [InlineData(1, 0.0, 17.0, 0.0, MassarAverageComparisonStatus.Match)]
    [InlineData(2, 17.0, 0.0, 0.0, MassarAverageComparisonStatus.Match)]
    [InlineData(1, null, 17.0, 0.0, MassarAverageComparisonStatus.MissingMarks)]
    [InlineData(2, 17.0, null, 0.0, MassarAverageComparisonStatus.MissingMarks)]
    public async Task ComparesTheSelectedTermWithoutTreatingZeroOrOtherTermAsMissing(
        int semester,
        double? term1,
        double? term2,
        double? reference,
        MassarAverageComparisonStatus expected)
    {
        var reader = new FakeWorkbookReader(Workbook(
            semester,
            Sheet("SYNTHETIC", Reference("SYN-001", reference))));
        var results = new FakeResultsCalculation(Output(
            [Student("SYN-001", term1, term2)],
            [Roster("SYN-001")]));
        var service = new MassarAverageComparisonService(reader, results, Actor());
        using var cts = new CancellationTokenSource();
        var request = new MassarAverageComparisonRequest(
            @"C:\synthetic\MoyenneCc.xlsx",
            SchoolYear,
            Cycle,
            new DateOnly(2026, 2, 15));

        MassarAverageComparisonReport report = await service.CompareAsync(request, cts.Token);

        MassarAverageComparisonRow row = Assert.Single(report.Rows);
        Assert.Equal(semester == 1 ? term1 : term2, row.AppAverage);
        Assert.Equal(reference, row.MassarAverage);
        Assert.Equal(expected, row.Status);
        Assert.Equal(semester, report.Semester);
        Assert.True(results.LastQuery!.IncludeAssessmentDetails);
        Assert.Equal(request.SchoolYear, results.LastQuery.SchoolYear);
        Assert.Equal(request.CycleCode, results.LastQuery.CycleCode);
        Assert.Equal(request.ReferenceDate, results.LastQuery.ReferenceDate);
        Assert.Equal(cts.Token, reader.LastCancellationToken);
        Assert.Equal(cts.Token, results.LastCancellationToken);
    }

    [Theory]
    [InlineData(10, 14, 13)]
    [InlineData(11, 13, 12.5)]
    public async Task ReconstructsFromPublishedSubjectsAndDetectsDifferencesEvenWhenTermMatches(
        double appMathAverage, double appArabicAverage, double appTermAverage)
    {
        MassarAverageReferenceRow source = new(
            19,
            " m-001 ",
            "Synthetic pupil",
            12.5,
            Subjects(
                ("  الرِّياضيات  ", 14),
                ("اللُغَةُ  العَرَبِيَّةُ", 12)));
        var reader = new FakeWorkbookReader(Workbook(
            1,
            new MassarAverageSheet("  sheet a  ", " 1apic-1 ", Level, [source])));
        ClassResultSubjectDetails math = Subject("MATH", "الرياضيات", appMathAverage, coefficient: 1);
        ClassResultSubjectDetails arabic = Subject("ARABIC", "اللغة العربية", appArabicAverage, coefficient: 3);
        var results = new FakeResultsCalculation(Output(
            [
                Student(
                    "M-001",
                    term1: appTermAverage,
                    term2: 15,
                    section: "1APIC-1",
                    term1Subjects: [math, arabic]),
            ],
            [
                Roster("M-001", section: "1APIC-1", level: Level),
            ]));
        var service = new MassarAverageComparisonService(reader, results, Actor());

        MassarAverageComparisonReport report = await service.CompareAsync(
            new MassarAverageComparisonRequest(
                @"C:\synthetic\MoyenneCc.xlsx",
                SchoolYear,
                Cycle));

        MassarAverageComparisonRow row = Assert.Single(report.Rows);
        Assert.Equal("M-001", row.StudentCode);
        Assert.Equal(MassarAverageComparisonStatus.Difference, row.Status);
        Assert.Equal(appTermAverage, row.AppAverage);
        Assert.Equal(12.5, row.MassarAverage);
        Assert.Equal(12.5, row.ReconstructedAverage);
        Assert.Equal("1APIC-1", row.LocalSection);
        Assert.Equal(2, row.Subjects.Count);

        MassarAverageSubjectComparison mathComparison =
            row.Subjects.Single(subject => subject.SubjectCode == "MATH");
        Assert.Equal(appMathAverage, mathComparison.AppAverage);
        Assert.Equal(14, mathComparison.MassarAverage);
        Assert.Equal(MassarAverageComparisonStatus.Difference, mathComparison.Status);
        Assert.Equal(math, mathComparison.Calculation);

        MassarAverageSubjectComparison arabicComparison =
            row.Subjects.Single(subject => subject.SubjectCode == "ARABIC");
        Assert.Equal(appArabicAverage, arabicComparison.AppAverage);
        Assert.Equal(12, arabicComparison.MassarAverage);
        Assert.Equal(MassarAverageComparisonStatus.Difference, arabicComparison.Status);
    }

    [Fact]
    public async Task DistinguishesMissingInputsUnknownPupilsAndSectionMismatch()
    {
        MassarAverageSheet currentSection = new(
            "Current",
            Section,
            Level,
            [
                Reference("NO-GRADES", 10, ("MATH", 10)),
                Reference("NO-REFERENCE", null, ("الرياضيات", null)),
                Reference("UNKNOWN", 10),
            ]);
        MassarAverageSheet mismatchedSection = new(
            "Different",
            "1APIC-2",
            Level,
            [Reference("MOVED", 8)]);
        var reader = new FakeWorkbookReader(Workbook(
            1,
            currentSection,
            mismatchedSection));
        var results = new FakeResultsCalculation(Output(
            [
                Student(
                    "NO-REFERENCE",
                    term1: 9,
                    term2: null,
                    term1Subjects: [Subject("MATH", "الرياضيات", 9, coefficient: 1)]),
                Student("MOVED", term1: 8, term2: null, section: Section),
            ],
            [
                Roster("NO-GRADES", section: "1APIC - 1"),
                Roster("NO-REFERENCE"),
                Roster("MOVED"),
                Roster("APP-ONLY"),
            ]));
        var service = new MassarAverageComparisonService(reader, results, Actor());

        MassarAverageComparisonReport report = await service.CompareAsync(
            new MassarAverageComparisonRequest(
                @"C:\synthetic\MoyenneCc.xlsx",
                SchoolYear,
                Cycle));

        MassarAverageComparisonRow noGrades = report.Rows.Single(row => row.StudentCode == "NO-GRADES");
        Assert.Equal(MassarAverageComparisonStatus.MissingMarks, noGrades.Status);
        Assert.Null(noGrades.AppAverage);
        Assert.Equal(10, noGrades.ReconstructedAverage);
        Assert.Equal(MassarAverageComparisonStatus.MissingReference,
            report.Rows.Single(row => row.StudentCode == "APP-ONLY").Status);
        MassarAverageComparisonRow noReference =
            report.Rows.Single(row => row.StudentCode == "NO-REFERENCE");
        Assert.Equal(MassarAverageComparisonStatus.MissingReference, noReference.Status);
        Assert.Equal(
            MassarAverageComparisonStatus.MissingReference,
            Assert.Single(noReference.Subjects).Status);
        Assert.Equal(
            MassarAverageComparisonStatus.StudentNotFound,
            report.Rows.Single(row => row.StudentCode == "UNKNOWN").Status);

        MassarAverageComparisonRow moved =
            report.Rows.Single(row => row.StudentCode == "MOVED" && row.SourceSheet == "Different");
        Assert.Equal(MassarAverageComparisonStatus.SectionMismatch, moved.Status);
        Assert.Equal("1APIC-2", moved.Section);
        Assert.Equal(Section, moved.LocalSection);
        Assert.Null(moved.AppAverage);
        Assert.Equal(8, moved.MassarAverage);

        MassarAverageComparisonRow local =
            report.Rows.Single(row => row.StudentCode == "MOVED" && row.Section == Section);
        Assert.Equal(MassarAverageComparisonStatus.MissingReference, local.Status);
        Assert.Equal(8, local.AppAverage);
        Assert.Null(local.MassarAverage);
    }

    [Fact]
    public async Task SectionLevelReadFailurePreventsComparisonsEvenWithAnAvailableRoster()
    {
        var reader = new FakeWorkbookReader(Workbook(1,
            Sheet("SYNTHETIC", Reference("SYN-001", 10))));
        ClassResultsOutput failingOutput = Output([Student("SYN-001", 10, null)], [Roster("SYN-001")]) with
        {
            SectionLevelReadException = new InvalidOperationException("Synthetic read failure"),
        };
        var service = new MassarAverageComparisonService(reader, new FakeResultsCalculation(failingOutput), Actor());

        await Assert.ThrowsAsync<MassarAverageWorkbookException>(() =>
            service.CompareAsync(new MassarAverageComparisonRequest("synthetic.xlsx", SchoolYear, Cycle)));
    }

    [Fact]
    public async Task ASubjectWithMarksAndAMissingCoefficientIdentifiesTheRuleGap()
    {
        ClassResultSubjectDetails french = Subject("FRENCH", "اللغة الفرنسية", 12, coefficient: 1);
        french = french with
        {
            Coefficient = french.Coefficient! with { Ok = false, Code = StageRuleErrorCodes.MissingRule },
        };
        var reader = new FakeWorkbookReader(Workbook(1,
            Sheet("SYNTHETIC", Reference("SYN-001", 12, ("FRENCH", 12)))));
        var results = new FakeResultsCalculation(Output(
            [Student("SYN-001", null, null, term1Subjects: [french])], [Roster("SYN-001")]));

        MassarAverageComparisonReport report = await new MassarAverageComparisonService(reader, results, Actor())
            .CompareAsync(new MassarAverageComparisonRequest("synthetic.xlsx", SchoolYear, Cycle));

        MassarAverageComparisonRow row = Assert.Single(report.Rows);
        Assert.Equal(MassarAverageComparisonStatus.MissingRule, row.Status);
        Assert.Equal(MassarAverageComparisonStatus.MissingRule, Assert.Single(row.Subjects).Status);
    }

    [Fact]
    public async Task RulesAndPartialInputFailuresFailClosedBeforeValueComparison()
    {
        MassarAverageWorkbook workbook = Workbook(
            1,
            Sheet(
                "Rule input",
                Reference("RULE-GAP", 12, ("  الرياضيات  ", 12))));
        ClassResultsOutput missingRule = Output(
            [
                Student(
                    "RULE-GAP",
                    term1: 12,
                    term2: null,
                    incomplete: true,
                    term1Subjects:
                    [
                        Subject(
                            "MATH",
                            "الرياضيات",
                            average: null,
                            coefficient: null,
                            ruleError: StageRuleErrorCodes.MissingRule),
                    ]),
            ],
            [Roster("RULE-GAP")],
            rulesAvailable: false);
        var missingRuleService = new MassarAverageComparisonService(
            new FakeWorkbookReader(workbook),
            new FakeResultsCalculation(missingRule),
            Actor());

        MassarAverageComparisonReport missingRuleReport =
            await missingRuleService.CompareAsync(
                new MassarAverageComparisonRequest(
                    @"C:\synthetic\MoyenneCc.xlsx",
                    SchoolYear,
                    Cycle));

        MassarAverageComparisonRow missingRuleRow = Assert.Single(missingRuleReport.Rows);
        Assert.Equal(MassarAverageComparisonStatus.MissingRule, missingRuleRow.Status);
        Assert.Equal(
            MassarAverageComparisonStatus.MissingRule,
            Assert.Single(missingRuleRow.Subjects).Status);
        Assert.Null(missingRuleRow.ReconstructedAverage);

        ClassResultsOutput partialRead = Output(
            [],
            [Roster("RULE-GAP")],
            gradeReadException: new InvalidOperationException("partial grade read"));
        var partialReadReader = new FakeWorkbookReader(workbook);
        var partialReadResults = new FakeResultsCalculation(partialRead);
        var partialReadService = new MassarAverageComparisonService(
            partialReadReader,
            partialReadResults,
            Actor());

        await Assert.ThrowsAsync<MassarAverageWorkbookException>(() =>
            partialReadService.CompareAsync(
                new MassarAverageComparisonRequest(
                    @"C:\synthetic\MoyenneCc.xlsx",
                    SchoolYear,
                    Cycle)));
        Assert.Equal(1, partialReadReader.ReadCount);
        Assert.Equal(1, partialReadResults.ComputeCount);

        ClassResultsOutput partialRoster = Output(
            [],
            [],
            studentLookupException: new InvalidOperationException("partial roster read"));
        var partialRosterReader = new FakeWorkbookReader(workbook);
        var partialRosterResults = new FakeResultsCalculation(partialRoster);
        var partialRosterService = new MassarAverageComparisonService(
            partialRosterReader,
            partialRosterResults,
            Actor());

        await Assert.ThrowsAsync<MassarAverageWorkbookException>(() =>
            partialRosterService.CompareAsync(
                new MassarAverageComparisonRequest(
                    @"C:\synthetic\MoyenneCc.xlsx",
                    SchoolYear,
                    Cycle)));
        Assert.Equal(1, partialRosterReader.ReadCount);
        Assert.Equal(1, partialRosterResults.ComputeCount);
    }

    [Fact]
    public async Task AuthorizationHappensBeforeWorkbookIoAndGradeRead()
    {
        var reader = new FakeWorkbookReader(Workbook(
            1,
            Sheet("SYNTHETIC", Reference("SYN-001", 10))));
        var results = new FakeResultsCalculation(Output(
            [Student("SYN-001", 10, null)],
            [Roster("SYN-001")]));
        var service = new MassarAverageComparisonService(
            reader,
            results,
            Actor(Roles.AdminAssistant));

        await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.CompareAsync(
                new MassarAverageComparisonRequest(
                    @"C:\synthetic\MoyenneCc.xlsx",
                    SchoolYear,
                    Cycle)));

        Assert.Equal(0, reader.ReadCount);
        Assert.Equal(0, results.ComputeCount);
    }

    [Fact]
    public async Task ScopeGuardsRunBeforeTheScopedGradeRead()
    {
        var invalidYearReader = new FakeWorkbookReader(Workbook(
            1,
            Sheet("SYNTHETIC", Reference("SYN-001", 10))));
        var invalidYearResults = new FakeResultsCalculation(Output(
            [Student("SYN-001", 10, null)],
            [Roster("SYN-001")]));
        var invalidYearService = new MassarAverageComparisonService(
            invalidYearReader,
            invalidYearResults,
            Actor());

        await Assert.ThrowsAsync<MassarAverageWorkbookException>(() =>
            invalidYearService.CompareAsync(
                new MassarAverageComparisonRequest(
                    @"C:\synthetic\MoyenneCc.xlsx",
                    "not-a-school-year",
                    Cycle)));
        Assert.Equal(0, invalidYearReader.ReadCount);
        Assert.Equal(0, invalidYearResults.ComputeCount);

        var foreignCycleReader = new FakeWorkbookReader(Workbook(
            1,
            Sheet("SYNTHETIC", Reference("SYN-001", 10))));
        var foreignCycleResults = new FakeResultsCalculation(Output(
            [Student("SYN-001", 10, null)],
            [Roster("SYN-001")]));
        var foreignCycleService = new MassarAverageComparisonService(
            foreignCycleReader,
            foreignCycleResults,
            Actor());

        await Assert.ThrowsAsync<AuthorizationException>(() =>
            foreignCycleService.CompareAsync(
                new MassarAverageComparisonRequest(
                    @"C:\synthetic\MoyenneCc.xlsx",
                    SchoolYear,
                    CycleCodes.Qualifiant)));
        Assert.Equal(0, foreignCycleReader.ReadCount);
        Assert.Equal(0, foreignCycleResults.ComputeCount);

        await AssertWorkbookScopeFailsBeforeGradeReadAsync(
            new MassarAverageWorkbook(
                "2024/2025",
                Cycle,
                1,
                [Sheet("SYNTHETIC", Reference("SYN-001", 10))]));
        await AssertWorkbookScopeFailsBeforeGradeReadAsync(
            new MassarAverageWorkbook(
                SchoolYear,
                CycleCodes.Qualifiant,
                1,
                [Sheet("SYNTHETIC", Reference("SYN-001", 10))]));
        await AssertWorkbookScopeFailsBeforeGradeReadAsync(
            new MassarAverageWorkbook(
                SchoolYear,
                Cycle,
                3,
                [Sheet("SYNTHETIC", Reference("SYN-001", 10))]));
    }

    private static async Task AssertWorkbookScopeFailsBeforeGradeReadAsync(
        MassarAverageWorkbook workbook)
    {
        var reader = new FakeWorkbookReader(workbook);
        var results = new FakeResultsCalculation(Output(
            [Student("SYN-001", 10, null)],
            [Roster("SYN-001")]));
        var service = new MassarAverageComparisonService(reader, results, Actor());

        await Assert.ThrowsAsync<MassarAverageWorkbookException>(() =>
            service.CompareAsync(
                new MassarAverageComparisonRequest(
                    @"C:\synthetic\MoyenneCc.xlsx",
                    SchoolYear,
                    Cycle)));

        Assert.Equal(1, reader.ReadCount);
        Assert.Equal(0, results.ComputeCount);
    }

    private static MassarAverageWorkbook Workbook(
        int semester,
        params MassarAverageSheet[] sheets) =>
        new(SchoolYear, Cycle, semester, sheets);

    private static MassarAverageSheet Sheet(
        string name,
        params MassarAverageReferenceRow[] rows) =>
        new(name, Section, Level, rows);

    private static MassarAverageReferenceRow Reference(
        string code,
        double? average,
        params (string Subject, double? Average)[] subjects) =>
        new(9, code, $"Synthetic {code}", average, Subjects(subjects));

    private static Dictionary<string, double?> Subjects(
        params (string Subject, double? Average)[] subjects) =>
        subjects.ToDictionary(
            item => item.Subject,
            item => item.Average,
            StringComparer.OrdinalIgnoreCase);

    private static MassarComparisonRosterStudent Roster(
        string code,
        string section = Section,
        string level = Level) =>
        new(code, $"Synthetic {code}", section, level);

    private static ComputedStudentResult Student(
        string code,
        double? term1,
        double? term2,
        string section = Section,
        bool incomplete = false,
        IReadOnlyList<ClassResultSubjectDetails>? term1Subjects = null,
        IReadOnlyList<ClassResultSubjectDetails>? term2Subjects = null) =>
        new(
            StudentId: null,
            StudentCode: code,
            StudentName: $"Synthetic {code}",
            Section: section,
            LevelCode: Level,
            Status: StudentStatus.Active,
            Term1Average: term1,
            Term2Average: term2,
            GeneralAverage: StudentAverages.ComputeSemesterFirstAnnualAverage(term1, term2),
            Term1Text: term1.HasValue ? "synthetic" : string.Empty,
            Term2Text: term2.HasValue ? "synthetic" : string.Empty,
            GeneralText: string.Empty,
            Mention: null,
            Comment: null,
            PassingText: null,
            Metadata: new ResultMetadata(
                incomplete ? "incomplete" : "complete",
                incomplete,
                [],
                incomplete ? StageRuleErrorCodes.MissingRule : null),
            IsIncomplete: incomplete,
            HasGrades: term1.HasValue || term2.HasValue || term1Subjects is not null || term2Subjects is not null,
            MissingReasons: [],
            InputSnapshotHash: "synthetic")
        {
            AssessmentDetails = Details(
                term1,
                term2,
                term1Subjects ?? [],
                term2Subjects ?? []),
        };

    private static ClassResultAssessmentDetails Details(
        double? term1,
        double? term2,
        IReadOnlyList<ClassResultSubjectDetails>? term1Subjects = null,
        IReadOnlyList<ClassResultSubjectDetails>? term2Subjects = null)
    {
        var context = new GradingContextInput
        {
            SchoolYear = SchoolYear,
            CycleCode = Cycle,
            Section = Section,
            LevelCode = Level,
            RuleSet = SyntheticRules(),
        };

        return new ClassResultAssessmentDetails(
            context,
            new ClassResultTermDetails(
                new TermAverageResult(true, term1, false),
                term1Subjects ?? []),
            new ClassResultTermDetails(
                new TermAverageResult(true, term2, false),
                term2Subjects ?? []));
    }

    private static ClassResultSubjectDetails Subject(
        string code,
        string label,
        double? average,
        int? coefficient,
        string? ruleError = null)
    {
        var context = new GradingContextInput
        {
            SchoolYear = SchoolYear,
            CycleCode = Cycle,
            Section = Section,
            LevelCode = Level,
            SubjectCode = code,
            Subject = label,
        };
        CoefficientResolution? resolution = coefficient is { } value
            ? new CoefficientResolution(
                true,
                null,
                value,
                "synthetic",
                GradingContextBuilder.Build(label, label, null, context))
            : null;

        return new ClassResultSubjectDetails(
            code,
            label,
            average,
            ruleError,
            average is { } mark
                ? [new ClassResultAssessmentMark("EXAM_1", mark, false)]
                : [],
            average.HasValue ? 1 : null,
            average.HasValue ? new SubjectWeights(1, 0, true) : null,
            resolution);
    }

    private static ClassResultsOutput Output(
        IReadOnlyList<ComputedStudentResult> rows,
        IReadOnlyList<MassarComparisonRosterStudent> roster,
        bool rulesAvailable = true,
        Exception? gradeReadException = null,
        Exception? studentLookupException = null) =>
        new(
            Rows: rows,
            ReferenceDateSelection: null,
            ReferenceDateLabel: "synthetic reference date",
            IsInvalidReferenceDate: false,
            RulesAvailable: rulesAvailable,
            PolicyAvailable: rulesAvailable,
            OfficialExportBlocked: !rulesAvailable
                || gradeReadException is not null
                || studentLookupException is not null,
            RuleSet: SyntheticRules(),
            StudentLookupException: studentLookupException,
            GradeReadException: gradeReadException)
        {
            ComparisonRoster = roster,
        };

    private static RuleSetPayload SyntheticRules() => new()
    {
        RuleSet = new StageRuleSet
        {
            Id = 1,
            SchoolYear = SchoolYear,
            Revision = 1,
            Status = RuleSetStatuses.Active,
        },
        CalculationPolicy = CalculationPolicy.Legacy(1, 1, Cycle),
        Coefficients =
        [
            new CoefficientRuleRow
            {
                RuleSetId = 1,
                CycleCode = Cycle,
                LevelCode = "*",
                StreamCode = "*",
                SubjectCode = "MATH",
                Coefficient = 1,
                Source = RuleSource.Official,
            },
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
    };

    private static FakeActorProvider Actor(string role = Roles.Principal) =>
        new FakeActorProvider(new ActorContext(
            7,
            Cycle,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { role }));

    private sealed class FakeActorProvider(ActorContext current) : IActorProvider
    {
        public ActorContext Current { get; } = current;
    }

    private sealed class FakeWorkbookReader(MassarAverageWorkbook workbook)
        : IMassarAverageWorkbookReader
    {
        public int ReadCount { get; private set; }

        public CancellationToken? LastCancellationToken { get; private set; }

        public Task<MassarAverageWorkbook> ReadAsync(
            string path,
            CancellationToken ct = default)
        {
            ReadCount++;
            LastCancellationToken = ct;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(workbook);
        }
    }

    private sealed class FakeResultsCalculation(ClassResultsOutput output)
        : IClassResultsCalculationService
    {
        public int ComputeCount { get; private set; }

        public ClassResultsQuery? LastQuery { get; private set; }

        public CancellationToken? LastCancellationToken { get; private set; }

        public Task<ClassResultsOutput> ComputeGradeGroupedResultsAsync(
            ClassResultsQuery query,
            CancellationToken ct = default)
        {
            ComputeCount++;
            LastQuery = query;
            LastCancellationToken = ct;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(output);
        }

        public Task<ClassCohortResultsOutput> ComputeCohortCouncilResultsAsync(
            ClassCohortResultsQuery query,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
