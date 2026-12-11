// NavPerf: standalone page-navigation measurement harness for the Pencil2 WPF app.
// Builds the production DI container against a throw-away data dir, provisions it
// the way the real app does (first-run admin, unlock, migrate, lookups, login,
// session), seeds a realistic dataset, then measures every navigation stage on a
// real WPF UI thread plus the end-to-end ShellWindow path.
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;

namespace NavPerf;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Bad arguments: " + ex.Message);
            return 64;
        }

        Directory.CreateDirectory(options.OutputDir);
        using HarnessLog log = new(Path.Combine(options.OutputDir, "raw-" + options.Label + ".txt"));
        log.Info("NavPerf - Pencil2 navigation performance harness");
        log.Info("workspace=" + options.WorkspaceRoot);
        log.Info("out=" + options.OutputDir + " data=" + options.DataDir + " label=" + options.Label);
        log.Info($"students={options.Students} iterations={options.Iterations} e2e={options.RunE2e}");

        if (options.SelfCheck)
        {
            return PublishedSelfCheck.Run(log);
        }

        if (options.Published)
        {
            return PublishedColdRunner.Run(options, log);
        }

        if (options.Combine.Count > 0)
        {
            try
            {
                ReportWriter.Combine(options, log);
                log.Info("combined report written");
                return 0;
            }
            catch (Exception ex)
            {
                log.Info("COMBINE FAILED: " + ex);
                return 1;
            }
        }

        HarnessHost? host = null;
        try
        {
            host = HarnessHost.CreateAsync(options, log).GetAwaiter().GetResult();
            log.Info("host ready: db=" + host.DbPath + " year=" + host.SchoolYear + " cycle=" + host.CycleCode);
        }
        catch (Exception ex)
        {
            log.Info("HOST SETUP FAILED: " + ex);
            return 1;
        }

        int exitCode = 0;
        try
        {
            Exception? uiError = null;
            using ManualResetEventSlim finished = new();
            Thread uiThread = new(() =>
            {
                try
                {
                    UiMeasurements.Run(host, options, log);
                }
                catch (Exception ex)
                {
                    uiError = ex;
                    log.Info("UI PHASE FAILED: " + ex);
                }
                finally
                {
                    finished.Set();
                }
            })
            {
                IsBackground = false,
                Name = "NavPerf-UiThread",
            };
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();

            if (!finished.Wait(TimeSpan.FromMinutes(options.TimeoutMinutes)))
            {
                log.Info($"UI PHASE TIMED OUT after {options.TimeoutMinutes} min");
                exitCode = 2;
            }
            else if (uiError is not null)
            {
                exitCode = 1;
            }

            ReportWriter.Write(options, host, log);
        }
        catch (Exception ex)
        {
            log.Info("FATAL: " + ex);
            exitCode = 1;
        }
        finally
        {
            try
            {
                host.Dispose();
            }
            catch (Exception ex)
            {
                log.Info("host dispose failed: " + ex.Message);
            }
        }

        log.Info("NavPerf exit " + exitCode);
        return exitCode;
    }
}

internal static class RepoRoot
{
    public static string Find()
    {
        // The harness may run from a build copy under .scratch; walk up looking for the
        // repository root marker (the docs folder + .scratch target).
        string[] starts =
        [
            AppContext.BaseDirectory,
            Environment.CurrentDirectory,
        ];
        foreach (string start in starts)
        {
            DirectoryInfo? dir = new(start);
            while (dir is not null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, ".scratch"))
                    && Directory.Exists(Path.Combine(dir.FullName, "dotnet"))
                    && File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }
        }

        return Environment.CurrentDirectory;
    }
}

internal sealed class Options
{
    public required string WorkspaceRoot { get; init; }

    public required string OutputDir { get; init; }

    public required string DataDir { get; init; }

    public int Students { get; init; } = 2000;

    public int Iterations { get; init; } = 3;

    public bool FreshDb { get; init; } = true;

    public bool SkipSeed { get; init; }

    public bool RunE2e { get; init; } = true;

    /// <summary>Run the same-process shell-vs-isolated reconciliation phase.</summary>
    public bool RunReconcile { get; init; }

    public int TimeoutMinutes { get; init; } = 30;

    public IReadOnlyList<string> Pages { get; init; } = DefaultPages;

    /// <summary>Output label: results file becomes results-&lt;label&gt;.md / raw-&lt;label&gt;.txt.</summary>
    public string Label { get; init; } = "run";

    /// <summary>When non-empty, skip measurement and combine these labels from results-&lt;label&gt;.json.</summary>
    public IReadOnlyList<string> Combine { get; init; } = [];

    /// <summary>Fresh published-process route measurement. Does not run the in-process warmup phases.</summary>
    public bool Published { get; init; }

    public bool SkipTraceHook { get; init; }

    /// <summary>Run the pure checks and exit. No database and no UI.</summary>
    public bool SelfCheck { get; init; }

    /// <summary>Directory of a win-x64 published Pencil2.App.exe. Null uses the repository publish output.</summary>
    public string? PublishDir { get; init; }

    /// <summary>Student-count fixtures to provision, in order. Empty means <see cref="Students"/>.</summary>
    public IReadOnlyList<int> Sizes { get; init; } = [];

    /// <summary>After the cold first route, open home and measure one return visit in the same process.</summary>
    public bool MeasureReturn { get; init; } = true;

    public bool PagesSpecified { get; init; }

