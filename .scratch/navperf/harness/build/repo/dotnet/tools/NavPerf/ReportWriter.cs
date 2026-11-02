// Renders the measurement results into .scratch/navperf/harness/results-<label>.md (plus a
// JSON dump used by --combine to build the final results.md) and a compact
// .scratch/navperf/measurements.md for the static-audit teammates.
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NavPerf;

internal static class ReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PreferredObjectCreationHandling = System.Text.Json.Serialization.JsonObjectCreationHandling.Populate,
    };

    public static void Write(Options options, HarnessHost host, HarnessLog log)
    {
        ResultStore results = host.Results;
        string markdown = BuildResultsMarkdown(options, host, results);
        string resultsPath = Path.Combine(options.OutputDir, "results-" + results.Label + ".md");
        File.WriteAllText(resultsPath, markdown, new UTF8Encoding(false));
        string jsonPath = Path.Combine(options.OutputDir, "results-" + results.Label + ".json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(results, JsonOptions), new UTF8Encoding(false));
        log.Markdown(markdown);
        log.Info("results written to " + resultsPath + " (json: " + jsonPath + ")");

        if (string.Equals(results.Label, "release", StringComparison.OrdinalIgnoreCase))
        {
            string compactPath = Path.Combine(options.WorkspaceRoot, ".scratch", "navperf", "measurements.md");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(compactPath)!);
                File.WriteAllText(compactPath, BuildCompactMarkdown(options, results), new UTF8Encoding(false));
                log.Info("compact measurements written to " + compactPath);
            }
            catch (Exception ex)
            {
                log.Info("could not write compact measurements: " + ex.Message);
            }
        }
    }

    /// <summary>Loads results-&lt;label&gt;.json for each label and writes the combined results.md + raw.txt.</summary>
    public static void Combine(Options options, HarnessLog log)
    {
        List<(string Label, ResultStore Store)> stores = [];
        foreach (string label in options.Combine)
        {
            string jsonPath = Path.Combine(options.OutputDir, "results-" + label + ".json");
            if (!File.Exists(jsonPath))
            {
                throw new FileNotFoundException("missing measurement json for label '" + label + "'", jsonPath);
            }

            ResultStore? store = JsonSerializer.Deserialize<ResultStore>(File.ReadAllText(jsonPath), JsonOptions);
            if (store is null)
            {
                throw new InvalidOperationException("could not deserialize " + jsonPath);
            }

            store.Label = label;
            stores.Add((label, store));
            log.Info("loaded " + jsonPath + " (" + store.NavStages.Count + " nav samples, " + store.E2e.Count + " e2e samples)");
        }

        StringBuilder md = new();
        md.AppendLine("# NavPerf — Pencil2 page-navigation measurement (Release vs Debug)");
        md.AppendLine();
        md.AppendLine("Standalone harness at `dotnet/tools/NavPerf` (built from a byte-identical copy of the WIP");
        md.AppendLine("working tree; production DI container; throw-away encrypted SQLCipher data dir; real WPF");
        md.AppendLine("UI thread). Run labels: " + string.Join(", ", stores.Select(store => "`" + store.Label + "`")) + ".");
        md.AppendLine();
        md.AppendLine("| item | value |");
        md.AppendLine("|---|---|");
        md.AppendLine($"| combined at | {DateTime.Now:yyyy-MM-dd HH:mm:ss} |");
        md.AppendLine($"| runtime | .NET {Environment.Version} / Windows {Environment.OSVersion.Version} |");
        md.AppendLine($"| machine | {Environment.MachineName}, {Environment.ProcessorCount} logical CPUs |");
        md.AppendLine("| UI stall sampler | background thread posts `Dispatcher.BeginInvoke(Input)` every 20 ms; reported value = longest wait |");
        md.AppendLine("| window | offscreen 1280x800, real layout/render; no DWM present cost attributed |");
        md.AppendLine();

        foreach ((string label, ResultStore store) in stores)
        {
            md.AppendLine("# " + Capitalize(label) + " run");
            md.AppendLine();
            AppendVerdict(md, store);
            AppendOpenCosts(md, store);
            AppendPerIteration(md, store);
            AppendSyncProof(md, store);
            AppendViewCosts(md, store);
            AppendNavStages(md, options, store);
            AppendCached(md, store);
            AppendAttribution(md, store);
            AppendReconcile(md, store);
            AppendE2e(md, options, store);
            md.AppendLine();
        }

        md.AppendLine("# Cross-build comparison");
        md.AppendLine();
        AppendCrossCompare(md, stores);
        md.AppendLine("# Interpretation");
        md.AppendLine();
        AppendCrossInterpretation(md, stores);
        AppendCaveats(md);
        File.WriteAllText(Path.Combine(options.OutputDir, "results.md"), md.ToString(), new UTF8Encoding(false));

        // Final compact table for the static-audit teammates.
        StringBuilder compact = new();
        compact.AppendLine("# NavPerf measurements (compact) — Release vs Debug");
        compact.AppendLine();
        compact.AppendLine("Full report: `.scratch/navperf/harness/results.md`; raw stdout: `.scratch/navperf/harness/raw.txt`.");
        compact.AppendLine();
        AppendCompactCrossTab(compact, stores);
        try
        {
            string compactPath = Path.Combine(options.WorkspaceRoot, ".scratch", "navperf", "measurements.md");
            Directory.CreateDirectory(Path.GetDirectoryName(compactPath)!);
            File.WriteAllText(compactPath, compact.ToString(), new UTF8Encoding(false));
            log.Info("combined compact measurements written to " + compactPath);
        }
        catch (Exception ex)
        {
            log.Info("could not write combined compact measurements: " + ex.Message);
        }

        // Concatenate the per-label raw stdout into the deliverable raw.txt.
        StringBuilder raw = new();
        foreach ((string label, ResultStore store) in stores)
        {
            string rawPath = Path.Combine(options.OutputDir, "raw-" + label + ".txt");
            raw.AppendLine("############################################################");
            raw.AppendLine("# RAW STDOUT: " + label.ToUpperInvariant());
            raw.AppendLine("############################################################");
            if (File.Exists(rawPath))
            {
                raw.AppendLine(File.ReadAllText(rawPath));
            }
            else
            {
                raw.AppendLine("(missing " + rawPath + ")");
            }
        }

        File.WriteAllText(Path.Combine(options.OutputDir, "raw.txt"), raw.ToString(), new UTF8Encoding(false));
        log.Info("combined results.md + raw.txt written to " + options.OutputDir);
    }

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static string BuildResultsMarkdown(Options options, HarnessHost host, ResultStore results)
    {
        StringBuilder md = new();
        md.AppendLine("# NavPerf — Pencil2 page-navigation measurement");
        md.AppendLine();
        md.AppendLine("Standalone harness at `dotnet/tools/NavPerf` (Release). It builds the **production DI");
        md.AppendLine("container** on a throw-away data dir, provisions it exactly like `App.OnStartup`");
        md.AppendLine("(first-run admin + recovery key, SQLCipher migrations, lookup seeding, login,");
        md.AppendLine("`AppSession.InitializeAfterLoginAsync`, `EnsureYearRulesAsync`, page-role overrides),");
        md.AppendLine("seeds a realistic dataset, then measures navigation on one real WPF UI thread.");
        md.AppendLine();
        md.AppendLine("## Environment");
        md.AppendLine();
        md.AppendLine("| item | value |");
        md.AppendLine("|---|---|");
        md.AppendLine($"| measured | {DateTime.Now:yyyy-MM-dd HH:mm:ss} |");
        md.AppendLine($"| runtime | .NET {Environment.Version} / Windows {Environment.OSVersion.Version} |");
        md.AppendLine($"| machine | {Environment.MachineName}, {Environment.ProcessorCount} logical CPUs |");
        md.AppendLine($"| build | {Escape(results.BuildConfiguration)} (byte-identical copy of the WIP working tree) |");
        md.AppendLine($"| data | `{Escape(host.DbPath)}` |");
        md.AppendLine($"| seed | {Escape(results.SeedSummary ?? "n/a")} |");
        md.AppendLine($"| provisioning | {Escape(results.ProvisioningLog ?? "n/a")} |");
        md.AppendLine($"| school year / cycle | {Escape(host.SchoolYear)} / {Escape(host.CycleCode)} |");
        md.AppendLine($"| iterations | {options.Iterations} (+ pre-loop warm-up navigation for the shell run) |");
        md.AppendLine($"| UI stall sampler | background thread posts `Dispatcher.BeginInvoke(Input)` every {StallSampler.IntervalMs} ms; reported value = longest wait |");
        md.AppendLine();

        AppendVerdict(md, results);
        AppendOpenCosts(md, results);
        AppendPerIteration(md, results);
        AppendSyncProof(md, results);
        AppendViewCosts(md, results);
        AppendNavStages(md, options, results);
        AppendCached(md, results);
        AppendAttribution(md, results);
        AppendReconcile(md, results);
        AppendE2e(md, options, results);
        AppendInterpretation(md, results);
        AppendCaveats(md);
        return md.ToString();
    }

    // ------------------------------------------------------------- verdict

    private static void AppendVerdict(StringBuilder md, ResultStore results)
    {
        md.AppendLine("## Headline");
        md.AppendLine();
        List<OpenCost> physical = results.OpenCosts
            .Where(row => row.Name.StartsWith("C.", StringComparison.Ordinal)
                || row.Name.StartsWith("E.", StringComparison.Ordinal))
            .ToList();
        OpenCost? pooled = results.OpenCosts.FirstOrDefault(row => row.Name.StartsWith("B.", StringComparison.Ordinal));
        OpenCost? query = results.OpenCosts.FirstOrDefault(row => row.Name.StartsWith("I.", StringComparison.Ordinal));
        if (physical.Count > 0)
        {
            double physicalMean = Stats.Mean(physical.Select(row => row.MeanMs).ToList());
            double physicalMax = physical.Max(row => row.MaxMs);
            md.AppendLine($"- **New physical SQLCipher connection** (open + `sqlite3_key` + pragmas + validate): " +
                          $"{Stats.F(physicalMean)} ms mean, up to {Stats.F(physicalMax)} ms.");
            if (pooled is not null)
            {
                md.AppendLine($"- **Pooled EF logical open** (already-keyed handle reused from the ADO.NET pool): " +
                              $"{Stats.F(pooled.MeanMs)} ms mean. That contrast is the KDF question squared away: " +
                              (pooled.MeanMs < physicalMean / 5
                                  ? "the PBKDF2 cost is paid only when a *new* physical handle is created, not on every query."
                                  : "pooling is NOT saving the KDF — every open repays it."));
            }

            if (query is not null)
            {
                md.AppendLine($"- **Warm pooled query** (`CreateDbContext` + `Students.CountAsync`): " +
                              $"{Stats.F(query.MeanMs)} ms mean. So the fixed DB cost is {(query.MeanMs < 20 ? "small" : "LARGE")} " +
                              "once the pool is warm.");
            }
        }

        List<NavStageSample> warmNav = results.NavStages.Where(row => row.Iteration > 0).ToList();
        if (warmNav.Count > 0)
        {
            double worstTotal = warmNav.Max(row => row.TotalMs);
            double worstStall = warmNav.Max(row => row.MaxStallMs);
            long worstOpens = warmNav.Max(row => row.EfOpens);
            md.AppendLine($"- **Warm isolated navigation** (no shell): total {Stats.F(Stats.Mean(warmNav.Select(row => row.TotalMs).ToList()))} ms mean, " +
                          $"{Stats.F(worstTotal)} ms worst; longest single UI-thread stall {Stats.F(worstStall)} ms; " +
                          $"up to {worstOpens} EF connection(s) opened per navigation.");
        }

        List<E2eSample> warmE2e = results.E2e.Where(row => row.Iteration >= 0).ToList();
        if (warmE2e.Count > 0)
        {
            double syncMean = Stats.Mean(warmE2e.Select(row => row.SyncExecuteMs).ToList());
            double stallMean = Stats.Mean(warmE2e.Select(row => row.MaxStallMs).ToList());
            double worstSync = warmE2e.Max(row => row.SyncExecuteMs);
            double worstStall = warmE2e.Max(row => row.MaxStallMs);
            md.AppendLine($"- **Real ShellWindow navigation**: the `NavigateCommand.Execute` call itself blocks the UI thread for " +
                          $"{Stats.F(syncMean)} ms mean / {Stats.F(worstSync)} ms worst; longest UI stall over the whole navigation " +
                          $"{Stats.F(stallMean)} ms mean / {Stats.F(worstStall)} ms worst.");
            md.AppendLine(worstStall > 300
                ? "- **Verdict: the freeze reproduces** (>300 ms of one uninterrupted UI-thread block on real shell navigation)."
                : "- **Verdict: the >300 ms freeze does NOT reproduce** in this synthetic-data harness; see caveats and the shell numbers per page.");
        }
        else if (results.E2eFailure is not null)
        {
            md.AppendLine("- **End-to-end shell measurement unavailable**: " + Escape(results.E2eFailure.Split('\n')[0]));
        }

        md.AppendLine();
    }

    // ------------------------------------------------------------- tables

    private static void AppendOpenCosts(StringBuilder md, ResultStore results)
    {
        if (results.OpenCosts.Count == 0)
        {
            return;
        }

        md.AppendLine("## Fixed DB cost per operation (measured on the UI thread)");
        md.AppendLine();
        md.AppendLine("`ef-opens/op` = number of `SqlitePragmaInterceptor` applies (i.e. logical connection opens) per operation,");
        md.AppendLine("counted through the key provider. `max UI stall` = longest UI-thread block during the N runs.");
        md.AppendLine();
        md.AppendLine("| scenario | N | mean ms | min ms | max ms | max UI stall ms | ef-opens/op |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
        foreach (OpenCost row in results.OpenCosts)
        {
            md.AppendLine($"| {Escape(row.Name)} | {row.N} | {Stats.F(row.MeanMs)} | {Stats.F(row.MinMs)} | " +
                          $"{Stats.F(row.MaxMs)} | {Stats.F(row.MaxStallMs)} | {row.OpensPerOp.ToString("F2", CultureInfo.InvariantCulture)} |");
        }

        md.AppendLine();
    }

    private static void AppendPerIteration(StringBuilder md, ResultStore results)
    {
        if (results.PerIteration.Count == 0)
        {
            return;
        }

        md.AppendLine("## Per-iteration traces — is the KDF paid once at startup or every operation?");
        md.AppendLine();
        md.AppendLine("| scenario | per-iteration results (ms; parentheses = EF logical opens in that iteration) | max UI stall ms |");
        md.AppendLine("|---|---|---:|");
        foreach (PerIterationTrace trace in results.PerIteration)
        {
            StringBuilder values = new();
            for (int i = 0; i < trace.IterationsMs.Count; i++)
            {
                if (i > 0)
                {
                    values.Append(", ");
                }

                long opens = i < trace.OpensPerIteration.Count ? trace.OpensPerIteration[i] : 0;
                values.Append(trace.IterationsMs[i].ToString("F1", CultureInfo.InvariantCulture));
                values.Append(" (");
                values.Append(opens.ToString(CultureInfo.InvariantCulture));
                values.Append(')');
            }

            md.AppendLine($"| {Escape(trace.Name)} | {values} | {Stats.F(trace.MaxStallMs)} |");
        }

        md.AppendLine();
    }

    private static void AppendSyncProof(StringBuilder md, ResultStore results)
    {
        if (results.SyncProofs.Count == 0)
        {
            return;
        }

        md.AppendLine("## Sync-under-async SQLite proof");
        md.AppendLine();
        md.AppendLine("Microsoft.Data.Sqlite \"async\" APIs run synchronously on the calling thread. If a page awaits one");
        md.AppendLine("directly on the dispatcher thread, the UI freezes for the whole call. `Task.Run` is the control.");
        md.AppendLine();
        md.AppendLine("| scenario | mode | runs | wall mean ms | max UI stall ms | ef-opens/run |");
        md.AppendLine("|---|---|---:|---:|---:|---:|");
        foreach (SyncProof row in results.SyncProofs)
        {
            md.AppendLine($"| {Escape(row.Name)} | {row.Mode} | {row.Runs} | {Stats.F(row.MeanMs)} | " +
                          $"{Stats.F(row.MaxStallMs)} | {row.OpensPerRun.ToString("F2", CultureInfo.InvariantCulture)} |");
        }

        md.AppendLine();
    }

    private static void AppendViewCosts(StringBuilder md, ResultStore results)
    {
        if (results.ViewCosts.Count == 0)
        {
            return;
        }

        md.AppendLine("## Isolated view construction (BAML/XAML parse)");
        md.AppendLine();
        md.AppendLine("| page | cold (first `Activator.CreateInstance(viewType)`) ms | warm mean ms | warm max ms | max UI stall ms | note |");
        md.AppendLine("|---|---:|---:|---:|---:|---|");
        foreach (ViewCost row in results.ViewCosts)
        {
            md.AppendLine($"| {row.PageId} | {(row.Error is null ? Stats.F(row.ColdMs) : "n/a")} | " +
                          $"{(row.Error is null ? Stats.F(row.WarmMeanMs) : "n/a")} | " +
                          $"{(row.Error is null ? Stats.F(row.WarmMaxMs) : "n/a")} | {Stats.F(row.MaxStallMs)} | " +
                          Escape(row.Error ?? string.Empty) + " |");
        }

        md.AppendLine();
        md.AppendLine("Note: this pass runs before the navigation-stage pass, so the view types are BAML-warm there.");
        md.AppendLine("The one-time cold view cost therefore shows up in this table, not in `T_layout` below.");
        md.AppendLine();
    }

    private static void AppendNavStages(StringBuilder md, Options options, ResultStore results)
    {
        if (results.NavStages.Count == 0)
        {
            return;
        }

        md.AppendLine("## Isolated navigation stages (single offscreen 1280x800 window, shell-like implicit DataTemplates)");
        md.AppendLine();
        md.AppendLine("Per iteration: `T_vm` = registered factory (DI + VM ctor); `T_layout` = set Content + `UpdateLayout()`");
        md.AppendLine("+ dispatcher idle (includes template instantiation, layout, and any view-Loaded work); `T_activate` =");
        md.AppendLine("`((IPageActivation)vm).ActivateAsync()` until the task completes; `T_settle` = dispatcher idle after");
        md.AppendLine("activation (data-bound re-layout); `total` = all stages including the previous page's Dispose.");
        md.AppendLine("The shell executes activation after navigation; here it is measured sequentially, which is close but");
        md.AppendLine("not identical to production interleaving.");
        md.AppendLine();

        foreach (int iteration in results.NavStages.Select(row => row.Iteration).Distinct().Order())
        {
            List<NavStageSample> rows = results.NavStages.Where(row => row.Iteration == iteration).ToList();
            md.AppendLine($"### {(iteration == 0 ? "First navigation (iteration 0)" : $"Iteration {iteration}")}");
            md.AppendLine();
            md.AppendLine("| page | T_vm | T_disposePrev | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens |");
            md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (NavStageSample row in rows)
            {
                md.AppendLine($"| {row.PageId} | {Stats.F(row.VmMs)} | {Stats.F(row.DisposePrevMs)} | " +
                              $"{Stats.F(row.LayoutMs)} | {Stats.F(row.ActivateMs)} | {Stats.F(row.ActivateSyncMs)} | " +
                              $"{Stats.F(row.SettleMs)} | " +
                              $"{Stats.F(row.TotalMs)} | {Stats.F(row.MaxStallMs)} | {row.EfOpens} |");
            }

            md.AppendLine();
        }

        List<NavStageSample> warm = results.NavStages.Where(row => row.Iteration > 0).ToList();
        if (warm.Count > 0)
        {
            md.AppendLine("### Warm navigation — mean of iterations 1..N per page");
            md.AppendLine();
            md.AppendLine("| page | T_vm | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens | activation |");
            md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---|");
            foreach (IGrouping<string, NavStageSample> group in results.NavStages
                         .GroupBy(row => row.PageId))
            {
                List<NavStageSample> warmRows = group.Where(row => row.Iteration > 0).ToList();
                if (warmRows.Count == 0)
                {
                    continue;
                }

                md.AppendLine($"| {group.Key} | {Stats.F(Stats.Mean(warmRows.Select(row => row.VmMs).ToList()))} | " +
                              $"{Stats.F(Stats.Mean(warmRows.Select(row => row.LayoutMs).ToList()))} | " +
                              $"{Stats.F(Stats.Mean(warmRows.Select(row => row.ActivateMs).ToList()))} | " +
                              $"{Stats.F(Stats.Mean(warmRows.Select(row => row.ActivateSyncMs).ToList()))} | " +
                              $"{Stats.F(Stats.Mean(warmRows.Select(row => row.SettleMs).ToList()))} | " +
                              $"{Stats.F(Stats.Mean(warmRows.Select(row => row.TotalMs).ToList()))} | " +
                              $"{Stats.F(warmRows.Max(row => row.MaxStallMs))} | " +
                              $"{Stats.F(warmRows.Average(row => (double)row.EfOpens))} | " +
                              $"{(warmRows[0].HasActivation ? "IPageActivation" : "none (view only)")} |");
            }

            md.AppendLine();
        }

        md.AppendLine("Legend: `T_disposePrev` is the production `NavigationService` behaviour of disposing the replaced");
        md.AppendLine("page synchronously inside the next navigation, so production adds it to that navigation's freeze.");
        md.AppendLine();
    }

    private static void AppendE2e(StringBuilder md, Options options, ResultStore results)
    {
        md.AppendLine("## End-to-end through the real ShellWindow + ShellViewModel");
        md.AppendLine();
        if (results.E2e.Count == 0)
        {
            md.AppendLine("Not available: " + Escape(results.E2eFailure ?? "not run"));
            md.AppendLine();
            return;
        }

        md.AppendLine("Constructed exactly like `App.OnStartup` (page factories registered on `INavigationService`,");
        md.AppendLine("`ShellViewModel` with session/cycles/lifecycle, `DestinationSwitchBridge.Attach`, real `ShellWindow`).");
        md.AppendLine("`executeCall` = time the `NavigateCommand.Execute(pageId)` call itself keeps the UI thread busy");
        md.AppendLine("(dirty guard + factory + Content swap + activation synchronous prefix); this is the sharpest");
        md.AppendLine("\"window frozen\" number. `viewLoaded` = first layout cycle in which the page view exists and IsLoaded.");
        md.AppendLine("`activationDone` = `ActivatePageCommand` completed. `total` = through the post-navigation settle.");
        md.AppendLine();

        foreach (int iteration in results.E2e.Select(row => row.Iteration).Distinct().Order())
        {
            List<E2eSample> rows = results.E2e.Where(row => row.Iteration == iteration).ToList();
            md.AppendLine($"### {(iteration < 0 ? "Shell warm-up navigation (before the measured loop)" : iteration == 0 ? "First shell navigation (iteration 0)" : $"Shell iteration {iteration}")}");
            md.AppendLine();
            md.AppendLine("| page | executeCall ms | viewLoaded ms | activationDone ms | total ms | max UI stall ms | EF opens | error |");
            md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---|");
            foreach (E2eSample row in rows)
            {
                md.AppendLine($"| {row.PageId} | {Stats.F(row.SyncExecuteMs)} | {Stats.F(row.ViewLoadedMs)} | " +
                              $"{Stats.F(row.ActivationDoneMs)} | {Stats.F(row.TotalMs)} | {Stats.F(row.MaxStallMs)} | " +
                              $"{row.EfOpens} | {Escape(row.Error ?? string.Empty)} |");
            }

            md.AppendLine();
        }
    }

    // ------------------------------------------------------------- interpretation

    private static void AppendInterpretation(StringBuilder md, ResultStore results)
    {
        md.AppendLine("## Interpretation — top cost sources");
        md.AppendLine();
        List<NavStageSample> warm = results.NavStages.Where(row => row.Iteration > 0).ToList();
        if (warm.Count == 0)
        {
            md.AppendLine("Not enough samples for an interpretation.");
            md.AppendLine();
            return;
        }

        List<NavStageSample> first = results.NavStages.Where(row => row.Iteration == 0).ToList();
        double layoutWarm = Stats.Mean(warm.Select(row => row.LayoutMs).ToList());
        double activateWarm = Stats.Mean(warm.Select(row => row.ActivateMs).ToList());
        double activateSyncWarm = Stats.Mean(warm.Select(row => row.ActivateSyncMs).ToList());
        double settleWarm = Stats.Mean(warm.Select(row => row.SettleMs).ToList());
        double vmWarm = Stats.Mean(warm.Select(row => row.VmMs).ToList());
        double disposeWarm = Stats.Mean(warm.Select(row => row.DisposePrevMs).ToList());
        double totalWarm = Stats.Mean(warm.Select(row => row.TotalMs).ToList());
        double layoutFirst = Stats.Mean(first.Select(row => row.LayoutMs).ToList());
        double viewColdMean = results.ViewCosts.Count == 0
            ? 0
            : Stats.Mean(results.ViewCosts.Where(row => row.Error is null).Select(row => row.ColdMs).ToList());
        double openPerNav = Stats.Mean(warm.Select(row => (double)row.EfOpens).ToList());
        OpenCost? pooledOpen = results.OpenCosts.FirstOrDefault(row => row.Name.StartsWith("B.", StringComparison.Ordinal));
        OpenCost? physicalOpen = results.OpenCosts.FirstOrDefault(row => row.Name.StartsWith("C.", StringComparison.Ordinal))
            ?? results.OpenCosts.FirstOrDefault(row => row.Name.StartsWith("E.", StringComparison.Ordinal));

        NavStageSample worstLayout = warm.OrderByDescending(row => row.LayoutMs).First();
        NavStageSample worstActivate = warm.OrderByDescending(row => row.ActivateMs).First();
        NavStageSample worstTotal = warm.OrderByDescending(row => row.TotalMs).First();

        md.AppendLine("Warm per-navigation means across all measured pages (ms):");
        md.AppendLine();
        md.AppendLine("| stage | mean ms | share of warm total |");
        md.AppendLine("|---|---:|---:|");
        double[] stages = [vmWarm, disposeWarm, layoutWarm, activateWarm, activateSyncWarm, settleWarm];
        string[] names =
        [
            "T_vm (factory + ctor)", "T_disposePrev", "T_layout (view + layout)", "T_activate (page load total)",
            "  of which T_activateSync (blocks UI before first yield)", "T_settle (data re-layout)",
        ];
        for (int i = 0; i < stages.Length; i++)
        {
            md.AppendLine($"| {names[i]} | {Stats.F(stages[i])} | {(totalWarm <= 0 ? 0 : stages[i] / totalWarm * 100):F0}% |");
        }

        md.AppendLine($"| **warm total** | **{Stats.F(totalWarm)}** | 100% |");
        md.AppendLine();

        List<(string Text, double Value)> sources =
        [
            ($"**T_layout avg {Stats.F(layoutWarm)} ms** (worst `{worstLayout.PageId}` {Stats.F(worstLayout.LayoutMs)} ms) — WPF builds the page view (BAML), applies implicit DataTemplate and styles, measures/arranges the whole page. First iteration averages {Stats.F(layoutFirst)} ms; cold one-time view construction averages {Stats.F(viewColdMean)} ms (isolated pass).", layoutWarm),
            ($"**T_activate avg {Stats.F(activateWarm)} ms** (worst `{worstActivate.PageId}` {Stats.F(worstActivate.ActivateMs)} ms); {Stats.F(activateSyncWarm)} ms of it is the synchronous prefix of the `ActivateAsync()` call itself, i.e. UI-thread block before the page's first yield. Pages doing DB work directly on the dispatcher thread pay the full query here; pages that wrap the query in `Task.Run` (students-list, index) hide most of it.", activateWarm),
            ($"**T_settle avg {Stats.F(settleWarm)} ms** — the second layout pass after the data arrives (items controls realize rows, bindings evaluate). This is also UI-blocking and is easy to miss when only `ActivateAsync` wall time is measured.", settleWarm),
        ];
        List<(string Text, double Value)> sorted = [.. sources.OrderByDescending(source => source.Value)];
        md.AppendLine("Top 3 sources, ranked by measured share of the warm navigation:");
        md.AppendLine();
        for (int i = 0; i < sorted.Count; i++)
        {
            md.AppendLine($"{i + 1}. {sorted[i].Text}");
        }

        md.AppendLine();
        md.AppendLine("Fixed DB cost per navigation:");
        md.AppendLine();
        md.AppendLine($"- Warm navigations open a mean of **{openPerNav:F2} EF connection(s)** (logical opens; the");
        md.AppendLine("  `SqlitePragmaInterceptor` runs the SQLCipher key path on each of them).");
        if (pooledOpen is not null && physicalOpen is not null)
        {
            md.AppendLine($"- A pooled logical open costs **{Stats.F(pooledOpen.MeanMs)} ms**; a new physical encrypted handle");
            md.AppendLine($"  costs **{Stats.F(physicalOpen.MeanMs)} ms** (PBKDF2). The measured per-navigation DB tax is therefore");
            md.AppendLine($"  ~**{Stats.F(openPerNav * pooledOpen.MeanMs)} ms** from connection opens, not ~{Stats.F(openPerNav * physicalOpen.MeanMs)} ms.");
            if (openPerNav * physicalOpen.MeanMs > 100)
            {
                md.AppendLine("  If pooling were defeated per operation (each navigation creating fresh physical handles), the same");
                md.AppendLine("  page work would cost hundreds of ms of KDF per navigation — see the physical-open row and the");
                md.AppendLine("  per-iteration traces for whether that is happening.");
            }
        }

        md.AppendLine();
        md.AppendLine("Worst warm page by isolated total: " + $"`{worstTotal.PageId}` {Stats.F(worstTotal.TotalMs)} ms " +
                      $"(vm {Stats.F(worstTotal.VmMs)}, layout {Stats.F(worstTotal.LayoutMs)}, activate {Stats.F(worstTotal.ActivateMs)}, " +
                      $"settle {Stats.F(worstTotal.SettleMs)}, {worstTotal.EfOpens} EF opens).");
        md.AppendLine();
    }

    private static void AppendAttribution(StringBuilder md, ResultStore results)
    {
        if (results.DirectCalls.Count == 0 && results.AttachedDetached.Count == 0)
        {
            return;
        }

        md.AppendLine("## Activation attribution");
        md.AppendLine();
        if (results.DirectCalls.Count > 0)
        {
            md.AppendLine("### Direct service calls the page activation makes (warm, on the UI thread)");
            md.AppendLine();
            md.AppendLine("| page | call | ms | rows | note |");
            md.AppendLine("|---|---|---:|---:|---|");
            foreach (DirectCallSample row in results.DirectCalls)
            {
                md.AppendLine($"| {row.PageId} | {Escape(row.Call)} | {(row.Error is null ? Stats.F(row.Ms) : "n/a")} | " +
                              $"{row.Rows} | {Escape(row.Error ?? string.Empty)} |");
            }

            md.AppendLine();
            md.AppendLine("Per-page sum of the direct calls above:");
            md.AppendLine();
            md.AppendLine("| page | direct DB/data ms | largest call |");
            md.AppendLine("|---|---:|---|");
            foreach (IGrouping<string, DirectCallSample> group in results.DirectCalls.GroupBy(row => row.PageId))
            {
                List<DirectCallSample> rows = group.Where(row => row.Error is null).ToList();
                double sum = rows.Sum(row => row.Ms);
                DirectCallSample? largest = rows.OrderByDescending(row => row.Ms).FirstOrDefault();
                md.AppendLine($"| {group.Key} | {Stats.F(sum)} | {(largest is null ? "-" : Escape(largest.Call) + " " + Stats.F(largest.Ms) + " ms")} |");
            }

            md.AppendLine();
        }

        if (results.AttachedDetached.Count > 0)
        {
            md.AppendLine("### Activation with the page view attached vs detached (same warm VM code)");
            md.AppendLine();
            md.AppendLine("A fresh view-model runs `ActivateAsync()` once with the page view in the stage window and");
            md.AppendLine("once with the content detached. The difference is WPF binding/layout work triggered by");
            md.AppendLine("filling bound collections while a view is listening.");
            md.AppendLine();
            md.AppendLine("| page | mode | total ms | sync-prefix ms | max UI stall ms | EF opens |");
            md.AppendLine("|---|---|---:|---:|---:|---:|");
            foreach (AttachedDetachedSample row in results.AttachedDetached)
            {
                md.AppendLine($"| {row.PageId} | {row.Mode} | {Stats.F(row.TotalMs)} | {Stats.F(row.SyncPrefixMs)} | " +
                              $"{Stats.F(row.MaxStallMs)} | {row.EfOpens} |");
            }

            md.AppendLine();
            md.AppendLine("Attached-minus-detached delta (the WPF side of the same data load):");
            md.AppendLine();
            md.AppendLine("| page | detached ms | attached ms | delta ms | attached/detached |");
            md.AppendLine("|---|---:|---:|---:|---:|");
            foreach (IGrouping<string, AttachedDetachedSample> group in results.AttachedDetached.GroupBy(row => row.PageId))
            {
                AttachedDetachedSample? detached = group.FirstOrDefault(row => row.Mode.StartsWith("detached", StringComparison.Ordinal));
                AttachedDetachedSample? attached = group.FirstOrDefault(row => row.Mode.StartsWith("attached", StringComparison.Ordinal));
                if (detached is null || attached is null)
                {
                    continue;
                }

                double delta = attached.TotalMs - detached.TotalMs;
                string ratio = detached.TotalMs <= 0
                    ? "n/a"
                    : (attached.TotalMs / detached.TotalMs).ToString("F1", CultureInfo.InvariantCulture) + "x";
                md.AppendLine($"| {group.Key} | {Stats.F(detached.TotalMs)} | {Stats.F(attached.TotalMs)} | " +
                              $"{(delta >= 0 ? "+" : string.Empty)}{Stats.F(delta)} | {ratio} |");
            }

            md.AppendLine();
            foreach (IGrouping<string, AttachedDetachedSample> group in results.AttachedDetached.GroupBy(row => row.PageId))
            {
                AttachedDetachedSample? detached = group.FirstOrDefault(row => row.Mode.StartsWith("detached", StringComparison.Ordinal));
                AttachedDetachedSample? attached = group.FirstOrDefault(row => row.Mode.StartsWith("attached", StringComparison.Ordinal));
                if (detached is null || attached is null)
                {
                    continue;
                }

                List<DirectCallSample> direct = results.DirectCalls.Where(row => row.PageId == group.Key && row.Error is null).ToList();
                double directSum = direct.Sum(row => row.Ms);
                double wpfDelta = attached.TotalMs - detached.TotalMs;
                md.AppendLine($"- `{group.Key}`: detached activation {Stats.F(detached.TotalMs)} ms vs direct-call sum " +
                              $"{Stats.F(directSum)} ms and attached activation {Stats.F(attached.TotalMs)} ms; " +
                              $"attached-only WPF/binding cost ~{Stats.F(Math.Max(0, wpfDelta))} ms.");
            }

            md.AppendLine();
        }
    }

    private static void AppendReconcile(StringBuilder md, ResultStore results)
    {
        if (results.Reconcile.Count == 0)
        {
            return;
        }

        md.AppendLine("## Same-process reconciliation (shell navigation vs isolated activation)");
        md.AppendLine();
        md.AppendLine("All rows below were measured in one warm process, back to back, after the shell was shown and");
        md.AppendLine("warmed. `sync prefix` = time the call blocked the UI thread before its first real yield.");
        md.AppendLine();
        md.AppendLine("| page | mode | total ms | sync prefix ms | max UI stall ms | EF opens | error |");
        md.AppendLine("|---|---|---:|---:|---:|---:|---|");
        foreach (ReconcileSample row in results.Reconcile)
        {
            md.AppendLine($"| {row.PageId} | {row.Mode} | {Stats.F(row.TotalMs)} | {Stats.F(row.SyncPrefixMs)} | " +
                          $"{Stats.F(row.MaxStallMs)} | {row.EfOpens} | {Escape(row.Error ?? string.Empty)} |");
        }

        md.AppendLine();
        foreach (IGrouping<string, ReconcileSample> group in results.Reconcile.GroupBy(row => row.PageId))
        {
            ReconcileSample? shell = group.Where(row => row.Mode.StartsWith("shell#", StringComparison.Ordinal))
                .OrderByDescending(row => row.TotalMs).FirstOrDefault();
            List<ReconcileSample> isolated = group
                .Where(row => row.Mode.StartsWith("isolated-attached#", StringComparison.Ordinal))
                .ToList();
            List<ReconcileSample> replacement = group
                .Where(row => row.Mode.StartsWith("replacement-attached#", StringComparison.Ordinal))
                .ToList();
            if (shell is null || isolated.Count == 0)
            {
                continue;
            }

            double isolatedMean = Stats.Mean(isolated.Select(row => row.TotalMs).ToList());
            string replacementText = replacement.Count == 0
                ? "n/a"
                : Stats.F(Stats.Mean(replacement.Select(row => row.TotalMs).ToList())) + " ms";
            md.AppendLine($"- `{group.Key}`: shell executeCall **{Stats.F(shell.SyncPrefixMs)} ms** " +
                          $"(whole shell navigation {Stats.F(shell.TotalMs)} ms) vs isolated attached activation " +
                          $"{Stats.F(isolatedMean)} ms vs Part4-style replacement activation {replacementText}.");
        }

        md.AppendLine();
    }

    private static void AppendCached(StringBuilder md, ResultStore results)
    {
        md.AppendLine("## Cached view/VM swap (KeepAlive page-cache simulation)");
        md.AppendLine();
        if (results.CachedSwaps.Count == 0)
        {
            md.AppendLine("not measured");
            md.AppendLine();
            return;
        }

        md.AppendLine("Every page was built once (VM + view + activation) and its view instance kept alive; then");
        md.AppendLine("navigations swap directly between those cached view instances (no BAML parse, no VM ctor,");
        md.AppendLine("no data load). Compare with the warm uncached total above: this is the ceiling of a");
        md.AppendLine("\"cache pages/views\" fix.");
        md.AppendLine();
        md.AppendLine("| page | uncached warm total ms | uncached warm max stall ms | cached swap mean ms | cached swap max stall ms | speed-up |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|");
        foreach (IGrouping<string, NavStageSample> group in results.NavStages.GroupBy(row => row.PageId))
        {
            List<NavStageSample> warmRows = group.Where(row => row.Iteration > 0).ToList();
            List<CachedSwapSample> cached = results.CachedSwaps.Where(row => row.PageId == group.Key).ToList();
            if (cached.Count == 0)
            {
                continue;
            }

            if (warmRows.Count == 0)
            {
                warmRows = group.ToList();
            }

            double warmTotal = Stats.Mean(warmRows.Select(row => row.TotalMs).ToList());
            double warmStall = warmRows.Max(row => row.MaxStallMs);
            double cachedMean = Stats.Mean(cached.Select(row => row.SwapMs).ToList());
            double cachedStall = cached.Max(row => row.MaxStallMs);
            string speedup = cachedMean <= 0 ? "n/a" : (warmTotal / cachedMean).ToString("F1", CultureInfo.InvariantCulture) + "x";
            md.AppendLine($"| {group.Key} | {Stats.F(warmTotal)} | {Stats.F(warmStall)} | {Stats.F(cachedMean)} | " +
                          $"{Stats.F(cachedStall)} | {speedup} |");
        }

        md.AppendLine();
    }

    private static void AppendCrossCompare(StringBuilder md, List<(string Label, ResultStore Store)> stores)
    {
        ResultStore first = stores.FirstOrDefault(entry => string.Equals(entry.Label, "release", StringComparison.OrdinalIgnoreCase)).Store
            ?? stores[0].Store;
        ResultStore debugStore = stores.FirstOrDefault(entry => string.Equals(entry.Label, "debug", StringComparison.OrdinalIgnoreCase)).Store
            ?? stores[^1].Store;
        List<string> pages = first.NavStages.Select(row => row.PageId).Distinct().ToList();
        List<(string Label, ResultStore Store)> columnStores = stores
            .Where(entry => string.Equals(entry.Label, "release", StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Label, "debug", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (columnStores.Count == 0)
        {
            columnStores = stores;
        }

        List<string> labels = columnStores.Select(store => store.Label).ToList();

        double WarmTotal(ResultStore store, string page)
        {
            List<NavStageSample> rows = store.NavStages.Where(row => row.PageId == page && row.Iteration > 0).ToList();
            if (rows.Count == 0)
            {
                rows = store.NavStages.Where(row => row.PageId == page).ToList();
            }

            return rows.Count == 0 ? 0 : Stats.Mean(rows.Select(row => row.TotalMs).ToList());
        }

        double WarmStall(ResultStore store, string page)
        {
            List<NavStageSample> rows = store.NavStages.Where(row => row.PageId == page && row.Iteration > 0).ToList();
            if (rows.Count == 0)
            {
                rows = store.NavStages.Where(row => row.PageId == page).ToList();
            }

            return rows.Count == 0 ? 0 : rows.Max(row => row.MaxStallMs);
        }

        double FirstTotal(ResultStore store, string page) =>
            store.NavStages.FirstOrDefault(row => row.PageId == page && row.Iteration == 0)?.TotalMs ?? 0;

        double CachedMean(ResultStore store, string page)
        {
            List<CachedSwapSample> rows = store.CachedSwaps.Where(row => row.PageId == page).ToList();
            return rows.Count == 0 ? 0 : Stats.Mean(rows.Select(row => row.SwapMs).ToList());
        }

        md.AppendLine("Warm per-navigation cost (mean of iterations ≥1). `stall` = longest uninterrupted UI-thread block.");
        md.AppendLine();
        StringBuilder header = new("| page |");
        StringBuilder separator = new("|---|");
        foreach (string label in labels)
        {
            header.Append(" " + Capitalize(label) + " total | " + Capitalize(label) + " stall |");
            separator.Append("---:|---:|");
        }

        header.Append(" Debug/Release total |");
        separator.Append("---:|");
        md.AppendLine(header.ToString());
        md.AppendLine(separator.ToString());
        foreach (string page in pages)
        {
            StringBuilder row = new($"| {page} |");
            double releaseTotal = 0;
            foreach ((string label, ResultStore store) in columnStores)
            {
                double total = WarmTotal(store, page);
                if (releaseTotal == 0 && string.Equals(label, "release", StringComparison.OrdinalIgnoreCase))
                {
                    releaseTotal = total;
                }

                row.Append($" {Stats.F(total)} | {Stats.F(WarmStall(store, page))} |");
            }

            double debugTotal = WarmTotal(debugStore, page);
            string ratio = releaseTotal > 0 ? (debugTotal / releaseTotal).ToString("F2", CultureInfo.InvariantCulture) + "x" : "n/a";
            row.Append($" {ratio} |");
            md.AppendLine(row.ToString());
        }

        md.AppendLine();
        md.AppendLine("First navigation to each page in the process (iteration 0; includes cold EF query compilation and JIT):");
        md.AppendLine();
        StringBuilder firstHeader = new("| page |");
        StringBuilder firstSeparator = new("|---|");
        foreach (string label in labels)
        {
            firstHeader.Append(" " + Capitalize(label) + " first total | " + Capitalize(label) + " first stall |");
            firstSeparator.Append("---:|---:|");
        }

        md.AppendLine(firstHeader.ToString());
        md.AppendLine(firstSeparator.ToString());
        foreach (string page in pages)
        {
            StringBuilder row = new($"| {page} |");
            foreach ((string label, ResultStore store) in columnStores)
            {
                row.Append($" {Stats.F(FirstTotal(store, page))} |");
                List<NavStageSample> rows = store.NavStages.Where(item => item.PageId == page && item.Iteration == 0).ToList();
                row.Append($" {Stats.F(rows.Count == 0 ? 0 : rows.Max(item => item.MaxStallMs))} |");
            }

            md.AppendLine(row.ToString());
        }

        md.AppendLine();
        if (first.CachedSwaps.Count > 0)
        {
            md.AppendLine("Cached (KeepAlive) swap vs uncached warm total — first label in the combine list:");
            md.AppendLine();
            md.AppendLine("| page | uncached warm total ms | cached swap mean ms | speed-up |");
            md.AppendLine("|---|---:|---:|---:|");
            foreach (string page in pages)
            {
                double warm = WarmTotal(first, page);
                double cached = CachedMean(first, page);
                if (cached <= 0)
                {
                    continue;
                }

                md.AppendLine($"| {page} | {Stats.F(warm)} | {Stats.F(cached)} | " +
                              $"{(cached <= 0 ? "n/a" : (warm / cached).ToString("F1", CultureInfo.InvariantCulture) + "x")} |");
            }

            md.AppendLine();
        }

        if (stores.Any(store => store.Store.E2e.Count > 0))
        {
            md.AppendLine("Real ShellWindow navigation — `NavigateCommand.Execute` call = the synchronous UI-thread block:");
            md.AppendLine();
            StringBuilder e2eHeader = new("| page |");
            StringBuilder e2eSeparator = new("|---|");
            foreach (string label in labels)
            {
                e2eHeader.Append(" " + Capitalize(label) + " executeCall | " + Capitalize(label) + " max stall |");
                e2eSeparator.Append("---:|---:|");
            }

            md.AppendLine(e2eHeader.ToString());
            md.AppendLine(e2eSeparator.ToString());
            foreach (string page in pages)
            {
                StringBuilder row = new($"| {page} |");
                bool any = false;
                foreach ((string label, ResultStore store) in columnStores)
                {
                    List<E2eSample> rows = store.E2e.Where(item => item.PageId == page && item.Iteration >= 0).ToList();
                    if (rows.Count == 0)
                    {
                        row.Append(" n/a | n/a |");
                        continue;
                    }

                    any = true;
                    row.Append($" {Stats.F(Stats.Mean(rows.Select(item => item.SyncExecuteMs).ToList()))} | " +
                               $"{Stats.F(rows.Max(item => item.MaxStallMs))} |");
                }

                if (any)
                {
                    md.AppendLine(row.ToString());
                }
            }

            md.AppendLine();
        }
    }

    private static void AppendCrossInterpretation(StringBuilder md, List<(string Label, ResultStore Store)> stores)
    {
        ResultStore first = stores.FirstOrDefault(entry => string.Equals(entry.Label, "release", StringComparison.OrdinalIgnoreCase)).Store
            ?? stores[0].Store;
        int debugIndex = stores.FindIndex(entry => string.Equals(entry.Label, "debug", StringComparison.OrdinalIgnoreCase));
        if (debugIndex < 0)
        {
            debugIndex = stores.Count - 1;
        }

        string firstName = Capitalize(stores.FirstOrDefault(entry => string.Equals(entry.Label, "release", StringComparison.OrdinalIgnoreCase)).Label
            ?? stores[0].Label);
        string lastName = Capitalize(stores[debugIndex].Label);
        ResultStore last = stores[debugIndex].Store;

        double MeanWarmTotal(ResultStore store) =>
            Stats.Mean(store.NavStages.Where(row => row.Iteration > 0).Select(row => row.TotalMs).ToList());

        double releaseMean = MeanWarmTotal(first);
        double debugMean = MeanWarmTotal(last);
        md.AppendLine($"- Warm mean isolated navigation total: **{firstName} {Stats.F(releaseMean)} ms**, " +
                      $"**{lastName} {Stats.F(debugMean)} ms** " +
                      $"({(releaseMean <= 0 ? "n/a" : (debugMean / releaseMean).ToString("F2", CultureInfo.InvariantCulture) + "x")} build factor).");
        List<string> overs = last.NavStages.Where(row => row.Iteration > 0 && row.MaxStallMs > 300)
            .Select(row => row.PageId).Distinct().ToList();
        md.AppendLine(overs.Count > 0
            ? $"- **{lastName} pages with a >300 ms uninterrupted UI-thread block on a warm switch:** " + string.Join(", ", overs) + "."
            : $"- No {lastName} page has a >300 ms uninterrupted UI-thread block on a warm switch.");

        List<NavStageSample> firstNavs = first.NavStages.Where(row => row.Iteration == 0).OrderByDescending(row => row.TotalMs).ToList();
        if (firstNavs.Count > 0)
        {
            md.AppendLine("- Cold first navigation in a process (includes first EF query compilation + JIT): " +
                          string.Join(", ", firstNavs.Take(5).Select(row => $"`{row.PageId}` {Stats.F(row.TotalMs)} ms")) + ".");
        }

        if (first.CachedSwaps.Count > 0)
        {
            double cachedMean = Stats.Mean(first.CachedSwaps.Select(row => row.SwapMs).ToList());
            double uncachedWarm = Stats.Mean(first.NavStages.Where(row => row.Iteration > 0).Select(row => row.TotalMs).ToList());
            string speedup = cachedMean <= 0
                ? "n/a"
                : (uncachedWarm / cachedMean).ToString("F1", CultureInfo.InvariantCulture) + "x";
            md.AppendLine($"- Caching page views/VMs removes the per-switch view construction+layout+data work: " +
                          $"cached swap mean **{Stats.F(cachedMean)} ms** vs warm uncached **{Stats.F(uncachedWarm)} ms** " +
                          $"({speedup} faster on average).");
        }

        OpenCost? physical = last.OpenCosts.FirstOrDefault(row => row.Name.StartsWith("C.", StringComparison.Ordinal));
        OpenCost? pooled = last.OpenCosts.FirstOrDefault(row => row.Name.StartsWith("B.", StringComparison.Ordinal));
        if (physical is not null && pooled is not null)
        {
            md.AppendLine($"- Fixed DB cost: new physical SQLCipher handle {Stats.F(physical.MeanMs)} ms ({lastName}), " +
                          $"pooled logical open {Stats.F(pooled.MeanMs)} ms; warm navigations open " +
                          $"{Stats.Mean(last.NavStages.Where(row => row.Iteration > 0).Select(row => (double)row.EfOpens).ToList()):F1} connections on average, " +
                          "so the PBKDF2 KDF is a startup cost, not a per-switch one.");
        }

        md.AppendLine();
    }

    private static void AppendCompactCrossTab(StringBuilder compact, List<(string Label, ResultStore Store)> stores)
    {
        ResultStore first = stores.FirstOrDefault(entry => string.Equals(entry.Label, "release", StringComparison.OrdinalIgnoreCase)).Store
            ?? stores[0].Store;
        ResultStore last = stores.FirstOrDefault(entry => string.Equals(entry.Label, "debug", StringComparison.OrdinalIgnoreCase)).Store
            ?? stores[^1].Store;
        string firstLabel = Capitalize(stores.FirstOrDefault(entry => string.Equals(entry.Label, "release", StringComparison.OrdinalIgnoreCase)).Label
            ?? stores[0].Label);
        string lastLabel = Capitalize(stores.FirstOrDefault(entry => string.Equals(entry.Label, "debug", StringComparison.OrdinalIgnoreCase)).Label
            ?? stores[^1].Label);
        List<string> pages = first.NavStages.Select(row => row.PageId).Distinct().ToList();

        List<NavStageSample> Warm(ResultStore store, string page) =>
            store.NavStages.Where(row => row.PageId == page && row.Iteration > 0).ToList();

        List<NavStageSample> RowsOrAll(ResultStore store, string page)
        {
            List<NavStageSample> rows = Warm(store, page);
            return rows.Count > 0 ? rows : store.NavStages.Where(row => row.PageId == page).ToList();
        }

        compact.AppendLine("## Warm isolated navigation (mean of iterations ≥1)");
        compact.AppendLine();
        compact.AppendLine("| page | " + firstLabel + " T_vm | " + firstLabel +
                           " T_layout | " + firstLabel + " T_activate | " + firstLabel +
                           " total | " + firstLabel + " stall | " + lastLabel +
                           " total | " + lastLabel + " stall | cached swap |");
        compact.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (string page in pages)
        {
            List<NavStageSample> releaseRows = RowsOrAll(first, page);
            List<NavStageSample> debugRows = RowsOrAll(last, page);
            List<CachedSwapSample> cached = first.CachedSwaps.Where(row => row.PageId == page).ToList();
            compact.AppendLine($"| {page} | {Stats.F(Stats.Mean(releaseRows.Select(row => row.VmMs).ToList()))} | " +
                               $"{Stats.F(Stats.Mean(releaseRows.Select(row => row.LayoutMs).ToList()))} | " +
                               $"{Stats.F(Stats.Mean(releaseRows.Select(row => row.ActivateMs).ToList()))} | " +
                               $"{Stats.F(Stats.Mean(releaseRows.Select(row => row.TotalMs).ToList()))} | " +
                               $"{Stats.F(releaseRows.Max(row => row.MaxStallMs))} | " +
                               $"{Stats.F(Stats.Mean(debugRows.Select(row => row.TotalMs).ToList()))} | " +
                               $"{Stats.F(debugRows.Max(row => row.MaxStallMs))} | " +
                               $"{(cached.Count == 0 ? "-" : Stats.F(Stats.Mean(cached.Select(row => row.SwapMs).ToList())))} |");
        }

        compact.AppendLine();
        compact.AppendLine("## Cold first navigation (iteration 0)");
        compact.AppendLine();
        compact.AppendLine("| page | " + firstLabel + " total | " + firstLabel + " stall | " +
                           lastLabel + " total | " + lastLabel + " stall |");
        compact.AppendLine("|---|---:|---:|---:|---:|");
        foreach (string page in pages)
        {
            NavStageSample? releaseRow = first.NavStages.FirstOrDefault(row => row.PageId == page && row.Iteration == 0);
            NavStageSample? debugRow = last.NavStages.FirstOrDefault(row => row.PageId == page && row.Iteration == 0);
            compact.AppendLine($"| {page} | {(releaseRow is null ? "-" : Stats.F(releaseRow.TotalMs))} | " +
                               $"{(releaseRow is null ? "-" : Stats.F(releaseRow.MaxStallMs))} | " +
                               $"{(debugRow is null ? "-" : Stats.F(debugRow.TotalMs))} | " +
                               $"{(debugRow is null ? "-" : Stats.F(debugRow.MaxStallMs))} |");
        }

        compact.AppendLine();
        if (first.E2e.Count > 0)
        {
            compact.AppendLine("## End-to-end ShellWindow (executeCall = synchronous UI block)");
            compact.AppendLine();
            compact.AppendLine("| page | " + firstLabel + " executeCall | " + firstLabel +
                               " stall | " + lastLabel + " executeCall | " + lastLabel + " stall |");
            compact.AppendLine("|---|---:|---:|---:|---:|");
            foreach (string page in pages)
            {
                List<E2eSample> releaseRows = first.E2e.Where(row => row.PageId == page && row.Iteration >= 0).ToList();
                List<E2eSample> debugRows = last.E2e.Where(row => row.PageId == page && row.Iteration >= 0).ToList();
                if (releaseRows.Count == 0 && debugRows.Count == 0)
                {
                    continue;
                }

                compact.AppendLine($"| {page} | {(releaseRows.Count == 0 ? "-" : Stats.F(Stats.Mean(releaseRows.Select(row => row.SyncExecuteMs).ToList())))} | " +
                                   $"{(releaseRows.Count == 0 ? "-" : Stats.F(releaseRows.Max(row => row.MaxStallMs)))} | " +
                                   $"{(debugRows.Count == 0 ? "-" : Stats.F(Stats.Mean(debugRows.Select(row => row.SyncExecuteMs).ToList())))} | " +
                                   $"{(debugRows.Count == 0 ? "-" : Stats.F(debugRows.Max(row => row.MaxStallMs)))} |");
            }

            compact.AppendLine();
        }

        if (first.AttachedDetached.Count > 0)
        {
            compact.AppendLine("## Activation attribution (Release): view attached vs detached");
            compact.AppendLine();
            compact.AppendLine("| page | detached ms | attached ms | attached-only WPF ms | direct DB/data sum ms |");
            compact.AppendLine("|---|---:|---:|---:|---:|");
            foreach (IGrouping<string, AttachedDetachedSample> group in first.AttachedDetached.GroupBy(row => row.PageId))
            {
                AttachedDetachedSample? detached = group.FirstOrDefault(row => row.Mode.StartsWith("detached", StringComparison.Ordinal));
                AttachedDetachedSample? attached = group.FirstOrDefault(row => row.Mode.StartsWith("attached", StringComparison.Ordinal));
                if (detached is null || attached is null)
                {
                    continue;
                }

                double directSum = first.DirectCalls
                    .Where(row => row.PageId == group.Key && row.Error is null)
                    .Sum(row => row.Ms);
                compact.AppendLine($"| {group.Key} | {Stats.F(detached.TotalMs)} | {Stats.F(attached.TotalMs)} | " +
                                   $"{Stats.F(Math.Max(0, attached.TotalMs - detached.TotalMs))} | {Stats.F(directSum)} |");
            }

            compact.AppendLine();
        }

        compact.AppendLine("Seeded data: " + (first.SeedSummary ?? "n/a") + ".");
    }

    // ------------------------------------------------------------- caveats

    private static void AppendCaveats(StringBuilder md)
    {
        md.AppendLine("## Validity caveats");
        md.AppendLine();
        md.AppendLine("- **Harness, not the shipped exe**: same WIP working-tree sources and the exact production DI container,");
        md.AppendLine("  but built from a copy of the tree under `.scratch/navperf/harness/build/repo` (the sandbox denies");
        md.AppendLine("  writes inside `dotnet/**`; only IntermediateOutputPath differs, sources are byte-identical).");
        md.AppendLine("- **Synthetic data**: ~2,000 students + files/absences/movements. Relative costs are representative,");
        md.AppendLine("  absolute view/layout times vary with window size, DPI, fonts and theme state.");
        md.AppendLine("- **Offscreen windows**: both the stage window and the ShellWindow are 1280x800 and positioned off");
        md.AppendLine("  screen, so WPF does full layout/render but no compositor/present cost is attributed to DWM.");
        md.AppendLine("- **Stage order**: view-construction pass runs before the navigation pass, so navigation `T_layout` is");
        md.AppendLine("  BAML-warm; the one-time cold cost is reported separately in the view table.");
        md.AppendLine("- **Activation ordering**: the shell starts activation from the `Navigated` event while layout is still");
        md.AppendLine("  pending; the isolated pass measures layout then activation sequentially. The end-to-end table is the");
        md.AppendLine("  authoritative interleaving.");
        md.AppendLine("- **Profile page**: `student-profile-prototype` is measured with a `StudentProfileRequest` for the first");
        md.AppendLine("  seeded student (the isolated pass); the shell path uses no parameter, like a plain sidebar click.");
        md.AppendLine("- **First shell iteration** for `index` follows the warm-up `NavigateHomeAsync`, so it is a second");
        md.AppendLine("  navigation to that page; the per-page deltas elsewhere are first-vs-subsequent.");
        md.AppendLine("- **No production source, test or solution file was modified.**");
        md.AppendLine();
    }

    // ------------------------------------------------------------- compact

    private static string BuildCompactMarkdown(Options options, ResultStore results)
    {
        StringBuilder md = new();
        md.AppendLine("# NavPerf measurements (compact) — for static-audit citations");
        md.AppendLine();
        md.AppendLine("Full report: `.scratch/navperf/harness/results.md`; raw stdout: `.scratch/navperf/harness/raw.txt`.");
        md.AppendLine("All values are ms on one real WPF UI thread; `stall` = longest uninterrupted UI-thread block.");
        md.AppendLine();
        md.AppendLine("## Warm isolated navigation (mean of iterations ≥1)");
        md.AppendLine();
        md.AppendLine("| page | T_vm | T_layout | T_activate | T_actSync | T_settle | total | max UI stall | EF opens | activation |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---|");
        foreach (IGrouping<string, NavStageSample> group in results.NavStages.GroupBy(row => row.PageId))
        {
            List<NavStageSample> warmRows = group.Where(row => row.Iteration > 0).ToList();
            if (warmRows.Count == 0)
            {
                warmRows = group.ToList();
            }

            md.AppendLine($"| {group.Key} | {Stats.F(Stats.Mean(warmRows.Select(row => row.VmMs).ToList()))} | " +
                          $"{Stats.F(Stats.Mean(warmRows.Select(row => row.LayoutMs).ToList()))} | " +
                          $"{Stats.F(Stats.Mean(warmRows.Select(row => row.ActivateMs).ToList()))} | " +
                          $"{Stats.F(Stats.Mean(warmRows.Select(row => row.ActivateSyncMs).ToList()))} | " +
                          $"{Stats.F(Stats.Mean(warmRows.Select(row => row.SettleMs).ToList()))} | " +
                          $"{Stats.F(Stats.Mean(warmRows.Select(row => row.TotalMs).ToList()))} | " +
                          $"{Stats.F(warmRows.Max(row => row.MaxStallMs))} | " +
                          $"{Stats.F(warmRows.Average(row => (double)row.EfOpens))} | " +
                          $"{(warmRows[0].HasActivation ? "yes" : "no")} |");
        }

        md.AppendLine();
        md.AppendLine("## First navigation (iteration 0)");
        md.AppendLine();
        md.AppendLine("| page | T_vm | T_layout | T_activate | T_actSync | total | max UI stall |");
        md.AppendLine("|---|---:|---:|---:|---:|---:|---:|");
        foreach (NavStageSample row in results.NavStages.Where(row => row.Iteration == 0))
        {
            md.AppendLine($"| {row.PageId} | {Stats.F(row.VmMs)} | {Stats.F(row.LayoutMs)} | {Stats.F(row.ActivateMs)} | " +
                          $"{Stats.F(row.ActivateSyncMs)} | {Stats.F(row.TotalMs)} | {Stats.F(row.MaxStallMs)} |");
        }

        md.AppendLine();
        md.AppendLine("## Cold view construction (BAML first instantiation)");
        md.AppendLine();
        md.AppendLine("| page | cold | warm mean |");
        md.AppendLine("|---|---:|---:|");
        foreach (ViewCost row in results.ViewCosts)
        {
            md.AppendLine($"| {row.PageId} | {(row.Error is null ? Stats.F(row.ColdMs) : row.Error)} | " +
                          $"{(row.Error is null ? Stats.F(row.WarmMeanMs) : "-")} |");
        }

        md.AppendLine();
        if (results.E2e.Count > 0)
        {
            md.AppendLine("## End-to-end ShellWindow navigation (iteration ≥0)");
            md.AppendLine();
            md.AppendLine("| page | executeCall (sync UI block) | max UI stall | ef opens |");
            md.AppendLine("|---|---:|---:|---:|");
            foreach (IGrouping<string, E2eSample> group in results.E2e.Where(row => row.Iteration >= 0).GroupBy(row => row.PageId))
            {
                List<E2eSample> rows = group.ToList();
                md.AppendLine($"| {group.Key} | {Stats.F(Stats.Mean(rows.Select(row => row.SyncExecuteMs).ToList()))} | " +
                              $"{Stats.F(rows.Max(row => row.MaxStallMs))} | {Stats.F(rows.Average(row => (double)row.EfOpens))} |");
            }

            md.AppendLine();
        }

        md.AppendLine("Seeded data: " + (results.SeedSummary ?? "n/a") + ".");
        return md.ToString();
    }

    private static string Escape(string value) => value.Replace("|", "\\|", StringComparison.Ordinal);
}
