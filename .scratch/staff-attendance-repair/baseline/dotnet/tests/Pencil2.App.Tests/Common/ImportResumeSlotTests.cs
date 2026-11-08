using Pencil2.App.Common.Session;
using Pencil2.Application.ImportCenter;
using Xunit;

namespace Pencil2.App.Tests.Common;

public sealed class ImportResumeSlotTests
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    [Fact]
    public void TakeReturnsThePendingHandOffOnlyOnce()
    {
        var clock = new MutableClock();
        ImportResumeSlot slot = new(clock);
        slot.Put(ImportKind.Grades, ["a.xlsx", "b.xlsx"]);

        (ImportKind Kind, IReadOnlyList<string> Paths)? first = slot.Take(MaxAge);
        (ImportKind Kind, IReadOnlyList<string> Paths)? second = slot.Take(MaxAge);

        Assert.NotNull(first);
        Assert.Equal(ImportKind.Grades, first.Value.Kind);
        Assert.Equal(["a.xlsx", "b.xlsx"], first.Value.Paths);
        Assert.Null(second);
    }

    [Fact]
    public void TakeDiscardsAnExpiredHandOff()
    {
        var clock = new MutableClock();
        ImportResumeSlot slot = new(clock);
        slot.Put(ImportKind.Grades, ["a.xlsx"]);
        clock.Now += MaxAge + TimeSpan.FromSeconds(1);

        Assert.Null(slot.Take(MaxAge));
        Assert.Null(slot.Take(MaxAge));
    }

    [Fact]
    public void ClearDropsThePendingHandOff()
    {
        ImportResumeSlot slot = new();
        slot.Put(ImportKind.Grades, ["a.xlsx"]);

        slot.Clear();

        Assert.Null(slot.Take(MaxAge));
    }

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
