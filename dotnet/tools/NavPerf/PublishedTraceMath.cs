using System.Globalization;
using System.Text.Json;

namespace NavPerf;

internal readonly record struct StageEvent(
    DateTime Utc,
    double ElapsedMs,
    string Name,
    double? DurationMs,
    int? ReadCount,
    int? RecordsAffected,
    string? SqlKind,
    int JitCount,
    int GcSuspendCount);

internal sealed record TraceSummary(
    int LogicalOpens,
    int SlowLogicalOpens,
    int FastLogicalOpens,
    double? FirstOpenMs,
    double MaxOpenMs,
    int Commands,
    int Reads,
    double CommandDurationSumMs,
    double CommandWallMs,
    double MaxCommandMs,
    string? SlowestSqlKind,
    IReadOnlyDictionary<string, int> CommandsByKind,
    int QueryCompilations,
    int ContextInitializations,
    int ServiceProvidersCreated,
    int JitEvents,
    int GcSuspends,
    bool HookSeen);

internal static class PublishedTraceMath
{
    /// <summary>
    /// A threshold for the EF diagnostic interval. Connection initialization may continue
    /// in interceptors after the event, and this event does not classify native handles.
    /// </summary>
    public const double SlowOpenThresholdMs = 50;

    public static IReadOnlyList<StageEvent> Parse(string jsonl)
    {
        List<StageEvent> events = [];
        foreach (string raw in jsonl.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            string kind = ReadString(root, "kind") ?? string.Empty;
            DateTime utc = ReadUtc(root);
            double elapsed = ReadDouble(root, "ms") ?? 0;
            if (kind == "tick")
            {
                events.Add(new StageEvent(
                    utc,
                    elapsed,
                    "tick",
                    null,
                    null,
                    null,
                    null,
                    ReadInt(root, "jit") ?? 0,
                    ReadInt(root, "gcSuspend") ?? 0));
                continue;
            }

            if (kind is not ("stage" or "mark"))
            {
                continue;
            }

            events.Add(new StageEvent(
                utc,
                elapsed,
                ReadString(root, "name") ?? string.Empty,
                ReadDouble(root, "durationMs"),
                ReadInt(root, "readCount"),
                ReadInt(root, "recordsAffected"),
                ReadString(root, "sql"),
                0,
                0));
        }

        return events;
    }

    public static TraceSummary Summarize(
        IReadOnlyList<StageEvent> events,
        DateTime? windowStart,
        DateTime? windowEnd,
        double slowOpenThresholdMs = SlowOpenThresholdMs)
    {
        bool InWindow(StageEvent stage)
        {
            if (windowStart is null && windowEnd is null)
            {
                return true;
            }

            if (stage.Utc == default)
            {
                return false;
            }

            if (windowStart is not null && stage.Utc < windowStart.Value)
            {
                return false;
            }

            return windowEnd is null || stage.Utc <= windowEnd.Value;
        }

        List<StageEvent> opens = events.Where(stage => stage.Name == "ConnectionOpened" && InWindow(stage)).ToList();
        int slow = opens.Count(stage => (stage.DurationMs ?? 0) >= slowOpenThresholdMs);
        int fast = opens.Count - slow;
        StageEvent? firstOpen = opens.OrderBy(stage => stage.Utc).Cast<StageEvent?>().FirstOrDefault();

        List<StageEvent> executed = events.Where(stage => stage.Name == "CommandExecuted" && InWindow(stage)).ToList();
        List<StageEvent> executing = events.Where(stage => stage.Name == "CommandExecuting" && InWindow(stage)).ToList();
        double wall = 0;
        if (executed.Count > 0)
        {
            DateTime start = executing.Count > 0
                ? executing.Min(stage => stage.Utc)
                : executed.Min(stage => stage.Utc);
            DateTime end = executed.Max(stage => stage.Utc);
            wall = Math.Max(0, (end - start).TotalMilliseconds);
        }

        StageEvent? slowest = executed
            .OrderByDescending(stage => stage.DurationMs ?? 0)
            .Cast<StageEvent?>()
            .FirstOrDefault();
        Dictionary<string, int> byKind = executed
            .GroupBy(stage => stage.SqlKind ?? "UNKNOWN")
            .ToDictionary(group => group.Key, group => group.Count());

        int reads = events.Where(stage => stage.Name == "DataReaderDisposing" && InWindow(stage))
            .Sum(stage => stage.ReadCount ?? 0);
        if (reads == 0)
        {
            reads = executed.Sum(stage => Math.Max(0, stage.RecordsAffected ?? 0));
        }

        int jitBaseline = events
            .Where(stage => stage.Name == "tick" && windowStart is not null && stage.Utc != default && stage.Utc < windowStart.Value)
            .Select(stage => stage.JitCount)
            .DefaultIfEmpty(0)
            .Max();
        int jitEnd = events.Where(stage => stage.Name == "tick" && InWindow(stage))
            .Select(stage => stage.JitCount)
            .DefaultIfEmpty(windowStart is null ? 0 : jitBaseline)
            .Max();
        int gcBaseline = events
            .Where(stage => stage.Name == "tick" && windowStart is not null && stage.Utc != default && stage.Utc < windowStart.Value)
            .Select(stage => stage.GcSuspendCount)
            .DefaultIfEmpty(0)
            .Max();
        int gcEnd = events.Where(stage => stage.Name == "tick" && InWindow(stage))
            .Select(stage => stage.GcSuspendCount)
            .DefaultIfEmpty(windowStart is null ? 0 : gcBaseline)
            .Max();

        return new TraceSummary(
            LogicalOpens: opens.Count,
            SlowLogicalOpens: slow,
            FastLogicalOpens: fast,
            FirstOpenMs: firstOpen?.DurationMs,
            MaxOpenMs: opens.Count == 0 ? 0 : opens.Max(stage => stage.DurationMs ?? 0),
            Commands: executed.Count,
            Reads: reads,
            CommandDurationSumMs: executed.Sum(stage => stage.DurationMs ?? 0),
            CommandWallMs: wall,
            MaxCommandMs: slowest?.DurationMs ?? 0,
            SlowestSqlKind: slowest?.SqlKind,
            CommandsByKind: byKind,
            QueryCompilations: events.Count(stage => stage.Name == "QueryCompilationStarting" && InWindow(stage)),
            ContextInitializations: events.Count(stage => stage.Name == "ContextInitialized" && InWindow(stage)),
            ServiceProvidersCreated: events.Count(stage => stage.Name == "ServiceProviderCreated" && InWindow(stage)),
            JitEvents: Math.Max(0, jitEnd - (windowStart is null ? 0 : jitBaseline)),
            GcSuspends: Math.Max(0, gcEnd - (windowStart is null ? 0 : gcBaseline)),
            HookSeen: events.Any(stage => stage.Name == "hook"));
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int number)
            ? number
            : null;

    private static double? ReadDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static DateTime ReadUtc(JsonElement root)
    {
        string? text = ReadString(root, "utc");
        return text is not null
            && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime parsed)
            ? parsed
            : default;
    }
}