    public bool IterationsSpecified { get; init; }

    public static readonly string[] DefaultPages =
    [
        "index",
        "students-list",
        "students-register",
        "students-status",
        "students-movement",
        "students-files",
        "student-profile-prototype",
        "settings-school",
        "settings-imports",
        "settings-users",
        "settings-defaults",
        "absence-daily",
        "teachers-list",
    ];

    public static Options Parse(string[] args)
    {
        string workspace = RepoRoot.Find();
        string output = Path.Combine(workspace, ".scratch", "navperf", "harness");
        string data = Path.Combine(output, "data");
        int students = 2000;
        int iterations = 3;
        bool fresh = true;
        bool skipSeed = false;
        bool e2e = true;
        bool reconcile = false;
        int timeout = 30;
        string[] pages = DefaultPages;
        string label = "run";
        string[] combine = [];
        bool published = false;
        bool selfCheck = false;
        bool skipTraceHook = false;
        bool outputSpecified = false;
        bool pagesSpecified = false;
        bool iterationsSpecified = false;
        bool measureReturn = true;
        string? publishDir = null;
        int[] sizes = [];

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException("missing value for " + arg);
            switch (arg)
            {
                case "--out":
                    output = Path.GetFullPath(Next());
                    data = Path.Combine(output, "data");
                    outputSpecified = true;
                    break;
                case "--data":
                    data = Path.GetFullPath(Next());
                    break;
                case "--students":
                    students = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "--iterations":
                    iterations = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture);
                    iterationsSpecified = true;
                    break;
                case "--no-fresh":
                    fresh = false;
                    break;
                case "--skip-seed":
                    skipSeed = true;
                    fresh = false;
                    break;
                case "--no-e2e":
                    e2e = false;
                    break;
                case "--reconcile":
                    reconcile = true;
                    break;
                case "--timeout-min":
                    timeout = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "--pages":
                    pages = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    pagesSpecified = true;
                    break;
                case "--label":
                    label = Next();
                    break;
                case "--combine":
                    combine = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    break;
                case "--published":
                    published = true;
                    break;
                case "--no-hook":
                    skipTraceHook = true;
                    break;
                case "--self-check":
                    selfCheck = true;
                    break;
                case "--publish-dir":
                    publishDir = Path.GetFullPath(Next());
                    break;
                case "--sizes":
                    sizes = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(value => int.Parse(value, System.Globalization.CultureInfo.InvariantCulture))
                        .ToArray();
                    break;
                case "--no-return":
                    measureReturn = false;
                    break;
                default:
                    throw new ArgumentException("unknown argument " + arg);
            }
        }

        if (published && !outputSpecified)
        {
            output = Path.Combine(workspace, ".scratch", "navperf", "published");
            data = Path.Combine(output, "data");
        }

        if (published && !iterationsSpecified)
        {
            iterations = 1;
        }

        return new Options
        {
            WorkspaceRoot = workspace,
            OutputDir = output,
            DataDir = data,
            Students = Math.Max(0, students),
            Iterations = Math.Max(1, iterations),
            FreshDb = fresh,
            SkipSeed = skipSeed,
            RunE2e = e2e,
            RunReconcile = reconcile,
            TimeoutMinutes = Math.Max(1, timeout),
            Pages = pages,
            Label = label,
            Combine = combine,
            Published = published,
            SkipTraceHook = skipTraceHook,
            SelfCheck = selfCheck,
            PublishDir = publishDir,
            Sizes = sizes.Select(value => Math.Max(0, value)).ToArray(),
            MeasureReturn = measureReturn,
            PagesSpecified = pagesSpecified,
            IterationsSpecified = iterationsSpecified,
        };
    }

    internal Options ForFixture(string dataDir, int students, string label) => new()
    {
        WorkspaceRoot = WorkspaceRoot,
        OutputDir = OutputDir,
        DataDir = dataDir,
        Students = students,
        Iterations = 1,
        FreshDb = true,
        SkipSeed = false,
        RunE2e = false,
        RunReconcile = false,
        TimeoutMinutes = TimeoutMinutes,
        Pages = Pages,
        Label = label,
        Combine = [],
        Published = false,
        SelfCheck = false,
        MeasureReturn = false,
    };
}

internal sealed class HarnessLog : IDisposable
{
    private readonly TextWriter _writer;
    private readonly object _gate = new();

    public HarnessLog(string path)
    {
        _writer = new StreamWriter(path, append: false, new UTF8Encoding(false)) { AutoFlush = true };
    }

    public void Info(string message)
    {
        lock (_gate)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) + "] " + message;
            _writer.WriteLine(line);
            Console.WriteLine(line);
        }
    }

    public void Markdown(string markdown)
    {
        lock (_gate)
        {
            _writer.WriteLine();
            _writer.WriteLine(markdown);
            _writer.WriteLine();
        }
    }

    public void Dispose() => _writer.Dispose();
}

internal sealed class Counter
{
    private long _value;

    public long Current => Interlocked.Read(ref _value);

    public void Increment() => Interlocked.Increment(ref _value);

    public long ReadAndReset() => Interlocked.Exchange(ref _value, 0);

    public void Reset() => Interlocked.Exchange(ref _value, 0);
}

internal sealed class OpenCounter
{
    public Counter EfConnectionOpens { get; } = new();
}

internal sealed class NoopAppRestart : IAppRestart
{
    public void Restart()
    {
        // Harness must never relaunch the process.
    }
}
