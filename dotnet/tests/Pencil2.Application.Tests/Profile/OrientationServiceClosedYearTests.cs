using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Profile;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class OrientationServiceClosedYearTests
{
    private const string OpenYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string PrimaryCycle = CycleCodes.Primary;

    private sealed class FakeCalendarSnapshot(params string[] closedYears) : ISchoolYearCalendarSnapshot
    {
        private readonly HashSet<string> _closedYears = new(closedYears, StringComparer.Ordinal);

        public bool IsClosed(string schoolYear) => _closedYears.Contains(schoolYear);
    }

    private sealed class FakeOrientationRepository : IOrientationRepository
    {
        public int ListCalls { get; private set; }
        public int BulkUpsertCalls { get; private set; }
        public int ClearYearCalls { get; private set; }
        public int DeleteCalls { get; private set; }

        public IReadOnlyList<OrientationRecord> List(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListCalls++;
            return [];
        }

        public Task<OrientationImportResult> BulkUpsertAsync(
            string schoolYear, string cycleCode, IReadOnlyList<OrientationRecord> records, CancellationToken ct = default)
        {
            BulkUpsertCalls++;
            return Task.FromResult(new OrientationImportResult(true, null, records.Count, 0, 0, 0, []));
        }

        public Task<int> ClearYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ClearYearCalls++;
            return Task.FromResult(1);
        }

        public Task<bool> DeleteAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            DeleteCalls++;
            return Task.FromResult(true);
        }
    }

    private static ActorContext CreateActor(string role = Roles.Directeur, string cycle = PrimaryCycle) =>
        new(1, cycle, new HashSet<string>(StringComparer.Ordinal) { role });

    private static (OrientationService Service, FakeOrientationRepository Repo) CreateService(
        ActorContext actor,
        ISchoolYearCalendarSnapshot snapshot)
    {
        var repo = new FakeOrientationRepository();
        var actorProvider = new StubActorProvider(actor);
        var guard = new AcademicWriteGuard(actorProvider, snapshot);
        var service = new OrientationService(repo, actorProvider, guard);
        return (service, repo);
    }

    [Fact]
    public async Task BulkUpsertRefusesWriteWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        BusinessRuleException exception = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.BulkUpsertAsync(ClosedYear, []));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(0, repo.BulkUpsertCalls);
    }

    [Fact]
    public async Task ClearYearRefusesWriteWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        BusinessRuleException exception = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.ClearYearAsync(ClosedYear));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(0, repo.ClearYearCalls);
    }

    [Fact]
    public async Task DeleteRefusesWriteWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        BusinessRuleException exception = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.DeleteAsync("S123", ClosedYear));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(0, repo.DeleteCalls);
    }

    [Fact]
    public async Task BulkUpsertAllowsWriteWhenYearIsOpen()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        OrientationImportResult result = await service.BulkUpsertAsync(OpenYear, []);
        Assert.True(result.Ok);
        Assert.Equal(1, repo.BulkUpsertCalls);
    }

    [Fact]
    public void ListAllowsReadWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        IReadOnlyList<OrientationRecord> result = service.List(ClosedYear);
        Assert.NotNull(result);
        Assert.Equal(1, repo.ListCalls);
    }
}
