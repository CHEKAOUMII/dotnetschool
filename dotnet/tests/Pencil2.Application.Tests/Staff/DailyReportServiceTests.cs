using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

/// <summary>Rebuild plan §6.5a: dedupe, sessions, lost hours, admin seeding, tags, settings.</summary>
public sealed class DailyReportServiceTests
{
    private static readonly DateOnly Monday = new(2025, 10, 13);
    private const string Year = "2025/2026";

    private sealed class FakeAttendanceRepository : IStaffAttendanceRepository
    {
        public List<StaffAttendanceRecord> Absences { get; } = [];
        public List<StaffAttendanceRecord> Lates { get; } = [];

        public Task<StaffAttendanceBatchOutcome> SaveBatchAsync(
            IReadOnlyList<StaffAttendanceRecord> records, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateAsync(StaffAttendanceRecord record, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(int id, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<StaffAttendanceRecord>> QueryAsync(
            StaffAttendanceEntryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(filter.Type == AttendanceType.Late
                ? (IReadOnlyList<StaffAttendanceRecord>)Lates
                : Absences);

        public Task<int> CountAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Absences.Count + Lates.Count);

        public Task<StaffAttendanceMonthStats> GetStatsAsync(
            string schoolYear, DateOnly today, CancellationToken ct = default) =>
            Task.FromResult(new StaffAttendanceMonthStats(0, 0, 0));
    }

    private sealed class FakeTimetable : IStaffTimetableReader
    {
        public Dictionary<string, List<StaffLesson>> LessonsByTeacher { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public bool HasData { get; set; } = true;

        public Task<bool> HasTimetableDataAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(HasData);

        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StaffLesson>>(
                LessonsByTeacher.TryGetValue(
                    teacherId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? teacherName, out List<StaffLesson>? lessons)
                    ? lessons
                    : []);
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
    }

    private sealed class FakeCompensationService : ICompensationService
    {
        public List<(DateOnly From, DateOnly To)> Seeds { get; } = [];

        public Func<DateOnly, DateOnly, IReadOnlyList<CompensationSession>>? SeedRows { get; set; }
        public Exception? SeedThrows { get; set; }

        public Task<CompensationSeedOutcome> SeedFromAttendanceAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default)
        {
            if (SeedThrows is not null)
            {
                throw SeedThrows;
            }

            Seeds.Add((from, to));
            IReadOnlyList<CompensationSession> rows =
                SeedRows?.Invoke(from, to) ?? [];
            return Task.FromResult(new CompensationSeedOutcome(rows.Count, 0));
        }

        public Task<CompensationPage> QueryAsync(
            CompensationFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new CompensationPage(0, []));

        public Task SetDoneAsync(
            IReadOnlyList<int> ids, bool done, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CompensationStats> GetStatsAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default) =>
            Task.FromResult(new CompensationStats(0, 0, 0));

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationTopItem>>([]);

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationTopItem>>([]);

        public Task<CompensationFilterOptions> GetFilterOptionsAsync(
            DateOnly from, DateOnly to, CancellationToken ct = default) =>
            Task.FromResult(new CompensationFilterOptions([], [], []));
    }

    private sealed class FakeTagNoteService : ITagNoteService
    {
        public List<TagNoteGroup> Groups { get; } = [];

        public Task SaveAsync(TagNoteSaveRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UpdateAsync(
            string noteGroup, TagNoteSaveRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(string noteGroup, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TagNoteGroup>> ListByDateAsync(
            DateOnly day, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TagNoteGroup>>(Groups);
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

    private static ActorStub Admin() => new ActorStub(new ActorContext(
        1, CycleCodes.Collegial, new HashSet<string> { Roles.Admin }));

    private static ActorStub Viewer() => new ActorStub(new ActorContext(
        2, CycleCodes.Collegial, new HashSet<string> { Roles.Viewer }));

    private static StaffLesson Lesson(
        string section,
        string slot,
        int order,
        DayPeriod period = DayPeriod.Morning,
        string subject = "رياضيات",
        string? cycle = null,
        DayOfWeek day = DayOfWeek.Monday) =>
        new(day, period, slot, order, section, subject, "1", cycle);

    private static StaffAttendanceRecord Absence(
        int? teacherId = 1,
        string name = "أحمد العلمي",
        string? subject = "رياضيات",
        AbsencePeriod period = AbsencePeriod.FullDay,
        string? reason = "رخصة",
        string? notes = null,
        AttendanceType type = AttendanceType.Absence) =>
        new()
        {
            TeacherId = teacherId,
            TeacherName = name,
            Subject = subject,
            AttendanceDate = Monday,
            Type = type,
            AbsencePeriod = period,
            Reason = reason,
            Notes = notes,
            ArrivalTime = type == AttendanceType.Late ? "08:20" : null,
            LateDuration = type == AttendanceType.Late ? 20 : null,
            SchoolYear = Year,
        };

    private static DailyReportService CreateService(
        FakeAttendanceRepository attendance,
        FakeTimetable timetable,
        FakeCompensationRepository compensationRows,
        FakeCompensationService compensationService,
        FakeTagNoteService tags,
        IActorProvider actor,
        DailyReportOptions? options = null,
        CompensationOptions? compensationOptions = null) =>
        new(attendance, timetable, compensationRows, compensationService, tags, actor,
            new FakeSchoolYear(), options, compensationOptions);

    [Fact]
    public async Task AbsencesDedupeByTeacherId()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence(subject: "رياضيات"));
        attendance.Absences.Add(Absence(subject: "فيزياء"));
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1)];
        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal(1, report.AbsentTeachers);
        Assert.Single(report.Absences);
        Assert.Single(report.SessionsNeedingCompensation);
    }

    [Fact]
    public async Task AbsencesDedupeByNameAndSubjectWhenNoId()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence(teacherId: null, name: "أحمد العلمي", subject: "رياضيات"));
        attendance.Absences.Add(Absence(teacherId: null, name: "أحمد العلمي", subject: "رياضيات"));
        attendance.Absences.Add(Absence(teacherId: null, name: "أحمد العلمي", subject: "فيزياء"));
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["أحمد العلمي"] = [Lesson("1AS", "h1", 1)];
        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal(2, report.AbsentTeachers);
        Assert.Equal(2, report.SessionsNeedingCompensation.Count);
    }

    [Fact]
    public async Task SessionsAndLostHoursUseTheWeekdayLessons()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] =
        [
            Lesson("1AS", "h1", 1),
            Lesson("1AS", "h2", 2),
            Lesson("2AS", "h3", 3),
            Lesson("1AS", "h1", 1, day: DayOfWeek.Tuesday), // other day: ignored
        ];
        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal(3, report.SessionsNeedingCompensation.Count);
        Assert.Equal(3d, report.LostHours);
        Assert.Equal(2, report.AffectedSections);
        Assert.Equal("1AS", report.HoursBySection[0].Section);
        Assert.Equal(2, report.HoursBySection[0].Hours);
        Assert.Equal("أحمد العلمي", Assert.Single(report.HoursBySection[0].AbsentTeachers));
        Assert.Equal("08:30-09:30", report.SessionsNeedingCompensation[0].PeriodTime);
    }

