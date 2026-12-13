using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringNetworkRatesTests
{
    private sealed class Clock : TimeProvider
    {
        public override long TimestampFrequency => 1;
        public long Timestamp { get; set; }
        public override long GetTimestamp() => Timestamp;
    }

    [Fact]
    public void AggregatesDeltasAndSeparatesIdleFromUnknown()
    {
        var clock = new Clock();
        long n = 0;
        var rates = new MonitoringNetworkRates(clock, () => new()
        {
            ["one"] = (1000 + n, 900 + 2 * n),
            ["two"] = (800 + 2 * n, 100 + n)
        });
        Assert.Null(rates.Read().ReceiveBytesPerSecond);
        n = 120;
        clock.Timestamp += 30;
        var measured = rates.Read();
        Assert.Equal(12d, measured.ReceiveBytesPerSecond);
        Assert.Equal(12d, measured.SendBytesPerSecond);
        clock.Timestamp += 50;
        Assert.Equal(0d, rates.Read().ReceiveBytesPerSecond);
        Assert.Null(rates.Read().SendBytesPerSecond);
    }

    [Fact]
    public void InterfaceChangesCounterResetsAndReadFailuresRequireNewBaselines()
    {
        var clock = new Clock();
        var samples = new Queue<Dictionary<string, (long, long)>?>();
        samples.Enqueue(new() { ["a"] = (100, 100) });
        samples.Enqueue(new() { ["b"] = (200, 200) });
        samples.Enqueue(new() { ["b"] = (10, 201) });
        samples.Enqueue(null);
        samples.Enqueue(new() { ["b"] = (300, 300) });
        samples.Enqueue(new() { ["b"] = (320, 350) });
        var rates = new MonitoringNetworkRates(clock, () => samples.Dequeue() ?? throw new IOException());
        for (int i = 0; i < 5; i++)
        {
            clock.Timestamp += 10;
            var reading = rates.Read();
            Assert.Null(reading.ReceiveBytesPerSecond);
            Assert.Null(reading.SendBytesPerSecond);
        }
        clock.Timestamp += 10;
        var valid = rates.Read();
        Assert.Equal(2d, valid.ReceiveBytesPerSecond);
        Assert.Equal(5d, valid.SendBytesPerSecond);
    }
}
