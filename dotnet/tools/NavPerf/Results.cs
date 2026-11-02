// Structured measurement results produced by the harness; ReportWriter turns them
// into .scratch/navperf/harness/results.md.
namespace NavPerf;

/// <summary>One fixed-cost scenario: N repetitions of one operation.</summary>
internal sealed record OpenCost(
    string Name,
    int N,
    double MeanMs,
    double MinMs,
    double MaxMs,
    double MaxStallMs,
    double OpensPerOp);

/// <summary>Sync-under-async proof: one query path measured on the UI thread vs Task.Run.</summary>
internal sealed record SyncProof(
    string Name,
    int Runs,
    double MeanMs,
    double MaxStallMs,
    double OpensPerRun,
    string Mode);

/// <summary>Isolated view construction cost (BAML/XAML parse) for one page view type.</summary>
internal sealed record ViewCost(
    string PageId,
    double ColdMs,
    double WarmMeanMs,
    double WarmMaxMs,
    double MaxStallMs,
    string? Error);

/// <summary>One isolated navigation: server-side stages, no shell.</summary>
internal sealed record NavStageSample(
    string PageId,
    int Iteration,
    double VmMs,
    double DisposePrevMs,
    double LayoutMs,
    double ActivateMs,
    double ActivateSyncMs,
    double SettleMs,
    double TotalMs,
    double MaxStallMs,
    long EfOpens,
    bool HasActivation,
    string? Error);

/// <summary>Per-iteration trace for the fixed DB cost question (pool reuse vs KDF per open).</summary>
internal sealed record PerIterationTrace(
    string Name,
    IReadOnlyList<double> IterationsMs,
    IReadOnlyList<long> OpensPerIteration,
    double MaxStallMs);

/// <summary>KeepAlive simulation: swapping to an already-built view/VM instance (no BAML, no VM ctor).</summary>
internal sealed record CachedSwapSample(string PageId, int Iteration, double SwapMs, double MaxStallMs);

/// <summary>One direct service call the page activation makes (DB/data cost attribution).</summary>
internal sealed record DirectCallSample(string PageId, string Call, double Ms, int Rows, string? Error);

/// <summary>Activation measured with the page view attached vs detached (WPF binding-churn attribution).</summary>
internal sealed record AttachedDetachedSample(
    string PageId,
    string Mode,
    double TotalMs,
    double SyncPrefixMs,
    double MaxStallMs,
    long EfOpens,
    string? Error);

/// <summary>Reconciliation: same-process shell navigation vs fresh isolated activation vs Part4-style replacement.</summary>
internal sealed record ReconcileSample(
    string PageId,
    string Mode,
    double TotalMs,
    double SyncPrefixMs,
    double MaxStallMs,
    long EfOpens,
    string? Error);

/// <summary>One end-to-end navigation through the real ShellWindow + ShellViewModel.</summary>
internal sealed record E2eSample(
    string PageId,
    int Iteration,
    double SyncExecuteMs,
    double CommandCompleteMs,
    double ViewLoadedMs,
    double ActivationDoneMs,
    double TotalMs,
    double MaxStallMs,
    long EfOpens,
    string? Error);

internal sealed class ResultStore
{
    public List<OpenCost> OpenCosts { get; } = [];

    public List<PerIterationTrace> PerIteration { get; } = [];

    public List<SyncProof> SyncProofs { get; } = [];

    public List<ViewCost> ViewCosts { get; } = [];

    public List<NavStageSample> NavStages { get; } = [];

    public List<E2eSample> E2e { get; } = [];

    public List<CachedSwapSample> CachedSwaps { get; } = [];

    public List<DirectCallSample> DirectCalls { get; } = [];

    public List<AttachedDetachedSample> AttachedDetached { get; } = [];

    public List<ReconcileSample> Reconcile { get; } = [];

    public string Label { get; set; } = "run";

    public string BuildConfiguration { get; set; } = "unknown";

    public string? E2eFailure { get; set; }

    public string? SeedSummary { get; set; }

    public Dictionary<string, string> Metadata { get; } = new(StringComparer.Ordinal);

    public string? ProvisioningLog { get; set; }
}

internal static class Stats
{
    public static double Mean(IReadOnlyList<double> values) =>
        values.Count == 0 ? 0 : values.Sum() / values.Count;

    public static double Max(IReadOnlyList<double> values) =>
        values.Count == 0 ? 0 : values.Max();

    public static string F(double value) =>
        value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);
}
