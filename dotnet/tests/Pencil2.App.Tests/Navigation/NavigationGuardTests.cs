using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.StageRules;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.App.Tests.Navigation;

/// <summary>H15: every dirtiness-tracking page asks before it is navigated away from.</summary>
public sealed class NavigationGuardTests
{
    private sealed class FakeMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public int ConfirmCalls { get; private set; }
        public ConfirmRequest? LastRequest { get; private set; }
        public List<(string Message, MessageSeverity Severity)> Toasts { get; } = [];

        public Task<ConfirmResult> ConfirmAsync(
            ConfirmRequest request,
            CancellationToken ct = default)
        {
            ConfirmCalls++;
            LastRequest = request;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public void Toast(
            string message,
            MessageSeverity severity = MessageSeverity.Info)
        {
            Toasts.Add((message, severity));
            ToastRaised?.Invoke(this, (message, severity));
        }

        public ILoadingHandle Loading(string message) =>
            throw new NotImplementedException();

        public Task<int> ActionAsync(
            ActionRequest request,
            CancellationToken ct = default) =>
            throw new NotImplementedException();

        public void ReportValidation(IEnumerable<FieldValidation> issues)
        {
        }

        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised;
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported
        {
            add { }
            remove { }
        }
    }

    private sealed class DraftPage : IDirtyAware, Pencil2.App.InputProtection.IProtectedPage
    {
        public bool IsDirty => true;
        public string DirtyMessageKey => "Nav.UnsavedMessage";
        public int Calls { get; private set; }
        public Task<bool> TryLeaveAsync(CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(false);
        }
    }

    [Fact]
    public async Task DraftPageRejectsForcedRefreshAndNavigationWithOneDecisionPerGesture()
    {
        var messages = new FakeMessages();
        var navigation = CreateNavigation(messages);
        var page = new DraftPage();
        navigation.RegisterFactory("grades-sheets", () => page);
        navigation.RegisterFactory("students-list", () => new object());
        Assert.True(await navigation.NavigateAsync("grades-sheets"));
        Assert.False(await navigation.RefreshAsync());
        Assert.Equal(1, page.Calls);
        Assert.False(await navigation.NavigateAsync("students-list"));
        Assert.Equal(2, page.Calls);
        Assert.Same(page, navigation.CurrentViewModel);
        Assert.Equal(0, messages.ConfirmCalls);
    }

    private sealed class DirtyPage : IDirtyAware
    {
        public bool IsDirty { get; set; } = true;
        public string DirtyMessageKey => "Nav.UnsavedMessage";
    }

    private sealed class TargetPage : INavigationTarget, IDirtyAware, IDisposable
    {
        public object? NavigationParameter { get; private set; }
        public bool IsDirty { get; set; } = true;
        public bool IsDisposed { get; private set; }
        public string DirtyMessageKey => "Nav.UnsavedMessage";

        public void SetNavigationParameter(object? parameter) =>
            NavigationParameter = parameter;

        public void Dispose() => IsDisposed = true;
    }

    private sealed class FakeSchoolIdentityStore : ISchoolIdentityStore
    {
        public SchoolIdentity Current { get; set; } = SchoolIdentity.Defaults;

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(Current);

        public Task SaveAsync(
            SchoolIdentity identity,
            CancellationToken ct = default)
        {
            Current = identity;
            return Task.CompletedTask;
        }
    }

    private sealed class FakePageAccessStore : IPageAccessStore
    {
        public Dictionary<string, IReadOnlyList<string>> Rows { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyList<string>?> GetPageRolesAsync(
            string pageId,
            CancellationToken ct = default) =>
            Task.FromResult(
                Rows.TryGetValue(pageId, out IReadOnlyList<string>? roles)
                    ? roles
                    : null);

        public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(Rows);
    }

    private sealed class MutableActorProvider(string role) : IActorProvider
    {
        public string Role { get; set; } = role;

        public ActorContext Current => new(
            1,
            "C",
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Role });
    }

    private sealed class AdminActor : IActorProvider
    {
        public ActorContext Current { get; } = new(
            1,
            "C",
            new HashSet<string> { "directeur" });
    }

