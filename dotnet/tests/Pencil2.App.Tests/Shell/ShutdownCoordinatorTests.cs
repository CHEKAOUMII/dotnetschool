// Task 18: closing the shell shows a busy overlay and awaits the encrypted
// backup off the UI thread before the window closes.
using System.Windows;
using System.Windows.Threading;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.Theming;
using Pencil2.Infrastructure.Backup;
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
        await Task.Delay(50);

        Assert.False(pending.IsCompleted);
        Assert.Equal([true], overlay);
        Assert.Equal(0, closes);
        Assert.False(coordinator.BackupAttempted);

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
        await Task.Delay(50);
        Task<bool> second = coordinator.RequestCloseAsync(() => closes++);

        Assert.False(await second);
        Assert.False(first.IsCompleted);

        gate.SetResult(Manifest);
        Assert.False(await first);

        Assert.Equal(1, backup.CreateCalls);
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
        Exception? failure = null;
        var overlay = new List<bool>();
        bool closed = false;
        bool overlayVisibleDuringBackup = false;
        Thread thread = new(() =>
        {
            try
            {
                // No Application instance: a shut-down one from another test would make
                // `new Application()` throw, and the window runs on this dispatcher.
                ShellViewModel shell = NewShell();
                var backup = new FakeBackupService(async ct =>
                {
                    await Task.Delay(200, ct);
                    return Manifest;
                });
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

                PumpUntil(() => closed, TimeSpan.FromSeconds(15));
                Assert.True(closed);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.True(overlayVisibleDuringBackup);
        Assert.Equal([true, false], overlay);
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

    private static ShellViewModel NewShell()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        NavigationService navigation = new(messages, localizer);
        PageRegistrations.RegisterFactories(navigation, _ => new object());
        return new ShellViewModel(
            new PageRegistry(), navigation, messages, new ThemeManager(), localizer,
            new Pencil2.App.Common.Mvvm.CommandErrorSink(messages), null, schoolYears: null, role: "admin");
    }

    private sealed class FakeBackupService(Func<CancellationToken, Task<BackupManifest>> create) : IBackupService
    {
        public int CreateCalls;

        public Task<BackupManifest> CreateBackupAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref CreateCalls);
            return create(cancellationToken);
        }

        public Task<BackupValidationResult> ValidateBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RestoreBackupAsync(string backupPath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IReadOnlyList<BackupManifest> ListBackups() => throw new NotSupportedException();
    }
}
