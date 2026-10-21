using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Xunit;

namespace Pencil2.App.Tests.Common;

/// <summary>Task 14: guarded commands surface failures and stay re-executable.</summary>
public sealed class PageViewModelTests
{
    [Fact]
    public async Task GuardedCommandReportsFailureAndBecomesReExecutable()
    {
        RecordingSink sink = new();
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
        RecordingSink sink = new();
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

    private sealed class TestPageViewModel(ICommandErrorSink sink) : PageViewModel(sink)
    {
        public IAsyncRelayCommand Run(Func<CancellationToken, Task> body) => GuardedCommand(body);
    }

    private sealed class RecordingSink : ICommandErrorSink
    {
        public List<Exception> Reported { get; } = [];

        public void Report(Exception exception) => Reported.Add(exception);
    }
}
