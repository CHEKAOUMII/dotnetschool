// Task 18: closing the shell shows a busy overlay and awaits the encrypted
// backup off the UI thread before the window closes.
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.Infrastructure.Backup;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.Shell;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ShutdownCoordinatorTests
{
    private static readonly BackupManifest Manifest = new(
        "pencil2-backup-test.db", "sha256", DateTime.UnixEpoch, Encrypted: true, "1", "test");

    [Fact]
    public async Task CloseRequestAwaitsBackupThenCloses()
    {
        var gate = new TaskCompletionSource<BackupManifest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backup = new FakeBackupService(_ => gate.Task);
        var overlay = new List<bool>();
        int closes = 0;
        ShutdownCoordinator coordinator = new(backup, overlay.Add, _ => Assert.Fail("no failure expected"));

        Task<bool> pending = coordinator.RequestCloseAsync(() => closes++);
        // Task 22: the backup start is observable, so no sleep is needed to know
        // the close path is parked on the backup.
        await backup.Started.Task;

        Assert.False(pending.IsCompleted);
        Assert.Equal([true], overlay);
        Assert.Equal(0, closes);
        Assert.True(coordinator.BackupAttempted);

        gate.SetResult(Manifest);
        Assert.False(await pending);

        Assert.Equal(1, closes);
        Assert.Equal([true, false], overlay);
        Assert.True(coordinator.BackupAttempted);
        Assert.Equal(1, backup.CreateCalls);
    }

    [Fact]
    public async Task BackupRunsOffTheCallingThread()
    {
        var backup = new FakeBackupService(_ =>
            Task.FromResult(Thread.CurrentThread.IsThreadPoolThread ? Manifest : throw new InvalidOperationException("backup ran on the caller thread")));
        ShutdownCoordinator coordinator = new(backup, _ => { }, _ => Assert.Fail("no failure expected"));

        await coordinator.RequestCloseAsync(() => { });

        Assert.Equal(1, backup.CreateCalls);
    }

    [Fact]
    public async Task BackupFailureStillClosesAndIsLogged()
    {
        var failure = new InvalidOperationException("disk full");
        var backup = new FakeBackupService(_ => Task.FromException<BackupManifest>(failure));
        var overlay = new List<bool>();
        var logged = new List<Exception>();
        int closes = 0;
        ShutdownCoordinator coordinator = new(backup, overlay.Add, logged.Add);

        Assert.False(await coordinator.RequestCloseAsync(() => closes++));

        Assert.Equal(1, closes);
        Assert.Same(failure, Assert.Single(logged));
        Assert.Equal([true, false], overlay);
        Assert.True(coordinator.BackupAttempted);
    }

    [Fact]
    public async Task SecondCloseRequestDuringBackupIsIgnored()
    {
        var gate = new TaskCompletionSource<BackupManifest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backup = new FakeBackupService(_ => gate.Task);
        int closes = 0;
        ShutdownCoordinator coordinator = new(backup, _ => { }, _ => Assert.Fail("no failure expected"));

        Task<bool> first = coordinator.RequestCloseAsync(() => closes++);
        await backup.Started.Task;
        Task<bool> second = coordinator.RequestCloseAsync(() => closes++);

        Assert.False(await second);
        Assert.False(first.IsCompleted);

        gate.SetResult(Manifest);
        Assert.False(await first);

        Assert.Equal(1, backup.CreateCalls);
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task ExitDuringRunningCloseBackupWaitsWithoutStartingASecond()
    {
        var gate = new TaskCompletionSource<BackupManifest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backup = new FakeBackupService(_ => gate.Task);
        int closes = 0;
        ShutdownCoordinator coordinator = new(backup, _ => { }, _ => Assert.Fail("no failure expected"));

        Task<bool> close = coordinator.RequestCloseAsync(() => closes++);
        await backup.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(coordinator.BackupAttempted);

        Task<bool> exit = coordinator.WaitForBackupAsync(TimeSpan.FromSeconds(30));

        Assert.False(exit.IsCompleted);
        Assert.Equal(1, backup.CreateCalls);

        gate.SetResult(Manifest);
        Assert.True(await exit);
        Assert.False(await close.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, backup.CreateCalls);
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task DefaultCloseUsesExitBackupTimeoutAndAwaitsTimeoutWarningBeforeClosing()
    {
        var time = new FakeTimeProvider();
        var backupGate = new TaskCompletionSource<BackupManifest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backup = new FakeBackupService(ct =>
        {
            ct.Register(() => backupGate.TrySetCanceled(ct));
            return backupGate.Task;
        });
        var presented = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presentationGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int closes = 0;
        bool notificationFinishedBeforeClose = false;
        ShutdownCoordinator coordinator = new(
            backup,
            _ => { },
            _ => { },
            timeProvider: time,
            presentBackupFailure: ex =>
            {
                presented.TrySetResult(ex);
                return presentationGate.Task;
            });

        Task<bool> close = coordinator.RequestCloseAsync(() =>
        {
            notificationFinishedBeforeClose = presentationGate.Task.IsCompletedSuccessfully;
            closes++;
        });
        await backup.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(close.IsCompleted);

        time.Advance(ShutdownCoordinator.ExitBackupTimeout - TimeSpan.FromMilliseconds(1));
        Assert.False(close.IsCompleted);
        Assert.False(presented.Task.IsCompleted);
        Assert.Equal(0, closes);

        time.Advance(TimeSpan.FromMilliseconds(1));
        Exception failure = await presented.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<TimeoutException>(failure);
        Assert.True(backup.LastToken.IsCancellationRequested);
        Assert.Equal(1, backup.CreateCalls);

        // The window stays open while the warning is on screen.
        Assert.False(close.IsCompleted);
        Assert.Equal(0, closes);

        presentationGate.SetResult();
        Assert.False(await close.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, closes);
        Assert.True(notificationFinishedBeforeClose);
        Assert.Equal(1, backup.CreateCalls);
    }

    [Fact]
    public async Task FailedBackupPresentsOnceBeforeCloseAndCompletionDoesNotRepeatIt()
    {
        var failure = new InvalidOperationException("disk full");
        var backupGate = new TaskCompletionSource<BackupManifest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backup = new FakeBackupService(_ => backupGate.Task);
        var presented = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var presentationGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int notifications = 0;
        int closes = 0;
        ShutdownCoordinator coordinator = new(
            backup,
            _ => { },
            _ => { },
            presentBackupFailure: ex =>
            {
                notifications++;
                presented.TrySetResult(ex);
                return presentationGate.Task;
            });

        Task<bool> close = coordinator.RequestCloseAsync(() => closes++);
        await backup.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        backupGate.SetException(failure);

        Assert.Same(failure, await presented.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(close.IsCompleted);
        Assert.Equal(0, closes);

        // A close request while the warning is shown must not start another
        // backup or a second warning.
        Assert.False(await coordinator.RequestCloseAsync(() => closes++));
        Assert.Equal(0, closes);
        Assert.Equal(1, notifications);
        Assert.Equal(1, backup.CreateCalls);

        presentationGate.SetResult();
        Assert.False(await close.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, closes);
        Assert.Equal(1, backup.CreateCalls);

        Assert.True(await coordinator.RequestCloseAsync(() => closes++));
        Assert.Equal(1, notifications);
        Assert.Equal(1, closes);
        Assert.Equal(1, backup.CreateCalls);
    }

    [Fact]
    public async Task SuccessfulCloseDoesNotPresentAWarningOrRepeatBackup()
    {
        var backup = new FakeBackupService(_ => Task.FromResult(Manifest));
        int notifications = 0;
        int closes = 0;
        ShutdownCoordinator coordinator = new(
            backup,
            _ => { },
            _ => Assert.Fail("no failure expected"),
            presentBackupFailure: _ =>
            {
                notifications++;
                return Task.CompletedTask;
            });

        Assert.False(await coordinator.RequestCloseAsync(() => closes++));
        Assert.True(await coordinator.RequestCloseAsync(() => closes++));

        Assert.Equal(0, notifications);
        Assert.Equal(1, closes);
        Assert.Equal(1, backup.CreateCalls);
    }

    [Fact]
    public async Task BoundedPathWithoutPresentationStillClosesOnFailure()
    {
        var failure = new InvalidOperationException("disk full");
        var backup = new FakeBackupService(_ => Task.FromException<BackupManifest>(failure));
        var logged = new List<Exception>();
        int notifications = 0;
        int closes = 0;
        ShutdownCoordinator coordinator = new(
            backup,
            _ => { },
            logged.Add,
            presentBackupFailure: _ =>
            {
                notifications++;
                return Task.CompletedTask;
            });

        Assert.False(await coordinator.RequestCloseAsync(
            () => closes++, ShutdownCoordinator.ExitBackupTimeout, presentFailure: false));

        Assert.Equal(0, notifications);
        Assert.Same(failure, Assert.Single(logged));
        Assert.Equal(1, closes);
        Assert.Equal(1, backup.CreateCalls);
    }

    [Fact]
    public async Task ExitBackupTokenIsCancelledWhenTheBoundExpires()
    {
        var backupTcs = new TaskCompletionSource<BackupManifest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backup = new FakeBackupService(ct =>
        {
            ct.Register(() => backupTcs.TrySetCanceled(ct));
            return backupTcs.Task;
        });

        var logged = new List<Exception>();
        ShutdownCoordinator coordinator = new(backup, _ => { }, logged.Add);

        await coordinator.RequestCloseAsync(() => { }, TimeSpan.FromMilliseconds(50));

        Assert.True(backup.LastToken.IsCancellationRequested);
        Assert.Single(logged);
        Assert.IsType<TimeoutException>(logged[0]);
    }

    [Fact]
    public async Task CloseAfterRestoreDoesNotStartAnotherBackup()
    {
        var lifecycle = new DatabaseLifecycle();
        lifecycle.MarkOpen();
        lifecycle.MarkRestoring();
        lifecycle.MarkClosing();
        var backup = new FakeBackupService(_ => Task.FromResult(Manifest));
        int closes = 0;
        ShutdownCoordinator coordinator = new(
            backup, _ => { }, _ => Assert.Fail("no failure expected"), lifecycle);

        Assert.False(await coordinator.RequestCloseAsync(() => closes++));

        Assert.True(coordinator.IsCompleted);
        Assert.False(coordinator.BackupAttempted);
        Assert.Equal(0, backup.CreateCalls);
        Assert.Equal(1, closes);
    }

    [Fact]
    public async Task CloseRequestAfterCompletionProceedsImmediately()
    {
        var backup = new FakeBackupService(_ => Task.FromResult(Manifest));
        ShutdownCoordinator coordinator = new(backup, _ => { }, _ => Assert.Fail("no failure expected"));

        Assert.False(coordinator.IsCompleted);
        Assert.False(await coordinator.RequestCloseAsync(() => { }));
        Assert.True(coordinator.IsCompleted);
        Assert.True(await coordinator.RequestCloseAsync(() => Assert.Fail("close must not run twice")));

        Assert.Equal(1, backup.CreateCalls);
    }

    [Fact]
    public void ShellWindowClosingShowsOverlayAndClosesAfterBackup()
    {
        var overlay = new List<bool>();
        bool closed = false;
        bool overlayVisibleDuringBackup = false;
        var backupGate = new TaskCompletionSource<BackupManifest>(TaskCreationOptions.RunContinuationsAsynchronously);
        WpfTestApp.Run(() =>
        {
            // Runs on the shared WPF test dispatcher: windows need the Pencil2.UI resources (Ui.Window).
            ShellViewModel shell = NewShell();
            var backup = new FakeBackupService(_ => backupGate.Task);
            ShutdownCoordinator coordinator = new(
                backup,
                visible =>
                {
                    overlay.Add(visible);
                    shell.IsShutdownBusy = visible;
                },
                ex => throw ex);
            ShellWindow window = new(coordinator) { DataContext = shell, Width = 800, Height = 600, ShowInTaskbar = false };
            window.Closed += (_, _) => closed = true;
            window.Show();
            window.Close();

            // The handler cancels the first close and shows the overlay synchronously.
            window.UpdateLayout();
            FrameworkElement shutdownOverlay = (FrameworkElement)window.FindName("ShutdownOverlay");
            overlayVisibleDuringBackup = shutdownOverlay.Visibility == Visibility.Visible;
            Assert.True(shell.IsShutdownBusy);

            // The backup completes only now (Task 22: gated on a task, not a sleep).
            backupGate.SetResult(Manifest);
            PumpUntil(() => closed, TimeSpan.FromSeconds(15));
            Assert.True(closed);
        });

        Assert.True(overlayVisibleDuringBackup);
        Assert.Equal([true, false], overlay);
    }

    [Fact]
    public async Task ShellWindowClosingWithDirtyPageAndCancelledConfirmationKeepsWindowOpenAndSkipsBackup()
    {
        bool visibleAfterRefusal = false;
        bool backupStartedDuringRefusal = false;
        bool closed = false;
        ResxLocalizer localizer = new();
        ConfirmMessages messages = new() { ConfirmAnswer = false };
        NavigationService navigation = new(
            messages,
            localizer,
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.Admin());
        navigation.RegisterFactory("students-list", () => new DirtyPage());
        Assert.True(await navigation.NavigateAsync("students-list"));

        WpfTestApp.Run(() =>
        {
            ShellViewModel shell = NewShell(navigation, messages);
            var backup = new FakeBackupService(_ => Task.FromResult(Manifest));
            ShutdownCoordinator coordinator = new(backup, _ => { }, ex => throw ex);
            ShellWindow window = new(coordinator, navigation) { DataContext = shell, Width = 800, Height = 600, ShowInTaskbar = false };
            window.Closed += (_, _) => closed = true;
            window.Show();
            window.Close();
            window.UpdateLayout();

            visibleAfterRefusal = window.IsVisible;
            backupStartedDuringRefusal = coordinator.BackupAttempted || backup.CreateCalls > 0;
            Assert.True(window.IsVisible);
            Assert.False(closed);
            Assert.False(coordinator.BackupAttempted);
            Assert.Equal(0, backup.CreateCalls);
            Assert.Equal(1, messages.ConfirmCalls);

            // Leave no live window behind for the shared WPF dispatcher.
            messages.ConfirmAnswer = true;
            window.Close();
            PumpUntil(() => closed, TimeSpan.FromSeconds(10));
            Assert.True(closed);
        });

        Assert.True(visibleAfterRefusal);
        Assert.False(backupStartedDuringRefusal);
    }

    [Fact]
    public async Task PresentedBackupFailureLogsOnlyThroughPresenterUnlessPresenterThrows()
    {
        var failure = new InvalidOperationException("disk full");
        var loggedWhenPresented = new List<Exception>();
        ShutdownCoordinator okPresenterCoordinator = new(
            new FakeBackupService(_ => Task.FromException<BackupManifest>(failure)),
            _ => { },
            loggedWhenPresented.Add,
            presentBackupFailure: _ => Task.CompletedTask);

        await okPresenterCoordinator.RequestCloseAsync(() => { });
        Assert.Empty(loggedWhenPresented);

        var presenterError = new InvalidOperationException("dialog failed");
        var loggedWhenThrowing = new List<Exception>();
        ShutdownCoordinator throwingPresenterCoordinator = new(
            new FakeBackupService(_ => Task.FromException<BackupManifest>(failure)),
            _ => { },
            loggedWhenThrowing.Add,
            presentBackupFailure: _ => Task.FromException(presenterError));

        await throwingPresenterCoordinator.RequestCloseAsync(() => { });
        Assert.Equal([failure, presenterError], loggedWhenThrowing);
    }

    [Fact]
    public async Task ShellWindowClosingWhenLifecycleIsClosingSkipsDirtyGuardAndDisposesViewModel()
    {
        ResxLocalizer localizer = new();
        WpfMessageService wpfMessages = new(localizer);
        List<(string Message, MessageSeverity Severity)> fallbackToasts = [];
        wpfMessages.NoSurfaceFallback = (msg, sev) => fallbackToasts.Add((msg, sev));

        NavigationService navigation = new(
            wpfMessages,
            localizer,
            new PageRegistry(),
            FakeModuleAvailability.AllAvailable(),
            TestActorProvider.Admin());
        navigation.RegisterFactory("students-list", () => new DirtyPage());
        Assert.True(await navigation.NavigateAsync("students-list"));

        var lifecycle = new DatabaseLifecycle();
        lifecycle.MarkOpen();
        lifecycle.MarkRestoring();
        lifecycle.MarkClosing();

        bool closed = false;
        var backup = new FakeBackupService(_ => Task.FromResult(Manifest));
        WpfTestApp.Run(() =>
        {
            ShellViewModel shell = NewShell(navigation, wpfMessages);
            ShutdownCoordinator coordinator = new(backup, _ => { }, ex => throw ex, lifecycle);
            ShellWindow window = new(coordinator, navigation, lifecycle: lifecycle)
            {
                DataContext = shell,
                Width = 800,
                Height = 600,
                ShowInTaskbar = false,
            };
            window.Closed += (_, _) => closed = true;
            window.Show();
            window.Close();

            Assert.True(closed);
            Assert.Equal(0, backup.CreateCalls);

            wpfMessages.Toast("late warning", MessageSeverity.Warning);
            Assert.Empty(shell.Toasts);
            Assert.Equal([("late warning", MessageSeverity.Warning)], fallbackToasts);
        });
    }

    [Fact]
    public void ShellWindowClosingReportsAsyncExceptionsToErrorSink()
    {
        var sink = new Pencil2.App.Tests.TestDoubles.RecordingErrorSink();
        var throwingNav = new ThrowingLeaveNavigationService();
        bool closed = false;

        WpfTestApp.Run(() =>
        {
            ShellViewModel shell = NewShell();
            var backup = new FakeBackupService(_ => Task.FromResult(Manifest));
            ShutdownCoordinator coordinator = new(backup, _ => { }, ex => throw ex);
            ShellWindow window = new(coordinator, throwingNav, errors: sink)
            {
                DataContext = shell,
                Width = 800,
                Height = 600,
                ShowInTaskbar = false,
            };
            window.Closed += (_, _) => closed = true;
            window.Show();
            window.Close();
            window.UpdateLayout();

            Assert.Single(sink.Reported);
            Assert.IsType<InvalidOperationException>(sink.Reported[0]);

            // Allow clean close so no window lingers on WpfTestApp.
            throwingNav.ThrowOnLeave = false;
            window.Close();
            PumpUntil(() => closed, TimeSpan.FromSeconds(10));
            Assert.True(closed);
        });
    }

    private sealed class ThrowingLeaveNavigationService : INavigationService
    {
        public bool ThrowOnLeave { get; set; } = true;
        public string? CurrentPageId => null;
        public object? CurrentViewModel => null;
        public IReadOnlyCollection<string> RegisteredPageIds => [];
        public event EventHandler<string>? Navigated { add { } remove { } }
        public void RegisterFactory(string pageId, Func<object> viewModelFactory) { }
        public Task<bool> CanLeaveAsync(CancellationToken ct = default) =>
            ThrowOnLeave ? Task.FromException<bool>(new InvalidOperationException("leave guard boom")) : Task.FromResult(true);
        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default) => Task.FromResult(false);
    }

    private static void PumpUntil(Func<bool> done, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        DispatcherFrame frame = new();
        DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            if (done() || DateTime.UtcNow > deadline)
            {
                timer.Stop();
                frame.Continue = false;
            }
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static ShellViewModel NewShell(
        INavigationService? navigation = null,
        IMessageService? messages = null)
    {
        ResxLocalizer localizer = new();
        messages ??= new WpfMessageService(localizer);
        PageRegistry registry = new();
        IModuleAvailability availability = FakeModuleAvailability.UnavailablePagePorts();
        if (navigation is null)
        {
            NavigationService created = new(
                messages,
                localizer,
                registry,
                availability,
                TestActorProvider.Admin());
            PageRegistrations.RegisterFactories(created, _ => new object());
            navigation = created;
        }

        return new ShellViewModel(
            registry, navigation, messages, new ThemeManager(), localizer,
            new Pencil2.App.Common.Mvvm.CommandErrorSink(messages, localizer),
            availability, null, schoolYears: null, role: "directeur");
    }

    private sealed class ConfirmMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public int ConfirmCalls { get; private set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmCalls++;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info)
        {
        }

        public ILoadingHandle Loading(string message) => throw new NotSupportedException();

        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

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
        public bool IsDirty => true;
        public string DirtyMessageKey => "Nav.UnsavedMessage";
    }

    private sealed class FakeBackupService(Func<CancellationToken, Task<BackupManifest>> create) : IBackupService
    {
        public int CreateCalls;
        public BackupReason? LastReason;
        public CancellationToken LastToken;

        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<BackupManifest> CreateBackupAsync(CancellationToken cancellationToken = default) =>
            CreateBackupAsync(BackupReason.Routine, cancellationToken);

        public Task<BackupManifest> CreateBackupAsync(
            BackupReason reason = BackupReason.Routine,
            CancellationToken cancellationToken = default)
        {
            LastReason = reason;
            LastToken = cancellationToken;
            Interlocked.Increment(ref CreateCalls);
            Started.TrySetResult();
            return create(cancellationToken);
        }

        public Task<BackupManifest> ExportBackupAsync(string destinationDirectory, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<BackupValidationResult> ValidateBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IReadOnlyList<BackupManifest> ListBackups() => throw new NotSupportedException();

        public void SweepStaleRestoreStaging() { }
    }
}
