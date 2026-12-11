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

public sealed class StaffAttendanceServiceClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";

    private static readonly DateOnly Monday = new(2026, 10, 5);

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

    private sealed class FakeTimetableReader : IStaffTimetableReader
    {
        public bool HasData { get; set; } = true;

        public Task<bool> HasTimetableDataAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(HasData);

        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StaffLesson>>([]);
    }

    private sealed class FakeAttendanceRepository : IStaffAttendanceRepository
    {
        public List<StaffAttendanceRecord> Records { get; } = [];
        public List<StaffAttendanceRecord> Updated { get; } = [];
        public int SaveCalls { get; private set; }

        public void Seed(StaffAttendanceRecord record) => Records.Add(record);

        public Task<StaffAttendanceBatchOutcome> SaveBatchAsync(
            IReadOnlyList<StaffAttendanceRecord> records, CancellationToken ct = default)
        {
            SaveCalls++;
            var savedDates = new List<DateOnly>(records.Count);
            foreach (StaffAttendanceRecord record in records)
            {
                Records.Add(record);
                savedDates.Add(record.AttendanceDate);
            }

            return Task.FromResult(new StaffAttendanceBatchOutcome(records.Count, savedDates, []));
        }

        public Task<StaffAttendanceRecord?> FindByIdAsync(int id, CancellationToken ct = default)
        {
            StaffAttendanceRecord? record = Records.FirstOrDefault(r => r.Id == id && !r.DeletedAt.HasValue);
            return Task.FromResult(record);
        }

        public Task UpdateAsync(StaffAttendanceRecord record, CancellationToken ct = default)
        {
            Updated.Add(record);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<StaffAttendanceRecord>> QueryAsync(
            StaffAttendanceEntryFilter filter, CancellationToken ct = default)
        {
            IEnumerable<StaffAttendanceRecord> query = Records
                .Where(r => r.SchoolYear == filter.SchoolYear && !r.DeletedAt.HasValue);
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

        public Task<int> CountAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<StaffAttendanceMonthStats> GetStatsAsync(
            string schoolYear, DateOnly today, CancellationToken ct = default) =>
            throw new NotImplementedException();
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
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) =>
        [
            new Teacher
            {
                Id = 7,
                SchoolYear = schoolYear,
                FullName = "الحسني",
                Active = true,
            },
        ];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private static (StaffAttendanceService Service, FakeAttendanceRepository Repo) CreateService(
        string activeYear,
        FakeAttendanceRepository? repo = null,
        FakeTimetableReader? reader = null)
    {
        var attendance = repo ?? new FakeAttendanceRepository();
        var actor = new StubActorProvider(Writer);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new StaffAttendanceService(
            attendance,
            reader ?? new FakeTimetableReader(),
            new FakeTeacherRepository(),
            actor,
            new FixedSchoolYearProvider(activeYear),
            guard: guard);
        return (service, attendance);
    }

    private static StaffAttendanceSaveRequest Absence(DateOnly from, DateOnly? to = null, int? id = null, bool acknowledgeNoTimetable = false) =>
        new(id, 7, "الحسني", "رياضيات", AttendanceType.Absence, AbsencePeriod.Morning, from, to, "رخصة", null, null, null, acknowledgeNoTimetable);

    [Fact]
    public async Task SaveAsyncRefusesClosedYear()
    {
        var repo = new FakeAttendanceRepository();
        var (service, _) = CreateService(ClosedYear, repo);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveAsync(Absence(Monday, Monday)));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Equal(0, repo.SaveCalls);
        Assert.Empty(repo.Records);
    }

    [Fact]
    public async Task SaveAsyncAcceptsActiveYear()
    {
        var repo = new FakeAttendanceRepository();
        var reader = new FakeTimetableReader { HasData = false };
        var (service, _) = CreateService(ActiveYear, repo, reader);

        StaffAttendanceSaveOutcome outcome = await service.SaveAsync(Absence(Monday, Monday, acknowledgeNoTimetable: true));

        Assert.Equal(1, outcome.Saved);
        StaffAttendanceRecord record = Assert.Single(repo.Records);
        Assert.Equal(ActiveYear, record.SchoolYear);
    }

    [Fact]
    public async Task UpdateAsyncRefusesClosedYear()
    {
        var repo = new FakeAttendanceRepository();
        var (service, _) = CreateService(ClosedYear, repo);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateAsync(Absence(Monday, Monday, id: 5)));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Updated);
    }

    [Fact]
    public async Task UpdateAsyncAcceptsActiveYear()
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 5,
            SchoolYear = ActiveYear,
            TeacherId = 7,
            TeacherName = "الحسني",
            AttendanceDate = Monday,
            Type = AttendanceType.Absence,
            AbsencePeriod = AbsencePeriod.Morning,
        });
        var (service, _) = CreateService(ActiveYear, repo, new FakeTimetableReader { HasData = false });

        await service.UpdateAsync(Absence(Monday, Monday, id: 5) with { AcknowledgeNoTimetable = true });

        StaffAttendanceRecord record = Assert.Single(repo.Updated);
        Assert.Equal(5, record.Id);
        Assert.Equal(ActiveYear, record.SchoolYear);
    }

    [Fact]
    public async Task QueryAsyncStillWorksOnClosedYear()
    {
        var repo = new FakeAttendanceRepository();
        repo.Seed(new StaffAttendanceRecord
        {
            Id = 1,
            TeacherId = 7,
            TeacherName = "الحسني",
            AttendanceDate = Monday,
            Type = AttendanceType.Absence,
            AbsencePeriod = AbsencePeriod.Morning,
            SchoolYear = ClosedYear,
        });
        var (service, _) = CreateService(ClosedYear, repo);

        StaffAttendancePage page = await service.QueryAsync(
            new StaffAttendanceEntryFilter(ClosedYear, Monday, Monday, AttendanceType.Absence));

        Assert.Equal(1, page.Total);
        StaffAttendanceRow row = Assert.Single(page.Rows);
        Assert.Equal(ClosedYear, row.Record.SchoolYear);
    }
}
