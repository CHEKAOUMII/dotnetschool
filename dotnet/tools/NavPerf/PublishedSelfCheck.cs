namespace NavPerf;

internal static class PublishedSelfCheck
{
    public static int Run(HarnessLog log)
    {
        AssertInvariants();
        log.Info("published self-check passed");
        return 0;
    }

    public static void AssertInvariants()
    {
        if (!PublishedRoute.DefaultPageIds.SequenceEqual(["settings-school", "students-list", "settings-defaults"]))
        {
            throw new InvalidOperationException("phase-zero routes changed");
        }

        foreach (string pageId in PublishedRoute.DefaultPageIds)
        {
            _ = PublishedRoute.Require(pageId);
        }

        DateTime origin = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
        StageEvent[] events =
        [
            new(origin, 0, "hook", null, null, null, null, 0, 0),
            new(origin.AddMilliseconds(5), 5, "ConnectionOpened", 1.2, null, null, null, 0, 0),
            new(origin.AddMilliseconds(8), 8, "ConnectionOpened", 1700, null, null, null, 0, 0),
            new(origin.AddMilliseconds(20), 20, "CommandExecuting", null, null, null, "SELECT", 0, 0),
            new(origin.AddMilliseconds(24), 24, "CommandExecuted", 4, null, 25, "SELECT", 0, 0),
            new(origin.AddMilliseconds(25), 25, "DataReaderDisposing", null, 25, null, null, 0, 0),
            new(origin.AddMilliseconds(30), 30, "CommandExecuting", null, null, null, "SELECT", 0, 0),
            new(origin.AddMilliseconds(40), 40, "CommandExecuted", 80, null, 1, "SELECT", 0, 0),
            new(origin.AddMilliseconds(200), 200, "tick", null, null, null, null, 40, 1),
        ];

        TraceSummary summary = PublishedTraceMath.Summarize(events, origin, origin.AddSeconds(1));
        if (summary.LogicalOpens != 2 || summary.SlowLogicalOpens != 1 || summary.FastLogicalOpens != 1)
        {
            throw new InvalidOperationException(
                $"open classification logical={summary.LogicalOpens} slow={summary.SlowLogicalOpens} fast={summary.FastLogicalOpens}");
        }

        if (Math.Abs((summary.FirstOpenMs ?? 0) - 1.2) > 0.01)
        {
            throw new InvalidOperationException("first open did not have the expected shorter duration");
        }

        if (summary.Commands != 2 || summary.Reads != 25)
        {
            throw new InvalidOperationException($"commands={summary.Commands} reads={summary.Reads}");
        }

        if (summary.CommandDurationSumMs <= summary.CommandWallMs)
        {
            throw new InvalidOperationException("overlapping command durations were folded into the wall clock");
        }

        if (summary.JitEvents != 40 || summary.GcSuspends != 1 || !summary.HookSeen)
        {
            throw new InvalidOperationException("runtime tick window was not counted from the hook mark");
        }

        const string jsonl = """
            {"kind":"mark","utc":"2026-12-08T00:00:00.0000000Z","ms":0,"name":"hook"}
            {"kind":"stage","utc":"2026-12-08T00:00:00.0100000Z","ms":10,"name":"ConnectionOpened","durationMs":1700,"id":"abc"}
            {"kind":"tick","utc":"2026-12-08T00:00:01.0000000Z","ms":1000,"jit":3,"gcSuspend":0}
            """;
        IReadOnlyList<StageEvent> parsed = PublishedTraceMath.Parse(jsonl);
        TraceSummary parsedSummary = PublishedTraceMath.Summarize(parsed, null, null);
        if (parsedSummary.SlowLogicalOpens != 1 || parsedSummary.JitEvents != 3 || !parsedSummary.HookSeen)
        {
            throw new InvalidOperationException("jsonl parse did not preserve slow open and JIT tick");
        }

        Options options = Options.Parse(["--published", "--self-check", "--no-return"]);
        if (!options.Published || !options.SelfCheck || options.MeasureReturn || options.RunReconcile || options.Iterations != 1)
        {
            throw new InvalidOperationException("published flags were not parsed as a fresh-process run");
        }
    }
}
