namespace Pencil2.Server.Monitoring;

/// <summary>
/// Pure transition rules between consecutive sampled points. The first observed
/// point is a baseline, not a transition, so startup never fabricates an event.
/// </summary>
public static class MonitoringHistoryEventRules
{
    public static IReadOnlyList<MonitoringHistoryEvent> Transitions(
        MonitoringHistoryPoint? previous, MonitoringHistoryPoint current)
    {
        if (previous is null)
        {
            return [];
        }

        var events = new List<MonitoringHistoryEvent>(3);
        if (current.StartedAtUtc != previous.StartedAtUtc)
        {
            events.Add(new MonitoringHistoryEvent(current.MeasuredAtUtc, "process", "restarted"));
        }

        if (current.ServiceAvailable != previous.ServiceAvailable)
        {
            events.Add(new MonitoringHistoryEvent(
                current.MeasuredAtUtc, "service", current.ServiceAvailable ? "available" : "unavailable"));
        }

        string previousDatabase = DatabaseStatus(previous.DatabaseReady);
        string currentDatabase = DatabaseStatus(current.DatabaseReady);
        if (!string.Equals(previousDatabase, currentDatabase, StringComparison.Ordinal))
        {
            events.Add(new MonitoringHistoryEvent(current.MeasuredAtUtc, "database", currentDatabase));
        }

        return events;
    }

    private static string DatabaseStatus(bool? databaseReady) => databaseReady switch
    {
        true => "ready",
        false => "not-ready",
        _ => "unknown"
    };
}
