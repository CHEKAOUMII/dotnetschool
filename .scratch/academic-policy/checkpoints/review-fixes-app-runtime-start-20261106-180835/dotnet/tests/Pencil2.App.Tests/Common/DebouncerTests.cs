using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common.Mvvm;
using Xunit;

namespace Pencil2.App.Tests.Common;

/// <summary>Task 14: the shared debouncer runs only the last action and never loses failures.
/// Task 22: the clock is a FakeTimeProvider, so tests advance time instead of sleeping.</summary>
public sealed class DebouncerTests
{
    [Fact]
    public async Task OnlyTheLastActionInTheWindowRuns()
    {
        var time = new FakeTimeProvider();
        using var debouncer = new Debouncer(TimeSpan.FromMilliseconds(30), timeProvider: time);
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

        time.Advance(TimeSpan.FromMilliseconds(30));

        Assert.False(firstRan);
        await secondRan.Task;
        await debouncer.Pending;
    }

    [Fact]
    public async Task ActionFailuresAreObservedAndDoNotFaultThePendingTask()
    {
        var time = new FakeTimeProvider();
        List<Exception> observed = [];
        using var debouncer = new Debouncer(TimeSpan.FromMilliseconds(10), observed.Add, time);

        debouncer.Debounce(_ => throw new InvalidOperationException("boom"));

        time.Advance(TimeSpan.FromMilliseconds(10));

        // Must complete (not throw): the failure went to the observer.
        await debouncer.Pending;

        Assert.Single(observed);
        Assert.IsType<InvalidOperationException>(observed[0]);
    }

    [Fact]
    public async Task CancelDropsThePendingActionButKeepsTheDebouncerUsable()
    {
        var time = new FakeTimeProvider();
        using var debouncer = new Debouncer(TimeSpan.FromMilliseconds(30), timeProvider: time);
        bool ran = false;

        debouncer.Debounce(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        });
        debouncer.Cancel();

        await debouncer.Pending;
        time.Advance(TimeSpan.FromMilliseconds(30));
        Assert.False(ran);

        var secondRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        debouncer.Debounce(_ =>
        {
            secondRan.SetResult();
            return Task.CompletedTask;
        });
        time.Advance(TimeSpan.FromMilliseconds(30));
        await secondRan.Task;
    }

    [Fact]
    public async Task DisposeCancelsThePendingAction()
    {
        var time = new FakeTimeProvider();
        var debouncer = new Debouncer(TimeSpan.FromMilliseconds(30), timeProvider: time);
        bool ran = false;

        debouncer.Debounce(_ =>
        {
            ran = true;
            return Task.CompletedTask;
        });
        debouncer.Dispose();

        await debouncer.Pending;
        time.Advance(TimeSpan.FromMilliseconds(30));

        Assert.False(ran);
    }
}
