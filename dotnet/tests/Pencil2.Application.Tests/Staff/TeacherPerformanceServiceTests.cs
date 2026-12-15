using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Staff;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

/// <summary>Rebuild plan §6.6 golden values: rating, bins, rank/benchmark, radar, trend,
/// comp/support, activities, CSV, cascade options and the teacher-name sanitizer.</summary>
public sealed class TeacherPerformanceServiceTests
{
    private const string Year = "2025/2026";
    private static readonly DateTimeOffset Now = new(2025, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeGradeStore : IGradeStore
    {
        public List<GradeRecord> Rows { get; } = [];
        public int ListByYearCallCount { get; private set; }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListByYearCallCount++;
            return Task.FromResult<IReadOnlyList<GradeRecord>>(Rows);
        }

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

    private sealed class FakeCompensationRepository : ICompensationRepository
    {
        public List<CompensationSession> Rows { get; } = [];

        public Task<CompensationSeedOutcome> InsertIgnoreBatchAsync(
            IReadOnlyList<CompensationSession> rows, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CompensationSession>> QueryAsync(
            CompensationFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationSession>>(Rows);

        public Task<IReadOnlyList<CompensationSession>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationSession>>(Rows);

        public Task<int> CountFilteredAsync(
            CompensationFilter filter, CancellationToken ct = default) => Task.FromResult(Rows.Count);

        public Task SetDoneAsync(
            IReadOnlyList<int> ids, bool done, DateOnly today, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CompensationStats> GetStatsAsync(
            string schoolYear, DateOnly from, DateOnly through, CancellationToken ct = default) =>
            Task.FromResult(new CompensationStats(0, 0, 0));

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
            string schoolYear, DateOnly from, DateOnly through, int count,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CompensationTopItem>>([]);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
            string schoolYear, DateOnly from, DateOnly through, int count,
            CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CompensationTopItem>>([]);

        public Task<IReadOnlyList<string>> GetDistinctValuesAsync(
            string schoolYear, CompensationDistinctField field, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<CompensationSession>> GetSessionsForTeacherAndDateAsync(
            string schoolYear, int? teacherId, string teacherName, DateOnly targetDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationSession>>([]);

        public Task ReconcileSessionsAsync(
            IReadOnlyList<int> toDeleteIds, IReadOnlyList<CompensationSession> toAdd, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeSupportReader : ISupportSessionReader
    {
        public List<SupportSession> Rows { get; } = [];

        public Task<IReadOnlyList<SupportSession>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SupportSession>>(Rows);
    }

    private sealed class FakeTagRepository : ITagNoteRepository
    {
        public List<SystemTag> Rows { get; } = [];

        public Task<IReadOnlyList<SystemTag>> ListByDateAsync(
            DateOnly day, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SystemTag>>(
                Rows.Where(row => row.TagDate == day).ToList());

        public Task<IReadOnlyList<SystemTag>> ListByEntityNameAsync(
            string entityName, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SystemTag>>(
                Rows.Where(row =>
                    string.Equals(row.EntityName, entityName, StringComparison.Ordinal)
                    || string.Equals(
                        row.EntityId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        entityName,
                        StringComparison.Ordinal))
                    .ToList());

        public Task AddGroupAsync(IReadOnlyList<SystemTag> group, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task ReplaceGroupAsync(
            string noteGroup, IReadOnlyList<SystemTag> group, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteGroupAsync(string noteGroup, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeSchoolYear : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(Year);
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private static ActorStub Admin() => new(new ActorContext(
        1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));

    private static PerformanceInputs Inputs(
        string? subject = null, string? semester = null, string? teacherKey = null) =>
        new(Year, CycleCodes.Collegial, subject, semester, teacherKey);

    private static TeacherPerformanceService CreateService(
        FakeGradeStore grades,
        FakeCompensationRepository? compensation = null,
        FakeSupportReader? support = null,
        FakeTagRepository? tags = null,
        TimeProvider? clock = null) =>
        new(grades, compensation ?? new FakeCompensationRepository(),
            support ?? new FakeSupportReader(), tags ?? new FakeTagRepository(),
            Admin(), new FakeSchoolYear(), clock ?? new FixedTimeProvider(Now));

    private static GradeRecord Grade(
        int teacherId,
        string teacher,
        double? grade,
        string subject = "رياضيات",
        string section = "1AS",
        string? semester = "1",
        int studentId = 1,
        int? id = null)
    {
        return new GradeRecord
        {
            Id = id ?? 0,
            SchoolYear = Year,
            CycleCode = CycleCodes.Collegial,
            StudentId = studentId,
            StudentCode = $"S{studentId}",
            Section = section,
            Subject = subject,
            Grade = grade,
            Semester = semester,
            TeacherId = teacherId,
            TeacherName = teacher,
        };
    }

    private static TeacherPerformanceRow RowFor(PerformanceAnalysis analysis, string teacher) =>
        analysis.Rows.Single(row => row.TeacherName == teacher);

    [Fact]
    public async Task RatingThresholdsFollowTheLegacyTable()
    {
        FakeGradeStore grades = new();
        grades.Rows.AddRange(
        [
            Grade(1, "أحمد", 16, studentId: 1),
            Grade(1, "أحمد", 12, studentId: 2),
            Grade(1, "أحمد", 8, studentId: 3),
            Grade(2, "سعاد", 14, studentId: 1),
            Grade(2, "سعاد", 18, studentId: 2),
            Grade(2, "سعاد", 20, studentId: 3),
            Grade(3, "كريم", 8, studentId: 1),
            Grade(3, "كريم", 9, studentId: 2),
        ]);

        PerformanceAnalysis analysis = await CreateService(grades).AnalyzeAsync(Inputs());

        Assert.Equal("مقبول", RowFor(analysis, "أحمد").Rating);
        Assert.Equal("ممتاز", RowFor(analysis, "سعاد").Rating);
        Assert.Equal("يحتاج دعم", RowFor(analysis, "كريم").Rating);
        Assert.Equal(12, RowFor(analysis, "أحمد").Average, 3);
        Assert.Equal(66.67, RowFor(analysis, "أحمد").PassRate, 2);
        Assert.Equal(17.33, RowFor(analysis, "سعاد").Average, 2);
        Assert.Equal("ممتاز", analysis.Rows[0].Rating);
    }

    [Fact]
    public async Task DistributionCountsEveryGradeOnce()
    {
        FakeGradeStore grades = new();
        double[] values = [9.99, 10, 11.99, 12, 13.99, 14, 15.99, 16, 20];
        for (int i = 0; i < values.Length; i++)
        {
            grades.Rows.Add(Grade(1, "أحمد", values[i], studentId: i + 1));
        }

        PerformanceAnalysis analysis = await CreateService(grades).AnalyzeAsync(Inputs());

        PerformanceDistribution distribution = analysis.Distribution;
        Assert.Equal(2, distribution.Excellent); // 16, 20
        Assert.Equal(2, distribution.Good);      // 14, 15.99
        Assert.Equal(2, distribution.Fair);      // 12, 13.99
        Assert.Equal(2, distribution.Acceptable); // 10, 11.99
        Assert.Equal(1, distribution.Insufficient); // 9.99
        int total = distribution.Excellent + distribution.Good + distribution.Fair + distribution.Acceptable + distribution.Insufficient;
        Assert.Equal(values.Length, total);
    }

    [Fact]
    public async Task RankAndBenchmarkUseSoleSubjectPeers()
    {
        FakeGradeStore grades = new();
        grades.Rows.AddRange(
        [
            Grade(1, "أحمد", 16, studentId: 1),
            Grade(1, "أحمد", 16, studentId: 2),
            Grade(2, "سعاد", 14, studentId: 1),
            Grade(2, "سعاد", 14, studentId: 2),
            Grade(3, "كريم", 10, subject: "فيزياء", studentId: 1),
        ]);

        PerformanceAnalysis analysis = await CreateService(grades).AnalyzeAsync(Inputs());

        TeacherPerformanceRow ahmed = RowFor(analysis, "أحمد");
        TeacherPerformanceRow souad = RowFor(analysis, "سعاد");
        TeacherPerformanceRow karim = RowFor(analysis, "كريم");
        Assert.Equal(1, ahmed.Rank);
        Assert.Equal(2, souad.Rank);
        Assert.Equal(2, ahmed.PeerCount);
        Assert.Equal(100, ahmed.BenchmarkPercent);
        Assert.Equal(50, souad.BenchmarkPercent);
        Assert.Equal(1, karim.Rank);
        Assert.Equal(1, karim.PeerCount);
        Assert.Equal(100, karim.BenchmarkPercent);
    }

    [Fact]
    public async Task SemesterAveragesAndRadarScores()
    {
        FakeGradeStore grades = new();
        grades.Rows.AddRange(
        [
            Grade(1, "أحمد", 10, semester: "1", studentId: 1),
            Grade(1, "أحمد", 14, semester: "2", studentId: 2),
        ]);

        PerformanceAnalysis analysis = await CreateService(grades).AnalyzeAsync(Inputs());

        TeacherPerformanceRow row = RowFor(analysis, "أحمد");
        Assert.Equal(10, row.Sem1Average!.Value, 3);
        Assert.Equal(14, row.Sem2Average!.Value, 3);
        Assert.Equal(4, row.SemesterDiff!.Value, 3);
        PerformanceRadar radar = Assert.IsType<PerformanceRadar>(analysis.Radar);
        Assert.Equal(60, radar.Average, 3);
        Assert.Equal(100, radar.PassRate, 3);
        Assert.Equal(80, radar.Consistency, 3); // σ=2 → (1−0.2)*100
        Assert.Equal(20, radar.Sections, 3);
        Assert.Equal(90, radar.SemesterProgress, 3); // 50 + 4*10
        PerformanceSemesterCompare compare = Assert.Single(analysis.SemesterCompare);
        Assert.Equal("أحمد", compare.TeacherName);
    }

    [Fact]
    public async Task TrendClassifiesByTheHalfPointBoundary()
    {
        FakeGradeStore grades = new();
        grades.Rows.AddRange(
        [
            Grade(1, "أحمد", 10, subject: "رياضيات (فرض 1)", studentId: 1, id: 1),
            Grade(1, "أحمد", 12, subject: "رياضيات (فرض 2)", studentId: 1, id: 2),
            Grade(1, "أحمد", 14, subject: "رياضيات (فرض 1)", studentId: 2, id: 3),
            Grade(1, "أحمد", 10, subject: "رياضيات (فرض 2)", studentId: 2, id: 4),
        ]);

        PerformanceAnalysis analysis = await CreateService(grades).AnalyzeAsync(Inputs());

        TeacherPerformanceRow row = RowFor(analysis, "أحمد");
        Assert.Equal("تراجع", row.Trend);
        Assert.Equal(-1, row.TrendDelta!.Value, 3);
    }

    [Fact]
    public async Task TrendBoundaryExactlyHalfIsStable()
    {
        FakeGradeStore grades = new();
        grades.Rows.AddRange(
        [
            Grade(1, "أحمد", 10, subject: "رياضيات (فرض 1)", studentId: 1, id: 1),
            Grade(1, "أحمد", 10.5, subject: "رياضيات (فرض 2)", studentId: 1, id: 2),
        ]);

        PerformanceAnalysis analysis = await CreateService(grades).AnalyzeAsync(Inputs());

        Assert.Equal("مستقر", RowFor(analysis, "أحمد").Trend);
        Assert.Equal(0.5, RowFor(analysis, "أحمد").TrendDelta!.Value, 3);
    }

    [Fact]
    public async Task TrendIgnoresOralMarksBecauseTheyHaveNoExamNumber()
    {
        FakeGradeStore grades = new();
        grades.Rows.AddRange(
        [
            Grade(1, "أحمد", 10, subject: "رياضيات (فرض 1)", studentId: 1, id: 1),
            Grade(1, "أحمد", 14, subject: "رياضيات (الفرض الشفهي)", studentId: 1, id: 2),
        ]);

        PerformanceAnalysis analysis = await CreateService(grades).AnalyzeAsync(Inputs());

        TeacherPerformanceRow row = RowFor(analysis, "أحمد");
        Assert.Equal(string.Empty, row.Trend);
        Assert.Null(row.TrendDelta);
    }

    [Fact]
    public async Task CompensationAndSupportBlockAggregates()
    {
        FakeGradeStore grades = new();
        grades.Rows.Add(Grade(1, "أحمد", 12, studentId: 1));
        FakeCompensationRepository compensation = new();
        compensation.Rows.AddRange(
        [
            new CompensationSession { Id = 1, AbsenceDate = new(2025, 10, 1), TeacherId = 1, TeacherName = "أحمد", Compensated = true, SchoolYear = Year },
            new CompensationSession { Id = 2, AbsenceDate = new(2025, 10, 2), TeacherId = 1, TeacherName = "أحمد", Compensated = false, SchoolYear = Year },
        ]);
        FakeSupportReader support = new();
        support.Rows.AddRange(
        [
            new SupportSession { Id = 1, TeacherId = 1, TeacherName = "أحمد", Section = "1AS", DurationHours = 1.5, SchoolYear = Year, SessionDate = new(2025, 10, 1) },
            new SupportSession { Id = 2, TeacherId = 1, TeacherName = "أحمد", Section = "2AS", DurationHours = 2.5, SchoolYear = Year, SessionDate = new(2025, 10, 2) },
        ]);

        PerformanceAnalysis analysis = await CreateService(grades, compensation, support).AnalyzeAsync(Inputs());

        PerformanceCompSupport block = analysis.CompSupport;
        Assert.Equal(1, block.Done);
        Assert.Equal(1, block.Pending);
        Assert.Equal(50, block.CompletionPercent);
        Assert.Equal("يستوجب المتابعة", block.PendingBadge);
        Assert.Equal(2, block.SupportSessions);
        Assert.Equal(4, block.SupportHours, 3);
        Assert.Equal(2, block.SupportSections.Count);
        Assert.Equal("2AS", block.TopSections[0].Section);
        Assert.Equal(2.5, block.TopSections[0].Average, 3);
    }

    [Fact]
    public async Task ActivitiesMatchByIdOrNameDedupeByGroupAndSortNewestFirst()
    {
        FakeGradeStore grades = new();
        grades.Rows.Add(Grade(5, "أحمد", 12, studentId: 1));
        FakeTagRepository tags = new();
        tags.Rows.AddRange(
        [
            new SystemTag
            {
                Id = 1, TagDate = new(2025, 10, 10), EntityType = "teacher", EntityId = 5,
                EntityName = "أحمد", TagKey = "inspection", TagLabel = "زيارة تفتيشية",
                NoteGroup = "g1", Details = "time::09:00|زيارة", NoteText = "[id:5] ملاحظة",
                SchoolYear = Year,
            },
            new SystemTag
            {
                Id = 2, TagDate = new(2025, 10, 12), EntityType = "teacher", EntityId = 5,
                EntityName = "أحمد", TagKey = "cultural_activity", TagLabel = "نشاط ثقافي",
                NoteGroup = "g2", Details = "معرض الكتاب", NoteText = "نص",
                SchoolYear = Year,
            },
            new SystemTag
            {
                Id = 3, TagDate = new(2025, 10, 12), EntityType = "teacher", EntityId = 5,
                EntityName = "أحمد", TagKey = "cultural_activity", TagLabel = "نشاط ثقافي",
                NoteGroup = "g2", Details = "معرض الكتاب", SchoolYear = Year,
            },
        ]);

        PerformanceAnalysis analysis = await CreateService(grades, tags: tags).AnalyzeAsync(Inputs());

        Assert.Equal(2, analysis.Activities.Count);
        Assert.Equal("activity", analysis.Activities[0].Kind);
        Assert.Equal("معرض الكتاب", analysis.Activities[0].Title);
        Assert.Equal<DateOnly?>(new DateOnly(2025, 10, 12), analysis.Activities[0].Date);
        Assert.Equal("inspection", analysis.Activities[1].Kind);
        Assert.Equal("زيارة", analysis.Activities[1].Title);
        Assert.Equal("ملاحظة", analysis.Activities[1].Details);
    }

    [Fact]
    public async Task CsvUsesBomLegacyHeaderAndClockFilename()
    {
        FakeGradeStore grades = new();
        grades.Rows.AddRange(
        [
            Grade(1, "أحمد", 12, studentId: 1),
            Grade(2, "سعاد", 16, studentId: 1),
        ]);

        (string fileName, string content) =
            await CreateService(grades).ExportCsvAsync(Inputs());

        Assert.Equal("tracking-teachers-performance-2025-10-15.csv", fileName);
        Assert.StartsWith("\uFEFFالأستاذ,المادة,الأقسام,التلاميذ,المعدل,نسبة النجاح,التصنيف,فرق الدورتين", content,
            StringComparison.Ordinal);
        string[] lines = content.Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("\"سعاد\"", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("\"أحمد\"", lines[2], StringComparison.Ordinal);
        Assert.Contains("16.00", lines[1], StringComparison.Ordinal);
        Assert.Contains("100.0%", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task CascadeOptionsComeFromTheFilteredGrades()
    {
        FakeGradeStore grades = new();
        grades.Rows.AddRange(
        [
            Grade(1, "أحمد", 12, subject: "فيزياء", semester: "1"),
            Grade(2, "سعاد", 12, subject: "رياضيات", semester: "2"),
            Grade(2, "سعاد", 12, subject: "رياضيات", semester: "1"),
        ]);
        TeacherPerformanceService service = CreateService(grades);

        IReadOnlyList<string> subjects =
            await service.GetSubjectOptionsAsync(Year, CycleCodes.Collegial);
        IReadOnlyList<string> semesters =
            await service.GetSemesterOptionsAsync(Year, CycleCodes.Collegial, "رياضيات");
        IReadOnlyList<PerformanceTeacherOption> teachers =
            await service.GetTeacherOptionsAsync(Inputs(subject: "رياضيات"));

        Assert.Equal(2, subjects.Count);
        Assert.Contains("رياضيات", subjects);
        Assert.Contains("فيزياء", subjects);
        Assert.Equal(2, semesters.Count);
        Assert.Contains("1", semesters);
        Assert.Contains("2", semesters);
        PerformanceTeacherOption teacher = Assert.Single(teachers);
        Assert.Equal("id:2", teacher.Key);
        Assert.Equal("سعاد", teacher.Name);
    }

    [Fact]
    public async Task EmptyFilteredDataWarnsInsteadOfThrowing()
    {
        FakeGradeStore grades = new();
        grades.Rows.Add(Grade(1, "أحمد", 12, subject: "رياضيات"));

        PerformanceAnalysis analysis = await CreateService(grades).AnalyzeAsync(Inputs(subject: "فيزياء"));

        Assert.Empty(analysis.Rows);
        Assert.Contains(analysis.Warnings, warning => warning.Contains("لا توجد معطيات", StringComparison.Ordinal));
        Assert.Null(analysis.Radar);
    }

    [Theory]
    [InlineData("123", "")]
    [InlineData("12,5", "")]
    [InlineData("2BACPC-3", "")]
    [InlineData("ملاحظة الأستاذ", "")]
    [InlineData("Teacher", "")]
    [InlineData("N/A", "")]
    [InlineData("أحمد_العلمي", "أحمد العلمي")]
    [InlineData("  أحمد   العلمي ", "أحمد العلمي")]
    public void SanitizerRejectsJunkTeacherNames(string input, string expected) =>
        Assert.Equal(expected, TeacherNameSanitizer.Sanitize(input));

    [Fact]
    public async Task CascadeCallsLoadGradesOnceUntilInvalidated()
    {
        FakeGradeStore grades = new();
        grades.Rows.AddRange(
        [
            Grade(1, "أحمد", 12, subject: "رياضيات", semester: "1"),
            Grade(2, "سعاد", 14, subject: "فيزياء", semester: "2"),
        ]);
        TeacherPerformanceService service = CreateService(grades);

        IReadOnlyList<string> subjects = await service.GetSubjectOptionsAsync(Year, CycleCodes.Collegial);
        IReadOnlyList<string> semesters = await service.GetSemesterOptionsAsync(Year, CycleCodes.Collegial, "رياضيات");
        IReadOnlyList<PerformanceTeacherOption> teachers = await service.GetTeacherOptionsAsync(Inputs(subject: "رياضيات"));
        PerformanceAnalysis analysis = await service.AnalyzeAsync(Inputs(subject: "رياضيات"));

        Assert.NotEmpty(subjects);
        Assert.NotEmpty(semesters);
        Assert.NotEmpty(teachers);
        Assert.NotEmpty(analysis.Rows);
        Assert.Equal(1, grades.ListByYearCallCount);

        service.InvalidateCache();

        await service.AnalyzeAsync(Inputs(subject: "رياضيات"));
        Assert.Equal(2, grades.ListByYearCallCount);
    }
}
