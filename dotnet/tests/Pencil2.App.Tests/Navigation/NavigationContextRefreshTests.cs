using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Navigation;

public sealed class NavigationContextRefreshTests
{
    private sealed class FakeMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public int ConfirmCalls { get; private set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmCalls++;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotImplementedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    private sealed class TargetPage : INavigationTarget, IDirtyAware, IDisposable
    {
        public int CreationId { get; }
        public object? NavigationParameter { get; private set; }
        public bool IsDirty { get; set; }
        public string DirtyMessageKey => "Nav.UnsavedMessage";
        public bool IsDisposed { get; private set; }

        public TargetPage(int creationId) => CreationId = creationId;

        public void SetNavigationParameter(object? parameter) =>
            NavigationParameter = parameter;

        public void Dispose() => IsDisposed = true;
    }

    [Fact]
    public async Task SamePageNavigateRetainsInstanceAndUpdatesParameter()
    {
        FakeMessages messages = new();
        NavigationService nav = new(
            messages,
            new ResxLocalizer(),
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.Admin());
        int createdCount = 0;
        nav.RegisterFactory("students-list", () => new TargetPage(++createdCount));

        await nav.NavigateAsync("students-list", "param1");
        TargetPage first = Assert.IsType<TargetPage>(nav.CurrentViewModel);
        Assert.Equal(1, first.CreationId);
        Assert.Equal("param1", first.NavigationParameter);

        // Same page navigation (e.g. tab switch inside page) retains same instance
        await nav.NavigateAsync("students-list", "param2");
        TargetPage second = Assert.IsType<TargetPage>(nav.CurrentViewModel);
        Assert.Same(first, second);
        Assert.Equal(1, second.CreationId);
        Assert.Equal("param2", second.NavigationParameter);
        Assert.False(first.IsDisposed);
    }

    [Fact]
    public async Task RefreshAsyncRecreatesViewModelFromFactoryAndPreservesParameter()
    {
        FakeMessages messages = new();
        NavigationService nav = new(
            messages,
            new ResxLocalizer(),
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.Admin());
        int createdCount = 0;
        nav.RegisterFactory("students-list", () => new TargetPage(++createdCount));

        string? navigatedPage = null;
        nav.Navigated += (_, id) => navigatedPage = id;

        await nav.NavigateAsync("students-list", "preserved-student-request");
        TargetPage first = Assert.IsType<TargetPage>(nav.CurrentViewModel);
        Assert.Equal(1, first.CreationId);

        navigatedPage = null;
        bool refreshed = await nav.RefreshAsync();
        Assert.True(refreshed);
        Assert.Equal("students-list", navigatedPage);

        TargetPage fresh = Assert.IsType<TargetPage>(nav.CurrentViewModel);
        Assert.NotSame(first, fresh);
        Assert.Equal(2, fresh.CreationId);
        Assert.Equal("preserved-student-request", fresh.NavigationParameter);
        Assert.True(first.IsDisposed);
    }

    [Fact]
    public async Task CanLeaveRefusalPreventsDirtyPageContextSwitch()
    {
        FakeMessages messages = new() { ConfirmAnswer = false };
        NavigationService nav = new(
            messages,
            new ResxLocalizer(),
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.Admin());
        int createdCount = 0;
        nav.RegisterFactory("students-list", () => new TargetPage(++createdCount) { IsDirty = true });

        await nav.NavigateAsync("students-list");
        bool canLeave = await nav.CanLeaveAsync();
        Assert.False(canLeave);
        Assert.Equal(1, messages.ConfirmCalls);
    }
}