    [Fact]
    public async Task HonorAbsencePeriodLimitsMorningAbsencesToMorningLessons()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence(period: AbsencePeriod.Morning));
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] =
        [
            Lesson("1AS", "h1", 1),
            Lesson("2AS", "h5", 5, period: DayPeriod.Afternoon),
        ];

        DailyReportDto legacy = await CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin())
            .BuildAsync(Monday);
        DailyReportDto fixedMode = await CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin(),
            compensationOptions: new CompensationOptions(HonorAbsencePeriod: true))
            .BuildAsync(Monday);

        Assert.Equal(2, legacy.SessionsNeedingCompensation.Count);
        Assert.Equal(2d, legacy.LostHours);
        Assert.Single(fixedMode.SessionsNeedingCompensation);
        Assert.Equal(1d, fixedMode.LostHours);
        Assert.Equal(DayPeriod.Afternoon, timetable.LessonsByTeacher["1"][1].Period);
    }

    [Fact]
    public async Task DedupeSessionsSettingCollapsesDuplicateTimetableRows()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] =
        [
            Lesson("1AS-1", "h1", 1),
            Lesson("1AS-1", "h1", 1), // same lesson via a second matching timetable key
        ];

        DailyReportDto legacy = await CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin())
            .BuildAsync(Monday);
        DailyReportDto deduped = await CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin(),
            options: new DailyReportOptions(DedupeSessions: true))
            .BuildAsync(Monday);

        Assert.Equal(2, legacy.SessionsNeedingCompensation.Count);
        Assert.Equal(2d, legacy.LostHours);
        Assert.Single(deduped.SessionsNeedingCompensation);
        Assert.Equal(1d, deduped.LostHours);
    }

    [Fact]
    public async Task AdministrativeContextSkipsSeedingAndCompensationCounts()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1)];
        FakeCompensationService seed = new();
        FakeCompensationRepository rows = new();
        rows.Rows.Add(new CompensationSession
        {
            Id = 1, AbsenceDate = Monday, TeacherId = 1, TeacherName = "أحمد العلمي",
            Section = "1AS", PeriodSlot = "h1", PeriodTime = "08:30-09:30",
            Subject = "رياضيات", Compensated = true, SchoolYear = Year,
        });
        DailyReportService service = CreateService(
            attendance, timetable, rows, seed, new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday, administrative: true);

        Assert.Empty(seed.Seeds);
        Assert.Equal(0, report.CompensatedDone);
        Assert.Equal(0, report.CompensatedTotal);
        Assert.False(report.SessionsNeedingCompensation[0].Persisted);
    }

    [Fact]
    public async Task NonAdministrativeContextSeedsAndMarksPersistedSessions()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1)];
        FakeCompensationService seed = new();
        FakeCompensationRepository rows = new();
        rows.Rows.Add(new CompensationSession
        {
            Id = 1, AbsenceDate = Monday, TeacherId = 1, TeacherName = "أحمد العلمي",
            Section = "1AS", PeriodSlot = "h1", PeriodTime = "08:30-09:30",
            Subject = "رياضيات", Compensated = true, SchoolYear = Year,
        });
        DailyReportService service = CreateService(
            attendance, timetable, rows, seed, new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal((Monday, Monday), Assert.Single(seed.Seeds));
        Assert.True(report.SessionsNeedingCompensation[0].Persisted);
        Assert.Equal(1, report.CompensatedDone);
        Assert.Equal(1, report.CompensatedTotal);
    }

    [Fact]
    public async Task ViewerDoesNotSeedButStillGetsTheReport()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1)];
        FakeCompensationService seed = new();
        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            seed, new FakeTagNoteService(), Viewer());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Empty(seed.Seeds);
        Assert.Single(report.SessionsNeedingCompensation);
    }

    [Fact]
    public async Task CycleLabelUsesTheLinkedLessonCycleAndFallsBackOtherwise()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence(teacherId: 1, name: "أحمد العلمي"));
        attendance.Absences.Add(Absence(teacherId: 2, name: "سعاد بناني"));
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1, cycle: "C")];
        timetable.LessonsByTeacher["2"] = [Lesson("2AS", "h1", 1)];
        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal("C", report.Absences[0].LinkedCycleLabel);
        Assert.Equal(DailyReportService.UnlinkedCycleLabel, report.Absences[1].LinkedCycleLabel);
    }

    [Fact]
    public async Task TardinessTagsAndNoTimetableAreReported()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Lates.Add(Absence(type: AttendanceType.Late, reason: "بدون"));
        FakeTimetable timetable = new() { HasData = false };
        FakeTagNoteService tags = new();
        tags.Groups.Add(new TagNoteGroup(
            "g1", "meeting", "اجتماع", "09:15", "مجلس القسم", "ملاحظة",
            ["أحمد العلمي"]));
        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), tags, Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.False(report.HasTimetableData);
        DailyReportTardinessRow late = Assert.Single(report.Tardiness);
        Assert.Equal("08:20", late.ArrivalTime);
        Assert.Equal(20, late.LateDuration);
        DailyReportTagRow tag = Assert.Single(report.Tags);
        Assert.Equal("09:15", tag.EventTime);
        Assert.Equal("مجلس القسم", tag.Title);
        Assert.Equal("أحمد العلمي", Assert.Single(tag.Mentions));
        Assert.Equal(1, report.Lates);
        Assert.Equal(0d, report.LostHours);
    }

    [Fact]
    public async Task CompensationSeedFailureInvokesCallback()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("T1", "08:30-09:30", 1)];
        FakeCompensationService compensation = new()
        {
            SeedThrows = new InvalidOperationException("boom"),
        };
        Exception? recordedEx = null;
        DateOnly recordedDate = default;
        int recordedCount = -1;
        Action<Exception, DateOnly, int> callback = (ex, d, c) =>
        {
            recordedEx = ex;
            recordedDate = d;
            recordedCount = c;
        };

        DailyReportService service = new(
            attendance, timetable, new FakeCompensationRepository(),
            compensation, new FakeTagNoteService(), Admin(),
            new FakeSchoolYear(), null, null, callback);

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.NotNull(report);
        Assert.NotNull(recordedEx);
        Assert.Equal("boom", recordedEx.Message);
        Assert.Equal(Monday, recordedDate);
        Assert.Equal(1, recordedCount);
    }
}
