namespace Pencil2.Server.Monitoring;

/// <summary>
/// Opt-in settings for the monitoring history store. History stays off unless
/// <c>Monitoring:HistoryEnabled</c> is true and a separate
/// <c>Monitoring:HistoryConnectionString</c> is configured.
/// </summary>
public sealed class MonitoringHistoryOptions
{
    public const int DefaultMaxWindowMinutes = 60;
    public const int MaxWindowMinutes = 30 * 24 * 60;

    public bool Enabled { get; init; }

    /// <summary>Connection string of the dedicated monitoring store. Never logged or returned.</summary>
    public string? ConnectionString { get; init; }

    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Fixed 30-day retention; points and events older than this are purged.</summary>
    public TimeSpan Retention { get; init; } = TimeSpan.FromDays(30);

    public int MaxPoints { get; init; } = 2000;

    public int MaxEvents { get; init; } = 500;

    internal bool IsUsable => Enabled && !string.IsNullOrWhiteSpace(ConnectionString);

    internal static MonitoringHistoryOptions FromConfiguration(IConfiguration configuration)
    {
        bool enabled = bool.TryParse(configuration["Monitoring:HistoryEnabled"], out bool parsedEnabled)
            && parsedEnabled;
        string? connectionString = configuration["Monitoring:HistoryConnectionString"];
        int intervalSeconds = ParseInt(configuration["Monitoring:HistorySampleIntervalSeconds"], 60);
        int maxPoints = ParseInt(configuration["Monitoring:HistoryMaxPoints"], 2000);
        int maxEvents = ParseInt(configuration["Monitoring:HistoryMaxEvents"], 500);
        return new MonitoringHistoryOptions
        {
            Enabled = enabled,
            ConnectionString = string.IsNullOrWhiteSpace(connectionString) ? null : connectionString,
            SampleInterval = TimeSpan.FromSeconds(Math.Clamp(intervalSeconds, 10, 3600)),
            Retention = TimeSpan.FromDays(30),
            MaxPoints = Math.Clamp(maxPoints, 100, 10000),
            MaxEvents = Math.Clamp(maxEvents, 10, 5000)
        };
    }

    private static int ParseInt(string? raw, int fallback) =>
        int.TryParse(raw, out int value) ? value : fallback;
}
