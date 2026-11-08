// D-RF8: a password-slot promotion rekeys the live database file, so it must
// hold the exclusive side of the database gate; a concurrent shared flow
// defers it. Staging and owner queries never touch the database and must not
// need the gate (they work even while the lifecycle is Locked).
using Pencil2.Application.SettingsMin;
using Pencil2.App.Services;
using Xunit;

namespace Pencil2.App.Tests.Services;

public sealed class GatedDatabaseKeySlotTests
{
    private sealed class RecordingSlot : IDatabaseKeyPasswordSlot
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Promotes;

        public Task<long> GetOwnerUserIdAsync(CancellationToken ct = default) => Task.FromResult(0L);

        public Task<bool> StagePasswordAsync(long userId, string newPassword, CancellationToken ct = default) =>
            Task.FromResult(true);

        public async Task<bool> PromoteStagedPasswordAsync(long userId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Promotes);
            Entered.SetResult();
            return true;
        }
    }

    [Fact]
    public async Task PromoteWaitsForAnInFlightSharedEntry()
    {
        var lifecycle = new DatabaseLifecycle();
        lifecycle.MarkOpen();
        var inner = new RecordingSlot();
        var slot = new GatedDatabaseKeySlot(inner, lifecycle);

        await using IAsyncDisposable lease = await lifecycle.EnterSharedAsync(CancellationToken.None);
        Task<bool> promote = slot.PromoteStagedPasswordAsync(1, CancellationToken.None);

        Assert.False(promote.IsCompleted);
        Assert.False(inner.Entered.Task.IsCompleted);

        await lease.DisposeAsync();
        Assert.True(await promote);
        Assert.Equal(1, inner.Promotes);
        Assert.Equal(DatabaseLifecycleState.Open, lifecycle.State);
    }

    [Fact]
    public async Task StageAndGetOwnerDoNotTakeTheGate()
    {
        var lifecycle = new DatabaseLifecycle();
        var inner = new RecordingSlot();
        var slot = new GatedDatabaseKeySlot(inner, lifecycle);

        Assert.Equal(0, await slot.GetOwnerUserIdAsync());
        Assert.True(await slot.StagePasswordAsync(1, "new-password"));
        Assert.Equal(0, inner.Promotes);
    }
}
