using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Tests.TestDoubles;
using Xunit;

namespace Pencil2.App.Tests.Common;

/// <summary>Task 14: guarded commands surface failures and stay re-executable.</summary>
public sealed class PageViewModelTests
{
    [Fact]
    public async Task GuardedCommandReportsFailureAndBecomesReExecutable()
    {
        RecordingErrorSink sink = new();
        TestPageViewModel vm = new(sink);
        int calls = 0;
        IAsyncRelayCommand command = vm.Run(async _ =>
        {
            calls++;
            await Task.Yield();
            throw new InvalidOperationException("boom");
        });

        await command.ExecuteAsync(null);
        await command.ExecuteAsync(null);

        Assert.Equal(2, calls);
        Assert.Equal(2, sink.Reported.Count);
        Assert.All(sink.Reported, error => Assert.IsType<InvalidOperationException>(error));
        Assert.True(command.CanExecute(null));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task GuardedCommandIgnoresCancellationAndKeepsBusyUntilTheBodyEnds()
    {
        RecordingErrorSink sink = new();
        TestPageViewModel vm = new(sink);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IAsyncRelayCommand command = vm.Run(async ct =>
        {
            await gate.Task.WaitAsync(ct);
            throw new OperationCanceledException(ct);
        });

        Task execution = command.ExecuteAsync(null);
        Assert.True(vm.IsBusy);

        gate.SetResult();
        await execution;

        Assert.Empty(sink.Reported);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task HttpTimeoutReachesTheErrorSinkAndReleasesBusyState()
    {
        RecordingErrorSink sink = new();
        using TestPageViewModel vm = new(sink);
        var timeout = new TaskCanceledException("Request timed out", new TimeoutException());
        await vm.Run(_ => Task.FromException(timeout)).ExecuteAsync(null);
        Assert.Same(timeout, Assert.Single(sink.Reported));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void DisposeCancelsThePageToken()
    {
        TestPageViewModel vm = new(new RecordingErrorSink());
        CancellationToken token = vm.TestPageToken;
        Assert.False(token.IsCancellationRequested);

        vm.Dispose();
        Assert.True(token.IsCancellationRequested);

        // Navigation may dispose a page more than once; the second call is a no-op.
        vm.Dispose();
    }

    [Fact]
    public void ReportErrorDelegatesToSink()
    {
        RecordingErrorSink sink = new();
        TestPageViewModel vm = new(sink);
        var ex = new InvalidOperationException("boom");
        vm.TestReportError(ex);
        Assert.Single(sink.Reported, ex);
    }

    [Fact]
    public void DescribeErrorDelegatesToSink()
    {
        RecordingErrorSink sink = new();
        TestPageViewModel vm = new(sink);
        var ex = new InvalidOperationException("boom");
        var error = vm.TestDescribeError(ex);
        Assert.Single(sink.Described, ex);
        Assert.Equal(ErrorKind.Unexpected, error.Kind);
    }

    [Fact]
    public void GuardedSyncCommandReportsFailureAndStaysExecutable()
    {
        RecordingErrorSink sink = new();
        TestPageViewModel vm = new(sink);
        int calls = 0;
        IRelayCommand command = vm.RunSync(() =>
        {
            calls++;
            throw new InvalidOperationException("boom");
        });

        command.Execute(null);
        command.Execute(null);

        Assert.Equal(2, calls);
        Assert.Equal(2, sink.Reported.Count);
        Assert.All(sink.Reported, error => Assert.IsType<InvalidOperationException>(error));
        Assert.True(command.CanExecute(null));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void GuardedSyncCommandIgnoresCancellation()
    {
        RecordingErrorSink sink = new();
        TestPageViewModel vm = new(sink);
        IRelayCommand command = vm.RunSync(() => throw new OperationCanceledException());

        command.Execute(null);

        Assert.Empty(sink.Reported);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void GuardedSyncCommandGenericPassesParameterThrough()
    {
        RecordingErrorSink sink = new();
        TestPageViewModel vm = new(sink);
        string? received = null;
        IRelayCommand<string?> command = vm.RunSync<string?>(param => received = param);

        command.Execute("test-param");

        Assert.Equal("test-param", received);
        Assert.Empty(sink.Reported);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task CreateGuardedAsyncCommandRoutesErrorsToSinkIgnoresCancellationAndPropagatesWithoutSink()
    {
        RecordingErrorSink sink = new();
        IAsyncRelayCommand guarded = PageViewModel.CreateGuardedAsyncCommand(
            sink,
            async _ =>
            {
                await Task.Yield();
                throw new InvalidOperationException("child boom");
            });

        await guarded.ExecuteAsync(null);
        Assert.Single(sink.Reported);
        Assert.IsType<InvalidOperationException>(sink.Reported[0]);

        IAsyncRelayCommand canceled = PageViewModel.CreateGuardedAsyncCommand(
            sink,
            _ => Task.FromCanceled(new CancellationToken(canceled: true)));

        await canceled.ExecuteAsync(null);
        Assert.Single(sink.Reported);

        IAsyncRelayCommand unguarded = PageViewModel.CreateGuardedAsyncCommand(
            null,
            async _ =>
            {
                await Task.Yield();
                throw new InvalidOperationException("raw boom");
            });

        await Assert.ThrowsAsync<InvalidOperationException>(() => unguarded.ExecuteAsync(null));
    }

    private sealed class TestPageViewModel(ICommandErrorSink sink) : PageViewModel(sink), IDisposable
    {
        public CancellationToken TestPageToken => PageToken;

        public IAsyncRelayCommand Run(Func<CancellationToken, Task> body) => GuardedCommand(body);
        public IRelayCommand RunSync(Action body, Func<bool>? canExecute = null) => GuardedSyncCommand(body, canExecute);
        public IRelayCommand<T> RunSync<T>(Action<T?> body, Predicate<T?>? canExecute = null) => GuardedSyncCommand<T>(body, canExecute);
        public void TestReportError(Exception ex) => ReportError(ex);
        public UserError TestDescribeError(Exception ex) => DescribeError(ex);
    }
}
