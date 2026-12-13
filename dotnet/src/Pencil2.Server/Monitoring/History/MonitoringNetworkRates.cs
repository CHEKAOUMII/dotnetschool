using System.Net.NetworkInformation;

namespace Pencil2.Server.Monitoring;

/// <summary>Traffic visible to the server's network namespace. Only rates leave this sampler.</summary>
internal sealed class MonitoringNetworkRates
{
    private readonly TimeProvider _clock;
    private readonly Func<Dictionary<string, (long Received, long Sent)>> _counters;
    private Dictionary<string, (long Received, long Sent)>? _previous;
    private long _lastTimestamp;

    internal MonitoringNetworkRates() : this(TimeProvider.System, ReadCounters) { }

    internal MonitoringNetworkRates(TimeProvider clock, Func<Dictionary<string, (long Received, long Sent)>> counters)
    {
        _clock = clock;
        _counters = counters;
    }

    internal (double? ReceiveBytesPerSecond, double? SendBytesPerSecond) Read()
    {
        try
        {
            var current = _counters();
            long timestamp = _clock.GetTimestamp();
            var previous = _previous;
            long last = _lastTimestamp;
            _previous = current;
            _lastTimestamp = timestamp;
            if (previous is null || current.Count == 0 || previous.Count != current.Count) { return default; }
            double seconds = _clock.GetElapsedTime(last, timestamp).TotalSeconds;
            if (seconds <= 0) { return default; }
            double received = 0;
            double sent = 0;
            foreach (var (key, value) in current)
            {
                if (!previous.TryGetValue(key, out var prior) || prior.Received < 0 || prior.Sent < 0 ||
                    value.Received < prior.Received || value.Sent < prior.Sent)
                {
                    return default;
                }
                received += value.Received - prior.Received;
                sent += value.Sent - prior.Sent;
            }
            return (received / seconds, sent / seconds);
        }
        catch (Exception)
        {
            // One inaccessible interface makes the total unknown. Restart from a fresh baseline.
            _previous = null;
            return default;
        }
    }

    private static Dictionary<string, (long Received, long Sent)> ReadCounters()
    {
        var counters = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
        foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) { continue; }
            var stats = adapter.GetIPStatistics();
            counters.Add(adapter.Id, (stats.BytesReceived, stats.BytesSent));
        }
        return counters;
    }
}
