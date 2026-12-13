using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Students;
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

        public Task<StaffAttendanceRecord?> FindByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(Absences.Concat(Lates).FirstOrDefault(r => r.Id == id && !r.DeletedAt.HasValue));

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

        /// <summary>When set, the completion read returns this list instead of filtering <see cref="Rows"/>.</summary>
        public IReadOnlyList<CompensationSession>? CompletedRows { get; set; }

        public int QueryCalls { get; private set; }

        public int YearListCalls { get; private set; }

        public int CompletedCalls { get; private set; }

        public Task<CompensationSeedOutcome> InsertIgnoreBatchAsync(
            IReadOnlyList<CompensationSession> rows, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CompensationSession>> QueryAsync(
            CompensationFilter filter, CancellationToken ct = default)
        {
            QueryCalls++;
            return Task.FromResult<IReadOnlyList<CompensationSession>>(Rows);
        }

        public Task<IReadOnlyList<CompensationSession>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default)
        {
            YearListCalls++;
            return Task.FromResult<IReadOnlyList<CompensationSession>>(Rows);
        }

        public Task<IReadOnlyList<CompensationSession>> ListCompletedOnDateAsync(
            string schoolYear, DateOnly day, CancellationToken ct = default)
        {
            CompletedCalls++;
            IReadOnlyList<CompensationSession> matches = CompletedRows ?? Rows
                .Where(row => row.SchoolYear == schoolYear
                    && row.Compensated
                    && (row.CompensatedDate ?? row.AbsenceDate) == day)
                .ToList();
            return Task.FromResult(matches);
        }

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

    private sealed class FakeCompensationService : ICompensationService
    {
        public List<(DateOnly From, DateOnly To)> Seeds { get; } = [];

        public List<(string SchoolYear, IReadOnlyList<CompensationSession> Rows)> SeedCalculatedCalls { get; } = [];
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

        public Task<CompensationSeedOutcome> SeedCalculatedSessionsAsync(
            string schoolYear, IReadOnlyList<CompensationSession> rows, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (SeedThrows is not null)
            {
                throw SeedThrows;
            }

            SeedCalculatedCalls.Add((schoolYear, rows));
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

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(new DateTime(2025, 10, 14, 12, 0, 0, DateTimeKind.Utc), TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private static ActorStub Admin() => new ActorStub(new ActorContext(
        1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));

    private static ActorStub Viewer() => new ActorStub(new ActorContext(
        2, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste }));

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public List<Student> Students { get; } = [];

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(Students);

        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string Section, string? Level)>>([]);

        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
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
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeStudentAbsenceRepository : IAbsenceRepository
    {
        public List<AbsenceDay> DayRows { get; } = [];
        public List<ClassSessionStatus> Statuses { get; } = [];

        public Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
            string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDay>>(
                DayRows.Where(r => targetDate is null || r.AbsenceDate == targetDate.Value).ToList());

        public Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(
            string schoolYear, string cycleCode, string section, DateOnly sessionDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ClassSessionStatus>>(
                Statuses.Where(s => s.SessionDate == sessionDate && string.Equals(s.Section, section, StringComparison.Ordinal)).ToList());

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public List<Teacher> Teachers { get; } = [];

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            Teachers.Where(t => t.SchoolYear == schoolYear && t.DeletedAt is null).ToList();

        public Teacher? Find(int id, CancellationToken ct = default) =>
            Teachers.FirstOrDefault(t => t.Id == id && t.DeletedAt is null);

        public int Add(Teacher teacher, CancellationToken ct = default) => throw new NotImplementedException();
        public void Update(Teacher teacher, CancellationToken ct = default) => throw new NotImplementedException();
        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotImplementedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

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
        CompensationOptions? compensationOptions = null,
        Action<Exception, DateOnly, int>? reportSeedFailure = null,
        IAbsenceRepository? studentAbsences = null,
        IStudentRepository? students = null,
        ITeacherRepository? teachers = null,
        TimeProvider? clock = null,
        IAcademicWriteGuard? guard = null) =>
        new(attendance, timetable, compensationRows, compensationService, tags, actor,
            new FakeSchoolYear(), options, compensationOptions, reportSeedFailure,
            studentAbsences, students, teachers, clock ?? new FixedClock(), guard);

    [Fact]
    public async Task MorningAndAfternoonWithTheSameLocalSlotAndSectionRemainDistinct()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence(period: AbsencePeriod.Morning));
        attendance.Absences.Add(Absence(period: AbsencePeriod.Afternoon));
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] =
        [
            Lesson("1AS", "H1", 1),
            Lesson("1AS", "h1", 1),
            Lesson("1AS", "H1", 1, period: DayPeriod.Afternoon),
        ];
        DailyReportService service = CreateService(attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Viewer());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal(1, report.AbsentTeachers);
        Assert.Equal(2d, report.LostHours);
        Assert.Equal(["h1", "h5"], report.SessionsNeedingCompensation.Select(s => s.PeriodSlot));
    }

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
            new FakeCompensationService(), new FakeTagNoteService(), Admin(),
            options: new DailyReportOptions(DedupeSessions: false));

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
            new FakeCompensationService(), new FakeTagNoteService(), Admin(),
            compensationOptions: new CompensationOptions(HonorAbsencePeriod: false))
            .BuildAsync(Monday);
        DailyReportDto fixedMode = await CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin())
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
            new FakeCompensationService(), new FakeTagNoteService(), Admin(),
            options: new DailyReportOptions(DedupeSessions: false))
            .BuildAsync(Monday);
        DailyReportDto deduped = await CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin())
            .BuildAsync(Monday);

        Assert.Equal(2, legacy.SessionsNeedingCompensation.Count);
        Assert.Equal(2d, legacy.LostHours);
        Assert.Single(deduped.SessionsNeedingCompensation);
        Assert.Equal(1d, deduped.LostHours);
    }

    [Fact]
    public async Task MorningAndAfternoonHalfDayAbsencesProduceAllSessionsWithoutDroppingPeriod()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence(period: AbsencePeriod.Morning));
        attendance.Absences.Add(Absence(period: AbsencePeriod.Afternoon));

        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] =
        [
            Lesson("1AS", "h1", 1, period: DayPeriod.Morning),
            Lesson("1AS", "h2", 2, period: DayPeriod.Morning),
            Lesson("2AS", "h5", 5, period: DayPeriod.Afternoon),
            Lesson("2AS", "h6", 6, period: DayPeriod.Afternoon),
        ];

        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal(1, report.AbsentTeachers);
        Assert.Equal(4, report.SessionsNeedingCompensation.Count);
        Assert.Equal(4d, report.LostHours);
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
        Assert.Empty(seed.SeedCalculatedCalls);
        Assert.Equal(DailyReportPersistenceStatus.Skipped, report.CompensationPersistence?.Status);
        Assert.Equal(DailyReportService.AdministrativeSkipCode, report.CompensationPersistence?.Code);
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

        // Seeding used the exact calculated candidates (not a recompute), in the captured scope.
        (string seededYear, IReadOnlyList<CompensationSession> seededRows) = Assert.Single(seed.SeedCalculatedCalls);
        Assert.Equal(Year, seededYear);
        CompensationSession seeded = Assert.Single(seededRows);
        Assert.Equal(Monday, seeded.AbsenceDate);
        Assert.Equal(1, seeded.TeacherId);
        Assert.Equal("أحمد العلمي", seeded.TeacherName);
        Assert.Equal("1AS", seeded.Section);
        Assert.Equal("h1", seeded.PeriodSlot);
        Assert.Equal("رياضيات", seeded.Subject);
        Assert.Equal(Year, seeded.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, seeded.CycleCode);

        Assert.Equal(DailyReportPersistenceStatus.Seeded, report.CompensationPersistence?.Status);
        Assert.Equal(1, report.CompensationPersistence?.Inserted);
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
        Assert.Empty(seed.SeedCalculatedCalls);
        Assert.Equal(DailyReportPersistenceStatus.Skipped, report.CompensationPersistence?.Status);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, report.CompensationPersistence?.Code);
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
            new FakeSchoolYear(), null, null, callback, clock: new FixedClock());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.NotNull(report);
        Assert.NotNull(recordedEx);
        Assert.Equal("boom", recordedEx.Message);
        Assert.Equal(Monday, recordedDate);
        Assert.Equal(1, recordedCount);
        // A genuine seed failure is exposed as failed; the report still renders.
        Assert.Equal(DailyReportPersistenceStatus.Failed, report.CompensationPersistence?.Status);
        Assert.Equal("boom", report.CompensationPersistence?.Error);
        Assert.Single(report.SessionsNeedingCompensation);
        Assert.False(report.SessionsNeedingCompensation[0].Persisted);
    }

    [Fact]
    public async Task HistoricalSessionYearSkipsSeedingWithGuardRefusalCode()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1)];
        FakeCompensationService seed = new();
        // Clock inside 2026/2027 makes the report year 2025/2026 a non-current (historical) year.
        TimeProvider futureClock = new FutureClock();

        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            seed, new FakeTagNoteService(), Admin(), clock: futureClock);

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Empty(seed.SeedCalculatedCalls);
        Assert.Equal(DailyReportPersistenceStatus.Skipped, report.CompensationPersistence?.Status);
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, report.CompensationPersistence?.Code);
        Assert.Single(report.SessionsNeedingCompensation);
    }

    [Fact]
    public async Task ClosedYearSkipsSeedingWithYearClosedCode()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1)];
        FakeCompensationService seed = new();
        var guard = new AcademicWriteGuard(Admin(), new ClosedYearSnapshot());

        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            seed, new FakeTagNoteService(), Admin(), guard: guard);

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Empty(seed.SeedCalculatedCalls);
        Assert.Equal(DailyReportPersistenceStatus.Skipped, report.CompensationPersistence?.Status);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, report.CompensationPersistence?.Code);
        Assert.Single(report.SessionsNeedingCompensation);
    }

    [Fact]
    public async Task SeedCancellationPropagatesOutOfBuildAsync()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1)];
        FakeCompensationService seed = new() { SeedThrows = new OperationCanceledException() };

        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            seed, new FakeTagNoteService(), Admin());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.BuildAsync(Monday));
    }

    [Fact]
    public async Task WritableReportWithNoCandidatesReportsSeededWithoutCallingTheSeedPort()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Lates.Add(Absence(type: AttendanceType.Late)); // lates never seed
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1)];
        FakeCompensationService seed = new();

        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            seed, new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Empty(seed.SeedCalculatedCalls);
        Assert.Equal(DailyReportPersistenceStatus.Seeded, report.CompensationPersistence?.Status);
        Assert.Equal(0, report.CompensationPersistence?.Inserted);
        Assert.Empty(report.SessionsNeedingCompensation);
    }

    private sealed class FutureClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc), TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ClosedYearSnapshot : Pencil2.Application.Calendar.ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, Year, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(CycleCodes.Collegial, "الثانوي الإعدادي")]
    [InlineData(CycleCodes.Qualifiant, "الثانوي التأهيلي")]
    [InlineData("secondary_qualifying", "الثانوي التأهيلي")]
    [InlineData(CycleCodes.Primary, "الابتدائي")]
    [InlineData("custom_code", "custom_code")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void FormatCycleLabelTranslatesCycleCodes(string? cycleCode, string expected)
    {
        Assert.Equal(expected, DailyReportService.FormatCycleLabel(cycleCode));
    }

    [Fact]
    public async Task CompensatedTodayListsSessionsCompensatedOnDayIncludingEarlierAbsenceDates()
    {
        DateOnly earlierDate = Monday.AddDays(-7);
        FakeAttendanceRepository attendance = new();
        FakeTimetable timetable = new();
        FakeCompensationRepository compensation = new();
        compensation.Rows.AddRange(
        [
            // Session 1: Earlier absence date, compensated today on Monday
            new CompensationSession
            {
                Id = 1,
                AbsenceDate = earlierDate,
                Compensated = true,
                CompensatedDate = Monday,
                TeacherId = 10,
                TeacherName = "سعاد بناني",
                Section = "2AS",
                PeriodSlot = "h3",
                PeriodTime = "10:30-11:30",
                Subject = "علوم",
                SchoolYear = Year,
            },
            // Session 2: Same-day absence date, compensated today on Monday
            new CompensationSession
            {
                Id = 2,
                AbsenceDate = Monday,
                Compensated = true,
                CompensatedDate = Monday,
                TeacherId = 1,
                TeacherName = "أحمد العلمي",
                Section = "1AS",
                PeriodSlot = "h1",
                PeriodTime = "08:30-09:30",
                Subject = "رياضيات",
                SchoolYear = Year,
            },
            // Session 3: Earlier absence date, compensated on another date (not today)
            new CompensationSession
            {
                Id = 3,
                AbsenceDate = earlierDate,
                Compensated = true,
                CompensatedDate = Monday.AddDays(-1),
                TeacherName = "أستاذ آخر",
                Section = "3AS",
                PeriodSlot = "h4",
                PeriodTime = "11:30-12:30",
                Subject = "عربية",
                SchoolYear = Year,
            },
            // Session 4: Same-day absence date, but not compensated
            new CompensationSession
            {
                Id = 4,
                AbsenceDate = Monday,
                Compensated = false,
                CompensatedDate = null,
                TeacherName = "أحمد العلمي",
                Section = "1AS",
                PeriodSlot = "h2",
                PeriodTime = "09:30-10:30",
                Subject = "رياضيات",
                SchoolYear = Year,
            },
        ]);

        DailyReportService service = CreateService(
            attendance, timetable, compensation, new FakeCompensationService(),
            new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.NotNull(report.CompensatedToday);
        var compensatedToday = report.CompensatedToday!;
        Assert.Equal(2, compensatedToday.Count);
        Assert.Equal(["h1", "h3"], compensatedToday.Select(r => r.PeriodSlot).ToList());
        DailyReportCompensatedSessionRow row1 = compensatedToday[0];
        Assert.Equal(Monday, row1.AbsenceDate);
        Assert.Equal("أحمد العلمي", row1.TeacherName);
        Assert.Equal("1AS", row1.Section);
        Assert.Equal("08:30-09:30", row1.PeriodTime);
        Assert.Equal("رياضيات", row1.Subject);

        DailyReportCompensatedSessionRow row2 = compensatedToday[1];
        Assert.Equal(earlierDate, row2.AbsenceDate);
        Assert.Equal("سعاد بناني", row2.TeacherName);
        Assert.Equal("2AS", row2.Section);
        Assert.Equal("10:30-11:30", row2.PeriodTime);
        Assert.Equal("علوم", row2.Subject);
    }

    [Fact]
    public async Task StudentDailyAbsencesAndUnheldSlotsAreAggregatedAccurately()
    {
        FakeAttendanceRepository attendance = new();
        // Add a teacher absence impacting section 3AS-1 so it is in candidateSections
        attendance.Absences.Add(Absence(teacherId: 1, name: "أحمد العلمي"));
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("3AS-1", "h1", 1)];

        FakeCompensationRepository compensation = new();
        FakeCompensationService compensationService = new();
        FakeTagNoteService tags = new();

        FakeStudentRepository students = new();
        students.Students.AddRange(
        [
            new Student { Id = 1, Code = "ST01", FullName = "زينب المنصوري", Section = "1AS-1", SchoolYear = Year, CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
            new Student { Id = 2, Code = "ST02", FullName = "أنس الإدريسي", Section = "1AS-1", SchoolYear = Year, CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
            new Student { Id = 3, Code = "ST03", FullName = "مريم العلمي", Section = "2AS-1", SchoolYear = Year, CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
            new Student { Id = 4, Code = "ST04", FullName = "يوسف التازي", Section = "2AS-1", SchoolYear = Year, CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
        ]);

        FakeStudentAbsenceRepository studentAbsences = new();
        studentAbsences.DayRows.AddRange(
        [
            // ST01: full day unjustified (Hours = 0 => 4h)
            new AbsenceDay
            {
                StudentCode = "ST01",
                AbsenceDate = Monday,
                IsFullDay = true,
                Hours = 0,
                AbsenceType = AbsenceType.Unjustified,
                SchoolYear = Year,
            },
            // ST02: partial day justified (2h)
            new AbsenceDay
            {
                StudentCode = "ST02",
                AbsenceDate = Monday,
                IsFullDay = false,
                Hours = 2,
                AbsenceType = AbsenceType.Justified,
                SchoolYear = Year,
            },
            // ST03: full day justified (4h)
            new AbsenceDay
            {
                StudentCode = "ST03",
                AbsenceDate = Monday,
                IsFullDay = true,
                Hours = 4,
                AbsenceType = AbsenceType.Justified,
                SchoolYear = Year,
            },
            // ST04: partial day unjustified (1.5h)
            new AbsenceDay
            {
                StudentCode = "ST04",
                AbsenceDate = Monday,
                IsFullDay = false,
                Hours = 1.5,
                AbsenceType = AbsenceType.Unjustified,
                SchoolYear = Year,
            },
            // ST05: ignored because Hours <= 0 and not full day
            new AbsenceDay
            {
                StudentCode = "ST05",
                AbsenceDate = Monday,
                IsFullDay = false,
                Hours = 0,
                AbsenceType = AbsenceType.Unjustified,
                SchoolYear = Year,
            },
            // ST01 on a different date (ignored)
            new AbsenceDay
            {
                StudentCode = "ST01",
                AbsenceDate = Monday.AddDays(1),
                IsFullDay = true,
                Hours = 4,
                AbsenceType = AbsenceType.Unjustified,
                SchoolYear = Year,
            },
        ]);

        studentAbsences.Statuses.AddRange(
        [
            new ClassSessionStatus { Section = "1AS-1", SessionDate = Monday, Slot = "8-9", Status = ClassSessionStatus.NotHeld },
            new ClassSessionStatus { Section = "1AS-1", SessionDate = Monday, Slot = "9-10", Status = ClassSessionStatus.NotHeld },
            new ClassSessionStatus { Section = "1AS-1", SessionDate = Monday, Slot = "10-11", Status = ClassSessionStatus.NoAbsence },
            new ClassSessionStatus { Section = "2AS-1", SessionDate = Monday, Slot = "14-15", Status = ClassSessionStatus.NotHeld },
            new ClassSessionStatus { Section = "3AS-1", SessionDate = Monday, Slot = "10-11", Status = ClassSessionStatus.NotHeld },
        ]);

        DailyReportService service = CreateService(
            attendance, timetable, compensation, compensationService, tags, Admin(),
            studentAbsences: studentAbsences, students: students);

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal(4, report.AbsentStudents);
        Assert.Equal(5.5, report.StudentUnjustifiedHours);
        Assert.Equal(6.0, report.StudentJustifiedHours);

        Assert.NotNull(report.StudentSections);
        var sections = report.StudentSections!;
        Assert.Equal(3, sections.Count);

        // First section: 1AS-1 (2 absent students, total hours = 6.0)
        DailyReportStudentSectionRow sec1 = sections[0];
        Assert.Equal("1AS-1", sec1.Section);
        Assert.Equal(2, sec1.AbsentStudents);
        Assert.Equal(4.0, sec1.UnjustifiedHours);
        Assert.Equal(2.0, sec1.JustifiedHours);
        Assert.Equal(["زينب المنصوري"], sec1.FullDayStudents);
        Assert.Equal(["8-9", "9-10"], sec1.UnheldSlots);

        // Second section: 2AS-1 (2 absent students, total hours = 5.5)
        DailyReportStudentSectionRow sec2 = sections[1];
        Assert.Equal("2AS-1", sec2.Section);
        Assert.Equal(2, sec2.AbsentStudents);
        Assert.Equal(1.5, sec2.UnjustifiedHours);
        Assert.Equal(4.0, sec2.JustifiedHours);
        Assert.Equal(["مريم العلمي"], sec2.FullDayStudents);
        Assert.Equal(["14-15"], sec2.UnheldSlots);

        // Third section: 3AS-1 (0 absent students, from impacted teacher sections with unheld slot)
        DailyReportStudentSectionRow sec3 = sections[2];
        Assert.Equal("3AS-1", sec3.Section);
        Assert.Equal(0, sec3.AbsentStudents);
        Assert.Equal(0.0, sec3.UnjustifiedHours);
        Assert.Equal(0.0, sec3.JustifiedHours);
        Assert.Empty(sec3.FullDayStudents);
        Assert.Equal(["10-11"], sec3.UnheldSlots);
    }

    [Fact]
    public async Task IdOnlyAbsenceWithResolvableSameYearTeacherRetainsRowLessonsAndLostHours()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence(teacherId: 10, name: "", subject: "رياضيات"));
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["10"] =
        [
            Lesson("1AS", "h1", 1),
            Lesson("1AS", "h2", 2),
        ];
        FakeTeacherRepository teachers = new();
        teachers.Teachers.Add(new Teacher
        {
            Id = 10,
            FullName = "يوسف المنصوري",
            SchoolYear = Year,
        });

        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin(),
            teachers: teachers);

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal(1, report.AbsentTeachers);
        Assert.Equal(2d, report.LostHours);
        DailyReportAbsenceRow absence = Assert.Single(report.Absences);
        Assert.Equal(10, absence.TeacherId);
        Assert.Equal("يوسف المنصوري", absence.TeacherName);
        Assert.Equal("رياضيات", absence.Subject);
        Assert.Equal(2, report.SessionsNeedingCompensation.Count);
        Assert.All(report.SessionsNeedingCompensation, s => Assert.Equal("يوسف المنصوري", s.TeacherName));
        DailyReportSectionHours sectionHours = Assert.Single(report.HoursBySection);
        Assert.Equal("1AS", sectionHours.Section);
        Assert.Equal("يوسف المنصوري", Assert.Single(sectionHours.AbsentTeachers));
    }

    [Fact]
    public async Task FirstGroupNameBlankButLaterNamePresentDoesNotDisappear()
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence(teacherId: 5, name: "", period: AbsencePeriod.Morning));
        attendance.Absences.Add(Absence(teacherId: 5, name: "فاطمة الزهراء", period: AbsencePeriod.Afternoon));
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["5"] =
        [
            Lesson("2AS", "h1", 1, period: DayPeriod.Morning),
            Lesson("2AS", "h5", 5, period: DayPeriod.Afternoon),
        ];

        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin());

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal(1, report.AbsentTeachers);
        Assert.Equal(2d, report.LostHours);
        DailyReportAbsenceRow absence = Assert.Single(report.Absences);
        Assert.Equal(5, absence.TeacherId);
        Assert.Equal("فاطمة الزهراء", absence.TeacherName);
        Assert.Equal(2, report.SessionsNeedingCompensation.Count);
        Assert.All(report.SessionsNeedingCompensation, s => Assert.Equal("فاطمة الزهراء", s.TeacherName));
    }

    [Theory]
    [InlineData("mismatched_year")]
    [InlineData("unknown_id")]
    [InlineData("null_teachers_repo")]
    public async Task UnknownOrMismatchedYearTeacherIsNotSubstitutedAndAbsenceRemains(string scenario)
    {
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence(teacherId: 99, name: "", subject: "فيزياء"));
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["99"] = [Lesson("3AS", "h1", 1)];

        FakeTeacherRepository? teachers = null;
        if (scenario == "mismatched_year")
        {
            teachers = new FakeTeacherRepository();
            teachers.Teachers.Add(new Teacher
            {
                Id = 99,
                FullName = "أستاذ قديم من سنة أخرى",
                SchoolYear = "2024/2025", // Different year!
            });
        }
        else if (scenario == "unknown_id")
        {
            teachers = new FakeTeacherRepository(); // Empty repo: ID 99 not found
        }

        DailyReportService service = CreateService(
            attendance, timetable, new FakeCompensationRepository(),
            new FakeCompensationService(), new FakeTagNoteService(), Admin(),
            teachers: teachers);

        DailyReportDto report = await service.BuildAsync(Monday);

        Assert.Equal(1, report.AbsentTeachers);
        Assert.Equal(1d, report.LostHours);
        DailyReportAbsenceRow absence = Assert.Single(report.Absences);
        Assert.Equal(99, absence.TeacherId);
        Assert.Equal(DailyReportService.MissingTeacherNameLabel, absence.TeacherName);
        Assert.NotEqual("أستاذ قديم من سنة أخرى", absence.TeacherName);
        DailyReportSessionRow session = Assert.Single(report.SessionsNeedingCompensation);
        Assert.Equal(DailyReportService.MissingTeacherNameLabel, session.TeacherName);
        Assert.Equal("3AS", session.Section);
    }

    [Fact]
    public async Task CompensationReportReusesTheDayReadAndKeepsEarlierCompletions()
    {
        DateOnly earlier = Monday.AddDays(-7);
        FakeCompensationRepository compensation = new();
        compensation.Rows.Add(Session(2, Monday, Monday, compensated: true, slot: "h1", section: "1AS"));
        compensation.Rows.Add(Session(4, Monday, null, compensated: false, slot: "h2", section: "1AS"));
        compensation.CompletedRows =
        [
            Session(2, Monday, Monday, compensated: true, slot: "h1", section: "1AS"),
            Session(1, earlier, Monday, compensated: true, slot: "h3", section: "2AS", teacher: "سعاد بناني"),
            Session(5, Monday, null, compensated: true, slot: "h4", section: "3AS", teacher: "أستاذ بلا تاريخ"),
        ];

        DailyReportDto report = await CreateService(
            new FakeAttendanceRepository(), new FakeTimetable(), compensation,
            new FakeCompensationService(), new FakeTagNoteService(), Admin())
            .BuildAsync(Monday);

        Assert.Equal(1, compensation.QueryCalls);
        Assert.Equal(1, compensation.CompletedCalls);
        Assert.Equal(0, compensation.YearListCalls);
        Assert.Equal(1, report.CompensatedDone);
        Assert.Equal(2, report.CompensatedTotal);
        Assert.NotNull(report.CompensatedToday);
        IReadOnlyList<DailyReportCompensatedSessionRow> compensatedToday = report.CompensatedToday;
        Assert.Equal(["h1", "h3", "h4"], compensatedToday.Select(row => row.PeriodSlot).ToList());
        Assert.Equal(earlier, compensatedToday[1].AbsenceDate);
        Assert.Equal(Monday, compensatedToday[2].AbsenceDate);
    }

    [Fact]
    public async Task CompensationReportKeepsCompletionListEmptyWhenTheCompletionReadReturnsNoRows()
    {
        FakeCompensationRepository compensation = new()
        {
            CompletedRows = [],
        };
        compensation.Rows.Add(Session(2, Monday, Monday, compensated: true, slot: "h1", section: "1AS"));

        DailyReportDto report = await CreateService(
            new FakeAttendanceRepository(), new FakeTimetable(), compensation,
            new FakeCompensationService(), new FakeTagNoteService(), Admin())
            .BuildAsync(Monday);

        Assert.Equal(1, compensation.QueryCalls);
        Assert.Equal(1, compensation.CompletedCalls);
        Assert.Equal(0, compensation.YearListCalls);
        Assert.NotNull(report.CompensatedToday);
        Assert.Empty(report.CompensatedToday);
        Assert.Equal(1, report.CompensatedDone);
        Assert.Equal(1, report.CompensatedTotal);
    }

    [Fact]
    public async Task NoCandidatesStillReadsCompensationOnce()
    {
        FakeCompensationRepository compensation = new();
        compensation.Rows.Add(Session(
            1, Monday.AddDays(-2), Monday, compensated: true, slot: "h3", section: "2AS"));
        FakeCompensationService seed = new();

        DailyReportDto report = await CreateService(
            new FakeAttendanceRepository(), new FakeTimetable(), compensation,
            seed, new FakeTagNoteService(), Admin())
            .BuildAsync(Monday);

        Assert.Empty(seed.SeedCalculatedCalls);
        Assert.Equal(DailyReportPersistenceStatus.Seeded, report.CompensationPersistence?.Status);
        Assert.Equal(0, report.CompensationPersistence?.Inserted);
        Assert.Equal(1, compensation.QueryCalls);
        Assert.Equal(1, compensation.CompletedCalls);
        Assert.Equal(0, compensation.YearListCalls);
        Assert.Equal(0, report.CompensatedDone);
        Assert.Equal(0, report.CompensatedTotal);
        Assert.NotNull(report.CompensatedToday);
        DailyReportCompensatedSessionRow row = Assert.Single(report.CompensatedToday);
        Assert.Equal(Monday.AddDays(-2), row.AbsenceDate);
    }

    [Fact]
    public async Task AdministrativeReportSkipsCompensationReads()
    {
        FakeCompensationRepository compensation = new();
        compensation.Rows.Add(Session(1, Monday, Monday, compensated: true, slot: "h1", section: "1AS"));
        FakeAttendanceRepository attendance = new();
        attendance.Absences.Add(Absence());
        FakeTimetable timetable = new();
        timetable.LessonsByTeacher["1"] = [Lesson("1AS", "h1", 1)];

        DailyReportDto report = await CreateService(
            attendance, timetable, compensation, new FakeCompensationService(),
            new FakeTagNoteService(), Admin())
            .BuildAsync(Monday, administrative: true);

        Assert.Equal(0, compensation.QueryCalls);
        Assert.Equal(0, compensation.CompletedCalls);
        Assert.Equal(0, compensation.YearListCalls);
        Assert.Equal(0, report.CompensatedDone);
        Assert.Equal(0, report.CompensatedTotal);
        Assert.NotNull(report.CompensatedToday);
        Assert.Empty(report.CompensatedToday);
        Assert.False(report.SessionsNeedingCompensation[0].Persisted);
    }

    private static CompensationSession Session(
        int id,
        DateOnly absenceDate,
        DateOnly? compensatedDate,
        bool compensated,
        string slot,
        string section,
        string teacher = "أحمد العلمي") =>
        new()
        {
            Id = id,
            AbsenceDate = absenceDate,
            Compensated = compensated,
            CompensatedDate = compensatedDate,
            TeacherId = 1,
            TeacherName = teacher,
            Section = section,
            PeriodSlot = slot,
            PeriodTime = "08:30-09:30",
            Subject = "رياضيات",
            SchoolYear = Year,
        };
}
