using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Profile;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

/// <summary>
/// Candidate 06: profile tab/snapshot writes are pinned to the scope captured when
/// the save begins. Admission re-checks the expected scope (actor, cycle, login and
/// context generations, selected year) and refuses writes whose scope drifted, and
/// refuses new writes while a destination switch is preparing.
/// </summary>
public sealed class ProfileTabServiceScopeTests
{
    private const string OpenYear = "2026/2027";

    private sealed class MutableActorProvider : IActorProvider
    {
        public ActorContext Current { get; set; } =
            new(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });
    }

    private sealed class MutableSession : ICorrectionSession
    {
        private readonly MutableActorProvider _actor;
        public MutableSession(MutableActorProvider actor) => _actor = actor;
        public ActorContext Current => _actor.Current;
        public CorrectionSessionStamp Stamp { get; set; } =
            new(LoginGeneration: 7, ContextGeneration: 42, SelectedYear: OpenYear);
        public CorrectionSessionStamp CorrectionStamp => Stamp;
    }

    private sealed class MutableGate : ISessionSwitchGate
    {
        public bool IsPreparing { get; set; }
    }

    private sealed class RecordingProfileRepository : IProfileRepository
    {
        public List<(string CycleCode, string TabKey)> SavedTabs { get; } = [];
        public List<string> SavedSnapshots { get; } = [];

        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ProfileTabRow>>([]);

        public Task<SaveTabOutcome> SaveTabAsync(
            string studentCode, string schoolYear, string cycleCode, string tabKey,
            string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null,
            CancellationToken ct = default)
        {
            SavedTabs.Add((cycleCode, tabKey));
            return Task.FromResult(new SaveTabOutcome(SaveTabStatus.Saved, DateTime.UtcNow));
        }

        public Task SaveRiskSnapshotAsync(
            string studentCode, string schoolYear, string cycleCode, long? riskScore,
            string? riskLevel, string? updatedBy, CancellationToken ct = default)
        {
            SavedSnapshots.Add(cycleCode);
            return Task.CompletedTask;
        }
    }

    private static (ProfileTabService Service, RecordingProfileRepository Repo, MutableActorProvider Actor,
        MutableSession Session, MutableGate Gate) CreateService()
    {
        var repo = new RecordingProfileRepository();
        var actor = new MutableActorProvider();
        var session = new MutableSession(actor);
        var gate = new MutableGate();
        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance);
        var service = new ProfileTabService(repo, actor, guard, session: session, switchGate: gate);
        return (service, repo, actor, session, gate);
    }

    private static ProfileWriteScope ScopeOf(MutableSession session, string year = OpenYear, string? cycle = null) =>
        new(year, cycle ?? CycleCodes.Collegial, 1, session.Stamp.LoginGeneration, session.Stamp.ContextGeneration);

    [Fact]
    public async Task SaveTabWithMatchingExpectedScopePersistsUnderTheCapturedCycle()
    {
        var (service, repo, _, session, _) = CreateService();
        ProfileWriteScope scope = ScopeOf(session);

        SaveTabResult result = await service.SaveTabAsync(
            new SaveTabRequest("S123", OpenYear, "social", "{}", "user1", ExpectedScope: scope));

        Assert.True(result.Ok);
        Assert.Equal([(CycleCodes.Collegial, "social")], repo.SavedTabs);
    }

    [Fact]
    public async Task TabAndSnapshotRefuseADifferentDataYearFromTheCapturedScope()
    {
        var (service, repo, _, session, _) = CreateService();
        ProfileWriteScope scope = ScopeOf(session);
        const string otherYear = "2025/2026";

        SaveTabResult tab = await service.SaveTabAsync(
            new SaveTabRequest("S123", otherYear, "social", "{}", "user1", ExpectedScope: scope));
        BusinessRuleException snapshot = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveRiskSnapshotAsync(
                new SaveRiskSnapshotRequest("S123", otherYear, 2, "low", "user1", scope)));

        Assert.Equal(ProfileTabService.ScopeChangedCode, tab.Code);
        Assert.Equal(ProfileTabService.ScopeChangedCode, snapshot.Code);
        Assert.Empty(repo.SavedTabs);
        Assert.Empty(repo.SavedSnapshots);
    }

    [Fact]
    public async Task SaveTabRefusesWhenTheContextGenerationDriftedAfterCapture()
    {
        var (service, repo, _, session, _) = CreateService();
        ProfileWriteScope scope = ScopeOf(session);
        // Simulate a destination switch published after the save began.
        session.Stamp = session.Stamp with { ContextGeneration = 43, SelectedYear = "2025/2026" };

        SaveTabResult result = await service.SaveTabAsync(
            new SaveTabRequest("S123", OpenYear, "social", "{}", "user1", ExpectedScope: scope));

        Assert.False(result.Ok);
        Assert.Equal(ProfileTabService.ScopeChangedCode, result.Code);
        Assert.Empty(repo.SavedTabs);
    }

    [Fact]
    public async Task SaveTabRefusesWhenTheCycleDriftedAfterCapture()
    {
        var (service, repo, actor, session, _) = CreateService();
        ProfileWriteScope scope = ScopeOf(session);
        actor.Current = actor.Current with { CycleCode = CycleCodes.Qualifiant };

        SaveTabResult result = await service.SaveTabAsync(
            new SaveTabRequest("S123", OpenYear, "social", "{}", "user1", ExpectedScope: scope));

        Assert.False(result.Ok);
        Assert.Equal(ProfileTabService.ScopeChangedCode, result.Code);
        Assert.Empty(repo.SavedTabs);
    }

    [Fact]
    public async Task SaveTabRefusesWhenAnotherUserSignedInAfterCapture()
    {
        var (service, repo, actor, session, _) = CreateService();
        ProfileWriteScope scope = ScopeOf(session);
        actor.Current = actor.Current with { UserId = 99 };
        session.Stamp = session.Stamp with { LoginGeneration = 8 };

        SaveTabResult result = await service.SaveTabAsync(
            new SaveTabRequest("S123", OpenYear, "social", "{}", "user1", ExpectedScope: scope));

        Assert.False(result.Ok);
        Assert.Equal(ProfileTabService.ScopeChangedCode, result.Code);
        Assert.Empty(repo.SavedTabs);
    }

    [Fact]
    public async Task SaveTabRefusesWhileADestinationSwitchIsPreparing()
    {
        var (service, repo, _, session, gate) = CreateService();
        gate.IsPreparing = true;
        ProfileWriteScope scope = ScopeOf(session);

        SaveTabResult result = await service.SaveTabAsync(
            new SaveTabRequest("S123", OpenYear, "social", "{}", "user1", ExpectedScope: scope));

        Assert.False(result.Ok);
        Assert.Equal(ProfileTabService.SwitchingCode, result.Code);
        Assert.Empty(repo.SavedTabs);
    }

    [Fact]
    public async Task SaveTabWithoutExpectedScopeKeepsTheLiveActorCycle()
    {
        var (service, repo, actor, _, _) = CreateService();
        actor.Current = actor.Current with { CycleCode = CycleCodes.Qualifiant };

        SaveTabResult result = await service.SaveTabAsync(
            new SaveTabRequest("S123", OpenYear, "social", "{}", "user1"));

        Assert.True(result.Ok);
        Assert.Equal([(CycleCodes.Qualifiant, "social")], repo.SavedTabs);
    }

    [Fact]
    public async Task SaveRiskSnapshotWithMatchingExpectedScopePersists()
    {
        var (service, repo, _, session, _) = CreateService();
        ProfileWriteScope scope = ScopeOf(session);

        await service.SaveRiskSnapshotAsync(
            new SaveRiskSnapshotRequest("S123", OpenYear, 42, "High", "user1", ExpectedScope: scope));

        Assert.Equal([CycleCodes.Collegial], repo.SavedSnapshots);
    }

    [Fact]
    public async Task SaveRiskSnapshotThrowsWhenTheScopeDriftedAfterCapture()
    {
        var (service, repo, _, session, _) = CreateService();
        ProfileWriteScope scope = ScopeOf(session);
        session.Stamp = session.Stamp with { ContextGeneration = 43 };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveRiskSnapshotAsync(
                new SaveRiskSnapshotRequest("S123", OpenYear, 42, "High", "user1", ExpectedScope: scope)));

        Assert.Equal(ProfileTabService.ScopeChangedCode, ex.Code);
        Assert.Empty(repo.SavedSnapshots);
    }

    [Fact]
    public async Task SaveRiskSnapshotThrowsWhileADestinationSwitchIsPreparing()
    {
        var (service, repo, _, session, gate) = CreateService();
        gate.IsPreparing = true;

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveRiskSnapshotAsync(
                new SaveRiskSnapshotRequest("S123", OpenYear, 42, "High", "user1", ExpectedScope: ScopeOf(session))));

        Assert.Equal(ProfileTabService.SwitchingCode, ex.Code);
        Assert.Empty(repo.SavedSnapshots);
    }

    [Fact]
    public async Task SaveTabStillRefusesClosedYearEvenWithAMatchingScope()
    {
        var repo = new RecordingProfileRepository();
        var actor = new MutableActorProvider();
        var session = new MutableSession(actor);
        var closedSnapshot = new ClosedSnapshot("2025/2026");
        var guard = new AcademicWriteGuard(actor, closedSnapshot);
        var service = new ProfileTabService(repo, actor, guard, session: session);
        ProfileWriteScope scope = new("2025/2026", CycleCodes.Collegial, 1,
            session.Stamp.LoginGeneration, session.Stamp.ContextGeneration);
        session.Stamp = session.Stamp with { SelectedYear = "2025/2026" };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveTabAsync(
                new SaveTabRequest("S123", "2025/2026", "social", "{}", "user1", ExpectedScope: scope)));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.SavedTabs);
    }

    private sealed class ClosedSnapshot(params string[] closedYears) : ISchoolYearCalendarSnapshot
    {
        private readonly HashSet<string> _closedYears = new(closedYears, StringComparer.Ordinal);
        public bool IsClosed(string schoolYear) => _closedYears.Contains(schoolYear);
    }
}
