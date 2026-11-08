using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Profile;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class StageTransitionServiceClosedYearTests
{
    private const string OpenYear1 = "2026/2027";
    private const string OpenYear2 = "2027/2028";
    private const string ClosedYear = "2025/2026";
    private const string PrimaryCycle = CycleCodes.Primary;

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeCalendarSnapshot(params string[] closedYears) : ISchoolYearCalendarSnapshot
    {
        private readonly HashSet<string> _closedYears = new(closedYears, StringComparer.Ordinal);

        public bool IsClosed(string schoolYear) => _closedYears.Contains(schoolYear);
    }

    private sealed class FakeStageTransitionRepository : IStageTransitionRepository
    {
        public int ApplyCalls { get; private set; }

        public StageTransitionResult Apply(StageTransitionRequest request, CancellationToken ct = default)
        {
            ApplyCalls++;
            return new StageTransitionResult(true, null, null);
        }
    }

    private static ActorContext CreateActor(string role = Roles.Principal, string cycle = PrimaryCycle) =>
        new(1, cycle, new HashSet<string>(StringComparer.Ordinal) { role });

    private static (StageTransitionService Service, FakeStageTransitionRepository Repo) CreateService(
        ActorContext actor,
        ISchoolYearCalendarSnapshot snapshot)
    {
        var repo = new FakeStageTransitionRepository();
        var actorProvider = new StubActorProvider(actor);
        var guard = new AcademicWriteGuard(actorProvider, snapshot, new FixedClock());
        var service = new StageTransitionService(repo, actorProvider, guard);
        return (service, repo);
    }

    [Fact]
    public void ApplyRefusesWriteWhenToYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new StageTransitionRequest(
            TransitionTypes.InterYear,
            "S123",
            OpenYear1,
            ClosedYear,
            CycleCodes.Collegial,
            CycleCodes.Qualifiant,
            "idemp-1",
            null,
            null);

        BusinessRuleException exception = Assert.Throws<BusinessRuleException>(() => service.Apply(request));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(0, repo.ApplyCalls);
    }

    [Fact]
    public void ApplyRefusesWriteWhenFromYearIsClosed()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new StageTransitionRequest(
            TransitionTypes.InterYear,
            "S123",
            ClosedYear,
            OpenYear1,
            CycleCodes.Collegial,
            CycleCodes.Qualifiant,
            "idemp-2",
            null,
            null);

        BusinessRuleException exception = Assert.Throws<BusinessRuleException>(() => service.Apply(request));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(0, repo.ApplyCalls);
    }

    [Fact]
    public void ApplyRefusesFutureYearEvenWhenBothYearsAreOpen()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new StageTransitionRequest(
            TransitionTypes.InterYear,
            "S123",
            OpenYear1,
            OpenYear2,
            CycleCodes.Collegial,
            CycleCodes.Qualifiant,
            "idemp-3",
            null,
            null);

        BusinessRuleException exception = Assert.Throws<BusinessRuleException>(() => service.Apply(request));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, exception.Code);
        Assert.Equal(0, repo.ApplyCalls);
    }

    [Fact]
    public void ApplyAllowsWriteWhenIntraYearIsOpen()
    {
        ActorContext actor = CreateActor();
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        var (service, repo) = CreateService(actor, snapshot);

        var request = new StageTransitionRequest(
            TransitionTypes.IntraYear,
            "S123",
            OpenYear1,
            OpenYear1,
            CycleCodes.Collegial,
            CycleCodes.Collegial,
            "idemp-4",
            null,
            null);

        StageTransitionResult result = service.Apply(request);
        Assert.True(result.Ok);
        Assert.Equal(1, repo.ApplyCalls);
    }
}
