// Task 18: closing the shell shows a busy overlay and awaits the encrypted
// backup off the UI thread before the window closes.
using System.Windows;
using System.Windows.Threading;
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
        NavigationService navigation = new(messages, localizer);
        navigation.RegisterFactory("dirty", () => new DirtyPage());
        Assert.True(await navigation.NavigateAsync("dirty"));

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
        if (navigation is null)
        {
            NavigationService created = new(messages, localizer);
            PageRegistrations.RegisterFactories(created, _ => new object());
            navigation = created;
        }

        return new ShellViewModel(
            new PageRegistry(), navigation, messages, new ThemeManager(), localizer,
            new Pencil2.App.Common.Mvvm.CommandErrorSink(messages, localizer),
            FakeModuleAvailability.UnavailablePagePorts(), null, schoolYears: null, role: "admin");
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

        public Task<BackupValidationResult> ValidateBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IReadOnlyList<BackupManifest> ListBackups() => throw new NotSupportedException();

        public void SweepStaleRestoreStaging() { }
    }
}
