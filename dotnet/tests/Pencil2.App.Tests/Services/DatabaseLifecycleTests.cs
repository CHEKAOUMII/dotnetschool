// Task 9 / D-RF8: the process-wide database gate is writer-preferring, so a
// waiting backup or restore is never starved by new readers, and re-entrant
// shared work in the same async flow does not deadlock behind that writer.
using Pencil2.App.Services;
using Xunit;

namespace Pencil2.App.Tests.Services;

public sealed class DatabaseLifecycleTests
{
    [Fact]
    public void StateFollowsTheLifecycleMachine()
    {
        var lifecycle = new DatabaseLifecycle();

        Assert.Equal(DatabaseLifecycleState.Locked, lifecycle.State);

        lifecycle.MarkOpen();
        Assert.Equal(DatabaseLifecycleState.Open, lifecycle.State);

        lifecycle.MarkBackingUp();
        Assert.Equal(DatabaseLifecycleState.BackingUp, lifecycle.State);

        lifecycle.MarkOpen();
        lifecycle.MarkRestoring();
        Assert.Equal(DatabaseLifecycleState.Restoring, lifecycle.State);

        lifecycle.MarkClosing();
        Assert.Equal(DatabaseLifecycleState.Closing, lifecycle.State);
    }

    [Fact]
    public async Task ExclusiveEntryWaitsForAnInFlightSharedEntry()
    {
        var lifecycle = new DatabaseLifecycle();
        lifecycle.MarkOpen();
        var sharedEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseShared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task sharedFlow = Task.Run(async () =>
        {
            await using IAsyncDisposable lease = await lifecycle.EnterSharedAsync(CancellationToken.None);
            sharedEntered.SetResult();
            await releaseShared.Task;
        });

        await sharedEntered.Task;
        Task<IAsyncDisposable> exclusive = lifecycle.EnterExclusiveAsync(CancellationToken.None);

        Assert.False(exclusive.IsCompleted);

        releaseShared.SetResult();
        await sharedFlow;
        IAsyncDisposable exclusiveLease = await exclusive;
        Assert.Equal(DatabaseLifecycleState.Open, lifecycle.State);
        await exclusiveLease.DisposeAsync();
    }

    [Fact]
    public async Task SharedEntriesWaitWhileExclusiveIsHeld()
    {
        var lifecycle = new DatabaseLifecycle();
        lifecycle.MarkOpen();
        IAsyncDisposable exclusiveLease = await lifecycle.EnterExclusiveAsync(CancellationToken.None);

        Task<IAsyncDisposable> shared = lifecycle.EnterSharedAsync(CancellationToken.None);

        Assert.False(shared.IsCompleted);

        await exclusiveLease.DisposeAsync();
        IAsyncDisposable sharedLease = await shared;
        await sharedLease.DisposeAsync();
    }

    [Fact]
    public async Task NestedSharedWorkInTheSameFlowDoesNotBlockBehindAWaitingWriter()
    {
        var lifecycle = new DatabaseLifecycle();
        lifecycle.MarkOpen();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nestedCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task flow = lifecycle.RunSharedAsync(async ct =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            await lifecycle.RunSharedAsync(_ =>
            {
                nestedCompleted.SetResult();
                return Task.CompletedTask;
            }, ct);
        }, CancellationToken.None);

        await entered.Task;
        // Task 22: a signal replaces the sleep; the nested shared work below is
        // re-entrant, so it runs inline regardless of when the writer parks.
        var writerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<IAsyncDisposable> writer = Task.Run(async () =>
        {
            writerStarted.SetResult();
            return await lifecycle.EnterExclusiveAsync(CancellationToken.None);
        });
        await writerStarted.Task;
        await Task.Yield();

        release.SetResult();
        await flow.WaitAsync(TimeSpan.FromSeconds(5));
        await nestedCompleted.Task;
        IAsyncDisposable writerLease = await writer.WaitAsync(TimeSpan.FromSeconds(5));
        await writerLease.DisposeAsync();
    }
}
