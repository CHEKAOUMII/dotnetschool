// UI-thread measurement phases. Everything here runs on the single STA dispatcher thread.
// 1) fixed cost per EF connection open (SQLCipher key / PBKDF2 path)
// 2) sync-under-async SQLite proof (UI thread await vs Task.Run)
// 3) isolated view construction (BAML/XAML parse)
// 4) isolated page-navigation stages (factory, layout, activation, settle)
// 5) end-to-end navigation through the real ShellWindow + ShellViewModel
using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.StudentProfile;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.UI.Theming;
using CommunityToolkit.Mvvm.Input;

namespace NavPerf;

internal sealed class UiMeasurements
{
    private const string PackBase = "pack://application:,,,/Pencil2.UI;component/Themes/";

    private readonly HarnessHost _host;
    private readonly Options _options;
    private readonly HarnessLog _log;
    private readonly StallSampler _sampler;
    private readonly ResultStore _results;

    private Window? _stageWindow;
    private ContentControl? _stageContent;
    private Window? _shellWindow;
    private object? _previousVm;

    private UiMeasurements(HarnessHost host, Options options, HarnessLog log, StallSampler sampler)
    {
        _host = host;
        _options = options;
        _log = log;
        _sampler = sampler;
        _results = host.Results;
    }

    public static void Run(HarnessHost host, Options options, HarnessLog log)
    {
        Application app = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri(PackBase + "Colors.Light.xaml", UriKind.Absolute),
        });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri(PackBase + "Pencil.xaml", UriKind.Absolute),
        });
        host.Services.GetRequiredService<ThemeManager>().Apply(app.Resources);

        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        StallSampler sampler = new(dispatcher);
        sampler.Start();
        UiMeasurements measurements = new(host, options, log, sampler);

        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
        {
            try
            {
                await measurements.RunAllAsync();
            }
            catch (Exception ex)
            {
                log.Info("MEASUREMENT FAILED: " + ex);
            }
            finally
            {
                try
                {
                    measurements.CloseWindows();
                }
                finally
                {
                    app.Shutdown();
                }
            }
        }));

        try
        {
            app.Run();
        }
        finally
        {
            sampler.Stop();
            sampler.Dispose();
        }

        log.Info("dispatcher loop finished");
    }

    private async Task RunAllAsync()
    {
        _log.Info("=== UI measurement phase start ===");
        await Part1OpenCostsAsync();
        await Part1bPerIterationTracesAsync();
        await Part2SyncUnderAsyncProofAsync();
        await Part3ViewConstructionAsync();
        await Part4NavStagesAsync();
        await Part4cCachedSwapAsync();
        if (_options.RunE2e)
        {
            try
            {
                await Part5ShellE2eAsync();
            }
            catch (Exception ex)
            {
                _results.E2eFailure = ex.ToString();
                _log.Info("E2E PHASE FAILED (results kept for the isolated measurements): " + ex);
            }
        }
        else
        {
            _results.E2eFailure = "disabled with --no-e2e";
        }

        await Part4dAttributionAsync();
        if (_options.RunReconcile)
        {
            try
            {
                await Part6ReconciliationAsync();
            }
            catch (Exception ex)
            {
                _log.Info("RECONCILIATION PHASE FAILED: " + ex);
            }
        }
    }

    // ------------------------------------------------- part 6 (reconciliation)

    /// <summary>
    /// Single-process reconciliation: real ShellWindow navigation to the worst page, then
    /// immediately the SAME page's fresh isolated activation, then a Part4-style content
    /// replacement activation. All in one warm process/state, so disagreement between the
    /// modes means the difference is the navigation context, not the data workload.
    /// </summary>
    private async Task Part6ReconciliationAsync()
    {
        _log.Info("=== PART 6: reconciliation — shell vs isolated activation in one warm process ===");
        ServiceProvider sp = _host.Services;
        INavigationService navigation = sp.GetRequiredService<INavigationService>();
        if (navigation.RegisteredPageIds.Count == 0)
        {
            PageRegistrations.RegisterFactories(navigation, vmType => PageViewModelFactory.Create(sp, vmType));
        }

        AppSession session = sp.GetRequiredService<AppSession>();
        ShellViewModel shell = new(
            sp.GetRequiredService<PageRegistry>(),
            navigation,
            sp.GetRequiredService<IMessageService>(),
            sp.GetRequiredService<ThemeManager>(),
            sp.GetRequiredService<ILocalizer>(),
            sp.GetRequiredService<ICommandErrorSink>(),
            sp.GetRequiredService<IModuleAvailability>(),
            session,
            session,
            session.User?.Role ?? "viewer",
            databaseLifecycle: sp.GetRequiredService<DatabaseLifecycle>());
        sp.GetRequiredService<DestinationSwitchBridge>().Attach(shell);
        Window shellWindow = new ShellWindow(null, navigation)
        {
            DataContext = shell,
            Left = -20000,
            Top = -20000,
            ShowInTaskbar = false,
        };
        shellWindow.Show();
        await SettleAsync();
        await shell.LoadCyclesAsync();
        await shell.LoadSchoolYearsAsync();
        await SettleAsync();
        await shell.NavigateHomeAsync();
        await SettleAsync();

        string[] pages = ["settings-defaults", "settings-imports", "student-profile-prototype"];
        foreach (string pageId in pages)
        {
            PageViewEntry? entry = PageRegistrations.Find(pageId);
            if (entry is null)
            {
                continue;
            }

            // 1) through the real shell (2x)
            for (int run = 1; run <= 2; run++)
            {
                long opensStart = _host.OpenCounter.EfConnectionOpens.Current;
                _sampler.BeginWindow("e2e-sync");
                long start = Stopwatch.GetTimestamp();
                string? error = null;
                try
                {
                    shell.NavigateCommand.Execute(pageId);
                    double executeCall = Ms(start);
                    Task? commandTask = shell.NavigateCommand.ExecutionTask;
                    if (commandTask is not null)
                    {
                        await commandTask;
                    }

                    Type viewType = entry.ViewType;
                    long deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 15);
                    while (true)
                    {
                        if (shellWindow.Content is DependencyObject root && FindLoadedView(root, viewType) is not null)
                        {
                            break;
                        }

                        if (Stopwatch.GetTimestamp() > deadline)
                        {
                            error = "page view not found within 15 s";
                            break;
                        }

                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    }

                    IAsyncRelayCommand<PageActivationRequest> activate = shell.ActivatePageCommand;
                    if (activate.IsRunning || (activate.ExecutionTask is { IsCompleted: false }))
                    {
                        Task? activationTask = activate.ExecutionTask;
                        if (activationTask is not null)
                        {
                            await activationTask;
                        }
                    }

                    await SettleAsync();
                    double total = Ms(start);
                    await PumpInputAsync();
                    WindowStats stall = _sampler.EndWindow();
                    long opens = _host.OpenCounter.EfConnectionOpens.Current - opensStart;
                    _results.Reconcile.Add(new ReconcileSample(
                        pageId, "shell#" + run, total, executeCall, stall.MaxMs, opens, error));
                    _log.Info($"  reconcile {pageId,-26} shell#{run}  executeCall={Stats.F(executeCall)} " +
                              $"total={Stats.F(total)} max-ui-stall={Stats.F(stall.MaxMs)} ef-opens={opens}");
                }
                catch (Exception ex)
                {
                    error = ex.GetType().Name + ": " + ex.Message;
                    _log.Info($"  reconcile {pageId} shell#{run} FAILED: {error}");
                    _results.Reconcile.Add(new ReconcileSample(pageId, "shell#" + run, 0, 0, 0, 0, error));
                }
            }

            // 2) fresh isolated activation, view attached (3x) — attribution style
            for (int repeat = 1; repeat <= 3; repeat++)
            {
                await ReconciliationIsolatedAsync(entry, "isolated-attached#" + repeat, replacement: false);
            }

            // 3) Part4-style content replacement activation (2x)
            for (int repeat = 1; repeat <= 2; repeat++)
            {
                await ReconciliationIsolatedAsync(entry, "replacement-attached#" + repeat, replacement: true);
            }
        }

        shellWindow.Close();
        shell.Dispose();
        _log.Info("reconciliation phase done");
    }

    private async Task ReconciliationIsolatedAsync(PageViewEntry entry, string mode, bool replacement)
    {
        _stageContent!.Content = null;
        _stageWindow!.UpdateLayout();
        await SettleAsync();

        try
        {
            object? previous = null;
            if (replacement)
            {
                PageViewEntry? other = PageRegistrations.Find("students-register");
                previous = other is null
                    ? null
                    : PageViewModelFactory.Create(_host.Services, other.ViewModelType);
                _stageContent.Content = previous;
                _stageWindow.UpdateLayout();
                await SettleAsync();
            }

            object vm = PageViewModelFactory.Create(_host.Services, entry.ViewModelType);
            if (vm is INavigationTarget target && entry.PageId == "student-profile-prototype"
                && !string.IsNullOrEmpty(_host.SampleStudentCode))
            {
                target.SetNavigationParameter(new StudentProfileRequest(_host.SampleStudentCode));
            }

            long opensStart = _host.OpenCounter.EfConnectionOpens.Current;
            _stageContent.Content = vm;
            double disposePrev = 0;
            if (previous is IDisposable disposable)
            {
                long disposeStart = Stopwatch.GetTimestamp();
                disposable.Dispose();
                disposePrev = Ms(disposeStart);
            }

            _stageWindow.UpdateLayout();
            await SettleAsync();

            _sampler.BeginWindow("attribution");
            long start = Stopwatch.GetTimestamp();
            double syncPrefix = 0;
            string? error = null;
            if (vm is IPageActivation activation)
            {
                Task task = activation.ActivateAsync();
                syncPrefix = Ms(start);
                await task;
            }

            double total = Ms(start);
            await PumpInputAsync();
            WindowStats stall = _sampler.EndWindow();
            long opens = _host.OpenCounter.EfConnectionOpens.Current - opensStart;
            _results.Reconcile.Add(new ReconcileSample(
                entry.PageId, mode, total, syncPrefix, stall.MaxMs, opens, null));
            _log.Info($"  reconcile {entry.PageId,-26} {mode,-24} total={Stats.F(total)} " +
                      $"sync-prefix={Stats.F(syncPrefix)} disposePrev={Stats.F(disposePrev)} " +
                      $"max-ui-stall={Stats.F(stall.MaxMs)} ef-opens={opens}");
        }
        catch (Exception ex)
        {
            string message = ex.GetType().Name + ": " + ex.Message;
            _results.Reconcile.Add(new ReconcileSample(entry.PageId, mode, 0, 0, 0, 0, message));
            _log.Info($"  reconcile {entry.PageId} {mode} FAILED: {message}");
        }
        finally
        {
            _stageContent!.Content = null;
            _stageWindow.UpdateLayout();
            await SettleAsync();
        }
    }

    // ------------------------------------------------------------------ part 1

    private async Task Part1OpenCostsAsync()
    {
        _log.Info("=== PART 1: fixed cost per EF connection open (SQLCipher key path) ===");
        IDbContextFactory<Pencil2DbContext> factory = _host.Factory;
        string dbPath = _host.DbPath;
        byte[]? key = _host.GetKeyCopy();
        string keyedNoPool = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();
        string rawKeyPragma = "PRAGMA key = \"x'" + Convert.ToHexString(key!).ToLowerInvariant() + "'\"; SELECT count(*) FROM sqlite_master;";

        // Warm up the model + native provider on the thread pool (not measured).
        await Task.Run(() =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
            return db.Students.Count();
        });

        await MeasureSyncAsync("A. CreateDbContext only (no connection opened)", () =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
        }, 10);

        await MeasureAsync("B. EF Database.OpenConnectionAsync (pooled logical open; interceptor applies sqlite3_key)", async () =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.OpenConnectionAsync();
            db.Database.CloseConnection();
        }, 10);

        await MeasureAsync("C. EF open after ClearAllPools (physical open + key + pragmas)", async () =>
        {
            SqliteConnection.ClearAllPools();
            using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.OpenConnectionAsync();
            db.Database.CloseConnection();
        }, 5);

        await MeasureSyncAsync("D. raw SqliteConnection Open + ApplyKeyAndPragmas (pooled)", () =>
        {
            using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
            SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        }, 10);

        await MeasureSyncAsync("E. raw keyed Open + ApplyKeyAndPragmas, Pooling=false (physical)", () =>
        {
            using SqliteConnection connection = new(keyedNoPool);
            SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        }, 5);

        await MeasureSyncAsync("F. control: plaintext :memory: Open (no key, no KDF)", () =>
        {
            using SqliteConnection connection = new("Data Source=:memory:");
            connection.Open();
        }, 10);

        await MeasureSyncAsync("G. control: :memory: Open + ApplyKeyAndPragmas with 32-byte key (KDF only, no file I/O)", () =>
        {
            using SqliteConnection connection = new("Data Source=:memory:");
            SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        }, 5);

        await MeasureSyncAsync("H. diagnostic: raw 32-byte key via PRAGMA key=x'..' (skips PBKDF2), Pooling=false", () =>
        {
            using SqliteConnection connection = new(keyedNoPool);
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = rawKeyPragma;
            command.ExecuteScalar();
        }, 5);

        await MeasureAsync("I. EF ctx.Students.CountAsync (pooled logical open + key + query)", async () =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
            await db.Students.CountAsync();
        }, 10);

        await MeasureAsync("J. EF ctx.Students.CountAsync after ClearAllPools (physical open + key + query)", async () =>
        {
            SqliteConnection.ClearAllPools();
            using Pencil2DbContext db = factory.CreateDbContext();
            await db.Students.CountAsync();
        }, 5);

        if (key is not null)
        {
            CryptographicOperations.ZeroMemory(key);
        }

        _host.OpenCounter.EfConnectionOpens.Reset();
    }

    /// <summary>
    /// Lets every already-queued Input-priority sampler callback run, so the latency samples
    /// posted during a synchronous block are recorded before the sampler window is closed.
    /// (They cannot run while the dispatcher thread is inside the block.)
    /// </summary>
    private static async Task PumpInputAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.Input);
    }

    private async Task MeasureSyncAsync(string name, Action action, int n)
    {
        action(); // warm-up, not measured
        List<double> times = new(n);
        long opensStart = _host.OpenCounter.EfConnectionOpens.Current;
        _sampler.BeginWindow("sqlcipher");
        for (int i = 0; i < n; i++)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            times.Add(Ms(start));
            await PumpInputAsync();
        }

        await PumpInputAsync();
        long opens = _host.OpenCounter.EfConnectionOpens.Current - opensStart;
        WindowStats stall = _sampler.EndWindow();
        RecordOpenCost(name, n, times, stall, opens);
    }

    private async Task MeasureAsync(string name, Func<Task> action, int n)
    {
        await action(); // warm-up, not measured
        List<double> times = new(n);
        long opensStart = _host.OpenCounter.EfConnectionOpens.Current;
        _sampler.BeginWindow("sqlcipher");
        for (int i = 0; i < n; i++)
        {
            long start = Stopwatch.GetTimestamp();
            await action();
            times.Add(Ms(start));
            await PumpInputAsync();
        }

        await PumpInputAsync();
        long opens = _host.OpenCounter.EfConnectionOpens.Current - opensStart;
        WindowStats stall = _sampler.EndWindow();
        RecordOpenCost(name, n, times, stall, opens);
    }

    private void RecordOpenCost(string name, int n, List<double> times, WindowStats stall, long opens)
    {
        OpenCost row = new(
            name,
            n,
            Stats.Mean(times),
            times.Min(),
            times.Max(),
            stall.MaxMs,
            n == 0 ? 0 : (double)opens / n);
        _results.OpenCosts.Add(row);
        _log.Info($"  {name}: mean={Stats.F(row.MeanMs)} ms min={Stats.F(row.MinMs)} max={Stats.F(row.MaxMs)} " +
                  $"max-ui-stall={Stats.F(row.MaxStallMs)} ms ef-opens/op={row.OpensPerOp:F2}");
    }

    // --------------------------------------------------- part 1b (per-iteration)

    /// <summary>
    /// Per-iteration trace for the decisive question: is the ~650 ms SQLCipher KDF paid
    /// once per process, or on every EF context/query? If iterations 2..N of the pooled
    /// query are milliseconds, ADO.NET pooling + the EF model cache keep the KDF at
    /// startup; if every iteration is hundreds of ms the pool is defeated per context.
    /// </summary>
    private async Task Part1bPerIterationTracesAsync()
    {
        _log.Info("=== PART 1b: per-iteration traces (pool reuse vs KDF per open) ===");
        IDbContextFactory<Pencil2DbContext> factory = _host.Factory;
        byte[]? key = _host.GetKeyCopy();
        string dbPath = _host.DbPath;
        string pooledByDefault = SqliteConnectionFactory.BuildConnectionString(dbPath);
        ISchoolIdentityStore identityStore = _host.Services.GetRequiredService<ISchoolIdentityStore>();

        await Task.Run(() =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
            return db.Students.Count();
        });

        await TraceSyncAsync("T1. CreateDbContext only, no connection", 10, () =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
        });

        await TraceAsync("T2. CreateDbContext + Students.CountAsync (UI thread, the page query shape)", 10, async () =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
            await db.Students.CountAsync();
        });

        await TraceAsync("T3. CreateDbContext + Students.ToListAsync (UI thread, 2k rows)", 10, async () =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
            await db.Students.ToListAsync();
        });

        await TraceAsync("T4. ISchoolIdentityStore.GetAsync (small read, representative page first query)", 10, async () =>
        {
            await identityStore.GetAsync();
        });

        await TraceSyncAsync("T5. raw SqliteConnection Open + ApplyKeyAndPragmas, pooled", 10, () =>
        {
            using SqliteConnection connection = new(pooledByDefault);
            SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        });

        await TraceSyncAsync("T6. raw SqliteConnection Open + ApplyKeyAndPragmas, physical (ClearAllPools each)", 5, () =>
        {
            SqliteConnection.ClearAllPools();
            using SqliteConnection connection = new(pooledByDefault);
            SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        });

        if (key is not null)
        {
            CryptographicOperations.ZeroMemory(key);
        }

        _host.OpenCounter.EfConnectionOpens.Reset();
    }

    private async Task TraceSyncAsync(string name, int n, Action action)
    {
        action();
        List<double> times = new(n);
        List<long> opens = new(n);
        _sampler.BeginWindow("sqlcipher");
        for (int i = 0; i < n; i++)
        {
            long openBefore = _host.OpenCounter.EfConnectionOpens.Current;
            long start = Stopwatch.GetTimestamp();
            action();
            times.Add(Ms(start));
            opens.Add(_host.OpenCounter.EfConnectionOpens.Current - openBefore);
            await PumpInputAsync();
        }

        await PumpInputAsync();
        WindowStats stall = _sampler.EndWindow();
        RecordTrace(name, times, opens, stall);
    }

    private async Task TraceAsync(string name, int n, Func<Task> action)
    {
        await action();
        List<double> times = new(n);
        List<long> opens = new(n);
        _sampler.BeginWindow("sqlcipher");
        for (int i = 0; i < n; i++)
        {
            long openBefore = _host.OpenCounter.EfConnectionOpens.Current;
            long start = Stopwatch.GetTimestamp();
            await action();
            times.Add(Ms(start));
            opens.Add(_host.OpenCounter.EfConnectionOpens.Current - openBefore);
            await PumpInputAsync();
        }

        await PumpInputAsync();
        WindowStats stall = _sampler.EndWindow();
        RecordTrace(name, times, opens, stall);
    }

    private void RecordTrace(string name, List<double> times, List<long> opens, WindowStats stall)
    {
        _results.PerIteration.Add(new PerIterationTrace(name, times, opens, stall.MaxMs));
        _log.Info("  trace " + name);
        _log.Info("        per-iteration: " + string.Join(", ",
            times.Select((value, index) => $"{value:F1}ms({opens[index]} open)")));
        _log.Info("        max-ui-stall=" + Stats.F(stall.MaxMs) + " ms");
    }

    // ------------------------------------------------------------------ part 2

    private async Task Part2SyncUnderAsyncProofAsync()
    {
        _log.Info("=== PART 2: sync-under-async SQLite proof (UI thread vs Task.Run) ===");
        IDbContextFactory<Pencil2DbContext> factory = _host.Factory;

        await MeasureProofAsync("UI thread: await ctx.Students.ToListAsync()", async () =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
            await db.Students.ToListAsync();
        }, "ui");

        await MeasureProofAsync("UI thread: await ctx.Students.CountAsync()", async () =>
        {
            using Pencil2DbContext db = factory.CreateDbContext();
            await db.Students.CountAsync();
        }, "ui");

        await MeasureProofAsync("Task.Run control: ctx.Students.ToListAsync()", async () =>
        {
            await Task.Run(async () =>
            {
                using Pencil2DbContext db = factory.CreateDbContext();
                await db.Students.ToListAsync();
            });
        }, "background");

        await MeasureProofAsync("Task.Run control: ctx.Students.CountAsync()", async () =>
        {
            await Task.Run(async () =>
            {
                using Pencil2DbContext db = factory.CreateDbContext();
                await db.Students.CountAsync();
            });
        }, "background");
    }

    private async Task MeasureProofAsync(string name, Func<Task> action, string mode)
    {
        await action(); // warm
        const int runs = 3;
        List<double> times = new(runs);
        long opensStart = _host.OpenCounter.EfConnectionOpens.Current;
        _sampler.BeginWindow("sync-proof");
        for (int i = 0; i < runs; i++)
        {
            long start = Stopwatch.GetTimestamp();
            await action();
            times.Add(Ms(start));
        }

        long opens = _host.OpenCounter.EfConnectionOpens.Current - opensStart;
        await PumpInputAsync();
        WindowStats stall = _sampler.EndWindow();
        SyncProof row = new(name, runs, Stats.Mean(times), stall.MaxMs, (double)opens / runs, mode);
        _results.SyncProofs.Add(row);
        _log.Info($"  {name}: wall mean={Stats.F(row.MeanMs)} ms max-ui-stall={Stats.F(row.MaxStallMs)} ms " +
                  $"ef-opens/run={row.OpensPerRun:F2} mode={mode}");
    }

    // ------------------------------------------------------------------ part 3

    private async Task Part3ViewConstructionAsync()
    {
        _log.Info("=== PART 3: isolated view construction (BAML/XAML parse) ===");
        foreach (string pageId in _options.Pages)
        {
            PageViewEntry? entry = PageRegistrations.Find(pageId);
            if (entry is null)
            {
                _results.ViewCosts.Add(new ViewCost(pageId, 0, 0, 0, 0, "page id not registered"));
                continue;
            }

            Type viewType = entry.ViewType;
            if (viewType.GetConstructor(Type.EmptyTypes) is null)
            {
                _results.ViewCosts.Add(new ViewCost(pageId, 0, 0, 0, 0, "view has no parameterless ctor"));
                continue;
            }

            try
            {
                _sampler.BeginWindow("view");
                long coldStart = Stopwatch.GetTimestamp();
                object cold = Activator.CreateInstance(viewType)!;
                double coldMs = Ms(coldStart);
                (cold as IDisposable)?.Dispose();
                await PumpInputAsync();
                double coldStall = _sampler.EndWindow().MaxMs;

                _sampler.BeginWindow("view");
                List<double> warm = new(3);
                for (int i = 0; i < 3; i++)
                {
                    long start = Stopwatch.GetTimestamp();
                    object view = Activator.CreateInstance(viewType)!;
                    warm.Add(Ms(start));
                    (view as IDisposable)?.Dispose();
                }

                await PumpInputAsync();
                double warmStall = _sampler.EndWindow().MaxMs;
                ViewCost row = new(pageId, coldMs, Stats.Mean(warm), warm.Max(), Math.Max(coldStall, warmStall), null);
                _results.ViewCosts.Add(row);
                _log.Info($"  {pageId,-28} view={viewType.Name,-28} cold={Stats.F(coldMs)} ms " +
                          $"warm-mean={Stats.F(row.WarmMeanMs)} ms max-ui-stall={Stats.F(row.MaxStallMs)} ms " +
                          $"(cold-stall={Stats.F(coldStall)} warm-stall={Stats.F(warmStall)})");
            }
            catch (Exception ex)
            {
                _results.ViewCosts.Add(new ViewCost(pageId, 0, 0, 0, 0, ex.GetType().Name + ": " + ex.Message));
                _log.Info($"  {pageId} view construction FAILED: {ex.Message}");
            }
        }
    }

    // ------------------------------------------------------------------ part 4

    private async Task Part4NavStagesAsync()
    {
        _log.Info("=== PART 4: isolated navigation stages (factory -> view -> layout -> activate) ===");
        await EnsureStageWindowAsync();

        List<string> pages = [.. _options.Pages];
        for (int iteration = 0; iteration < _options.Iterations; iteration++)
        {
            foreach (string pageId in pages)
            {
                await MeasureOneNavigationsAsync(pageId, iteration);
            }
        }

        _stageContent!.Content = null;
        if (_previousVm is IDisposable disposable)
        {
            disposable.Dispose();
        }

        _previousVm = null;
        await SettleAsync();
        _log.Info("stage window content cleared");
    }

    private async Task MeasureOneNavigationsAsync(string pageId, int iteration)
    {
        PageViewEntry? entry = PageRegistrations.Find(pageId);
        if (entry is null)
        {
            _results.NavStages.Add(new NavStageSample(
                pageId, iteration, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, "page id not registered"));
            return;
        }

        long opensStart = _host.OpenCounter.EfConnectionOpens.Current;
        _sampler.BeginWindow("vm");
        object? vm = null;
        double vmMs = 0;
        double disposeMs = 0;
        double layoutMs = 0;
        double activateMs = 0;
        double activateSyncMs = 0;
        double settleMs = 0;
        string? error = null;
        string? activationKind = entry.ViewModelType.Name + (typeof(IPageActivation).IsAssignableFrom(entry.ViewModelType) ? " (IPageActivation)" : " (no IPageActivation)");

        long start = Stopwatch.GetTimestamp();
        try
        {
            // a. registered factory = DI + view-model constructor
            long t = Stopwatch.GetTimestamp();
            vm = PageViewModelFactory.Create(_host.Services, entry.ViewModelType);
            vmMs = Ms(t);
            await PumpInputAsync();

            if (vm is INavigationTarget target && pageId == "student-profile-prototype"
                && !string.IsNullOrEmpty(_host.SampleStudentCode))
            {
                target.SetNavigationParameter(new StudentProfileRequest(_host.SampleStudentCode));
            }

            // Production NavigationService.cs disposes the replaced page after creating the next one.
            _sampler.SetStage("view");
            long d = Stopwatch.GetTimestamp();
            if (_previousVm is IDisposable previous)
            {
                previous.Dispose();
            }

            disposeMs = Ms(d);
            _previousVm = vm;
            await PumpInputAsync();

            // b/c. put the VM into the shell-like ContentControl and let WPF build + lay out the view
            _sampler.SetStage("layout");
            long layoutStart = Stopwatch.GetTimestamp();
            _stageContent!.Content = vm;
            _stageWindow!.UpdateLayout();
            await SettleAsync();
            layoutMs = Ms(layoutStart);

            // d. IPageActivation.ActivateAsync (shell executes this right after navigation).
            // The call itself runs the synchronous prefix: time until the first real yield is
            // the part that freezes the window before the page can even paint.
            _sampler.SetStage("activate");
            long activateStart = Stopwatch.GetTimestamp();
            if (vm is IPageActivation activation)
            {
                Task activationTask = activation.ActivateAsync();
                activateSyncMs = Ms(activateStart);
                await activationTask;
            }

            activateMs = Ms(activateStart);

            // e. post-activation settle: data bindings re-layout the newly populated view
            _sampler.SetStage("settle");
            long settleStart = Stopwatch.GetTimestamp();
            await SettleAsync();
            settleMs = Ms(settleStart);
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            _log.Info($"  {pageId} iteration {iteration} FAILED: {error}");
        }

        double totalMs = Ms(start);
        long opens = _host.OpenCounter.EfConnectionOpens.Current - opensStart;
        WindowStats stall = _sampler.EndWindow();
        NavStageSample sample = new(
            pageId, iteration, vmMs, disposeMs, layoutMs, activateMs, activateSyncMs, settleMs, totalMs,
            stall.MaxMs, opens, activationKind.EndsWith("(IPageActivation)", StringComparison.Ordinal), error);
        _results.NavStages.Add(sample);
        _log.Info($"  it{iteration} {pageId,-28} vm={Stats.F(vmMs)} disposePrev={Stats.F(disposeMs)} " +
                  $"layout={Stats.F(layoutMs)} activate={Stats.F(activateMs)} (sync-prefix={Stats.F(activateSyncMs)}) " +
                  $"settle={Stats.F(settleMs)} total={Stats.F(totalMs)} max-ui-stall={Stats.F(stall.MaxMs)} ef-opens={opens}");
        if (stall.PerStageMaxMs.Count > 0)
        {
            _log.Info("        stalls-by-stage: " + string.Join(", ",
                stall.PerStageMaxMs.Select(pair => pair.Key + "=" + Stats.F(pair.Value) + "ms")));
        }
    }

    private async Task EnsureStageWindowAsync()
    {
        if (_stageWindow is not null)
        {
            return;
        }

        _stageWindow = new Window
        {
            Title = "NavPerf stage (offscreen)",
            Width = 1280,
            Height = 800,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            ShowInTaskbar = false,
        };
        RegisterPageTemplates(_stageWindow.Resources);
        _stageContent = new ContentControl();
        Grid root = new() { FlowDirection = FlowDirection.RightToLeft };
        root.Children.Add(_stageContent);
        _stageWindow.Content = root;
        _stageWindow.Show();
        await SettleAsync();
        _log.Info("stage window shown (1280x800, offscreen)");
    }

    /// <summary>Same implicit DataTemplates ShellWindow.RegisterPageTemplates creates.</summary>
    private static void RegisterPageTemplates(ResourceDictionary resources)
    {
        foreach (PageViewEntry entry in PageRegistrations.All)
        {
            DataTemplateKey key = new(entry.ViewModelType);
            if (resources.Contains(key))
            {
                continue;
            }

            if (!typeof(FrameworkElement).IsAssignableFrom(entry.ViewType))
            {
                continue;
            }

            if (entry.ViewType.GetConstructor(Type.EmptyTypes) is null)
            {
                continue;
            }

            DataTemplate template = new() { DataType = entry.ViewModelType };
            template.VisualTree = new FrameworkElementFactory(entry.ViewType);
            resources.Add(key, template);
        }
    }

    // ------------------------------------------------- part 4c (page cache)

    /// <summary>
    /// KeepAlive simulation: build every page once (VM + view + activation), keep the view
    /// instance cached, then measure pure view swapping between the cached instances.
    /// This is the "cache pages/views" fix candidate: no BAML parse, no VM ctor, no data load —
    /// just detach one cached element and attach/measure the next.
    /// </summary>
    private async Task Part4cCachedSwapAsync()
    {
        _log.Info("=== PART 4c: cached view/VM swap (KeepAlive page-cache simulation) ===");
        Dictionary<string, (object Vm, FrameworkElement View)> cache = new(StringComparer.OrdinalIgnoreCase);

        foreach (string pageId in _options.Pages)
        {
            PageViewEntry? entry = PageRegistrations.Find(pageId);
            if (entry is null || !typeof(FrameworkElement).IsAssignableFrom(entry.ViewType))
            {
                _log.Info("  cached-swap " + pageId + ": no frame view, skipped");
                continue;
            }

            try
            {
                object vm = PageViewModelFactory.Create(_host.Services, entry.ViewModelType);
                _stageContent!.Content = vm;
                _stageWindow!.UpdateLayout();
                await SettleAsync();
                if (vm is IPageActivation activation)
                {
                    await activation.ActivateAsync();
                }

                await SettleAsync();
                FrameworkElement? view = _stageWindow.Content is DependencyObject root
                    ? FindLoadedView(root, entry.ViewType)
                    : null;
                _stageContent.Content = null;
                _stageWindow.UpdateLayout();
                await SettleAsync();
                if (view is null)
                {
                    _log.Info("  cached-swap " + pageId + ": view instance not found, skipped");
                    continue;
                }

                cache[pageId] = (vm, view);
                _log.Info("  cached page built: " + pageId);
            }
            catch (Exception ex)
            {
                _log.Info("  cached-swap setup " + pageId + " FAILED: " + ex.Message);
            }
        }

        int iterations = Math.Max(1, _options.Iterations);
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            foreach (string pageId in _options.Pages)
            {
                if (!cache.TryGetValue(pageId, out (object Vm, FrameworkElement View) cached))
                {
                    continue;
                }

                _sampler.BeginWindow("cached");
                long start = Stopwatch.GetTimestamp();
                string? error = null;
                try
                {
                    _stageContent!.Content = cached.View;
                    _stageWindow!.UpdateLayout();
                    await SettleAsync();
                }
                catch (Exception ex)
                {
                    error = ex.GetType().Name + ": " + ex.Message;
                    _log.Info($"  cached swap {pageId} FAILED: {error}");
                }

                double swapMs = Ms(start);
                await PumpInputAsync();
                WindowStats stall = _sampler.EndWindow();
                _results.CachedSwaps.Add(new CachedSwapSample(pageId, iteration, swapMs, stall.MaxMs));
                _log.Info($"  cached it{iteration} {pageId,-28} swap={Stats.F(swapMs)} max-ui-stall={Stats.F(stall.MaxMs)}" +
                          (error is null ? string.Empty : " ERROR=" + error));
            }
        }

        _stageContent!.Content = null;
        _stageWindow!.UpdateLayout();
        await SettleAsync();
        foreach ((object vm, FrameworkElement view) in cache.Values)
        {
            (view as IDisposable)?.Dispose();
            (vm as IDisposable)?.Dispose();
        }

        _log.Info("cached-swap phase done (" + cache.Count + " pages cached)");
    }

    // ------------------------------------------------- part 4d (attribution)

    /// <summary>
    /// Attributes the multi-second warm activation of the worst pages:
    /// (a) how long each direct service/data call the activation makes actually takes, and
    /// (b) whether the same ActivateAsync is fast when the page view is detached — i.e. how much
    ///     of the seconds is WPF binding/collection churn from filling bound collections item by item.
    /// Runs after the end-to-end phase so it cannot warm anything the shell numbers depend on.
    /// </summary>
    private async Task Part4dAttributionAsync()
    {
        _log.Info("=== PART 4d: attribution — direct service calls + activation attached vs detached ===");
        await MeasureDirectServiceCallsAsync();
        await MeasureAttachedDetachedAsync();
    }

    private async Task MeasureDirectServiceCallsAsync()
    {
        ServiceProvider sp = _host.Services;
        string year = _host.SchoolYear;
        string cycle = _host.CycleCode;
        IReferenceDataService referenceData = sp.GetRequiredService<IReferenceDataService>();
        ISchoolIdentityStore identityStore = sp.GetRequiredService<ISchoolIdentityStore>();
        ISchoolYearProvider years = sp.GetRequiredService<ISchoolYearProvider>();
        ICycleProvider cycles = sp.GetRequiredService<ICycleProvider>();
        IStudentRepository students = sp.GetRequiredService<IStudentRepository>();
        IAuditReader audit = sp.GetRequiredService<IAuditReader>();
        IStudentProfileQuery profile = sp.GetRequiredService<IStudentProfileQuery>();

        // settings-defaults (StageRulesViewModel.LoadAsync path)
        await TimeDirectCallAsync("settings-defaults", "ISchoolYearProvider.GetActiveAsync", async () =>
            await years.GetActiveAsync() is null ? 0 : 1);
        await TimeDirectCallAsync("settings-defaults", "ICycleProvider.GetActiveAsync", async () =>
            await cycles.GetActiveAsync() is null ? 0 : 1);
        await TimeDirectCallAsync("settings-defaults", "IReferenceDataService.GetCatalogsAsync", async () =>
            CountRows(await referenceData.GetCatalogsAsync(cycle)));
        await TimeDirectCallAsync("settings-defaults", "IReferenceDataService.GetCoefficientsAsync", async () =>
            (await referenceData.GetCoefficientsAsync(year, cycle, null, null)).Count);
        await TimeDirectCallAsync("settings-defaults", "IReferenceDataService.GetExamCountsAsync", async () =>
            (await referenceData.GetExamCountsAsync(year, cycle)).Count);
        await TimeDirectCallAsync("settings-defaults", "IReferenceDataService.GetWeightsAsync", async () =>
            (await referenceData.GetWeightsAsync(year, cycle)).Count);
        await TimeDirectCallAsync("settings-defaults", "IReferenceDataService.GetMissingRulesAsync", async () =>
            (await referenceData.GetMissingRulesAsync(year, cycle)).Count);
        await TimeDirectCallAsync("settings-defaults", "IReferenceDataService.GetLabelsAsync", async () =>
            (await referenceData.GetLabelsAsync(cycle)).Count);
        await TimeDirectCallAsync("settings-defaults", "IReferenceDataService.GetChangeLogAsync(200)", async () =>
            (await referenceData.GetChangeLogAsync(200)).Count);

        // settings-imports (ImportCenterViewModel.RefreshStateAsync representative calls)
        await TimeDirectCallAsync("settings-imports", "ISchoolIdentityStore.GetAsync", async () =>
        {
            await identityStore.GetAsync();
            return 1;
        });
        await TimeDirectCallAsync("settings-imports", "ISchoolYearProvider.GetActiveAsync", async () =>
            await years.GetActiveAsync() is null ? 0 : 1);
        await TimeDirectCallAsync("settings-imports", "IStudentRepository.ListByYearAsync", async () =>
            (await students.ListByYearAsync(year, cycle)).Count);
        await TimeDirectCallAsync("settings-imports", "IAuditReader.ListAsync(pageSize 50)", async () =>
            (await audit.ListAsync(pageSize: 50)).Count);

        // absence-daily (DailyAbsencesViewModel.ActivateAsync + LoadFiltersAsync)
        await TimeDirectCallAsync("absence-daily", "ISchoolYearProvider.GetActiveAsync", async () =>
            await years.GetActiveAsync() is null ? 0 : 1);
        await TimeDirectCallAsync("absence-daily", "IStudentRepository.ListByYearAsync", async () =>
            (await students.ListByYearAsync(year, cycle)).Count);

        // student-profile-prototype (StudentProfileViewModel.ActivateAsync with a request)
        await TimeDirectCallAsync("student-profile-prototype", "IStudentRepository.ListByYearAsync (picker)", async () =>
            (await students.ListByYearAsync(year, cycle)).Count);
        if (!string.IsNullOrEmpty(_host.SampleStudentCode))
        {
            await TimeDirectCallAsync("student-profile-prototype", "IStudentProfileQuery.BuildAsync", async () =>
            {
                _ = await profile.BuildAsync(_host.SampleStudentCode, year);
                return 1;
            });
        }
    }

    private async Task TimeDirectCallAsync(string pageId, string call, Func<Task<int>> action)
    {
        string? error = null;
        int rows = 0;
        try
        {
            rows = await action(); // warm-up, not measured
            _sampler.BeginWindow("attribution");
            long start = Stopwatch.GetTimestamp();
            rows = await action();
            double ms = Ms(start);
            await PumpInputAsync();
            WindowStats stall = _sampler.EndWindow();
            DirectCallSample row = new(pageId, call, ms, rows, null);
            _results.DirectCalls.Add(row);
            _log.Info($"  direct {pageId,-26} {call,-52} {Stats.F(ms)} ms rows={rows} " +
                      $"(max-ui-stall={Stats.F(stall.MaxMs)})");
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            _results.DirectCalls.Add(new DirectCallSample(pageId, call, 0, 0, error));
            _log.Info($"  direct {pageId} {call} FAILED: {error}");
        }
    }

    private static int CountRows(object? value)
    {
        if (value is null)
        {
            return 0;
        }

        if (value is string)
        {
            return 1;
        }

        if (value is System.Collections.IEnumerable enumerable)
        {
            int count = 0;
            foreach (object? item in enumerable)
            {
                count += item is null ? 0 : 1;
            }

            return count;
        }

        return 1;
    }

    private async Task MeasureAttachedDetachedAsync()
    {
        string[] pages =
        [
            "settings-defaults",
            "settings-imports",
            "absence-daily",
            "student-profile-prototype",
        ];
        foreach (string pageId in pages)
        {
            PageViewEntry? entry = PageRegistrations.Find(pageId);
            if (entry is null)
            {
                continue;
            }

            // Repeat twice: the first pair tells the steady-state cost, the repeat pair exposes
            // ordering/warm-up effects in the attribution phase.
            for (int repeat = 1; repeat <= 2; repeat++)
            {
                await MeasureActivationRunAsync(entry, attached: false, "detached#" + repeat);
                await MeasureActivationRunAsync(entry, attached: true, "attached#" + repeat);
            }
        }
    }

    private async Task MeasureActivationRunAsync(PageViewEntry entry, bool attached)
        => await MeasureActivationRunAsync(entry, attached, attached ? "attached" : "detached");

    private async Task MeasureActivationRunAsync(PageViewEntry entry, bool attached, string mode)
    {
        if (_stageWindow is null)
        {
            await EnsureStageWindowAsync();
        }

        _stageContent!.Content = null;
        _stageWindow!.UpdateLayout();
        await SettleAsync();

        string? error = null;
        double totalMs = 0;
        double syncPrefixMs = 0;
        double maxStall = 0;
        long opens = 0;
        object? vm = null;
        long opensStart = _host.OpenCounter.EfConnectionOpens.Current;
        try
        {
            vm = PageViewModelFactory.Create(_host.Services, entry.ViewModelType);
            if (vm is INavigationTarget target && entry.PageId == "student-profile-prototype"
                && !string.IsNullOrEmpty(_host.SampleStudentCode))
            {
                target.SetNavigationParameter(new StudentProfileRequest(_host.SampleStudentCode));
            }

            if (attached)
            {
                _stageContent.Content = vm;
                _stageWindow.UpdateLayout();
                await SettleAsync();
            }

            _sampler.BeginWindow("attribution");
            long start = Stopwatch.GetTimestamp();
            if (vm is IPageActivation activation)
            {
                Task task = activation.ActivateAsync();
                syncPrefixMs = Ms(start);
                await task;
            }

            totalMs = Ms(start);
            await PumpInputAsync();
            maxStall = _sampler.EndWindow().MaxMs;
            opens = _host.OpenCounter.EfConnectionOpens.Current - opensStart;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            totalMs = Ms(opensStart);
            _log.Info($"  attached/detached {entry.PageId} FAILED: {error}");
        }
        finally
        {
            _stageContent!.Content = null;
            _stageWindow!.UpdateLayout();
            await SettleAsync();
            (vm as IDisposable)?.Dispose();
        }

        AttachedDetachedSample row = new(
            entry.PageId,
            mode,
            totalMs,
            syncPrefixMs,
            maxStall,
            opens,
            error);
        _results.AttachedDetached.Add(row);
        _log.Info($"  activation {entry.PageId,-26} {mode,-12} " +
                  $"total={Stats.F(totalMs)} sync-prefix={Stats.F(syncPrefixMs)} max-ui-stall={Stats.F(maxStall)} " +
                  $"ef-opens={opens}" + (error is null ? string.Empty : " ERROR=" + error));
    }

    // ------------------------------------------------------------------ part 5

    private async Task Part5ShellE2eAsync()
    {
        _log.Info("=== PART 5: end-to-end ShellWindow + ShellViewModel navigation ===");
        ServiceProvider sp = _host.Services;
        INavigationService navigation = sp.GetRequiredService<INavigationService>();
        PageRegistrations.RegisterFactories(navigation, vmType => PageViewModelFactory.Create(sp, vmType));

        AppSession session = sp.GetRequiredService<AppSession>();
        ShellViewModel shell = new(
            sp.GetRequiredService<PageRegistry>(),
            navigation,
            sp.GetRequiredService<IMessageService>(),
            sp.GetRequiredService<ThemeManager>(),
            sp.GetRequiredService<ILocalizer>(),
            sp.GetRequiredService<ICommandErrorSink>(),
            sp.GetRequiredService<IModuleAvailability>(),
            session,
            session,
            session.User?.Role ?? "viewer",
            databaseLifecycle: sp.GetRequiredService<DatabaseLifecycle>());
        sp.GetRequiredService<DestinationSwitchBridge>().Attach(shell);

        _shellWindow = new ShellWindow(null, navigation)
        {
            DataContext = shell,
            Left = -20000,
            Top = -20000,
            ShowInTaskbar = false,
        };
        _shellWindow.Show();
        await SettleAsync();
        await shell.LoadCyclesAsync();
        await shell.LoadSchoolYearsAsync();
        await SettleAsync();
        await shell.NavigateHomeAsync();
        await SettleAsync();
        _log.Info("shell window shown; home page loaded before the measured loop");

        foreach (string pageId in _options.Pages)
        {
            await MeasureOneShellNavigationAsync(shell, pageId, -1);
        }

        for (int iteration = 0; iteration < _options.Iterations; iteration++)
        {
            foreach (string pageId in _options.Pages)
            {
                await MeasureOneShellNavigationAsync(shell, pageId, iteration);
            }
        }

        _shellWindow.Close();
        _shellWindow = null;
        shell.Dispose();
        _log.Info("shell window closed");
    }

    private async Task MeasureOneShellNavigationAsync(ShellViewModel shell, string pageId, int iteration)
    {
        PageViewEntry? entry = PageRegistrations.Find(pageId);
        if (entry is null)
        {
            _results.E2e.Add(new E2eSample(pageId, iteration, 0, 0, 0, 0, 0, 0, 0, "page id not registered"));
            return;
        }

        long opensStart = _host.OpenCounter.EfConnectionOpens.Current;
        _sampler.BeginWindow("e2e-sync");
        long start = Stopwatch.GetTimestamp();
        string? error = null;
        double syncMs = 0;
        double commandMs = 0;
        double loadedMs = 0;
        double activateMs = 0;
        double totalMs = 0;
        try
        {
            long executeStart = Stopwatch.GetTimestamp();
            shell.NavigateCommand.Execute(pageId);
            syncMs = Ms(executeStart);

            _sampler.SetStage("e2e-loaded");
            Task? commandTask = shell.NavigateCommand.ExecutionTask;
            if (commandTask is not null)
            {
                await commandTask;
            }

            commandMs = Ms(start);

            // Wait until the page view actually exists in the window's visual tree and is loaded.
            Type viewType = entry.ViewType;
            long deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 10);
            object? content = shell.CurrentContent;
            bool found = false;
            while (true)
            {
                if (_shellWindow?.Content is DependencyObject root && FindLoadedView(root, viewType) is not null)
                {
                    found = true;
                    break;
                }

                if (Stopwatch.GetTimestamp() > deadline)
                {
                    break;
                }

                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            }

            loadedMs = Ms(start);
            if (!found)
            {
                error = "page view not found in the visual tree within 10 s";
            }

            _sampler.SetStage("e2e-activate");
            IAsyncRelayCommand<PageActivationRequest> activate = shell.ActivatePageCommand;
            if (activate.IsRunning || (activate.ExecutionTask is { IsCompleted: false }))
            {
                Task? activationTask = activate.ExecutionTask;
                if (activationTask is not null)
                {
                    await activationTask;
                }
            }

            activateMs = Ms(start);
            _sampler.SetStage("e2e-settle");
            await SettleAsync();
            totalMs = Ms(start);
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            totalMs = Ms(start);
            _log.Info($"  e2e {pageId} iteration {iteration} FAILED: {error}");
        }

        long opens = _host.OpenCounter.EfConnectionOpens.Current - opensStart;
        await PumpInputAsync();
        WindowStats stall = _sampler.EndWindow();
        E2eSample sample = new(
            pageId, iteration, syncMs, commandMs, loadedMs, activateMs, totalMs, stall.MaxMs, opens, error);
        _results.E2e.Add(sample);
        _log.Info($"  e2e it{iteration} {pageId,-28} executeCall={Stats.F(syncMs)} " +
                  $"viewLoaded={Stats.F(loadedMs)} activationDone={Stats.F(activateMs)} " +
                  $"total={Stats.F(totalMs)} max-ui-stall={Stats.F(stall.MaxMs)} ef-opens={opens}" +
                  (error is null ? string.Empty : " ERROR=" + error));
        if (stall.PerStageMaxMs.Count > 0)
        {
            _log.Info("        stalls-by-stage: " + string.Join(", ",
                stall.PerStageMaxMs.Select(pair => pair.Key + "=" + Stats.F(pair.Value) + "ms")));
        }
    }

    // ------------------------------------------------------------------ helpers

    private static FrameworkElement? FindLoadedView(DependencyObject root, Type viewType)
    {
        if (root is FrameworkElement element && viewType.IsInstanceOfType(element) && element.IsLoaded)
        {
            return element;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            FrameworkElement? match = FindLoadedView(VisualTreeHelper.GetChild(root, i), viewType);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>Lets the dispatcher process every higher-priority operation (layout, render, Loaded, Normal continuations).</summary>
    private static async Task SettleAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
    }

    private static double Ms(long startTimestamp) =>
        (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;

    private void CloseWindows()
    {
        if (_stageWindow is not null)
        {
            _stageContent!.Content = null;
            _previousVm = null;
            _stageWindow.Close();
            _stageWindow = null;
        }

        if (_shellWindow is not null)
        {
            _shellWindow.Close();
            _shellWindow = null;
        }
    }
}
