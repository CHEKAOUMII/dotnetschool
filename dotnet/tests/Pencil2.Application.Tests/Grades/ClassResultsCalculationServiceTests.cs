using System.Reflection;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class ClassResultsCalculationServiceTests
{
    private const string SchoolYear = "2026/2027";
    private const string Cycle = CycleCodes.Qualifiant;

    [Fact]
    public async Task CohortIncludesStudentsWithZeroGradesAndExplainsMissingInputs()
    {
        var students = new[]
        {
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
            Student("S2", "سلمى", "2BACSPF-1", "2BAC"),
        };
        var grades = new[]
        {
            Grade("S1", "الرياضيات", "1", 15.0),
        };

        var service = CreateService(students, grades, CompleteRules());
        ClassCohortResultsOutput output = await service.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));

        Assert.Equal(2, output.Rows.Count);

        ComputedCohortStudentResult s1 = output.Rows.Single(r => r.Student.StudentCode == "S1");
        ComputedCohortStudentResult s2 = output.Rows.Single(r => r.Student.StudentCode == "S2");

        Assert.True(s1.Student.HasGrades);
        Assert.Equal(15.0, s1.Student.Term1Average);
        Assert.Equal(1, s1.ClassRank);
        Assert.True(s1.IsEligibleForOfficialDecision);

        Assert.False(s2.Student.HasGrades);
        Assert.Null(s2.Student.Term1Average);
        Assert.Null(s2.ClassRank);
        Assert.False(s2.IsEligibleForOfficialDecision);
        Assert.Contains(s2.TermMissingReasons, r => r.Contains("لا توجد نقط مسجلة"));
    }

    [Fact]
    public async Task LevelRankIsComputedAcrossAllSectionsOfLevelAndInvariantToSectionFilter()
    {
        var students = new[]
        {
            Student("S1", "أمين", "2BACSPF-1", "2BAC"),
            Student("S2", "بدر", "2BACSPF-1", "2BAC"),
            Student("S3", "كريمة", "2BACSMA-1", "2BAC"),
            Student("S4", "دلال", "2BACSMA-1", "2BAC"),
        };
        var grades = new[]
        {
            Grade("S1", "الرياضيات", "1", 16.0),
            Grade("S2", "الرياضيات", "1", 14.0),
            Grade("S3", "الرياضيات", "1", 16.0), // tied with S1 at level rank 1
            Grade("S4", "الرياضيات", "1", 12.0),
        };

        var service = CreateService(students, grades, CompleteRules());

        // Filter down to section 2BACSPF-1 only
        ClassCohortResultsOutput filtered = await service.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));

        Assert.Equal(2, filtered.Rows.Count);

        ComputedCohortStudentResult s1 = filtered.Rows.Single(r => r.Student.StudentCode == "S1");
        ComputedCohortStudentResult s2 = filtered.Rows.Single(r => r.Student.StudentCode == "S2");

        // Class ranks in 2BACSPF-1: S1=1/2, S2=2/2
        Assert.Equal(1, s1.ClassRank);
        Assert.Equal(2, s1.ClassCohortSize);
        Assert.False(s1.IsClassTie);
        Assert.Equal(2, s2.ClassRank);

        // Level ranks across ALL 4 students in 2BAC: S1 & S3 tied at 1/4 -> S2 is 3/4 (1,1,3,4)
        Assert.Equal(1, s1.LevelRank);
        Assert.Equal(4, s1.LevelCohortSize);
        Assert.True(s1.IsLevelTie);
        Assert.Equal(3, s2.LevelRank);
        Assert.Equal(4, s2.LevelCohortSize);
        Assert.False(s2.IsLevelTie);
    }

    [Fact]
    public async Task ExcludesUnifiedExamGradesFromContinuousAssessmentCalculation()
    {
        var students = new[]
        {
            Student("S1", "أحمد", "3APIC-1", "3APIC"),
        };
        var grades = new[]
        {
            Grade("S1", "الرياضيات", "1", 14.0, assessment: "EXAM_1"),
            Grade("S1", "الرياضيات", "1", 2.0, assessment: "LOCAL_EXAM"),
            Grade("S1", "الامتحان الموحد المحلي", "1", 1.0, assessment: "UNIFIED_LOCAL"),
        };

        var service = CreateService(students, grades, CompleteRules(CycleCodes.Collegial));
        ClassCohortResultsOutput output = await service.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, CycleCodes.Collegial, "1", "3APIC-1"));

        ComputedCohortStudentResult s1 = Assert.Single(output.Rows);
        Assert.Equal(14.0, s1.Student.Term1Average);
    }

    [Fact]
    public async Task Term2RequiresBothTermsForOfficialApprovalEvenWhenSingleTermGeneralIsShown()
    {
        var students = new[]
        {
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
        };
        var grades = new[]
        {
            Grade("S1", "الرياضيات", "1", 15.0),
        };

        var service = CreateService(students, grades, CompleteRules());
        ClassCohortResultsOutput output = await service.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, Cycle, "2", "2BACSPF-1"));

        ComputedCohortStudentResult s1 = Assert.Single(output.Rows);
        Assert.Equal(15.0, s1.Student.GeneralAverage); // preliminary single-term average
        Assert.False(s1.IsEligibleForOfficialDecision);
        Assert.Contains(s1.TermMissingReasons, r => r.Contains("الدورة الثانية"));
    }

    [Fact]
    public async Task Term1InputSnapshotHashIgnoresTerm2GradeAdditions()
    {
        var students = new[]
        {
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
        };
        RuleSetPayload rules = CompleteRules();

        ClassResultsCalculationService term1OnlyService = CreateService(
            students,
            [Grade("S1", "الرياضيات", "1", 15.0)],
            rules);
        ClassCohortResultsOutput beforeTerm2 = await term1OnlyService.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));

        ClassResultsCalculationService withTerm2Service = CreateService(
            students,
            [Grade("S1", "الرياضيات", "1", 15.0), Grade("S1", "الرياضيات", "2", 17.5)],
            rules);
        ClassCohortResultsOutput afterTerm2 = await withTerm2Service.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));

        Assert.Equal(
            beforeTerm2.Rows.Single().TermInputSnapshotHash,
            afterTerm2.Rows.Single().TermInputSnapshotHash);
    }

    [Fact]
    public async Task CohortTermFingerprintIsVersionedAndChangesWhenSectionPeerAltersRankOrTie()
    {
        Student[] students =
        [
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
            Student("S2", "سلمى", "2BACSPF-1", "2BAC"),
        ];
        RuleSetPayload rules = CompleteRules();

        ClassCohortResultsOutput initial = await CreateService(
                students,
                [Grade("S1", "الرياضيات", "1", 16.0), Grade("S2", "الرياضيات", "1", 14.0)],
                rules)
            .ComputeCohortCouncilResultsAsync(
                new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));
        ComputedCohortStudentResult initialS1 = initial.Rows.Single(r => r.Student.StudentCode == "S1");

        Assert.StartsWith("v2:", initialS1.TermInputSnapshotHash, StringComparison.Ordinal);
        Assert.Equal(67, initialS1.TermInputSnapshotHash.Length);
        Assert.Equal(64, initialS1.Student.InputSnapshotHash.Length);
        Assert.DoesNotContain("v2:", initialS1.Student.InputSnapshotHash, StringComparison.Ordinal);

        ClassResultsOutput grouped = await CreateService(
                students,
                [Grade("S1", "الرياضيات", "1", 16.0), Grade("S2", "الرياضيات", "1", 14.0)],
                rules)
            .ComputeGradeGroupedResultsAsync(
                new ClassResultsQuery(SchoolYear, Cycle, "2BACSPF-1"));
        Assert.Equal(
            64,
            grouped.Rows.Single(r => r.StudentCode == "S1").InputSnapshotHash.Length);
        Assert.DoesNotContain(
            "v2:",
            grouped.Rows.Single(r => r.StudentCode == "S1").InputSnapshotHash,
            StringComparison.Ordinal);

        ClassCohortResultsOutput tied = await CreateService(
                students,
                [Grade("S1", "الرياضيات", "1", 16.0), Grade("S2", "الرياضيات", "1", 16.0)],
                rules)
            .ComputeCohortCouncilResultsAsync(
                new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));
        ComputedCohortStudentResult tiedS1 = tied.Rows.Single(r => r.Student.StudentCode == "S1");
        Assert.True(tiedS1.IsClassTie);
        Assert.Equal(initialS1.Student.InputSnapshotHash, tiedS1.Student.InputSnapshotHash);
        Assert.NotEqual(initialS1.TermInputSnapshotHash, tiedS1.TermInputSnapshotHash);

        ClassCohortResultsOutput rankDropped = await CreateService(
                students,
                [Grade("S1", "الرياضيات", "1", 16.0), Grade("S2", "الرياضيات", "1", 18.0)],
                rules)
            .ComputeCohortCouncilResultsAsync(
                new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));
        ComputedCohortStudentResult rankDroppedS1 =
            rankDropped.Rows.Single(r => r.Student.StudentCode == "S1");
        Assert.Equal(2, rankDroppedS1.ClassRank);
        Assert.Equal(initialS1.Student.InputSnapshotHash, rankDroppedS1.Student.InputSnapshotHash);
        Assert.NotEqual(tiedS1.TermInputSnapshotHash, rankDroppedS1.TermInputSnapshotHash);
    }

    [Fact]
    public async Task CohortTermFingerprintChangesWhenOtherSectionPeerAltersLevelRankOrCohortSize()
    {
        Student[] students =
        [
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
            Student("S2", "سلمى", "2BACSPF-1", "2BAC"),
            Student("S3", "كريم", "2BACSMA-1", "2BAC"),
            Student("S4", "دلال", "2BACSMA-1", "2BAC"),
        ];
        RuleSetPayload rules = CompleteRules();

        ClassCohortResultsOutput initial = await CreateService(
                students,
                [
                    Grade("S1", "الرياضيات", "1", 16.0),
                    Grade("S2", "الرياضيات", "1", 12.0),
                    Grade("S3", "الرياضيات", "1", 14.0),
                ],
                rules)
            .ComputeCohortCouncilResultsAsync(
                new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));
        ComputedCohortStudentResult initialS1 = initial.Rows.Single(r => r.Student.StudentCode == "S1");
        Assert.Equal(1, initialS1.LevelRank);
        Assert.Equal(3, initialS1.LevelCohortSize);

        ClassCohortResultsOutput expanded = await CreateService(
                students,
                [
                    Grade("S1", "الرياضيات", "1", 16.0),
                    Grade("S2", "الرياضيات", "1", 12.0),
                    Grade("S3", "الرياضيات", "1", 14.0),
                    Grade("S4", "الرياضيات", "1", 10.0),
                ],
                rules)
            .ComputeCohortCouncilResultsAsync(
                new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));
        ComputedCohortStudentResult expandedS1 = expanded.Rows.Single(r => r.Student.StudentCode == "S1");
        Assert.Equal(1, expandedS1.LevelRank);
        Assert.Equal(4, expandedS1.LevelCohortSize);
        Assert.Equal(initialS1.Student.InputSnapshotHash, expandedS1.Student.InputSnapshotHash);
        Assert.NotEqual(initialS1.TermInputSnapshotHash, expandedS1.TermInputSnapshotHash);

        ClassCohortResultsOutput rankShifted = await CreateService(
                students,
                [
                    Grade("S1", "الرياضيات", "1", 16.0),
                    Grade("S2", "الرياضيات", "1", 12.0),
                    Grade("S3", "الرياضيات", "1", 18.0),
                    Grade("S4", "الرياضيات", "1", 10.0),
                ],
                rules)
            .ComputeCohortCouncilResultsAsync(
                new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));
        ComputedCohortStudentResult rankShiftedS1 =
            rankShifted.Rows.Single(r => r.Student.StudentCode == "S1");
        Assert.Equal(2, rankShiftedS1.LevelRank);
        Assert.Equal(initialS1.Student.InputSnapshotHash, rankShiftedS1.Student.InputSnapshotHash);
        Assert.NotEqual(expandedS1.TermInputSnapshotHash, rankShiftedS1.TermInputSnapshotHash);
    }

    [Fact]
    public async Task CohortTermFingerprintIgnoresPeerGradeChangeThatDoesNotAffectRankTieOrCohortSize()
    {
        Student[] students =
        [
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
            Student("S2", "سلمى", "2BACSPF-1", "2BAC"),
            Student("S3", "كريم", "2BACSPF-1", "2BAC"),
        ];
        RuleSetPayload rules = CompleteRules();

        ClassCohortResultsOutput before = await CreateService(
                students,
                [
                    Grade("S1", "الرياضيات", "1", 18.0),
                    Grade("S2", "الرياضيات", "1", 14.0),
                    Grade("S3", "الرياضيات", "1", 10.0),
                ],
                rules)
            .ComputeCohortCouncilResultsAsync(
                new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));
        ClassCohortResultsOutput after = await CreateService(
                students,
                [
                    Grade("S1", "الرياضيات", "1", 18.0),
                    Grade("S2", "الرياضيات", "1", 14.0),
                    Grade("S3", "الرياضيات", "1", 11.5),
                ],
                rules)
            .ComputeCohortCouncilResultsAsync(
                new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));

        ComputedCohortStudentResult beforeS1 = before.Rows.Single(r => r.Student.StudentCode == "S1");
        ComputedCohortStudentResult afterS1 = after.Rows.Single(r => r.Student.StudentCode == "S1");
        Assert.Equal("1 / 3", $"{beforeS1.ClassRank} / {beforeS1.ClassCohortSize}");
        Assert.Equal("1 / 3", $"{afterS1.ClassRank} / {afterS1.ClassCohortSize}");
        Assert.Equal(beforeS1.TermInputSnapshotHash, afterS1.TermInputSnapshotHash);
    }

    [Fact]
    public async Task CohortDefersFingerprintSerializationUntilAfterSectionFilter()
    {
        Student[] students =
        [
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
            Student("S2", "سلمى", "2BACSMA-1", "2BAC"),
        ];
        GradeRecord[] grades =
        [
            Grade("S1", "الرياضيات", "1", 15.0, section: "2BACSPF-1"),
            Grade("S2", "الرياضيات", "1", double.NaN, section: "2BACSMA-1"),
        ];

        ClassCohortResultsOutput output = await CreateService(
                students,
                grades,
                CompleteRules())
            .ComputeCohortCouncilResultsAsync(
                new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));

        ComputedCohortStudentResult row = Assert.Single(output.Rows);
        Assert.Equal("S1", row.Student.StudentCode);
        Assert.StartsWith("v2:", row.TermInputSnapshotHash, StringComparison.Ordinal);
        Assert.Equal(1, row.ClassCohortSize);
        Assert.Equal(1, row.LevelCohortSize);
    }

    [Fact]
    public async Task OrdinaryPrecisionFingerprintsRemainByteCompatible()
    {
        Student[] students =
        [
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
        ];
        GradeRecord[] grades =
        [
            Grade(
                "S1",
                "الرياضيات",
                "1",
                15.25,
                section: "2BACSPF-1",
                id: 101),
        ];

        ComputedCohortStudentResult row = Assert.Single(
            (await CreateService(students, grades, CompleteRules())
                .ComputeCohortCouncilResultsAsync(
                    new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1")))
            .Rows);

        Assert.Equal(
            "1f5476e2d5ba2f93bb4cc944c70d6a76d2b511e4ccb47d2b8d42037090157681",
            row.Student.InputSnapshotHash);
        Assert.Equal(
            "v2:f4a2c9d161a166ca5a7b7ef9afa6d9d026b08454f774df5d0279d252ddd1b4ac",
            row.TermInputSnapshotHash);
    }

    [Fact]
    public async Task PartialScopedGradeReadBlocksOfficialExportAndSurfacesTheIncompleteRead()
    {
        var students = new[] { Student("S1", "أحمد", "2BACSPF-1", "2BAC") };
        var grades = new[]
        {
            Grade("S1", "الرياضيات", "1", 15.0),
            Grade("S1", "الرياضيات (فرض 2)", "1", 17.0),
        };

        // Known partial input: the store reports more records in scope than it loaded.
        var gradeStore = new PartialGradeStore(grades, reportedTotal: grades.Length + 3);
        var studentRepo = DispatchProxy.Create<IStudentRepository, StudentRepoProxy>();
        ((StudentRepoProxy)studentRepo).Students = students;
        var service = new ClassResultsCalculationService(
            gradeStore, new FakeRuleSetStore(CompleteRules()), studentRepo, new FakeSectionLevels(students), new FixedClock());

        ClassResultsOutput output = await service.ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle, "2BACSPF-1"));

        Assert.True(output.OfficialExportBlocked);
        Assert.NotNull(output.GradeReadException);
        Assert.Empty(output.Rows);
    }

    [Fact]
    public async Task FailingScopedGradeReadBlocksOfficialExportInsteadOfComputing()
    {
        var students = new[] { Student("S1", "أحمد", "2BACSPF-1", "2BAC") };
        var grades = new[] { Grade("S1", "الرياضيات", "1", 15.0) };

        var gradeStore = new FailingGradeStore(grades, new InvalidOperationException("grade store unavailable"));
        var studentRepo = DispatchProxy.Create<IStudentRepository, StudentRepoProxy>();
        ((StudentRepoProxy)studentRepo).Students = students;
        var service = new ClassResultsCalculationService(
            gradeStore, new FakeRuleSetStore(CompleteRules()), studentRepo, new FakeSectionLevels(students), new FixedClock());

        ClassResultsOutput output = await service.ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle, "2BACSPF-1"));

        Assert.True(output.OfficialExportBlocked);
        Assert.NotNull(output.GradeReadException);
        Assert.Empty(output.Rows);
    }

    [Fact]
    public async Task CompleteScopedGradeReadKeepsOfficialExportAvailable()
    {
        var students = new[] { Student("S1", "أحمد", "2BACSPF-1", "2BAC") };
        var grades = new[] { Grade("S1", "الرياضيات", "1", 15.0) };

        var service = CreateService(students, grades, CompleteRules());
        ClassResultsOutput output = await service.ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle, "2BACSPF-1"));

        Assert.False(output.OfficialExportBlocked);
        Assert.Null(output.GradeReadException);
        ComputedStudentResult row = Assert.Single(output.Rows);
        Assert.Equal(15.0, row.Term1Average);
    }

    [Fact]
    public async Task GroupedResultsUsePerStudentSectionContextAcrossSectionFilter()
    {
        Student[] students =
        [
            Student("S1", "أحمد", "2BACSPF-1", "STALE_LEVEL"),
            Student("S2", "سلمى", "2BACSMA-1", "STALE_LEVEL"),
        ];
        GradeRecord[] grades =
        [
            Grade("S1", "الرياضيات", "1", 20.0, section: "2BACSPF-1"),
            Grade("S1", "اللغة العربية", "1", 10.0, section: "2BACSPF-1"),
            Grade("S2", "الرياضيات", "1", 20.0, section: "2BACSMA-1"),
            Grade("S2", "اللغة العربية", "1", 10.0, section: "2BACSMA-1"),
        ];
        var sectionLevels = new FixedSectionLevels(new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase)
        {
            ["2BACSPF-1"] = "2BAC",
            ["2BACSMA-1"] = "2BAC",
        });
        ClassResultsCalculationService service = CreateService(
            students,
            grades,
            StreamScopedRules(),
            sectionLevels);

        ClassResultsOutput wholeCycle = await service.ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle));
        ClassResultsOutput filtered = await service.ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle, "2BACSPF-1"));
        ClassCohortResultsOutput council = await service.ComputeCohortCouncilResultsAsync(
            new ClassCohortResultsQuery(SchoolYear, Cycle, "1", "2BACSPF-1"));

        ComputedStudentResult wholeS1 = wholeCycle.Rows.Single(r => r.StudentCode == "S1");
        ComputedStudentResult filteredS1 = Assert.Single(filtered.Rows);
        ComputedCohortStudentResult councilS1 = Assert.Single(council.Rows);

        Assert.Equal(12.5, wholeS1.Term1Average);
        Assert.Equal(wholeS1.Term1Average, filteredS1.Term1Average);
        Assert.Equal(councilS1.Student.Term1Average, filteredS1.Term1Average);
        Assert.Equal(wholeS1.InputSnapshotHash, filteredS1.InputSnapshotHash);
        Assert.Equal("2BACSPF-1", filteredS1.Section);
        Assert.Equal("2BAC", filteredS1.LevelCode);
        Assert.False(wholeCycle.OfficialExportBlocked);
        Assert.False(filtered.OfficialExportBlocked);

        ComputedStudentResult wholeS2 = wholeCycle.Rows.Single(r => r.StudentCode == "S2");
        Assert.Equal(17.5, wholeS2.Term1Average);
    }

    [Fact]
    public async Task GroupedResultsKeepGradeSectionFallbackButBlockOfficialOutputWithoutRosterMatch()
    {
        GradeRecord[] grades =
        [
            Grade("S1", "الرياضيات", "1", 15.0, section: "2BACSPF-1"),
        ];
        ClassResultsCalculationService service = CreateService([], grades, CompleteRules());

        ClassResultsOutput output = await service.ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle));

        ComputedStudentResult row = Assert.Single(output.Rows);
        Assert.Equal(15.0, row.Term1Average);
        Assert.Equal("2BACSPF-1", row.Section);
        Assert.Equal("2BAC", row.LevelCode);
        Assert.Null(row.StudentId);
        Assert.Empty(row.StudentName);
        Assert.NotNull(output.StudentLookupException);
        Assert.True(output.OfficialExportBlocked);
    }

    [Fact]
    public async Task GroupedResultsDoNotMatchTransferredStudentOutsideSelectedRosterScope()
    {
        Student[] students =
        [
            Student("S1", "أحمد", "2BACSMA-1", "2BAC"),
        ];
        GradeRecord[] grades =
        [
            Grade("S1", "الرياضيات", "1", 20.0, section: "2BACSPF-1"),
            Grade("S1", "اللغة العربية", "1", 10.0, section: "2BACSPF-1"),
        ];
        var sectionLevels = new FixedSectionLevels(new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase)
        {
            ["2BACSPF-1"] = "2BAC",
            ["2BACSMA-1"] = "2BAC",
        });
        ClassResultsCalculationService service = CreateService(
            students,
            grades,
            StreamScopedRules(),
            sectionLevels);

        ClassResultsOutput wholeCycle = await service.ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle));
        ComputedStudentResult transferred = Assert.Single(wholeCycle.Rows);
        Assert.Equal("أحمد", transferred.StudentName);
        Assert.Equal("2BACSMA-1", transferred.Section);
        Assert.Equal(17.5, transferred.Term1Average);
        Assert.Null(wholeCycle.StudentLookupException);
        Assert.False(wholeCycle.OfficialExportBlocked);

        ClassResultsOutput oldSection = await service.ComputeGradeGroupedResultsAsync(
            new ClassResultsQuery(SchoolYear, Cycle, "2BACSPF-1"));
        ComputedStudentResult fallback = Assert.Single(oldSection.Rows);
        Assert.Empty(fallback.StudentName);
        Assert.Null(fallback.StudentId);
        Assert.Equal("2BACSPF-1", fallback.Section);
        Assert.Equal(12.5, fallback.Term1Average);
        Assert.NotNull(oldSection.StudentLookupException);
        Assert.True(oldSection.OfficialExportBlocked);
    }

    [Fact]
    public async Task GroupedResultsRemainFailClosedForHistoricalScopeAndUnavailableRules()
    {
        Student[] students =
        [
            Student("S1", "أحمد", "2BACSPF-1", "2BAC"),
        ];
        GradeRecord[] grades =
        [
            Grade("S1", "الرياضيات", "1", 15.0),
        ];

        ClassResultsOutput historical = await CreateService(
                students,
                grades,
                CompleteRules())
            .ComputeGradeGroupedResultsAsync(
                new ClassResultsQuery("2025/2026", Cycle, "2BACSPF-1"));
        Assert.True(historical.ReferenceDateSelection?.IsHistoricalDefault);
        Assert.True(historical.OfficialExportBlocked);

        ClassResultsOutput unavailable = await CreateService(
                students,
                grades,
                rules: null)
            .ComputeGradeGroupedResultsAsync(
                new ClassResultsQuery(SchoolYear, Cycle, "2BACSPF-1"));
        Assert.False(unavailable.RulesAvailable);
        Assert.False(unavailable.PolicyAvailable);
        Assert.True(unavailable.OfficialExportBlocked);
        Assert.True(Assert.Single(unavailable.Rows).IsIncomplete);
    }

    private static ClassResultsCalculationService CreateService(
        IReadOnlyList<Student> students,
        IReadOnlyList<GradeRecord> grades,
        RuleSetPayload? rules,
        ISectionLevelProvider? sectionLevels = null)
    {
        var gradeStore = new FakeGradeStore(grades);
        var ruleStore = new FakeRuleSetStore(rules);
        var studentRepo = DispatchProxy.Create<IStudentRepository, StudentRepoProxy>();
        ((StudentRepoProxy)studentRepo).Students = students;
        sectionLevels ??= new FakeSectionLevels(students);
        return new ClassResultsCalculationService(gradeStore, ruleStore, studentRepo, sectionLevels, new FixedClock());
    }

    private static Student Student(string code, string name, string section, string level) => new()
    {
        Id = Math.Abs(code.GetHashCode(StringComparison.Ordinal)) + 1,
        Code = code,
        FullName = name,
        Section = section,
        Level = level,
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        Status = StudentStatus.Active,
    };

    private static GradeRecord Grade(
        string studentCode,
        string subject,
        string semester,
        double value,
        string? assessment = null,
        string? section = "2BACSPF-1",
        int? id = null) => new()
    {
        Id = id ?? Math.Abs((studentCode + subject + semester + assessment).GetHashCode(StringComparison.Ordinal)) + 1,
        SchoolYear = SchoolYear,
        CycleCode = Cycle,
        StudentCode = studentCode,
        Section = section,
        Subject = subject,
        Semester = semester,
        Grade = value,
        Assessment = assessment,
    };

    private static RuleSetPayload CompleteRules(string cycle = Cycle) => new()
    {
        RuleSet = new StageRuleSet { Id = 10, Revision = 2, SchoolYear = SchoolYear, Status = RuleSetStatuses.Active },
        CalculationPolicy = CalculationPolicy.Legacy(10, 2, cycle),
        Coefficients =
        [
            new CoefficientRuleRow
            {
                RuleSetId = 10,
                CycleCode = cycle,
                LevelCode = "*",
                StreamCode = "*",
                SubjectCode = "MATH",
                Coefficient = 3,
                Source = RuleSource.Official,
            },
        ],
    };

    private static RuleSetPayload StreamScopedRules() => new()
    {
        RuleSet = new StageRuleSet { Id = 10, Revision = 2, SchoolYear = SchoolYear, Status = RuleSetStatuses.Active },
        CalculationPolicy = CalculationPolicy.Legacy(10, 2, Cycle),
        Coefficients =
        [
            new CoefficientRuleRow
            {
                RuleSetId = 10,
                CycleCode = Cycle,
                LevelCode = "2BAC",
                StreamCode = "2BACSP",
                SubjectCode = "MATH",
                Coefficient = 1,
                Source = RuleSource.Official,
            },
            new CoefficientRuleRow
            {
                RuleSetId = 10,
                CycleCode = Cycle,
                LevelCode = "2BAC",
                StreamCode = "2BACSP",
                SubjectCode = "ARABIC",
                Coefficient = 3,
                Source = RuleSource.Official,
            },
            new CoefficientRuleRow
            {
                RuleSetId = 10,
                CycleCode = Cycle,
                LevelCode = "2BAC",
                StreamCode = "2BACSMA",
                SubjectCode = "MATH",
                Coefficient = 3,
                Source = RuleSource.Official,
            },
            new CoefficientRuleRow
            {
                RuleSetId = 10,
                CycleCode = Cycle,
                LevelCode = "2BAC",
                StreamCode = "2BACSMA",
                SubjectCode = "ARABIC",
                Coefficient = 1,
                Source = RuleSource.Official,
            },
        ],
    };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeSectionLevels(IReadOnlyList<Student> students) : ISectionLevelProvider
    {
        public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Dictionary<string, string> map = students
                .Where(s => !string.IsNullOrWhiteSpace(s.Section))
                .GroupBy(s => s.Section!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Level, StringComparer.OrdinalIgnoreCase);
            return Task.FromResult<IReadOnlyDictionary<string, string>>(map);
        }
    }

    private sealed class FixedSectionLevels(
        IReadOnlyDictionary<string, string> levels) : ISectionLevelProvider
    {
        public Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
            string schoolYear,
            string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult(levels);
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

    private class FakeGradeStore(IReadOnlyList<GradeRecord> rows) : IGradeStore
    {
        protected IReadOnlyList<GradeRecord> Rows => rows;

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new GradePage { Total = rows.Count, Rows = rows });

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(rows.Where(r => r.StudentCode == studentCode).ToList());

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(rows);

        public virtual Task<GradePage> ListScopedAsync(
            string schoolYear, string cycleCode, string? section, CancellationToken ct = default)
        {
            IReadOnlyList<GradeRecord> scoped = rows;
            if (!string.IsNullOrWhiteSpace(section))
            {
                string className = section.Trim();
                scoped = rows.Where(r => string.Equals(r.Section, className, StringComparison.Ordinal)).ToList();
            }

            return Task.FromResult(new GradePage { Total = scoped.Count, Rows = scoped });
        }

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class PartialGradeStore : FakeGradeStore
    {
        private readonly int _reportedTotal;

        public PartialGradeStore(IReadOnlyList<GradeRecord> rows, int reportedTotal)
            : base(rows) => _reportedTotal = reportedTotal;

        public override Task<GradePage> ListScopedAsync(
            string schoolYear, string cycleCode, string? section, CancellationToken ct = default) =>
            Task.FromResult(new GradePage { Total = _reportedTotal, Rows = Rows });
    }

    private sealed class FailingGradeStore : FakeGradeStore
    {
        private readonly Exception _failure;

        public FailingGradeStore(IReadOnlyList<GradeRecord> rows, Exception failure)
            : base(rows) => _failure = failure;

        public override Task<GradePage> ListScopedAsync(
            string schoolYear, string cycleCode, string? section, CancellationToken ct = default) =>
            Task.FromException<GradePage>(_failure);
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
