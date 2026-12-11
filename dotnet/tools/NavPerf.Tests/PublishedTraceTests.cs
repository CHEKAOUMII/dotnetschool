using NavPerf;
using Xunit;

namespace NavPerf.Tests;

public class PublishedTraceTests
{
    [Fact]
    public void SelfCheckCoversClassificationAndPublishedFlags() =>
        PublishedSelfCheck.AssertInvariants();

    [Fact]
    public void PhaseZeroRoutesStayOnTheThreeMeasuredDestinations()
    {
        Assert.Equal(3, PublishedRoute.DefaultPageIds.Count);
        Assert.Equal("settings-school", PublishedRoute.DefaultPageIds[0]);
        Assert.Equal("students-list", PublishedRoute.DefaultPageIds[1]);
        Assert.Equal("settings-defaults", PublishedRoute.DefaultPageIds[2]);
        Assert.Equal(FirstUsefulSignal.TextValue, PublishedRoute.Require("settings-school").Signal);
        Assert.Equal("عرض ملف التلميذ", PublishedRoute.Require("students-list").OpenRecordPrefix);
        Assert.Equal("تبويب عدد الفروض", PublishedRoute.Require("settings-defaults").TabProbeName);
    }

    [Fact]
    public void PooledAndSlowLogicalOpensStayDistinctFromCommandWallClock()
    {
        DateTime origin = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
        StageEvent[] events =
        [
            new(origin.AddMilliseconds(1), 1, "ConnectionOpened", 1.2, null, null, null, 0, 0),
            new(origin.AddMilliseconds(2), 2, "ConnectionOpened", 1700, null, null, null, 0, 0),
            new(origin.AddMilliseconds(10), 10, "CommandExecuted", 4, null, 10, "SELECT", 0, 0),
            new(origin.AddMilliseconds(12), 12, "DataReaderDisposing", null, 10, null, null, 0, 0),
            new(origin.AddMilliseconds(30), 30, "CommandExecuted", 90, null, 1, "PRAGMA", 0, 0),
        ];

        TraceSummary summary = PublishedTraceMath.Summarize(events, origin, origin.AddSeconds(1));

        Assert.Equal(2, summary.LogicalOpens);
        Assert.Equal(1, summary.SlowLogicalOpens);
        Assert.Equal(1, summary.FastLogicalOpens);
        Assert.Equal(10, summary.Reads);
        Assert.Equal(94, summary.CommandDurationSumMs, 3);
        Assert.True(summary.CommandWallMs < summary.CommandDurationSumMs);
    }
}
