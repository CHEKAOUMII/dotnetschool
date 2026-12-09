using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Application.Tests.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

public sealed class CompensationServiceClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";

    private static readonly DateOnly Monday = new(2026, 10, 5);
    private static readonly DateOnly Wednesday = new(2026, 10, 7);
    private static readonly DateOnly Thursday = new(2026, 10, 8);

    private static readonly ActorContext Writer =
        new(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Principal });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FixedSchoolYearProvider(string year) : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(year);
    }

    private sealed class FakeAttendanceRepository : IStaffAttendanceRepository
    {
        public List<StaffAttendanceRecord> Rows { get; } = [];

        public void Seed(StaffAttendanceRecord record) => Rows.Add(record);

        public Task<IReadOnlyList<StaffAttendanceRecord>> QueryAsync(
            StaffAttendanceEntryFilter filter, CancellationToken ct = default)
        {
            IEnumerable<StaffAttendanceRecord> query = Rows.Where(r => r.SchoolYear == filter.SchoolYear);
            if (filter.From is { } from)
            {
                query = query.Where(r => r.AttendanceDate >= from);
            }

            if (filter.To is { } to)
            {
                query = query.Where(r => r.AttendanceDate <= to);
            }

            if (filter.Type is { } type)
            {
                query = query.Where(r => r.Type == type);
            }

            return Task.FromResult<IReadOnlyList<StaffAttendanceRecord>>(query.ToList());
        }

        public Task<StaffAttendanceRecord?> FindByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(Rows.FirstOrDefault(r => r.Id == id && !r.DeletedAt.HasValue));

        public Task<StaffAttendanceBatchOutcome> SaveBatchAsync(
            IReadOnlyList<StaffAttendanceRecord> records, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task UpdateAsync(StaffAttendanceRecord record, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task DeleteAsync(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<int> CountAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<StaffAttendanceMonthStats> GetStatsAsync(
            string schoolYear, DateOnly today, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeTimetableReader : IStaffTimetableReader
    {
        public Dictionary<string, IReadOnlyList<StaffLesson>> LessonsByKey { get; } = new();

        public Task<bool> HasTimetableDataAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode,
            CancellationToken ct = default)
        {
            string key = teacherId is > 0 ? $"id:{teacherId}" : $"name:{teacherName.Trim()}";
            return LessonsByKey.TryGetValue(key, out IReadOnlyList<StaffLesson>? lessons)
                ? Task.FromResult(lessons)
                : Task.FromResult<IReadOnlyList<StaffLesson>>([]);
        }
    }

    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) => [];

        public Teacher? Find(int id, CancellationToken ct = default) => null;

        public int Add(Teacher teacher, CancellationToken ct = default) => 1;

        public void Update(Teacher teacher, CancellationToken ct = default)
        {
        }

        public void SoftDelete(int id, CancellationToken ct = default)
        {
        }

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class FakeCompensationRepository : ICompensationRepository
    {
        public List<CompensationSession> Rows { get; } = [];
        public CompensationStats NextStats { get; set; } = new(0, 0, 0);
        public (string Year, DateOnly From, DateOnly To)? StatsCall { get; private set; }

        public Task<CompensationSeedOutcome> InsertIgnoreBatchAsync(
            IReadOnlyList<CompensationSession> rows, CancellationToken ct = default)
        {
            Rows.AddRange(rows);
            return Task.FromResult(new CompensationSeedOutcome(rows.Count, 0));
        }

        public Task<CompensationStats> GetStatsAsync(
            string schoolYear, DateOnly from, DateOnly through, CancellationToken ct = default)
        {
            StatsCall = (schoolYear, from, through);
            return Task.FromResult(NextStats);
        }

        public Task<IReadOnlyList<CompensationSession>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<CompensationSession>> QueryAsync(
            CompensationFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<int> CountFilteredAsync(CompensationFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SetDoneAsync(
            IReadOnlyList<int> ids, bool done, DateOnly today, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
            string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
            string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<string>> GetDistinctValuesAsync(
            string schoolYear, CompensationDistinctField field, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<CompensationSession>> GetSessionsForTeacherAndDateAsync(
            string schoolYear, int? teacherId, string teacherName, DateOnly targetDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CompensationSession>>([]);

        public Task ReconcileSessionsAsync(
            IReadOnlyList<int> toDeleteIds, IReadOnlyList<CompensationSession> toAdd, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static (CompensationService Service, FakeCompensationRepository Repo) CreateService(
        string activeYear,
        FakeAttendanceRepository? attendance = null,
        FakeTimetableReader? reader = null)
    {
        var repo = new FakeCompensationRepository();
        var actor = new StubActorProvider(Writer);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new CompensationService(
            repo,
            attendance ?? new FakeAttendanceRepository(),
            reader ?? new FakeTimetableReader(),
            new FakeTeacherRepository(),
            actor,
            new FixedSchoolYearProvider(activeYear),
            guard: guard);
        return (service, repo);
    }

    private static StaffAttendanceRecord Absence(DateOnly date, string year) =>
        new()
        {
            TeacherId = 5,
            TeacherName = "الحسني",
            Subject = "رياضيات",
            AttendanceDate = date,
            Type = AttendanceType.Absence,
            AbsencePeriod = AbsencePeriod.Morning,
            Reason = "رخصة",
            SchoolYear = year,
        };

    [Fact]
    public async Task SeedFromAttendanceAsyncRefusesClosedYear()
    {
        var attendance = new FakeAttendanceRepository();
        attendance.Seed(Absence(Wednesday, ClosedYear));
        var (service, repo) = CreateService(ClosedYear, attendance);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SeedFromAttendanceAsync(Monday, Thursday));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Rows);
    }

    [Fact]
    public async Task SeedFromAttendanceAsyncAcceptsActiveYear()
    {
        var attendance = new FakeAttendanceRepository();
        attendance.Seed(Absence(Wednesday, ActiveYear));
        var reader = new FakeTimetableReader();
        reader.LessonsByKey["id:5"] =
        [
            new StaffLesson(DayOfWeek.Wednesday, DayPeriod.Morning, "H1", 0, "TC-1:G1", "رياضيات", "tafwij:الحسني"),
            new StaffLesson(DayOfWeek.Wednesday, DayPeriod.Morning, "H2", 0, "TC-1:G2", "رياضيات", "tafwij:الحسني"),
        ];
        var (service, repo) = CreateService(ActiveYear, attendance, reader);

        CompensationSeedOutcome outcome = await service.SeedFromAttendanceAsync(Monday, Thursday);

        Assert.Equal(2, outcome.Inserted);
        Assert.Equal(2, repo.Rows.Count);
        Assert.All(repo.Rows, r => Assert.Equal(ActiveYear, r.SchoolYear));
    }

    [Fact]
    public async Task GetStatsAsyncStillWorksOnClosedYear()
    {
        var (service, repo) = CreateService(ClosedYear);
        repo.NextStats = new CompensationStats(4, 1, 3);

        CompensationStats stats = await service.GetStatsAsync(Monday, Thursday);

        Assert.Same(repo.NextStats, stats);
        Assert.Equal(ClosedYear, repo.StatsCall?.Year);
    }
}
