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

        public IReadOnlyList<ProfileTabRow> ListTabs(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListTabsCalls++;
            return [new ProfileTabRow("general", "{}", null)];
        }

        public bool SaveTab(
            string studentCode,
            string schoolYear,
            string cycleCode,
            string tabKey,
            string sanitizedDataJson,
            string? updatedBy,
            CancellationToken ct = default)
        {
            SaveTabCalls++;
            return true;
        }

        public void SaveRiskSnapshot(
            string studentCode,
            string schoolYear,
            long? score,
            string? level,
            string? updatedBy,
            CancellationToken ct = default)
        {
            SaveRiskCalls++;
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
    public void SaveTabRefusesWriteWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new SaveTabRequest("S123", ClosedYear, "social", "{}", "user1");

        BusinessRuleException exception = Assert.Throws<BusinessRuleException>(() => service.SaveTab(request));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(0, repo.SaveTabCalls);
    }

    [Fact]
    public void SaveRiskSnapshotRefusesWriteWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new SaveRiskSnapshotRequest("S123", ClosedYear, 10, "High", "user1");

        BusinessRuleException exception = Assert.Throws<BusinessRuleException>(() => service.SaveRiskSnapshot(request));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(0, repo.SaveRiskCalls);
    }

    [Fact]
    public void SaveTabAllowsWriteWhenYearIsOpen()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new SaveTabRequest("S123", OpenYear, "social", "{}", "user1");

        SaveTabResult result = service.SaveTab(request);
        Assert.True(result.Ok);
        Assert.Equal(1, repo.SaveTabCalls);
    }

    [Fact]
    public void GetAllTabsAllowsReadWhenYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        IReadOnlyList<ProfileTabRow> tabs = service.GetAllTabs("S123", ClosedYear, PrimaryCycle);
        Assert.Single(tabs);
        Assert.Equal(1, repo.ListTabsCalls);
    }
}
