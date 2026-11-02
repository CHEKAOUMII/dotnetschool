// UI-thread responsiveness sampler: a background thread posts a Dispatcher.BeginInvoke
// at DispatcherPriority.Input every 20 ms and records how long each posted callback had
// to wait before the dispatcher could run it. While the UI thread runs a synchronous
// stage (EF open, XAML parse, layout, sync part of an async method) the callbacks pile
// up and the recorded latency equals the perceived freeze.
using System.Diagnostics;
using System.Windows.Threading;

namespace NavPerf;

internal sealed class StallSampler : IDisposable
{
    public const int IntervalMs = 20;

    private readonly Dispatcher _dispatcher;
    private readonly Thread _thread;
    private readonly object _gate = new();
    private readonly List<Sample> _samples = [];
    private volatile bool _stop;
    private volatile bool _enabled;
    private long _windowStart;
    private long _windowEnd;
    private volatile int _stage;
    private double _globalMaxMs;

    private static readonly string[] StageNames =
    [
        "idle", "vm", "view", "layout", "activate", "settle", "cached",
        "e2e-sync", "e2e-loaded", "e2e-activate", "e2e-settle",
        "sqlcipher", "sync-proof", "operations",
    ];

    public StallSampler(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _thread = new Thread(Loop) { IsBackground = true, Name = "NavPerf-UiStallSampler" };
        _thread.Start();
    }

    public void Start() => _enabled = true;

    public void Stop() => _enabled = false;

    public double GlobalMaxMs
    {
        get
        {
            lock (_gate)
            {
                return _globalMaxMs;
            }
        }
    }

    public void SetStage(string name)
    {
        int index = Array.IndexOf(StageNames, name);
        _stage = index < 0 ? 0 : index;
    }

    public void BeginWindow(string stage)
    {
        lock (_gate)
        {
            _samples.Clear();
            _windowStart = Stopwatch.GetTimestamp();
            _windowEnd = 0;
        }

        SetStage(stage);
    }

    public WindowStats EndWindow()
    {
        lock (_gate)
        {
            _windowEnd = Stopwatch.GetTimestamp();
            return ComputeLocked();
        }
    }

    public WindowStats Snapshot()
    {
        lock (_gate)
        {
            return ComputeLocked();
        }
    }

    private WindowStats ComputeLocked()
    {
        double max = 0;
        int over16 = 0;
        int over50 = 0;
        int over100 = 0;
        int over250 = 0;
        Dictionary<int, double> perStage = [];
        foreach (Sample sample in _samples)
        {
            max = Math.Max(max, sample.LatencyMs);
            over16 += sample.LatencyMs > 16 ? 1 : 0;
            over50 += sample.LatencyMs > 50 ? 1 : 0;
            over100 += sample.LatencyMs > 100 ? 1 : 0;
            over250 += sample.LatencyMs > 250 ? 1 : 0;
            perStage.TryGetValue(sample.Stage, out double existing);
            perStage[sample.Stage] = Math.Max(existing, sample.LatencyMs);
        }

        Dictionary<string, double> named = [];
        foreach ((int stage, double value) in perStage)
        {
            named[StageName(stage)] = value;
        }

        return new WindowStats(max, _samples.Count, over16, over50, over100, over250, named);
    }

    public static string StageName(int stage) =>
        StageNames[Math.Clamp(stage, 0, StageNames.Length - 1)];

    private void Loop()
    {
        while (!_stop)
        {
            if (_enabled)
            {
                long posted = Stopwatch.GetTimestamp();
                int stage = _stage;
                try
                {
                    _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Record(posted, stage)));
                }
                catch (InvalidOperationException)
                {
                    // Dispatcher already shut down; stop posting.
                    return;
                }
                catch (TaskCanceledException)
                {
                    return;
                }
            }

            Thread.Sleep(IntervalMs);
        }
    }

    private void Record(long posted, int stage)
    {
        double latencyMs = (Stopwatch.GetTimestamp() - posted) * 1000.0 / Stopwatch.Frequency;
        lock (_gate)
        {
            if (_windowStart != 0
                && posted >= _windowStart
                && (_windowEnd == 0 || posted <= _windowEnd))
            {
                _samples.Add(new Sample(latencyMs, stage));
            }

            if (latencyMs > _globalMaxMs)
            {
                _globalMaxMs = latencyMs;
            }
        }
    }

    public void Dispose()
    {
        _stop = true;
        _enabled = false;
        _thread.Join(1000);
    }
}

internal readonly record struct Sample(double LatencyMs, int Stage);

internal sealed record WindowStats(
    double MaxMs,
    int Count,
    int Over16Ms,
    int Over50Ms,
    int Over100Ms,
    int Over250Ms,
    IReadOnlyDictionary<string, double> PerStageMaxMs);
