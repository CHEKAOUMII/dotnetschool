using Pencil2.App.StudentProfile;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Profile;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

public sealed class ProfileSnapshotPolicyTests
{
    [Fact]
    public async Task SnapshotIsWrittenOnlyAfterAllTabsSave()
    {
        var repo = new ProfileRepository();
        StudentProfileViewModel vm = Create(repo);
        await vm.LoadAsync();
        Assert.NotNull(vm.Risk);
        Assert.NotEmpty(vm.BmScores);
        Assert.Equal(0, repo.Snapshots);
        vm.Economic.EcoStatus = "poor";
        Assert.Equal(0, repo.Snapshots);
        await vm.SaveAllTabsAsync();
        Assert.Equal(5, repo.Writes);
        Assert.Equal(1, repo.Snapshots);
    }

    [Fact]
    public async Task PartialFailureNeverWritesSnapshot()
    {
        var repo = new ProfileRepository { FailedTab = "health" };
        StudentProfileViewModel vm = Create(repo);
        await vm.LoadAsync();
        vm.Health.HealthGen = "bad";
        await vm.SaveAllTabsAsync();
        Assert.Equal(5, repo.Writes);
        Assert.Equal(0, repo.Snapshots);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task FailedUneditedTabRemainsPendingAfterSaveAll()
    {
        var repo = new ProfileRepository { FailedTab = "health" };
        using StudentProfileViewModel vm = Create(repo);
        await vm.LoadAsync();
        Assert.False(vm.HasUnsavedChanges);
        await vm.SaveAllTabsAsync();
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal("الجانب الصحي والنفسي", vm.DirtyTabSummary);
        Assert.Equal(0, repo.Snapshots);
    }

    [Fact]
    public async Task EditingDuringSaveKeepsPageDirtyAndDoesNotWriteSnapshot()
    {
        var repo = new ProfileRepository();
        StudentProfileViewModel vm = Create(repo);
        await vm.LoadAsync();
        repo.OnWrite = tab =>
        {
            if (tab == "economic")
            {
                vm.Social.FamilyStatus = "widow";
            }
        };
        await vm.SaveAllTabsAsync();
        Assert.Equal(0, repo.Snapshots);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task ChangedYearRequiresReloadBeforeSaving()
    {
        var repo = new ProfileRepository();
        StudentProfileViewModel vm = Create(repo);
        await vm.LoadAsync();
        vm.SchoolYear = "2026/2027";
        await vm.SaveAllTabsAsync();
        Assert.Equal(0, repo.Writes);
        Assert.Equal(0, repo.Snapshots);
    }

    [Fact]
    public async Task ClosedYearDisablesSaveAndDoesNotWrite()
    {
        var repo = new ProfileRepository();
        StudentProfileViewModel vm = Create(repo, closed: true);
        await vm.LoadAsync();
        Assert.False(vm.CanWriteProfile);
        Assert.False(vm.SaveAllTabsCommand.CanExecute(null));
        await vm.SaveAllTabsAsync();
        Assert.Equal(0, repo.Writes);
        Assert.Equal(0, repo.Snapshots);
    }

    [Fact]
    public async Task SnapshotFailureIsVisibleAndDoesNotBlockEditing()
    {
        var repo = new ProfileRepository { FailSnapshot = true };
        var errors = new RecordingErrorSink();
        StudentProfileViewModel vm = Create(repo, errors: errors);
        await vm.LoadAsync();
        await vm.SaveAllTabsAsync();
        Assert.Equal("تعذر حفظ مؤشر الخطر", vm.RiskTab.SnapshotError);
        Assert.Single(errors.Described);
        vm.Social.FamilyStatus = "widow";
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public void RiskTabShowsGuidanceAsTriggerAndDerivedFlag()
    {
        Pencil2.Domain.Profile.RiskInputs inputs = new() { Guidance = new(true, 28, "sp") };
        var assessment = StudentRiskEngine.Compute(inputs);
        var tab = new Pencil2.App.StudentProfile.Tabs.RiskTabViewModel();
        tab.Update(inputs, assessment, preliminary: true);
        Assert.Equal(6, tab.Axes.Count);
        Assert.Equal("F", tab.TriggeringAxis?.Key);
        Assert.Contains(tab.Flags, flag => flag.Key == "guidance_mismatch");
        Assert.Contains("الشعبة", tab.Recommendation, StringComparison.Ordinal);
        Assert.True(tab.Preliminary);
    }

    [Fact]
    public void RiskTabShowsAndClearsRepetitionOnlyAgeCriterion()
    {
        Pencil2.Domain.Profile.RiskInputs inputs = new();
        var tab = new Pencil2.App.StudentProfile.Tabs.RiskTabViewModel();
        var criticalInputs = inputs with
        {
            AgeOverLevel = new(
                null, 12, null, Pencil2.Domain.Students.CompulsorySchoolingStatus.Unknown,
                true, 2, 2, Pencil2.Domain.Profile.RiskLevel.Critical, "تكراران مرصودان"),
        };

        tab.Update(criticalInputs, StudentRiskEngine.Compute(criticalInputs), preliminary: false);

        Assert.True(tab.HasAgeCriterion);
        Assert.Equal("تكراران مرصودان", tab.AgeCriterion?.Detail);
        Assert.Contains(tab.Flags, flag => flag.Key == "AGE");
        Assert.Equal(6, tab.Axes.Count);

        tab.Update(inputs, StudentRiskEngine.Compute(inputs), preliminary: false);

        Assert.False(tab.HasAgeCriterion);
        Assert.DoesNotContain(tab.Flags, flag => flag.Key == "AGE");
    }

    private static StudentProfileViewModel Create(ProfileRepository repo, bool closed = false, RecordingErrorSink? errors = null)
    {
        var actor = TestActorProvider.Admin();
        var guard = new AcademicWriteGuard(actor, new CalendarSnapshot(closed), new AcademicYear2025Clock());
        return new StudentProfileViewModel(new ProfileTabService(repo, actor, guard), actor, errors ?? new RecordingErrorSink(), writeGuard: guard)
        {
            StudentCode = "S1", SchoolYear = "2025/2026",
        };
    }

    private sealed class CalendarSnapshot(bool closed) : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => closed;
    }

    private sealed class ProfileRepository : IProfileRepository
    {
        public int Writes { get; private set; }
        public int Snapshots { get; private set; }
        public string? FailedTab { get; init; }
        public bool FailSnapshot { get; init; }
        public Action<string>? OnWrite { get; set; }
        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(string code, string year, string cycle, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ProfileTabRow>>([]);
        public Task<SaveTabOutcome> SaveTabAsync(string code, string year, string cycle, string tab, string json, string? user, DateTime? expectedUpdatedAt = null, CancellationToken ct = default)
        {
            Writes++;
            OnWrite?.Invoke(tab);
            return Task.FromResult(tab != FailedTab ? new SaveTabOutcome(SaveTabStatus.Saved, DateTime.UtcNow) : new SaveTabOutcome(SaveTabStatus.ForeignCycle, null));
        }
        public Task SaveRiskSnapshotAsync(string code, string year, string cycle, long? score, string? level, string? user, CancellationToken ct = default)
        {
            Snapshots++;
            if (FailSnapshot)
            {
                throw new InvalidOperationException();
            }
            return Task.CompletedTask;
        }
    }
}
