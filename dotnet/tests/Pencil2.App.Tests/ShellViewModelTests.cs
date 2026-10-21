using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.Theming;
using Xunit;

namespace Pencil2.App.Tests;

public sealed class ShellViewModelTests
{
    private static ShellViewModel NewShell(
        PageRegistry registry,
        INavigationService navigation,
        IMessageService messages,
        ILocalizer localizer,
        ICycleProvider? cycles = null,
        ISchoolYearProvider? years = null,
        string role = "admin") =>
        new(registry, navigation, messages, new ThemeManager(), localizer,
            new CommandErrorSink(messages), cycles, years, role);

    private sealed class TrackingSchoolYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2025/2026";
        public IReadOnlyList<string> Years { get; set; } = ["2026/2027", "2025/2026", "2024/2025"];
        public int SetActiveCalls { get; private set; }
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult(Years);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            SetActiveCalls++;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class TrackingCycleProvider : ICycleProvider
    {
        public string? ActiveCycle { get; set; } = "secondary_collegial";
        public int SetActiveCalls { get; private set; }

        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default)
        {
            IReadOnlyList<(string, string, bool, string)> list =
            [
                ("secondary_collegial", "الثانوي الإعدادي", true, "supported"),
                ("secondary_qualifiant", "الثانوي التأهيلي", true, "supported"),
            ];
            return Task.FromResult(list);
        }

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveCycle);

        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default)
        {
            ActiveCycle = cycleCode;
            SetActiveCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class TrackingNavigationService : INavigationService
    {
        private readonly Func<string, Task<bool>>? _navigate;

        public TrackingNavigationService(Func<string, Task<bool>>? navigate = null) =>
            _navigate = navigate;

        public List<string> NavigatedPages { get; } = [];
        public string? CurrentPageId { get; private set; }
        public object? CurrentViewModel { get; private set; }
        public IReadOnlyCollection<string> RegisteredPageIds { get; } = [];
        public event EventHandler<string>? Navigated;

        public void RegisterFactory(string pageId, Func<object> viewModelFactory) { }

        public async Task<bool> NavigateAsync(string pageId, CancellationToken ct = default)
        {
            bool result = _navigate is null || await _navigate(pageId);
            if (!result)
            {
                return false;
            }

            CurrentPageId = pageId;
            CurrentViewModel = new object();
            NavigatedPages.Add(pageId);
            Navigated?.Invoke(this, pageId);
            return true;
        }
    }

    [Fact]
    public async Task LoadingOptionsDoesNotTriggerSwitchOrNavigation()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();

        Assert.Equal(0, cycleProvider.SetActiveCalls);
        Assert.Equal(0, yearProvider.SetActiveCalls);
        Assert.Empty(navigation.NavigatedPages);

        Assert.Equal("2025/2026", vm.SelectedSchoolYear);
        Assert.NotNull(vm.SelectedCycle);
        Assert.Equal("secondary_collegial", vm.SelectedCycle!.CycleCode);
        Assert.Equal("السلك", vm.SwitcherLabel);
        Assert.Equal("السنة الدراسية", vm.SchoolYearLabel);
    }

    [Fact]
    public async Task SwitchingYearUpdatesActiveAndRenavigatesCurrentPage()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();

        // Simulate navigating to students-list
        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);
        Assert.Equal("students-list", vm.CurrentPageId);

        // Switch school year
        await vm.SwitchSchoolYearAsync("2026/2027");

        Assert.Equal(1, yearProvider.SetActiveCalls);
        Assert.Equal("2026/2027", vm.SelectedSchoolYear);
        // Navigation called again to re-navigate current page
        Assert.Equal(2, navigation.NavigatedPages.Count);
        Assert.Equal("students-list", navigation.NavigatedPages[1]);
    }

    [Fact]
    public async Task SwitchingCycleUpdatesActiveAndRenavigatesCurrentPage()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();

        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);

        // Switch cycle
        await vm.SwitchCycleAsync("secondary_qualifiant");

        Assert.Equal(1, cycleProvider.SetActiveCalls);
        Assert.Equal("secondary_qualifiant", vm.SelectedCycle!.CycleCode);
        Assert.Equal(2, navigation.NavigatedPages.Count);
        Assert.Equal("students-list", navigation.NavigatedPages[1]);
    }

    [Fact]
    public async Task SwitchingToSameValueDoesNotTriggerRenavigation()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadCyclesAsync();
        await vm.LoadSchoolYearsAsync();

        await vm.NavigateCommand.ExecuteAsync("students-list");
        Assert.Single(navigation.NavigatedPages);

        // Switch to the year that is already active
        await vm.SwitchSchoolYearAsync("2025/2026");
        Assert.Equal(0, yearProvider.SetActiveCalls);
        Assert.Single(navigation.NavigatedPages);

        // Switch to the cycle that is already active
        await vm.SwitchCycleAsync("secondary_collegial");
        Assert.Equal(0, cycleProvider.SetActiveCalls);
        Assert.Single(navigation.NavigatedPages);
    }

    [Fact]
    public async Task ExternalActiveYearChangeUpdatesSelectedSchoolYear()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        TrackingNavigationService navigation = new();
        TrackingCycleProvider cycleProvider = new();
        TrackingSchoolYearProvider yearProvider = new();

        using ShellViewModel vm = NewShell(
            registry, navigation, messages, localizer, cycleProvider, yearProvider);

        await vm.LoadSchoolYearsAsync();
        Assert.Equal("2025/2026", vm.SelectedSchoolYear);

        // External update fires ActiveYearChanged
        await yearProvider.SetActiveAsync("2026/2027");

        await WaitUntilAsync(() => vm.SelectedSchoolYear == "2026/2027");
        Assert.Equal("2026/2027", vm.SelectedSchoolYear);
    }

    [Fact]
    public async Task NavigationFailureShowsAnErrorToast()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        TrackingNavigationService navigation = new(
            _ => throw new InvalidOperationException("nav boom"));
        using ShellViewModel vm = NewShell(
            new PageRegistry(), navigation, messages, localizer);

        List<(string Message, MessageSeverity Severity)> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast);

        await vm.NavigateCommand.ExecuteAsync("students-list");

        Assert.Contains(toasts, toast =>
            toast.Message.Contains("nav boom", StringComparison.Ordinal)
            && toast.Severity == MessageSeverity.Error);
    }

    [Fact]
    public async Task NavigationRendersTheViewModelExposedByThePort()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        TrackingNavigationService navigation = new();
        using ShellViewModel vm = NewShell(
            new PageRegistry(), navigation, messages, localizer);

        await vm.NavigateCommand.ExecuteAsync("students-list");

        Assert.NotNull(navigation.CurrentViewModel);
        Assert.Same(navigation.CurrentViewModel, vm.CurrentContent);
        Assert.Equal("students-list", vm.CurrentPageId);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "condition was not met in time");
    }
}
