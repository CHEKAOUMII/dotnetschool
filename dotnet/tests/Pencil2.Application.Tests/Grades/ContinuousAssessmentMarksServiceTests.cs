using System.Reflection;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class ContinuousAssessmentMarksServiceTests
{
    private const string CurrentYear = "2026/2027";
    private static readonly DateOnly Today = new(2026, 12, 7);

    [Fact]
    public async Task ExplicitJustifiedAbsenceHidesTheStaleMarkForTheSameAssessment()
    {
        var world = new World();
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(new GradeRecord
        {
            Id = 2,
            StudentCode = "M1",
            Subject = "اللغة العربية (فرض 1)",
            SubjectCode = "ARABIC",
            Grade = 12,
            Semester = "1",
            UpdatedAt = new DateTime(2026, 3, 1),
            CreatedAt = new DateTime(2026, 3, 1),
        });
        world.AddGrade(new GradeRecord
        {
            Id = 1,
            StudentCode = "M1",
            Subject = "اللغة العربية",
            SubjectCode = "ARABIC",
            Assessment = "EXAM_1",
            Absence = GradeValues.JustifiedAbsence,
            Semester = "1",
            UpdatedAt = new DateTime(2025, 1, 1),
            CreatedAt = new DateTime(2025, 1, 1),
        });
        world.AddGrade(new GradeRecord
        {
            Id = 3,
            StudentCode = "M1",
            SubjectCode = "ARABIC",
            Subject = "اللغة العربية",
            Assessment = "EXAM_2",
            Grade = 10,
            Semester = "1",
        });

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        ContinuousAssessmentMarksRow row = Assert.Single(sheet.Rows);
        Assert.Equal("غياب مبرر", Cell(row, "EXAM_1").Text);
        Assert.Equal("10.00", Cell(row, "EXAM_2").Text);
        Assert.Equal("10.00", row.AverageText);
        Assert.DoesNotContain(row.Cells, cell => cell.Text == "12.00");
        Assert.Null(world.Grades.LastSection);
        Assert.Equal(CurrentYear, world.Grades.LastYear);
        Assert.Equal(CycleCodes.Collegial, world.Grades.LastCycle);
    }

    [Fact]
    public async Task ArabicWithThreeExamsAveragesTheEnteredMarksAndKeepsZero()
    {
        var world = new World();
        world.Rules.Resolve = _ => ExamRules(CycleCodes.Collegial, ("ARABIC", "1AC", 3));
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1apic-1", status: StudentStatus.Inactive);
        world.AddGrade(Mark("M1", "EXAM_1", 12, section: null));
        world.AddGrade(Mark("M1", "EXAM_2", 0));
        world.AddGrade(new GradeRecord
        {
            StudentCode = "M1",
            SubjectCode = "ARABIC",
            Subject = "اللغة العربية",
            Assessment = "EXAM_3",
            Absence = GradeValues.JustifiedAbsence,
            Semester = "1",
            SchoolYear = CurrentYear,
            CycleCode = CycleCodes.Collegial,
        });
        world.AddGrade(Mark("M1", "EXAM_1", 19, semester: "2"));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        ContinuousAssessmentMarksRow row = Assert.Single(sheet.Rows);
        Assert.Equal(["الفرض الأول", "الفرض الثاني", "الفرض الثالث"], sheet.Columns.Select(column => column.Header).ToArray());
        Assert.Equal("12.00", row.Cells[0].Text);
        Assert.Equal(ContinuousAssessmentCellKind.Mark, row.Cells[1].Kind);
        Assert.Equal("0.00", row.Cells[1].Text);
        Assert.Equal("غياب مبرر", row.Cells[2].Text);
        Assert.Equal("6.00", row.AverageText);
        Assert.DoesNotContain("لا تتوفر أوزان", sheet.StatusText);
    }

    [Fact]
    public async Task EachStudentsSoleHistoricalRecordWithoutASuffixIsTheFirstExam()
    {
        var world = new World();
        world.Rules.Resolve = _ => ExamRules(CycleCodes.Collegial, ("ARABIC", "1AC", 3));
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddStudent("M2", "آدم", "1APIC-1");
        world.AddGrade(new GradeRecord
        {
            StudentCode = "M1",
            Subject = "اللغة العربية",
            Grade = 14,
            Semester = "1",
            SchoolYear = CurrentYear,
            CycleCode = CycleCodes.Collegial,
        });
        world.AddGrade(Legacy("M2", "اللغة العربية", 11));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.Equal(["EXAM_1", "EXAM_2", "EXAM_3"], sheet.Columns.Select(column => column.Key).ToArray());
        ContinuousAssessmentMarksRow row = sheet.Rows.Single(student => student.StudentCode == "M1");
        Assert.Equal("14.00", Cell(row, "EXAM_1").Text);
        Assert.Equal("—", Cell(row, "EXAM_2").Text);
        Assert.Equal("14.00", row.AverageText);
        Assert.Equal("11.00", Cell(sheet.Rows.Single(student => student.StudentCode == "M2"), "EXAM_1").Text);
    }

    [Fact]
    public async Task DistinctHistoricalAssessmentsContributeEveryDisplayedMarkToTheAverage()
    {
        var world = new World();
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "ALPHA", 4));
        world.AddGrade(Mark("M1", "BETA", 16));
        world.AddGrade(Legacy("M1", "اللغة العربية — الفرض الرابع", 7));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        ContinuousAssessmentMarksRow row = Assert.Single(sheet.Rows);
        Assert.Equal("7.00", Cell(row, "EXAM_4").Text);
        Assert.Contains(row.Cells, cell => cell.Text == "4.00");
        Assert.Contains(row.Cells, cell => cell.Text == "16.00");
        Assert.Equal("9.00", row.AverageText);
    }

    [Fact]
    public async Task HistoricalSuffixesAndHigherExamCodesKeepTheirColumns()
    {
        var world = new World();
        world.Rules.Resolve = _ => ExamRules(CycleCodes.Collegial, ("ARABIC", "1AC", 1));
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Legacy("M1", "اللغة العربية (فرض \u0665)", 11));
        world.AddGrade(Legacy("M1", "اللغة العربية \u2014 الفرض الأول", 9));
        world.AddGrade(Legacy("M1", "اللغة العربية - الأنشطة المندمجة", 8));
        world.AddGrade(Mark("M1", "EXAM_9", 7));
        world.AddGrade(Mark("M1", "EXAM_10", 6));
        world.AddGrade(new GradeRecord
        {
            StudentCode = "M1",
            SubjectCode = "ARABIC",
            Subject = "اللغة العربية",
            Assessment = "BETA",
            Grade = 4,
            Semester = "1",
            SchoolYear = CurrentYear,
            CycleCode = CycleCodes.Collegial,
        });
        world.AddGrade(new GradeRecord
        {
            StudentCode = "M1",
            SubjectCode = "ARABIC",
            Subject = "اللغة العربية",
            Assessment = "ALPHA",
            Grade = 3,
            Semester = "1",
            SchoolYear = CurrentYear,
            CycleCode = CycleCodes.Collegial,
        });

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.Equal("الفرض 5", Header(sheet, "EXAM_5"));
        Assert.Equal("11.00", Cell(Assert.Single(sheet.Rows), "EXAM_5").Text);
        Assert.Equal("الفرض الأول", Header(sheet, "EXAM_1"));
        Assert.Equal("الأنشطة المندمجة", Header(sheet, "ACTIVITIES"));
        int nine = Index(sheet, "EXAM_9");
        int ten = Index(sheet, "EXAM_10");
        Assert.True(nine >= 0 && ten > nine);
        int alpha = sheet.Columns.ToList().FindIndex(column => column.Header == "ALPHA");
        int beta = sheet.Columns.ToList().FindIndex(column => column.Header == "BETA");
        Assert.True(alpha >= 0 && beta > alpha);
        Assert.Equal("9.00", Cell(sheet.Rows[0], "EXAM_1").Text);
    }

    [Fact]
    public async Task UnifiedExamsStayOutOfTheSubjectAverage()
    {
        var world = new World();
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "EXAM_1", 10));
        world.AddGrade(Mark("M1", "UNIFIED", 20));
        world.AddGrade(new GradeRecord
        {
            StudentCode = "M1",
            Subject = "اللغة العربية الامتحان الموحد",
            Grade = 18,
            Semester = "1",
            SchoolYear = CurrentYear,
            CycleCode = CycleCodes.Collegial,
        });

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        ContinuousAssessmentMarksRow row = Assert.Single(sheet.Rows);
        Assert.Equal("10.00", row.AverageText);
        Assert.DoesNotContain(row.Cells, cell => cell.Text is "20.00" or "18.00");
    }

    [Fact]
    public async Task RosterPlacementKeepsMarksAfterAMoveAndDropsOrphans()
    {
        var world = new World();
        world.AddSection("S1", raw: "القسم الأول", level: "1AC");
        world.AddSection("S2", raw: "القسم الثاني", level: "1AC");
        world.AddStudent("M1", "سلمى", "القسم الأول");
        world.AddStudent("M2", "آدم", "S2");
        world.AddGrade(Mark("M1", "EXAM_1", 13, section: ""));
        world.AddGrade(Mark("M2", "EXAM_1", 19, section: "القسم الأول"));
        world.AddGrade(Mark("ORPHAN", "EXAM_1", 17, section: "القسم الأول"));

        ContinuousAssessmentMarksSheet current = await world.Sheet("S1");
        ContinuousAssessmentMarksSheet previous = await world.Sheet("S2");

        ContinuousAssessmentMarksRow moved = Assert.Single(current.Rows);
        Assert.Equal("M1", moved.StudentCode);
        Assert.Equal("13.00", Cell(moved, "EXAM_1").Text);
        Assert.Equal("M2", Assert.Single(previous.Rows).StudentCode);
        Assert.Equal("19.00", Cell(previous.Rows[0], "EXAM_1").Text);
    }

    [Fact]
    public async Task CanonicalSectionCodeTakesPrecedenceOverAnotherSectionsRawName()
    {
        var world = new World();
        world.AddSection("S1", raw: "القسم الأول", level: "1AC");
        world.AddSection("S2", raw: "S1", level: "1AC");
        world.AddStudent("M1", "سلمى", "القسم الأول");
        world.AddStudent("M2", "آدم", "S2");
        world.AddGrade(Mark("M1", "EXAM_1", 13));
        world.AddGrade(Mark("M2", "EXAM_1", 19));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("S1");

        Assert.Equal("M1", Assert.Single(sheet.Rows).StudentCode);
    }

    [Fact]
    public async Task SubjectColumnsChangeWithTheSelectedSubject()
    {
        var world = new World();
        world.Rules.Resolve = _ => ExamRules(
            CycleCodes.Collegial,
            ("ARABIC", "1AC", 3),
            ("MATH", "1AC", 1));
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "EXAM_1", 12));
        world.AddGrade(Mark("M1", "EXAM_1", 15, subjectCode: "MATH", subject: "الرياضيات"));

        ContinuousAssessmentMarksSheet arabic = await world.Sheet("1APIC-1");
        ContinuousAssessmentMarksSheet math = await world.Sheet("1APIC-1", "MATH");

        Assert.Equal(3, arabic.Columns.Count);
        Assert.Equal(["EXAM_1"], math.Columns.Select(column => column.Key).ToArray());
        Assert.Equal("15.00", Cell(Assert.Single(math.Rows), "EXAM_1").Text);
    }

    [Fact]
    public async Task AnObservedExamBeyondTheExpectedCountIsShown()
    {
        var world = new World();
        world.Rules.Resolve = _ => ExamRules(CycleCodes.Collegial, ("ARABIC", "1AC", 3));
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "EXAM_4", 16));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.Equal(["EXAM_1", "EXAM_2", "EXAM_3", "EXAM_4"], sheet.Columns.Select(column => column.Key).ToArray());
        Assert.Equal("الفرض الرابع", sheet.Columns[3].Header);
        Assert.Equal("16.00", Cell(Assert.Single(sheet.Rows), "EXAM_4").Text);
    }

    [Fact]
    public async Task MissingExamCountShowsObservedExamsOnly()
    {
        var world = new World();
        world.Rules.Resolve = _ => new RuleSetPayload { RuleSet = new StageRuleSet() };
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "EXAM_1", 12));
        world.AddGrade(Mark("M1", "EXAM_4", 8));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.False(sheet.ExpectedExamCountAvailable);
        Assert.Equal(["EXAM_1", "EXAM_4"], sheet.Columns.Select(column => column.Key).ToArray());
        Assert.Contains("العدد المتوقع للفروض غير متاح", sheet.StatusText);
        Assert.Equal("10.00", sheet.Rows[0].AverageText);
    }

    [Fact]
    public async Task AStudentWithNoMarksStaysOnTheSheet()
    {
        var world = new World();
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.False(sheet.ReadFailed);
        ContinuousAssessmentMarksRow row = Assert.Single(sheet.Rows);
        Assert.Equal("—", row.AverageText);
        Assert.Equal(ContinuousAssessmentCellKind.Empty, row.AverageKind);
        Assert.DoesNotContain("تعذر قراءة", sheet.StatusText);
    }

    [Fact]
    public async Task MoreThanFiveHundredGradeRecordsStillReachTheSelectedSubject()
    {
        var world = new World();
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        for (int index = 0; index < 500; index++)
        {
            world.AddGrade(Mark("M1", "EXAM_1", 1, subjectCode: "MATH", subject: "الرياضيات", id: index + 1));
        }

        world.AddGrade(Mark("M1", "EXAM_1", 12, id: 501));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.False(sheet.ReadFailed);
        Assert.Equal("12.00", Cell(Assert.Single(sheet.Rows), "EXAM_1").Text);
        Assert.Equal(501, world.Grades.LastCount);
    }

    [Fact]
    public async Task APartialGradeReadIsNotAnEmptySheet()
    {
        var world = new World();
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.Grades.ScopedPage = new GradePage
        {
            Total = 501,
            Rows = [Mark("M1", "EXAM_1", 12)],
        };

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.True(sheet.ReadFailed);
        Assert.Empty(sheet.Rows);
        Assert.Contains("تعذر قراءة سجلات النقط", sheet.StatusText);
    }

    [Fact]
    public async Task AFailedGradeReadIsNotAnEmptySheet()
    {
        var world = new World();
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        var failure = new IOException("grade database unavailable");
        world.Grades.Error = failure;

        IOException error = await Assert.ThrowsAsync<IOException>(() => world.Sheet("1APIC-1"));
        Assert.Same(failure, error);
    }

    [Fact]
    public async Task PrescribedWeightsApplyWhenExamsAndActivitiesAreBothPresent()
    {
        var world = new World();
        world.Rules.Resolve = _ => ExamRules(CycleCodes.Collegial, [("ARABIC", "1AC", 1)], 5000, 5000);
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "EXAM_1", 12));
        world.AddGrade(Mark("M1", "ACTIVITIES", 8));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.Equal("12.00", Cell(sheet.Rows[0], "EXAM_1").Text);
        Assert.Equal("8.00", Cell(sheet.Rows[0], "ACTIVITIES").Text);
        Assert.Equal("10.00", sheet.Rows[0].AverageText);
    }

    [Fact]
    public async Task MissingWeightsLeaveTheMarksAndOmitTheAverage()
    {
        var world = new World();
        world.Rules.Resolve = _ => ExamRules(CycleCodes.Collegial, ("ARABIC", "1AC", 1));
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "EXAM_1", 12));
        world.AddGrade(Mark("M1", "ACTIVITIES", 8));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.Equal("12.00", Cell(sheet.Rows[0], "EXAM_1").Text);
        Assert.Equal("8.00", Cell(sheet.Rows[0], "ACTIVITIES").Text);
        Assert.Equal("—", sheet.Rows[0].AverageText);
        Assert.Contains("لا تتوفر أوزان المادة", sheet.StatusText);
    }

    [Fact]
    public async Task APreviousSchoolYearUsesItsYearEndReferenceDate()
    {
        var world = new World { Year = "2025/2026" };
        world.Rules.Resolve = date => date == new DateOnly(2026, 7, 31)
            ? ExamRules(CycleCodes.Collegial, ("ARABIC", "1AC", 2))
            : ExamRules(CycleCodes.Collegial, ("ARABIC", "1AC", 9));
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "EXAM_1", 13));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.Equal(new DateOnly(2026, 7, 31), world.Rules.LastDate);
        Assert.True(sheet.ReferenceDateIsDefault);
        Assert.Contains("31/07/2026", sheet.ReferenceDateText);
        Assert.Contains("افتراضي", sheet.StatusText);
        Assert.Equal(["EXAM_1", "EXAM_2"], sheet.Columns.Select(column => column.Key).ToArray());
        Assert.Equal("13.00", Cell(sheet.Rows[0], "EXAM_1").Text);
    }

    [Fact]
    public async Task AFutureSchoolYearStillShowsMarksWhenNoReferenceDateExists()
    {
        var world = new World { Year = "2027/2028" };
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "EXAM_1", 15));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1");

        Assert.Equal(0, world.Rules.Calls);
        Assert.False(sheet.RulesAvailable);
        Assert.Null(sheet.ReferenceDateText);
        Assert.Contains("قواعد الحساب غير متوفرة لهذه السنة", sheet.StatusText);
        Assert.Equal("15.00", Cell(Assert.Single(sheet.Rows), "EXAM_1").Text);
    }

    [Fact]
    public async Task PrimaryZeroUsesTheTenPointScale()
    {
        var world = new World { Cycle = CycleCodes.Primary };
        world.AddSection("1AP-1", level: "1AP");
        world.AddStudent("M1", "سلمى", "1AP-1", level: "1AP");
        world.AddGrade(Mark("M1", "EXAM_1", 0));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1AP-1");

        Assert.Equal("0.00/10", Cell(Assert.Single(sheet.Rows), "EXAM_1").Text);
        Assert.Equal("0.00/10", sheet.Rows[0].AverageText);
        Assert.Equal(0d, sheet.Rows[0].Average);
    }

    [Fact]
    public async Task PrimaryLevelStaysUnspecifiedWhenSectionRecordsDisagree()
    {
        var world = new World { Cycle = CycleCodes.Primary };
        world.Rules.Resolve = _ => ExamRules(CycleCodes.Primary, ("ARABIC", "1AP", 4));
        world.AddSection("1AP-1", level: "1AP");
        world.AddSection("1AP-1", level: "2AP");
        world.AddStudent("M1", "سلمى", "1AP-1", level: "1AP");
        world.AddGrade(Mark("M1", "EXAM_1", 8));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1AP-1");

        Assert.Equal("المستوى غير محدد", sheet.LevelNotice);
        Assert.Equal(["EXAM_1"], sheet.Columns.Select(column => column.Key).ToArray());
        Assert.Equal("8.00/10", Cell(sheet.Rows[0], "EXAM_1").Text);
    }

    [Fact]
    public async Task PrimaryLevelUsesTheSectionThenAgreeingStudentRecords()
    {
        var sectionWins = new World { Cycle = CycleCodes.Primary };
        sectionWins.Rules.Resolve = _ => ExamRules(
            CycleCodes.Primary,
            ("ARABIC", "2AP", 3),
            ("ARABIC", "1AP", 1));
        sectionWins.AddSection("2AP-1", level: "2AP");
        sectionWins.AddStudent("M1", "سلمى", "2AP-1", level: "1AP");
        sectionWins.AddGrade(Mark("M1", "EXAM_1", 5));

        var studentsAgree = new World { Cycle = CycleCodes.Primary };
        studentsAgree.Rules.Resolve = _ => ExamRules(CycleCodes.Primary, ("ARABIC", "3AP", 2));
        studentsAgree.AddSection("قسم", level: null);
        studentsAgree.AddStudent("M1", "سلمى", "قسم", level: "3AP");
        studentsAgree.AddStudent("M2", "آدم", "قسم", level: "3AP");
        studentsAgree.AddGrade(Mark("M1", "EXAM_1", 4));

        ContinuousAssessmentMarksSheet fromSection = await sectionWins.Sheet("2AP-1");
        ContinuousAssessmentMarksSheet fromStudents = await studentsAgree.Sheet("قسم");

        Assert.Equal(3, fromSection.Columns.Count);
        Assert.Null(fromSection.LevelNotice);
        Assert.Equal(["EXAM_1", "EXAM_2"], fromStudents.Columns.Select(column => column.Key).ToArray());
        Assert.Null(fromStudents.LevelNotice);
    }

    [Fact]
    public async Task CatalogKeepsCycleSubjectsAndHistoricalSectionSubjects()
    {
        var world = new World();
        world.AddSection("1APIC-1", raw: "  1apic-1  ", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddStudent("M2", "آدم", "قسم قديم");
        world.AddGrade(Mark("M1", "EXAM_1", 10, subjectCode: null, subject: "نشاط حر"));
        world.AddGrade(Mark("M1", "EXAM_1", 9, subjectCode: "CONDUCT", subject: "المواظبة والسلوك"));
        world.AddGrade(Mark("M2", "EXAM_1", 8, subjectCode: null, subject: "مادة أخرى"));

        ContinuousAssessmentMarksCatalog catalog = await world.Service.GetCatalogAsync(world.Year, "1APIC-1");

        Assert.Contains(catalog.Sections, option => option.Key == "1APIC-1" && option.LevelCode == "1AC");
        Assert.Contains(catalog.Sections, option => option.Key == "قسم قديم");
        Assert.DoesNotContain(catalog.Subjects, option => option.Key == "CONDUCT");
        Assert.Contains(catalog.Subjects, option => option.Label == "نشاط حر (تاريخي)");
        Assert.DoesNotContain(catalog.Subjects, option => option.Label.Contains("مادة أخرى", StringComparison.Ordinal));
        Assert.Contains(catalog.Subjects, option => option.Key == "ARABIC");
    }

    [Fact]
    public async Task LegacyAssessmentLabelsProduceOneSubjectAndKeepTheirSeparateMarks()
    {
        var references = DispatchProxy.Create<IReferenceDataService, ReferenceCatalogProxy>();
        ((ReferenceCatalogProxy)references).Subjects =
        [
            new("الاجتماعيات (فرض 1)", "الاجتماعيات (فرض 1)"),
            new("الاجتماعيات (فرض 2)", "الاجتماعيات (فرض 2)"),
            new("SOCIAL_STUDIES", "الاجتماعيات (الفرض الثالث)"),
        ];
        var world = new World { ReferenceData = references };
        world.AddSection("1APIC-1");
        world.AddStudent("M1", "سلمى", "1APIC-1");
        world.AddGrade(Mark("M1", "EXAM_1", 10, subjectCode: "الاجتماعيات (فرض 1)", subject: "الاجتماعيات (فرض 1)"));
        var second = Legacy("M1", "الاجتماعيات", 14);
        second.SubjectCode = "الاجتماعيات (فرض 2)";
        world.AddGrade(second);
        world.AddGrade(Legacy("M1", "الاجتماعيات (الفرض الثالث)", 18));

        ContinuousAssessmentMarksCatalog catalog = await world.Service.GetCatalogAsync(world.Year, "1APIC-1");
        ContinuousAssessmentFilterOption subject = Assert.Single(catalog.Subjects);
        Assert.Equal("الاجتماعيات", subject.Label);
        Assert.Equal("SOCIAL_STUDIES", subject.Key);
        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1APIC-1", subject.Key);
        ContinuousAssessmentMarksRow row = Assert.Single(sheet.Rows);
        Assert.Equal([10d, 14d, 18d], row.Cells.Select(cell => cell.Mark!.Value));
        Assert.Equal(14, row.Average);
    }

    [Fact]
    public async Task SheetPopulatesMentionAndPassingStatusFromActiveCalculationPolicy()
    {
        var world = new World { Cycle = CycleCodes.Qualifiant };
        world.Rules.Resolve = _ => new RuleSetPayload
        {
            RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
            CalculationPolicy = CalculationPolicy.Legacy(1, 1, CycleCodes.Qualifiant),
        };
        world.AddSection("1BAC-1", level: "1BAC");
        world.AddStudent("M1", "سلمى", "1BAC-1", level: "1BAC");
        world.AddStudent("M2", "آدم", "1BAC-1", level: "1BAC");
        world.AddGrade(Mark("M1", "EXAM_1", 17, section: "1BAC-1"));
        world.AddGrade(Mark("M2", "EXAM_1", 8, section: "1BAC-1"));

        ContinuousAssessmentMarksSheet sheet = await world.Sheet("1BAC-1");

        ContinuousAssessmentMarksRow top = sheet.Rows.Single(row => row.StudentCode == "M1");
        ContinuousAssessmentMarksRow failing = sheet.Rows.Single(row => row.StudentCode == "M2");
        Assert.Equal("ممتاز", top.Mention);
        Assert.Equal("ناجح", top.PassingText);
        Assert.Equal("ضعيف", failing.Mention);
        Assert.Equal("غير ناجح", failing.PassingText);
    }

    [Fact]
    public async Task AnUnauthorizedRoleCannotReadTheSheet()
    {
        // Spécialiste has no GradesWrite, so the sheet read is refused.
        var world = new World { Role = Roles.Specialiste };
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");

        await Assert.ThrowsAsync<AuthorizationException>(() => world.Sheet("1APIC-1"));
        Assert.Null(world.Grades.LastYear);
    }

    [Fact]
    public async Task ARequestForAnotherEducationCycleIsRejected()
    {
        var world = new World { Role = Roles.Directeur };
        world.AddSection("1APIC-1", level: "1AC");
        world.AddStudent("M1", "سلمى", "1APIC-1");

        await Assert.ThrowsAsync<AuthorizationException>(() => world.Sheet("1APIC-1", requestedCycle: CycleCodes.Primary));
        Assert.Null(world.Grades.LastYear);
    }

    [Fact]
    public void NumericSortPlacesTenAfterNineAndKeepsAbsenceAfterMarks()
    {
        Assert.True(ContinuousAssessmentMarkOrdering.Compare(
            ContinuousAssessmentCellKind.Mark, 9.5,
            ContinuousAssessmentCellKind.Mark, 10,
            descending: false) < 0);
        Assert.True(ContinuousAssessmentMarkOrdering.Compare(
            ContinuousAssessmentCellKind.Mark, 10,
            ContinuousAssessmentCellKind.Mark, 9.5,
            descending: true) < 0);
        Assert.True(ContinuousAssessmentMarkOrdering.Compare(
            ContinuousAssessmentCellKind.Mark, 0,
            ContinuousAssessmentCellKind.JustifiedAbsence, null,
            descending: false) < 0);
        Assert.True(ContinuousAssessmentMarkOrdering.Compare(
            ContinuousAssessmentCellKind.Mark, 0,
            ContinuousAssessmentCellKind.JustifiedAbsence, null,
            descending: true) < 0);
        Assert.True(ContinuousAssessmentMarkOrdering.Compare(
            ContinuousAssessmentCellKind.JustifiedAbsence, null,
            ContinuousAssessmentCellKind.Empty, null,
            descending: false) < 0);
        Assert.True(ContinuousAssessmentMarkOrdering.Compare(
            ContinuousAssessmentCellKind.JustifiedAbsence, null,
            ContinuousAssessmentCellKind.Empty, null,
            descending: true) < 0);
    }

    private static ContinuousAssessmentCell Cell(ContinuousAssessmentMarksRow row, string key) =>
        row.Cells.Single(cell => cell.ColumnKey == key);

    private static string Header(ContinuousAssessmentMarksSheet sheet, string key) =>
        sheet.Columns.Single(column => column.Key == key).Header;

    private static int Index(ContinuousAssessmentMarksSheet sheet, string key) =>
        sheet.Columns.ToList().FindIndex(column => column.Key == key);

    private static GradeRecord Mark(
        string student, string assessment, double grade, string semester = "1", string? section = "1APIC-1",
        string? subjectCode = "ARABIC", string subject = "اللغة العربية", int id = 0) =>
        new()
        {
            Id = id,
            StudentCode = student,
            SubjectCode = subjectCode,
            Subject = subject,
            Assessment = assessment,
            Grade = grade,
            Semester = semester,
            Section = section,
        };

    private static GradeRecord Legacy(string student, string subject, double grade) =>
        new()
        {
            StudentCode = student,
            Subject = subject,
            Grade = grade,
            Semester = "1",
        };

    private static RuleSetPayload ExamRules(
        string cycle, params (string Subject, string Level, int Count)[] counts)
        => ExamRules(cycle, counts, examBps: null, activityBps: null);

    private static RuleSetPayload ExamRules(
        string cycle,
        (string Subject, string Level, int Count)[] counts,
        int? examBps,
        int? activityBps)
    {
        var payload = new RuleSetPayload
        {
            RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
            ExamCounts = counts.Select(count => new ExamCountRuleRow
            {
                CycleCode = cycle,
                LevelCode = count.Level,
                SubjectCode = count.Subject,
                ExamCount = count.Count,
                Source = RuleSource.Official,
            }).ToArray(),
        };
        if (examBps is int exams && activityBps is int activities)
        {
            payload.Weights =
            [
                new SubjectWeightRuleRow
                {
                    CycleCode = cycle,
                    SubjectCode = counts[0].Subject,
                    ExamWeightBps = exams,
                    ActivityWeightBps = activities,
                    Source = RuleSource.Official,
                },
            ];
        }

        return payload;
    }

    public class ReferenceCatalogProxy : DispatchProxy
    {
        public IReadOnlyList<ReferenceDataSubjectOption> Subjects { get; set; } = [];

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IReferenceDataService.GetCatalogsAsync)
                ? Task.FromResult(new ReferenceDataCatalogs([], [], [], Subjects))
                : throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class World
    {
        public string Year { get; set; } = CurrentYear;
        public string Cycle { get; set; } = CycleCodes.Collegial;
        public string Role { get; set; } = Roles.Directeur;
        public GradeDouble Grades { get; } = new();
        public List<Student> Students { get; } = [];
        public List<Section> Sections { get; } = [];
        public RuleDouble Rules { get; } = new();
        public IReferenceDataService? ReferenceData { get; init; }

        public ContinuousAssessmentMarksService Service => new(
            Grades,
            new StudentDouble(Students),
            new SectionDouble(Sections),
            Rules,
            new ActorDouble(Cycle, Role),
            referenceData: ReferenceData,
            clock: new ClockDouble(Today));

        public Task<ContinuousAssessmentMarksSheet> Sheet(string section, string subject = "ARABIC", string? requestedCycle = null) =>
            Service.GetSheetAsync(new ContinuousAssessmentMarksRequest(Year, section, "1", subject, requestedCycle));

        public void AddSection(string code, string? raw = null, string? level = "1AC") =>
            Sections.Add(new Section
            {
                SectionCode = code,
                RawName = raw ?? code,
                SchoolYear = Year,
                CycleCode = Cycle,
                LevelCode = level,
                IsActive = true,
            });

        public void AddStudent(string code, string name, string section, string level = "1AC", StudentStatus status = StudentStatus.Active) =>
            Students.Add(new Student
            {
                Code = code,
                FullName = name,
                Section = section,
                Level = level,
                SchoolYear = Year,
                CycleCode = Cycle,
                Status = status,
            });

        public void AddGrade(GradeRecord grade)
        {
            grade.SchoolYear = string.IsNullOrEmpty(grade.SchoolYear) ? Year : grade.SchoolYear;
            grade.CycleCode = string.IsNullOrEmpty(grade.CycleCode) ? Cycle : grade.CycleCode;
            Grades.Rows.Add(grade);
        }
    }

    private sealed class GradeDouble : IGradeStore
    {
        public List<GradeRecord> Rows { get; } = [];
        public Exception? Error { get; set; }
        public GradePage? ScopedPage { get; set; }
        public string? LastYear { get; private set; }
        public string? LastCycle { get; private set; }
        public string? LastSection { get; private set; }
        public int LastCount { get; private set; }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new GradePage { Total = Rows.Count, Rows = Rows.Take(500).ToList() });

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Rows);

        public Task<GradePage> ListScopedAsync(
            string schoolYear, string cycleCode, string? section, CancellationToken ct = default)
        {
            LastYear = schoolYear;
            LastCycle = cycleCode;
            LastSection = section;
            if (Error is not null)
            {
                return Task.FromException<GradePage>(Error);
            }

            if (ScopedPage is not null)
            {
                LastCount = ScopedPage.Rows.Count;
                return Task.FromResult(ScopedPage);
            }

            List<GradeRecord> rows = Rows
                .Where(grade => grade.SchoolYear == schoolYear && grade.CycleCode == cycleCode)
                .ToList();
            LastCount = rows.Count;
            return Task.FromResult(new GradePage { Total = rows.Count, Rows = rows });
        }

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class StudentDouble(List<Student> students) : IStudentRepository
    {
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(students.Where(student => student.SchoolYear == schoolYear && student.CycleCode == cycleCode).ToList());

        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            ListByYearAsync(schoolYear, cycleCode, ct);

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class SectionDouble(List<Section> sections) : ISectionStore
    {
        public Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Section>>(sections
                .Where(section => section.SchoolYear == schoolYear && section.CycleCode == cycleCode)
                .ToList());

        public Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SectionAlias>>([]);
    }

    private sealed class RuleDouble : IStageRuleSetStore
    {
        public Func<DateOnly, RuleSetPayload?> Resolve { get; set; } = _ => null;
        public DateOnly? LastDate { get; private set; }
        public int Calls { get; private set; }

        public Task<RuleSetPayload?> GetForCalculationAsync(
            string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default)
        {
            Calls++;
            LastDate = referenceDate;
            return Task.FromResult(Resolve(referenceDate));
        }

        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(null);
    }

    private sealed class ActorDouble(string cycle, string role) : IActorProvider
    {
        public ActorContext Current { get; } = new(1, cycle, new HashSet<string> { role });
    }

    private sealed class ClockDouble(DateOnly day) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(day, TimeOnly.MinValue, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
