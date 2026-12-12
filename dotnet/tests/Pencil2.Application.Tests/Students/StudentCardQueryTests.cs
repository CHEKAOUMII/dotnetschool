using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentCardQueryTests
{
    private static readonly ActorContext Actor = new(7, "C", new HashSet<string> { "directeur" });

    private static StudentDto Dto(string code = "M1", string section = "S1") =>
        new(1, code, "أحمد", null, "2015-03-10", "", "m", section,
            "الأولى", "", "2025/2026", "active", "new", "C");

    private static StudentCardQuery Query(
        IAbsenceRepository? absences = null,
        IGradeStore? grades = null,
        IStageRuleSetStore? rules = null) =>
        new(new StubActorProvider(Actor), absences, grades, rules, new FixedClock());

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 1, 0, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task BuildAsyncRejectsNullStudentAndMissingCycle()
    {
        StudentCardQuery query = Query();

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            query.BuildAsync(null!, "2025/2026"));
        StudentCardQuery noCycle = new(new StubActorProvider(
            new ActorContext(7, "", new HashSet<string>())));
        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(() =>
            noCycle.BuildAsync(Dto(), "2025/2026"));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, error.Code);
    }

    [Fact]
    public async Task BuildAsyncWithoutStoresReturnsIdentityOnly()
    {
        StudentCardQuery query = Query();

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        Assert.Equal("أحمد", card.Student.FullName);
        Assert.False(card.AbsencesAvailable);
        Assert.False(card.GradesAvailable);
        Assert.Null(card.GradesNote);
        Assert.Empty(card.Subjects);
        Assert.Equal(new StudentCardGradeKpis(null, false, 0, 0, null, null), card.Kpis);
    }

    [Fact]
    public async Task BuildAsyncSumsAbsenceHoursByType()
    {
        FakeAbsenceRepository absences = new(
        [
            Absence("M1", AbsenceType.Justified, 2),
            Absence("M1", AbsenceType.Justified, 1.5),
            Absence("M1", AbsenceType.Unjustified, 4),
            Absence("OTHER", AbsenceType.Unjustified, 99),
        ]);
        StudentCardQuery query = Query(absences, new FakeGradeStore([]));

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        Assert.True(card.AbsencesAvailable);
        Assert.Equal(3.5, card.JustifiedHours);
        Assert.Equal(4, card.UnjustifiedHours);
    }

    [Fact]
    public async Task BuildAsyncAbsenceFailureDegradesGracefully()
    {
        StudentCardQuery query = Query(new ThrowingAbsenceRepository(), new FakeGradeStore([]));

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        Assert.False(card.AbsencesAvailable);
        Assert.Equal(0, card.JustifiedHours);
        Assert.Equal(0, card.UnjustifiedHours);
    }

    [Fact]
    public async Task BuildAsyncNoGradesExplainsEmptyState()
    {
        StudentCardQuery query = Query(grades: new FakeGradeStore([]));

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        Assert.True(card.GradesAvailable);
        Assert.Equal("لا توجد نقط مسجلة لهذا التلميذ", card.GradesNote);
        Assert.Empty(card.Subjects);
        Assert.Equal(0, card.Kpis.SubjectCount);
    }

    [Fact]
    public async Task StudentCardExcludesLegacyMarkSupersededByJustifiedAbsence()
    {
        var absence = new GradeRecord
        {
            StudentCode = "M1", Semester = "1", Subject = "الرياضيات",
            Assessment = "EXAM_1", Absence = GradeValues.JustifiedAbsence,
        };
        var query = Query(grades: new FakeGradeStore([Grade("M1", "الرياضيات (فرض 1)", 12, "1"), absence]));

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        Assert.True(card.GradesAvailable);
        Assert.Empty(card.Subjects);
        Assert.Equal(0, card.Kpis.GradeCount);
    }

    [Fact]
    public async Task BuildAsyncGradeStoreFailureDegradesGracefully()
    {
        StudentCardQuery query = Query(grades: new ThrowingGradeStore());

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        Assert.False(card.GradesAvailable);
        Assert.Equal("تعذر تحميل النقط", card.GradesNote);
        Assert.Empty(card.Subjects);
    }

    [Fact]
    public async Task BuildAsyncDedupKeepsLatestGradePerSubjectAndSemester()
    {
        FakeGradeStore grades = new(
        [
            Grade("M1", "الرياضيات", 8, "1"),
            Grade("M1", "الرياضيات", 14, "1"),
        ]);
        StudentCardQuery query = Query(grades: grades);

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        Assert.Equal(1, card.Kpis.GradeCount);
        Assert.Equal(14, card.Kpis.Max);
        Assert.Single(card.Subjects.Single().Semesters.Single().Chips);
    }

    [Fact]
    public async Task BuildAsyncGroupsSubjectsSemestersAndKpis()
    {
        FakeGradeStore grades = new(
        [
            Grade("M1", "الرياضيات", 10, "1"),
            Grade("M1", "الرياضيات", 14, "2"),
            Grade("M1", "اللغة العربية", 12, "1"),
        ]);
        StudentCardQuery query = Query(grades: grades);

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        Assert.True(card.GradesAvailable);
        Assert.Null(card.GradesNote);
        Assert.Equal(2, card.Kpis.SubjectCount);
        Assert.Equal(3, card.Kpis.GradeCount);
        Assert.Equal(14, card.Kpis.Max);
        Assert.Equal(10, card.Kpis.Min);
        // Subjects are ordered with the Arabic locale.
        Assert.Equal(["الرياضيات", "اللغة العربية"], card.Subjects.Select(s => s.Subject).ToList());
        StudentCardSubject math = card.Subjects.First(s => s.Subject == "الرياضيات");
        Assert.Equal(2, math.Semesters.Count);
        Assert.True(math.Semesters.All(g => g.ShowHeader));
        Assert.Equal(["الدورة الأولى", "الدورة الثانية"], math.Semesters.Select(g => g.Label).ToList());
        Assert.Equal(
            SubjectAveraging.ComputeSubjectAverage("الرياضيات", [("الرياضيات", (object?)10.0), ("الرياضيات", (object?)14.0)], null),
            Assert.NotNull(math.Average),
            precision: 5);
        // Weighted general average needs an active rule set: null + incomplete (legacy '—').
        Assert.Null(card.Kpis.GeneralAverage);
        Assert.True(card.Kpis.GeneralIncomplete);
    }

    [Fact]
    public async Task BuildAsyncSingleUnlabeledSemesterRendersFlat()
    {
        FakeGradeStore grades = new([Grade("M1", "الرياضيات", 12, null)]);
        StudentCardQuery query = Query(grades: grades);

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        StudentCardSemesterGroup group = card.Subjects.Single().Semesters.Single();
        Assert.False(group.ShowHeader);
        Assert.Equal("غير محددة", group.Label);
        Assert.Equal("فرض 1", group.Chips.Single().Label);
    }

    [Fact]
    public async Task BuildAsyncLabelsExamsAndIntegratedActivities()
    {
        FakeGradeStore grades = new(
        [
            Grade("M1", "الرياضيات", 10, "1"),
            Grade("M1", "الرياضيات", 12, "1"),
            Grade("M1", "الرياضيات الأنشطة المندمجة", 16, "1"),
        ]);
        StudentCardQuery query = Query(grades: grades);

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        // All rows share one base subject; chips keep exam order with activity labels.
        List<StudentCardGradeChip> chips = card.Subjects.SelectMany(s => s.Semesters).SelectMany(g => g.Chips).ToList();
        Assert.Equal(["فرض 1", "أنشطة مندمجة"], chips.Select(c => c.Label).ToList());
        Assert.Equal([false, true], chips.Select(c => c.IsActivity).ToList());
    }

    [Fact]
    public async Task BuildAsyncMergesOralMarksIntoTheBaseSubject()
    {
        FakeGradeStore grades = new(
        [
            Grade("M1", "الرياضيات (فرض 1)", 10, "1"),
            Grade("M1", "الرياضيات (الفرض الشفهي)", 14, "1"),
        ]);
        StudentCardQuery query = Query(grades: grades);

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        StudentCardSubject subject = Assert.Single(card.Subjects);
        Assert.Equal("الرياضيات", subject.Subject);
        Assert.Equal(2, card.Kpis.GradeCount);
        List<StudentCardGradeChip> chips =
            subject.Semesters.SelectMany(semester => semester.Chips).ToList();
        Assert.Equal([10, 14], chips.Select(chip => chip.Grade).OrderBy(grade => grade).ToList());
        Assert.All(chips, chip => Assert.False(chip.IsActivity));
    }

    [Fact]
    public async Task BuildAsyncComputesGeneralAverageWhenRuleSetIsAvailable()
    {
        FakeGradeStore grades = new(
        [
            Grade("M1", "الرياضيات", 10, "1"),
            Grade("M1", "الرياضيات", 14, "2"),
            Grade("M1", "اللغة العربية", 16, "2"),
        ]);
        StudentCardQuery query = Query(grades: grades, rules: new FakeRuleSetStore(Payload()));

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        // Behavior decision: StudentCardQuery uses the shared semester-first annual policy
        // (StudentAverages.ComputeStudentAverages) instead of pooled cross-semester averaging (13.6):
        // Term 1 = 10, Term 2 = (14*3 + 16*2) / 5 = 14.8, General = (10 + 14.8) / 2 = 12.4.
        Assert.False(card.Kpis.GeneralIncomplete);
        Assert.NotNull(card.Kpis.GeneralAverage);
        Assert.Equal(12.4, card.Kpis.GeneralAverage!.Value, precision: 5);
    }

    [Fact]
    public async Task BuildAsyncRuleSetFailureDegradesToIncompleteAverage()
    {
        FakeGradeStore grades = new([Grade("M1", "الرياضيات", 12, "1")]);
        StudentCardQuery query = Query(grades: grades, rules: new ThrowingRuleSetStore());

        StudentCardDto card = await query.BuildAsync(Dto(), "2025/2026");

        Assert.True(card.Kpis.GeneralIncomplete);
        Assert.Null(card.Kpis.GeneralAverage);
        Assert.Single(card.Subjects);
    }

    private static RuleSetPayload Payload() => new()
    {
        RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
        Coefficients =
        [
            new CoefficientRuleRow
            {
                RuleSetId = 1, CycleCode = "C", LevelCode = "*", StreamCode = "*",
                SubjectCode = "MATH", Coefficient = 3, Source = RuleSource.Official,
            },
            new CoefficientRuleRow
            {
                RuleSetId = 1, CycleCode = "C", LevelCode = "*", StreamCode = "*",
                SubjectCode = "ARABIC", Coefficient = 2, Source = RuleSource.Official,
            },
        ],
    };

    private static AbsenceDto Absence(string code, AbsenceType type, double hours) =>
        new(1, null, code, "أحمد", "S1", null, "2025-10", type, hours, 0, null, "2025/2026", "C");

    private static GradeRecord Grade(string code, string subject, double grade, string? semester) =>
        new()
        {
            SchoolYear = "2025/2026",
            CycleCode = "C",
            StudentCode = code,
            Subject = subject,
            Grade = grade,
            Semester = semester,
        };

    private sealed class FakeAbsenceRepository : IAbsenceRepository
    {
        private readonly IReadOnlyList<AbsenceDto> _rows;

        public FakeAbsenceRepository(IReadOnlyList<AbsenceDto> rows) => _rows = rows;

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>(
                _rows.Where(r => r.StudentCode == studentCode).ToList());

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> DeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
            DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class ThrowingAbsenceRepository : IAbsenceRepository
    {
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("store down");
        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<int> DeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
            DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeGradeStore : IGradeStore
    {
        private readonly IReadOnlyList<GradeRecord> _rows;

        public FakeGradeStore(IReadOnlyList<GradeRecord> rows) => _rows = rows;

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(_rows);
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(_rows);

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class ThrowingGradeStore : IGradeStore
    {
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("store down");
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeRuleSetStore : IStageRuleSetStore
    {
        private readonly RuleSetPayload? _payload;

        public FakeRuleSetStore(RuleSetPayload? payload) => _payload = payload;

        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(_payload);

        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult(_payload);
    }

    private sealed class ThrowingRuleSetStore : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("rules down");

        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            throw new InvalidOperationException("rules down");
    }
}
