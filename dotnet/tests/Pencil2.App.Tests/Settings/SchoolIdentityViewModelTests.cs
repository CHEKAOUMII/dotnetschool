using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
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

        SchoolIdentityViewModel vm = new(store, actor, prompts, new RecordingErrorSink(), yearProvider);
        await vm.LoadAsync();

        Assert.Equal("2024/2025", vm.SchoolYear);

        vm.SchoolYear = "2026/2027";
        await vm.SaveAsync();

        Assert.Equal("2026/2027", store.Current.SchoolYear);
        Assert.Equal("2026/2027", yearProvider.ActiveYear);
        Assert.Equal("2026/2027", changedYear);
    }

    [Fact]
    public async Task NonAdminSaveThrowsAuthorizationException()
    {
        FakeSchoolIdentityStore store = new();
        FakeActorProvider actor = new(new ActorContext(2, "college", new HashSet<string> { "teacher" }));
        FakeUserPrompts prompts = new();
        TrackingSchoolYearProvider yearProvider = new();

        SchoolIdentityViewModel vm = new(store, actor, prompts, new RecordingErrorSink(), yearProvider);
        await Assert.ThrowsAsync<AuthorizationException>(() => vm.SaveAsync());
    }

    [Fact]
    public async Task ActivationLoadsStoredValuesAndEnablesSave()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolName = "مدرسة الاختبار", SchoolYear = "2024/2025" }
        };
        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "admin" }));
        SchoolIdentityViewModel vm = new(store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider());

        // C1: the page used to open empty with Save executable.
        Assert.False(vm.SaveCommand.CanExecute(null));

        await vm.ActivateAsync();

        Assert.True(vm.IsLoaded);
        Assert.Equal("مدرسة الاختبار", vm.SchoolName);
        Assert.Equal("2024/2025", vm.SchoolYear);
        Assert.False(vm.IsDirty);
        Assert.True(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task ExternalGuardianSeesReadOnlyIdentityAndSaveStaysDisabled()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolName = "مدرسة", SchoolYear = "2024/2025" }
        };
        FakeActorProvider actor = new(new ActorContext(3, "college", new HashSet<string> { "external-guardian" }));
        SchoolIdentityViewModel vm = new(
            store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider());

        await vm.ActivateAsync();

        Assert.False(vm.CanWrite);
        Assert.True(vm.IsReadOnly);
        Assert.False(vm.SaveCommand.CanExecute(null));
        await Assert.ThrowsAsync<AuthorizationException>(() => vm.SaveAsync());
    }

    [Fact]
    public async Task PrincipalCanSaveSchoolIdentity()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolName = "مدرسة", SchoolYear = "2024/2025" }
        };
        FakeActorProvider actor = new(new ActorContext(4, "college", new HashSet<string> { "principal" }));
        SchoolIdentityViewModel vm = new(
            store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider());

        await vm.ActivateAsync();
        vm.SchoolName = "مدرسة جديدة";
        await vm.SaveAsync();

        Assert.True(vm.CanWrite);
        Assert.False(vm.IsReadOnly);
        Assert.Equal("مدرسة جديدة", store.Current.SchoolName);
    }

    [Fact]
    public async Task SavingAfterEditingOneFieldLeavesTheOtherFieldsUnchanged()
    {
        SchoolIdentity stored = SchoolIdentity.Defaults with
        {
            Country = "المغرب",
            Ministry = "التربية الوطنية",
            Academy = "أكاديمية جهة",
            Directorate = "المديرية الإقليمية",
            SchoolName = "ثانوية",
            SchoolCode = "X1",
            DirectorName = "المدير",
            DirectorTitle = "مدير",
            City = "الرباط",
            Commune = "أكدال",
            SchoolYear = "2024/2025",
            FooterText = "تذييل",
        };
        FakeSchoolIdentityStore store = new() { Current = stored };
        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "admin" }));
        SchoolIdentityViewModel vm = new(store, actor, new FakeUserPrompts(), new RecordingErrorSink(), new TrackingSchoolYearProvider());
        await vm.ActivateAsync();

        vm.SchoolName = "ثانوية جديدة";
        await vm.SaveAsync();

        Assert.Equal("ثانوية جديدة", store.Current.SchoolName);
        Assert.Equal("المغرب", store.Current.Country);
        Assert.Equal("التربية الوطنية", store.Current.Ministry);
        Assert.Equal("أكاديمية جهة", store.Current.Academy);
        Assert.Equal("المديرية الإقليمية", store.Current.Directorate);
        Assert.Equal("X1", store.Current.SchoolCode);
        Assert.Equal("المدير", store.Current.DirectorName);
        Assert.Equal("مدير", store.Current.DirectorTitle);
        Assert.Equal("الرباط", store.Current.City);
        Assert.Equal("أكدال", store.Current.Commune);
        Assert.Equal("تذييل", store.Current.FooterText);
    }

    [Theory]
    [InlineData("2025/26")]
    [InlineData("٢٠٢٥/٢٠٢٦")]
    [InlineData("2025-2026")]
    [InlineData("invalid")]
    [InlineData("")]
    public async Task SavingWithInvalidSchoolYearSetsSchoolYearErrorAndDoesNotSave(string invalidYear)
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2024/2025" }
        };
        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "admin" }));
        FakeUserPrompts prompts = new();
        TrackingSchoolYearProvider yearProvider = new();

        SchoolIdentityViewModel vm = new(store, actor, prompts, new RecordingErrorSink(), yearProvider);
        await vm.LoadAsync();

        vm.SchoolYear = invalidYear;
        await vm.SaveAsync();

        Assert.NotNull(vm.SchoolYearError);
        Assert.Equal("2024/2025", store.Current.SchoolYear);
        Assert.Equal("2024/2025", yearProvider.ActiveYear);
    }

    [Fact]
    public async Task SavingWithValidSchoolYearClearsSchoolYearErrorAndPersists()
    {
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2024/2025" }
        };
        FakeActorProvider actor = new(new ActorContext(1, "college", new HashSet<string> { "admin" }));
        FakeUserPrompts prompts = new();
        TrackingSchoolYearProvider yearProvider = new();

        SchoolIdentityViewModel vm = new(store, actor, prompts, new RecordingErrorSink(), yearProvider);
        await vm.LoadAsync();

        // First trigger an error
        vm.SchoolYear = "2025/26";
        await vm.SaveAsync();
        Assert.NotNull(vm.SchoolYearError);

        // Now fix it
        vm.SchoolYear = "2025/2026";
        Assert.Null(vm.SchoolYearError);
        await vm.SaveAsync();

        Assert.Null(vm.SchoolYearError);
        Assert.Equal("2025/2026", store.Current.SchoolYear);
        Assert.Equal("2025/2026", yearProvider.ActiveYear);
    }
}
