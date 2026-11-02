using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

public sealed class StaffRecordsServiceClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = CycleCodes.Collegial;

    private static readonly ActorContext Admin =
        new(1, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Admin });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeSchoolYearProvider(string? activeYear) : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(activeYear);
    }

    private sealed class FakeStaffRecordsRepository : IStaffRecordsRepository
    {
        public List<TeacherAbsence> Added { get; } = [];
        public List<int> Deleted { get; } = [];
        public Dictionary<int, TeacherAbsence> Absences { get; } = [];

        public IReadOnlyList<TeacherAbsence> ListAbsences(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Absences.Values.Where(a => a.TeacherId == teacherId && string.Equals(a.SchoolYear, schoolYear, StringComparison.Ordinal)).ToList();

        public void AddAbsence(TeacherAbsence absence, CancellationToken ct = default)
        {
            absence.Id = Absences.Count + 1;
            Absences[absence.Id] = absence;
            Added.Add(absence);
        }

        public void DeleteAbsence(int id, CancellationToken ct = default)
        {
            Absences.Remove(id);
            Deleted.Add(id);
        }
    }

    private static (StaffRecordsService Service, FakeStaffRecordsRepository Repo) CreateService(
        string? activeContextYear = null)
    {
        var repo = new FakeStaffRecordsRepository();
        var actor = new StubActorProvider(Admin);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var schoolYears = activeContextYear is not null ? new FakeSchoolYearProvider(activeContextYear) : null;
        var service = new StaffRecordsService(repo, actor, guard, schoolYears);
        return (service, repo);
    }

    private static TeacherAbsence MakeAbsence(string year, int teacherId = 1, double hours = 2.0) =>
        new()
        {
            TeacherId = teacherId,
            SchoolYear = year,
            Date = new DateOnly(2026, 10, 1),
            Hours = hours,
            Reason = "غياب مبرر",
        };

    [Fact]
    public void AddAbsenceRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        BusinessRuleException ex = Assert.Throws<BusinessRuleException>(() =>
            service.AddAbsence(MakeAbsence(ClosedYear)));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Added);

        string? error = service.AddAbsence(MakeAbsence(ActiveYear));
        Assert.Null(error);
        Assert.Single(repo.Added);
        Assert.Equal(ActiveYear, repo.Added[0].SchoolYear);
    }

    [Fact]
    public async Task DeleteAbsenceRefusesClosedYearWhenYearProvided()
    {
        var (service, repo) = CreateService();

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.DeleteAbsenceAsync(1, ClosedYear));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Deleted);

        await service.DeleteAbsenceAsync(1, ActiveYear);
        Assert.Single(repo.Deleted);
        Assert.Equal(1, repo.Deleted[0]);
    }

    [Fact]
    public async Task DeleteAbsenceRefusesClosedYearFromActiveContext()
    {
        var (closedService, closedRepo) = CreateService(activeContextYear: ClosedYear);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            closedService.DeleteAbsenceAsync(1));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(closedRepo.Deleted);

        var (activeService, activeRepo) = CreateService(activeContextYear: ActiveYear);
        await activeService.DeleteAbsenceAsync(2);
        Assert.Single(activeRepo.Deleted);
        Assert.Equal(2, activeRepo.Deleted[0]);
    }

    [Fact]
    public async Task DeleteAbsenceAsyncAwaitsSchoolYearProviderWhenYearOmitted()
    {
        var (service, repo) = CreateService(activeContextYear: ActiveYear);

        await service.DeleteAbsenceAsync(5);

        Assert.Single(repo.Deleted);
        Assert.Equal(5, repo.Deleted[0]);
    }

    [Fact]
    public void ListAbsencesStillWorksOnClosedYear()
    {
        var (service, repo) = CreateService();

        repo.Absences[1] = MakeAbsence(ClosedYear, teacherId: 10);

        IReadOnlyList<TeacherAbsence> list = service.ListAbsences(10, ClosedYear);
        Assert.Single(list);
        Assert.Equal(ClosedYear, list[0].SchoolYear);
    }
}
