using Pencil2.App.Common.Mvvm;
using Xunit;

namespace Pencil2.App.Tests.Common;

/// <summary>Task 14: the shared debouncer runs only the last action and never loses failures.</summary>
public sealed class DebouncerTests
{
    [Fact]
    public async Task OnlyTheLastActionInTheWindowRuns()
    {
        using var debouncer = new Debouncer(TimeSpan.FromMilliseconds(30));
        bool firstRan = false;
        var secondRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        debouncer.Debounce(_ =>
        {
            firstRan = true;
            return Task.CompletedTask;
        });
        debouncer.Debounce(_ =>
        {
            secondRan.SetResult();
            return Task.CompletedTask;
        });

        await secondRan.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await debouncer.Pending.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(firstRan);
    }

    [Fact]
    public async Task ActionFailuresAreObservedAndDoNotFaultThePendingTask()
    {
        List<Exception> observed = [];
        using var debouncer = new Debouncer(TimeSpan.FromMilliseconds(10), observed.Add);

        debouncer.Debounce(_ => throw new InvalidOperationException("boom"));

        // Must complete (not throw): the failure went to the observer.
        await debouncer.Pending.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(observed);
        Assert.IsType<InvalidOperationException>(observed[0]);
    }

    [Fact]
    public async Task CancelDropsThePendingActionButKeepsTheDebouncerUsable()
    {
        using var debouncer = new Debouncer(TimeSpan.FromMilliseconds(30));
        bool ran = false;

        debouncer.Debounce(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        });
        debouncer.Cancel();

        await debouncer.Pending.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        Assert.False(ran);

        var secondRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        debouncer.Debounce(_ =>
        {
            secondRan.SetResult();
            return Task.CompletedTask;
        });
        await secondRan.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task DisposeCancelsThePendingAction()
    {
        var debouncer = new Debouncer(TimeSpan.FromMilliseconds(30));
        bool ran = false;

        debouncer.Debounce(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        });
        debouncer.Dispose();

        await debouncer.Pending.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        Assert.False(ran);
    }
}
