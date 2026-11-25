using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.StageRules;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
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

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmCalls++;
            LastRequest = request;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info)
        {
        }

        public ILoadingHandle Loading(string message) => throw new NotImplementedException();

        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public void ReportValidation(IEnumerable<FieldValidation> issues)
        {
        }

        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised
        {
            add { }
            remove { }
        }

        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported
        {
            add { }
            remove { }
        }
    }

    private sealed class DirtyPage : IDirtyAware
    {
        public bool IsDirty { get; set; } = true;
        public string DirtyMessageKey => "Nav.UnsavedMessage";
    }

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

    private sealed class AdminActor : IActorProvider
    {
        public ActorContext Current { get; } = new(1, "C", new HashSet<string> { "admin" });
    }

    private sealed class NoPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false)
        {
        }
    }

    [Fact]
    public async Task BackAsksBeforeLeavingDirtyPage()
    {
        FakeMessages messages = new() { ConfirmAnswer = false };
        NavigationService navigation = new(messages, new ResxLocalizer());
        navigation.RegisterFactory("previous", () => new object());
        navigation.RegisterFactory("profile", () => new DirtyPage());
        Assert.False(navigation.CanGoBack);
        await navigation.NavigateAsync("previous");
        Assert.False(navigation.CanGoBack);
        await navigation.NavigateAsync("profile");
        Assert.True(navigation.CanGoBack);

        Assert.False(await navigation.GoBackAsync());
        Assert.Equal("profile", navigation.CurrentPageId);
        Assert.Equal(1, messages.ConfirmCalls);
        messages.ConfirmAnswer = true;
        Assert.True(await navigation.GoBackAsync());
        Assert.Equal("previous", navigation.CurrentPageId);
        Assert.Equal(2, messages.ConfirmCalls);
    }

    [Fact]
    public async Task DirtyPageCanLeaveAsksForConfirmationAndDecliningStaysPut()
    {
        FakeMessages messages = new();
        ResxLocalizer localizer = new();
        NavigationService navigation = new(messages, localizer);
        DirtyPage dirty = new();
        navigation.RegisterFactory("dirty", () => dirty);
        navigation.RegisterFactory("clean", () => new object());

        Assert.True(await navigation.CanLeaveAsync());
        Assert.Equal(0, messages.ConfirmCalls);
        Assert.True(await navigation.NavigateAsync("dirty"));
        Assert.True(await navigation.CanLeaveAsync());
        Assert.Equal(1, messages.ConfirmCalls);

        messages.ConfirmAnswer = false;
        Assert.False(await navigation.CanLeaveAsync());
        Assert.Equal("dirty", navigation.CurrentPageId);
        Assert.Same(dirty, navigation.CurrentViewModel);
        Assert.Equal(2, messages.ConfirmCalls);
        Assert.Equal(localizer.GetString("Nav.UnsavedTitle"), messages.LastRequest!.Title);
        Assert.Equal(localizer.GetString("Nav.UnsavedMessage"), messages.LastRequest.Message);

        messages.ConfirmAnswer = true;
        Assert.True(await navigation.CanLeaveAsync());
        Assert.Equal(3, messages.ConfirmCalls);
    }

    [Fact]
    public async Task NavigationNoLongerAsksAboutDirtyPages()
    {
        FakeMessages messages = new();
        ResxLocalizer localizer = new();
        NavigationService navigation = new(messages, localizer);
        DirtyPage dirty = new();
        navigation.RegisterFactory("dirty", () => dirty);
        navigation.RegisterFactory("clean", () => new object());

        Assert.True(await navigation.NavigateAsync("dirty"));

        messages.ConfirmAnswer = false;
        Assert.True(await navigation.NavigateAsync("clean"));
        Assert.Equal("clean", navigation.CurrentPageId);
        Assert.Equal(0, messages.ConfirmCalls);
    }

    [Fact]
    public async Task SchoolIdentityEditsNowTriggerTheNavigationGuard()
    {
        FakeMessages messages = new();
        ResxLocalizer localizer = new();
        NavigationService navigation = new(messages, localizer);
        SchoolIdentityViewModel identity = new(new FakeSchoolIdentityStore(), new AdminActor(), new NoPrompts(), new RecordingErrorSink());
        await identity.ActivateAsync();
        navigation.RegisterFactory("settings-school", () => identity);
        navigation.RegisterFactory("clean", () => new object());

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
    public void DirtyTrackingViewModelsImplementIDirtyAware()
    {
        Assert.True(typeof(IDirtyAware).IsAssignableFrom(typeof(StudentEditorViewModel)));
        Assert.True(typeof(IDirtyAware).IsAssignableFrom(typeof(SchoolIdentityViewModel)));
        Assert.True(typeof(IDirtyAware).IsAssignableFrom(typeof(StageRulesViewModel)));
    }
}