    private sealed class NoPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(
            string title,
            string message,
            CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false)
        {
        }
    }

    private static NavigationService CreateNavigation(
        FakeMessages messages,
        PageRegistry? registry = null,
        IModuleAvailability? availability = null,
        IActorProvider? actor = null) =>
        new(
            messages,
            new ResxLocalizer(),
            registry ?? new PageRegistry(),
            availability ?? FakeModuleAvailability.AllAvailable(),
            actor ?? TestActorProvider.Admin());

    [Fact]
    public async Task BackAsksBeforeLeavingDirtyPage()
    {
        FakeMessages messages = new() { ConfirmAnswer = false };
        NavigationService navigation = CreateNavigation(messages);
        navigation.RegisterFactory("students-files", () => new object());
        navigation.RegisterFactory("students-list", () => new DirtyPage());
        Assert.False(navigation.CanGoBack);
        await navigation.NavigateAsync("students-files");
        Assert.False(navigation.CanGoBack);
        await navigation.NavigateAsync("students-list");
        Assert.True(navigation.CanGoBack);

        Assert.False(await navigation.GoBackAsync());
        Assert.Equal("students-list", navigation.CurrentPageId);
        Assert.Equal(1, messages.ConfirmCalls);
        Assert.True(navigation.CanGoBack);
        messages.ConfirmAnswer = true;
        Assert.True(await navigation.GoBackAsync());
        Assert.Equal("students-files", navigation.CurrentPageId);
        Assert.Equal(2, messages.ConfirmCalls);
    }

    [Fact]
    public async Task DirtyPageCanLeaveAsksForConfirmationAndDecliningStaysPut()
    {
        FakeMessages messages = new();
        ResxLocalizer localizer = new();
        NavigationService navigation = CreateNavigation(messages);
        DirtyPage dirty = new();
        navigation.RegisterFactory("students-list", () => dirty);
        navigation.RegisterFactory("students-files", () => new object());

        Assert.True(await navigation.CanLeaveAsync());
        Assert.Equal(0, messages.ConfirmCalls);
        Assert.True(await navigation.NavigateAsync("students-list"));
        Assert.True(await navigation.CanLeaveAsync());
        Assert.Equal(1, messages.ConfirmCalls);

        messages.ConfirmAnswer = false;
        Assert.False(await navigation.CanLeaveAsync());
        Assert.Equal("students-list", navigation.CurrentPageId);
        Assert.Same(dirty, navigation.CurrentViewModel);
        Assert.Equal(2, messages.ConfirmCalls);
        Assert.Equal(localizer.GetString("Nav.UnsavedTitle"), messages.LastRequest!.Title);
        Assert.Equal(localizer.GetString("Nav.UnsavedMessage"), messages.LastRequest.Message);

        messages.ConfirmAnswer = true;
        Assert.True(await navigation.CanLeaveAsync());
        Assert.Equal(3, messages.ConfirmCalls);
    }

    [Fact]
    public async Task NavigateAsyncEnforcesDirtyLeaveGuardAndStaysOnDecline()
    {
        FakeMessages messages = new() { ConfirmAnswer = false };
        NavigationService navigation = CreateNavigation(messages);
        DirtyPage dirty = new();
        int cleanFactoryCalls = 0;
        navigation.RegisterFactory("students-list", () => dirty);
        navigation.RegisterFactory("students-files", () =>
        {
            cleanFactoryCalls++;
            return new object();
        });

        Assert.True(await navigation.NavigateAsync("students-list"));
        Assert.False(await navigation.NavigateAsync("students-files"));
        Assert.Equal("students-list", navigation.CurrentPageId);
        Assert.Same(dirty, navigation.CurrentViewModel);
        Assert.Equal(1, messages.ConfirmCalls);
        Assert.Equal(0, cleanFactoryCalls);

        messages.ConfirmAnswer = true;
        Assert.True(await navigation.NavigateAsync("students-files"));
        Assert.Equal("students-files", navigation.CurrentPageId);
        Assert.Equal(2, messages.ConfirmCalls);
        Assert.Equal(1, cleanFactoryCalls);
    }

    [Fact]
    public async Task SchoolIdentityEditsNowTriggerTheNavigationGuard()
    {
        FakeMessages messages = new();
        NavigationService navigation = CreateNavigation(messages);
        SchoolIdentityViewModel identity = new(
            new FakeSchoolIdentityStore(),
            new AdminActor(),
            new NoPrompts(),
            new RecordingErrorSink());
        await identity.ActivateAsync();
        navigation.RegisterFactory("settings-school", () => identity);
        navigation.RegisterFactory("students-files", () => new object());

        Assert.True(await navigation.NavigateAsync("settings-school"));
        Assert.False(identity.IsDirty);

        identity.SchoolName = "ثانوية الاختبار";
        Assert.True(identity.IsDirty);

        messages.ConfirmAnswer = false;
        Assert.False(await navigation.CanLeaveAsync());
        Assert.Equal("settings-school", navigation.CurrentPageId);
        Assert.Equal(1, messages.ConfirmCalls);
    }

    [Fact]
    public async Task NavigateAsyncChecksRequestedAliasBeforeResolvingToTimetable()
    {
        FakeMessages messages = new();
        FakePageAccessStore store = new();
        store.Rows["timetable-teachers"] = [];
        store.Rows["timetable-rooms"] = [];
        PageRegistry registry = new(store);
        await registry.LoadOverridesAsync();
        NavigationService teacherNavigation = CreateNavigation(
            messages, registry,
            actor: TestActorProvider.ForRole(Roles.Censeur));
        var teacherPage = new TargetPage();
        int teacherFactoryCalls = 0;
        PageRegistrations.RegisterFactories(teacherNavigation, _ =>
        {
            teacherFactoryCalls++;
            return teacherPage;
        });

        Assert.False(await teacherNavigation.NavigateAsync("timetable-teachers"));
        Assert.False(await teacherNavigation.NavigateAsync("timetable-rooms"));
        Assert.Equal(0, teacherFactoryCalls);
        Assert.Equal(
            2,
            messages.Toasts.Count(toast =>
                toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                && toast.Severity == MessageSeverity.Warning));

        Assert.True(await teacherNavigation.NavigateAsync("timetable-students"));
        Assert.Equal(1, teacherFactoryCalls);
        Assert.Equal("students", teacherPage.NavigationParameter);

        FakeMessages principalMessages = new();
        NavigationService principalNavigation = CreateNavigation(
            principalMessages,
            actor: TestActorProvider.ForRole(Roles.Directeur));
        var principalPage = new TargetPage();
        PageRegistrations.RegisterFactories(principalNavigation, _ => principalPage);

        Assert.True(await principalNavigation.NavigateAsync("timetable-teachers"));
        Assert.Equal("teachers", principalPage.NavigationParameter);
    }

    [Fact]
    public async Task NavigateAsyncEnforcesPageRoleOverrideOnAliasAndCanonicalTarget()
    {
        FakePageAccessStore deniedStore = new();
        deniedStore.Rows["timetable"] = [];
        PageRegistry deniedRegistry = new(deniedStore);
        await deniedRegistry.LoadOverridesAsync();
        FakeMessages deniedMessages = new();
        NavigationService denied = CreateNavigation(
            deniedMessages,
            deniedRegistry,
            actor: TestActorProvider.ForRole(Roles.Censeur));
        int deniedFactoryCalls = 0;
        denied.RegisterAlias("timetable-students", "timetable", "students");
        denied.RegisterFactory("timetable", () =>
        {
            deniedFactoryCalls++;
            return new TargetPage();
        });

        Assert.False(await denied.NavigateAsync("timetable-students"));
        Assert.Equal(0, deniedFactoryCalls);
        Assert.Contains(
            deniedMessages.Toasts,
            toast => toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                && toast.Severity == MessageSeverity.Warning);

        FakePageAccessStore grantedStore = new();
        grantedStore.Rows["timetable-teachers"] = [Roles.Censeur];
        PageRegistry grantedRegistry = new(grantedStore);
        await grantedRegistry.LoadOverridesAsync();
        NavigationService granted = CreateNavigation(
            new FakeMessages(),
            grantedRegistry,
            actor: TestActorProvider.ForRole(Roles.Censeur));
        int grantedFactoryCalls = 0;
        granted.RegisterAlias("timetable-teachers", "timetable", "teachers");
        granted.RegisterFactory("timetable", () =>
        {
            grantedFactoryCalls++;
            return new TargetPage();
        });

        Assert.True(await granted.NavigateAsync("timetable-teachers"));
        Assert.Equal(1, grantedFactoryCalls);
    }

    [Fact]
    public async Task NavigateAsyncDeniesUnauthenticatedActorAndSetupForNonBypassRoles()
    {
        FakeMessages unauthenticatedMessages = new();
        NavigationService unauthenticated = CreateNavigation(
            unauthenticatedMessages,
            actor: TestActorProvider.Unauthenticated());
        unauthenticated.RegisterFactory("index", () => new object());

        Assert.False(await unauthenticated.NavigateAsync("index"));
        Assert.Contains(
            unauthenticatedMessages.Toasts,
            toast => toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                && toast.Severity == MessageSeverity.Warning);

        int setupFactoryCalls = 0;
        foreach (string role in new[] { Roles.Specialiste, Roles.Directeur })
        {
            FakeMessages messages = new();
            NavigationService navigation = CreateNavigation(
                messages,
                actor: TestActorProvider.ForRole(role));
            navigation.RegisterFactory("setup", () =>
            {
                setupFactoryCalls++;
                return new object();
            });

            Assert.False(await navigation.NavigateAsync("setup"));
            Assert.Contains(
                messages.Toasts,
                toast => toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                    && toast.Severity == MessageSeverity.Warning);
        }

        Assert.Equal(0, setupFactoryCalls);
    }

    [Fact]
    public async Task UnavailableOrUnregisteredPageFailsBeforeDirtyPrompt()
    {
        FakeMessages messages = new() { ConfirmAnswer = false };
        NavigationService navigation = CreateNavigation(
            messages,
            availability: FakeModuleAvailability.UnavailablePagePorts());
        DirtyPage dirty = new();
        int unavailableFactoryCalls = 0;
        navigation.RegisterFactory("students-list", () => dirty);
        navigation.RegisterFactory("exams-schedule", () =>
        {
            unavailableFactoryCalls++;
            return new object();
        });

        Assert.True(await navigation.NavigateAsync("students-list"));
        Assert.False(await navigation.NavigateAsync("exams-schedule"));
        Assert.False(await navigation.NavigateAsync("exams-tests"));
        Assert.Equal(0, messages.ConfirmCalls);
        Assert.Equal(0, unavailableFactoryCalls);
        Assert.Equal("students-list", navigation.CurrentPageId);
        Assert.Same(dirty, navigation.CurrentViewModel);
        Assert.Equal(
            2,
            messages.Toasts.Count(toast =>
                toast.Message == new ResxLocalizer().GetString("Nav.PageUnavailable")
                && toast.Severity == MessageSeverity.Warning));
    }

    [Fact]
    public async Task GoBackAsyncRechecksAccessIncludingOriginalAliasAndPreservesHistoryOnDenial()
    {
        FakePageAccessStore store = new();
        PageRegistry registry = new(store);
        FakeMessages messages = new() { ConfirmAnswer = false };
        NavigationService navigation = CreateNavigation(
            messages,
            registry,
            actor: TestActorProvider.ForRole(Roles.Directeur));
        Type indexViewModelType = PageRegistrations.Find("index")!.ViewModelType;
        PageRegistrations.RegisterFactories(
            navigation,
            type => type == indexViewModelType ? new DirtyPage() : new object());

        Assert.True(await navigation.NavigateAsync("timetable-teachers"));
        Assert.True(await navigation.NavigateAsync("index"));
        Assert.True(navigation.CanGoBack);

        store.Rows["timetable-teachers"] = [];
        await registry.LoadOverridesAsync();
        Assert.False(await navigation.GoBackAsync());

        Assert.Equal(0, messages.ConfirmCalls);
        Assert.Equal("index", navigation.CurrentPageId);
        Assert.True(navigation.CanGoBack);
        Assert.Contains(
            messages.Toasts,
            toast => toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                && toast.Severity == MessageSeverity.Warning);
    }

    [Fact]
    public async Task SamePageNavigationChecksAliasAccessBeforeUpdatingParameterAndSkipsLeavePromptWhenAllowed()
    {
        FakeMessages messages = new();
        MutableActorProvider actor = new(Roles.Censeur);
        FakePageAccessStore store = new();
        store.Rows["timetable-teachers"] = [Roles.Directeur];
        PageRegistry registry = new(store);
        await registry.LoadOverridesAsync();
        NavigationService navigation = CreateNavigation(messages, registry, actor: actor);
        var page = new TargetPage();
        navigation.RegisterFactory("timetable", () => page);
        navigation.RegisterAlias("timetable-teachers", "timetable", "teachers");

        Assert.True(await navigation.NavigateAsync("timetable", "initial"));
        Assert.False(await navigation.NavigateAsync("timetable-teachers"));
        Assert.Equal("initial", page.NavigationParameter);
        Assert.Equal(0, messages.ConfirmCalls);
        Assert.Contains(
            messages.Toasts,
            toast => toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                && toast.Severity == MessageSeverity.Warning);

        actor.Role = Roles.Directeur;
        Assert.True(await navigation.NavigateAsync("timetable-teachers"));
        Assert.Same(page, navigation.CurrentViewModel);
        Assert.Equal("teachers", page.NavigationParameter);
        Assert.Equal(0, messages.ConfirmCalls);
    }

    private sealed class ToggleableModuleAvailability : IModuleAvailability
    {
        public HashSet<Type> UnavailablePorts { get; } = [];
        public bool IsAvailable(Type port) => !UnavailablePorts.Contains(port);
    }

    [Fact]
    public async Task DirectRefreshProtectsAnUnsavedMemoryOnlyPage()
    {
        var messages = new FakeMessages { ConfirmAnswer = false };
        var navigation = CreateNavigation(messages);
        navigation.RegisterFactory("students-list", () => new TargetPage());
        Assert.True(await navigation.NavigateAsync("students-list"));
        var original = Assert.IsType<TargetPage>(navigation.CurrentViewModel);
        Assert.False(await navigation.RefreshAsync());
        Assert.Same(original, navigation.CurrentViewModel);
        Assert.False(original.IsDisposed);
        Assert.Equal(1, messages.ConfirmCalls);
        messages.ConfirmAnswer = true;
        Assert.True(await navigation.RefreshAsync());
        Assert.Equal(2, messages.ConfirmCalls);
        Assert.True(original.IsDisposed);
    }

    [Fact]
    public async Task RefreshAfterLeaveAsyncSkipsLeaveGuardWhileEnforcingAccessAndAvailability()
    {
        FakePageAccessStore store = new();
        PageRegistry registry = new(store);
        FakeMessages messages = new();
        ToggleableModuleAvailability availability = new();
        NavigationService navigation = CreateNavigation(
            messages,
            registry,
            availability,
            actor: TestActorProvider.ForRole(Roles.Specialiste));
        int creationCount = 0;
        navigation.RegisterFactory(
            "students-list",
            () =>
            {
                creationCount++;
                return new TargetPage();
            });
        int examCreationCount = 0;
        navigation.RegisterFactory(
            "exams-schedule",
            () =>
            {
                examCreationCount++;
                return new TargetPage();
            });

        Assert.True(await navigation.NavigateAsync("students-list", "filters"));
        TargetPage first = Assert.IsType<TargetPage>(navigation.CurrentViewModel);
        Assert.True(await navigation.RefreshAfterLeaveAsync());
        TargetPage refreshed = Assert.IsType<TargetPage>(navigation.CurrentViewModel);
        Assert.NotSame(first, refreshed);
        Assert.True(first.IsDisposed);
        Assert.Equal("filters", refreshed.NavigationParameter);
        Assert.Equal(0, messages.ConfirmCalls);
        Assert.Equal(2, creationCount);

        store.Rows["students-list"] = [];
        await registry.LoadOverridesAsync();
        Assert.False(await navigation.RefreshAfterLeaveAsync());
        Assert.Same(refreshed, navigation.CurrentViewModel);
        Assert.Equal("students-list", navigation.CurrentPageId);
        Assert.Equal(2, creationCount);
        Assert.Equal(0, messages.ConfirmCalls);
        Assert.Contains(
            messages.Toasts,
            toast => toast.Message == new ResxLocalizer().GetString("Nav.AccessDenied")
                && toast.Severity == MessageSeverity.Warning);

        messages.Toasts.Clear();
        NavigationService adminNav = CreateNavigation(
            messages,
            registry,
            availability,
            actor: TestActorProvider.Admin());
        adminNav.RegisterFactory(
            "exams-schedule",
            () =>
            {
                examCreationCount++;
                return new TargetPage();
            });
        Assert.True(await adminNav.NavigateAsync("exams-schedule"));
        TargetPage examPage = Assert.IsType<TargetPage>(adminNav.CurrentViewModel);
        availability.UnavailablePorts.Add(typeof(Pencil2.Application.Exams.IExamScheduleService));

        Assert.False(await adminNav.RefreshAfterLeaveAsync());
        Assert.Same(examPage, adminNav.CurrentViewModel);
        Assert.Equal("exams-schedule", adminNav.CurrentPageId);
        Assert.Equal(1, examCreationCount);
        Assert.Equal(0, messages.ConfirmCalls);
        Assert.Contains(
            messages.Toasts,
            toast => toast.Message == new ResxLocalizer().GetString("Nav.PageUnavailable")
                && toast.Severity == MessageSeverity.Warning);
    }

    [Fact]
    public void NormalizePageIdTrimsBeforeRemovingHtmlSuffix()
    {
        Assert.Equal(
            "students-list",
            PageRegistry.NormalizePageId("  Students-List.HTML  "));
    }

    [Fact]
    public void DirtyTrackingViewModelsImplementIDirtyAware()
    {
        Assert.True(typeof(IDirtyAware).IsAssignableFrom(typeof(StudentEditorViewModel)));
        Assert.True(typeof(IDirtyAware).IsAssignableFrom(typeof(SchoolIdentityViewModel)));
        Assert.True(typeof(IDirtyAware).IsAssignableFrom(typeof(StageRulesViewModel)));
    }
}
