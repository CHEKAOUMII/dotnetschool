using Pencil2.App.Navigation;
using Pencil2.App.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Staff;

/// <summary>H2: staff-daily-report loads attendance for the active year on activation.</summary>
public sealed class StaffViewModelActivationTests
{
    private sealed class FakeYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2025/2026";
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([ActiveYear!]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStaffRecordsRepository : IStaffRecordsRepository
    {
        public List<StaffAttendanceDay> Attendance { get; } = [];

        public IReadOnlyList<StaffAttendanceDay> ListAttendance(
            string schoolYear, DateOnly day, CancellationToken ct = default) =>
            Attendance.Where(a => a.SchoolYear == schoolYear && a.Date == day).ToList();

        public IReadOnlyList<TeacherAbsence> ListAbsences(int teacherId, string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void AddAbsence(TeacherAbsence absence, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void DeleteAbsence(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void UpsertAttendance(StaffAttendanceDay day, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public IReadOnlyList<CompensationEntry> ListCompensation(int teacherId, string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void AddCompensation(CompensationEntry entry, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void SetCompensationStatus(int id, string status, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public IReadOnlyList<TeacherPerformance> ListPerformance(int teacherId, string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void UpsertPerformance(TeacherPerformance performance, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeSmallDomainRepository : ISmallDomainRepository
    {
        public IReadOnlyList<Inspector> ListInspectors(string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void UpsertInspector(Inspector inspector, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void DeleteInspector(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public IReadOnlyList<SchoolEvent> ListEvents(string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void UpsertEvent(SchoolEvent schoolEvent, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void DeleteEvent(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public IReadOnlyList<SystemTag> ListTags(CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void UpsertTag(SystemTag tag, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void DeleteTag(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public IReadOnlyList<Notification> ListNotifications(bool unreadOnly, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void AddNotification(Notification notification, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public void MarkRead(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    [Fact]
    public async Task ActivationSeedsYearAndLoadsAttendance()
    {
        FakeStaffRecordsRepository repo = new();
        DateOnly today = DateOnly.FromDateTime(DateTime.Today);
        repo.Attendance.Add(new StaffAttendanceDay
        {
            TeacherId = 1,
            SchoolYear = "2025/2026",
            Date = today,
            Status = "present",
        });
        StaffViewModel vm = new(
            new StaffRecordsService(repo),
            new SmallDomainService(new FakeSmallDomainRepository()),
            new FakeSmallDomainRepository(),
            repo,
            new FakeYearProvider());

        await vm.ActivateAsync();

        Assert.Equal("2025/2026", vm.SchoolYear);
        Assert.Single(vm.Attendance);
        Assert.Null(vm.StatusMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ActivationWithoutActiveYearShowsClearMessage()
    {
        FakeStaffRecordsRepository repo = new();
        FakeYearProvider years = new() { ActiveYear = null };
        StaffViewModel vm = new(
            new StaffRecordsService(repo),
            new SmallDomainService(new FakeSmallDomainRepository()),
            new FakeSmallDomainRepository(),
            repo,
            years);

        await vm.ActivateAsync();

        Assert.Empty(vm.Attendance);
        Assert.Equal("السنة الدراسية غير محددة", vm.StatusMessage);
    }
}
