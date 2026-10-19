using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Students;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.App.Tests.Settings;

public sealed class SchoolIdentityViewModelTests
{
    private sealed class FakeSchoolIdentityStore : ISchoolIdentityStore
    {
        public SchoolIdentity Current { get; set; } = SchoolIdentity.Defaults;

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
        {
            Current = identity;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeActorProvider : IActorProvider
    {
        public ActorContext Current { get; set; }
        public FakeActorProvider(ActorContext current) => Current = current;
    }

    private sealed class FakeUserPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class TrackingSchoolYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2024/2025";
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AdminSaveUpdatesIdentityStoreAndSchoolYearProvider()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2024/2025" }
        };

        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "admin" }));
        FakeUserPrompts prompts = new();
        TrackingSchoolYearProvider yearProvider = new();

        string? changedYear = null;
        yearProvider.ActiveYearChanged += year => changedYear = year;

        SchoolIdentityViewModel vm = new(store, actor, prompts, yearProvider);
        await vm.LoadAsync();

        Assert.Equal("2024/2025", vm.SchoolYear);

        vm.SchoolYear = "2026/2027";
        await vm.SaveAsync();

        Assert.Equal("2026/2027", store.Current.SchoolYear);
        Assert.Equal("2026/2027", yearProvider.ActiveYear);
        Assert.Equal("2026/2027", changedYear);
    }

    [Fact]
    public async Task NonAdminSaveThrowsUnauthorizedException()
    {
        FakeSchoolIdentityStore store = new();
        FakeActorProvider actor = new(new ActorContext(2, "college", new HashSet<string> { "teacher" }));
        FakeUserPrompts prompts = new();
        TrackingSchoolYearProvider yearProvider = new();

        SchoolIdentityViewModel vm = new(store, actor, prompts, yearProvider);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => vm.SaveAsync());
    }
}
