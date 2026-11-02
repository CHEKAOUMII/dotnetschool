using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Profile;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class ProfileTabServiceClosedYearTests
{
    private const string OpenYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string PrimaryCycle = CycleCodes.Primary;

    private sealed class FakeCalendarSnapshot(params string[] closedYears) : ISchoolYearCalendarSnapshot
    {
        private readonly HashSet<string> _closedYears = new(closedYears, StringComparer.Ordinal);

        public bool IsClosed(string schoolYear) => _closedYears.Contains(schoolYear);
    }

    private sealed class FakeProfileRepository : IProfileRepository
    {
        public int ListTabsCalls { get; private set; }
        public int SaveTabCalls { get; private set; }
        public int SaveRiskCalls { get; private set; }

        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListTabsCalls++;
            return Task.FromResult<IReadOnlyList<ProfileTabRow>>([new ProfileTabRow("general", "{}", null)]);
        }

        public Task<SaveTabOutcome> SaveTabAsync(
            string studentCode,
            string schoolYear,
            string cycleCode,
            string tabKey,
            string sanitizedDataJson,
            string? updatedBy,
            DateTime? expectedUpdatedAt = null,
            CancellationToken ct = default)
        {
            SaveTabCalls++;
            return Task.FromResult(new SaveTabOutcome(SaveTabStatus.Saved, DateTime.UtcNow));
        }

        public Task SaveRiskSnapshotAsync(
            string studentCode,
            string schoolYear,
            string cycleCode,
            long? score,
            string? level,
            string? updatedBy,
            CancellationToken ct = default)
        {
            SaveRiskCalls++;
            return Task.CompletedTask;
        }
    }

    private static ActorContext CreateActor(string role = Roles.Principal, string cycle = PrimaryCycle) =>
        new(1, cycle, new HashSet<string>(StringComparer.Ordinal) { role });

    private static (ProfileTabService Service, FakeProfileRepository Repo) CreateService(
        ActorContext actor,
        ISchoolYearCalendarSnapshot snapshot)
    {
        var repo = new FakeProfileRepository();
        var actorProvider = new StubActorProvider(actor);
        var guard = new AcademicWriteGuard(actorProvider, snapshot);
        var service = new ProfileTabService(repo, actorProvider, guard);
        return (service, repo);
    }

    [Fact]
    public async Task SaveTabRefusesWriteWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new SaveTabRequest("S123", ClosedYear, "social", "{}", "user1");

        BusinessRuleException exception = await Assert.ThrowsAsync<BusinessRuleException>(() => service.SaveTabAsync(request));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(0, repo.SaveTabCalls);
    }

    [Fact]
    public async Task SaveRiskSnapshotRefusesWriteWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new SaveRiskSnapshotRequest("S123", ClosedYear, 10, "High", "user1");

        BusinessRuleException exception = await Assert.ThrowsAsync<BusinessRuleException>(() => service.SaveRiskSnapshotAsync(request));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(0, repo.SaveRiskCalls);
    }

    [Fact]
    public async Task SaveTabAllowsWriteWhenYearIsOpen()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new SaveTabRequest("S123", OpenYear, "social", "{}", "user1");

        SaveTabResult result = await service.SaveTabAsync(request);
        Assert.True(result.Ok);
        Assert.Equal(1, repo.SaveTabCalls);
    }

    [Fact]
    public async Task GetAllTabsAllowsReadWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        IReadOnlyList<ProfileTabRow> tabs = await service.GetAllTabsAsync("S123", ClosedYear, PrimaryCycle);
        Assert.Single(tabs);
        Assert.Equal(1, repo.ListTabsCalls);
    }
}
