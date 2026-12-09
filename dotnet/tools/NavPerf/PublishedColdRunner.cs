using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace NavPerf;

internal static class PublishedColdRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static int Run(Options options, HarnessLog log)
    {
        DateTime deadline = DateTime.UtcNow.AddMinutes(options.TimeoutMinutes);
        string publishDir = ResolvePublishDir(options);
        string exe = Path.Combine(publishDir, "Pencil2.App.exe");
        if (!File.Exists(exe))
        {
            log.Info("published exe missing: " + exe);
            return 1;
        }

        string hook = Path.Combine(AppContext.BaseDirectory, "NavPerf.TraceHook.dll");
        if (!options.SkipTraceHook && !File.Exists(hook))
        {
            log.Info("trace hook missing: " + hook);
            return 1;
        }

        string[] pageIds = options.PagesSpecified
            ? options.Pages.ToArray()
            : PublishedRoute.DefaultPageIds.ToArray();
        PublishedRoute[] routes = pageIds.Select(PublishedRoute.Require).ToArray();
        int[] sizes = options.Sizes.Count > 0 ? options.Sizes.ToArray() : [options.Students];
        log.Info("published exe=" + exe);
        log.Info("hook=" + (options.SkipTraceHook ? "disabled" : hook));
        log.Info("pages=" + string.Join(",", routes.Select(route => route.PageId)) + " sizes=" + string.Join(",", sizes));
        log.Info("protocol: one fresh process per route, no in-process NavPerf warmup, synthetic encrypted fixture");

        List<PublishedSample> samples = [];
        Dictionary<string, string> machine = CaptureMachine(exe, publishDir);
        Directory.CreateDirectory(options.OutputDir);
        File.WriteAllText(
            Path.Combine(options.OutputDir, "machine-" + options.Label + ".json"),
            JsonSerializer.Serialize(machine, JsonOptions));

        bool stop = false;
        foreach (int students in sizes)
        {
            if (stop || DateTime.UtcNow > deadline)
            {
                log.Info("stopping before students=" + students);
                break;
            }

            string fixture = Path.Combine(options.OutputDir, "fixtures", "students-" + students.ToString(System.Globalization.CultureInfo.InvariantCulture));
            try
            {
                EnsureFixture(options, log, students, fixture, machine["appDllSha256"]);
            }
            catch (Exception ex)
            {
                log.Info("FIXTURE FAILED students=" + students + ": " + ex);
                samples.Add(new PublishedSample
                {
                    PageId = "(fixture)",
                    Students = students,
                    Ok = false,
                    Error = ex.Message,
                });
                stop = true;
                break;
            }

            foreach (PublishedRoute route in routes)
            {
                for (int iteration = 1; iteration <= options.Iterations; iteration++)
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        log.Info("timeout before " + route.PageId);
                        stop = true;
                        break;
                    }

                    PublishedSample sample = MeasureOne(
                        options, log, exe, publishDir, hook, fixture, route, students, iteration);
                    samples.Add(sample);
                    if (!sample.Ok && sample.ShellReadyMs is null)
                    {
                        log.Info("shell was not reached; not launching the remaining routes on this fixture");
                        stop = true;
                        break;
                    }
                }

                if (stop)
                {
                    break;
                }
            }
        }

        string markdownPath = Path.Combine(options.OutputDir, "results-" + options.Label + ".md");
        string jsonPath = Path.Combine(options.OutputDir, "results-" + options.Label + ".json");
        PublishedReport.Write(markdownPath, jsonPath, options, machine, samples, publishDir);
        log.Info("wrote " + markdownPath);
        log.Info("wrote " + jsonPath);
        int failed = samples.Count(sample => !sample.Ok);
        log.Info($"published samples={samples.Count} failed={failed}");
        return failed == 0 && samples.Count > 0 ? 0 : 1;
    }

    private static PublishedSample MeasureOne(
        Options options,
        HarnessLog log,
        string exe,
        string publishDir,
        string hook,
        string fixture,
        PublishedRoute route,
        int students,
        int iteration)
    {
        string runDir = Path.Combine(
            options.OutputDir,
            "runs",
            "s" + students.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-" + route.PageId + "-" + iteration.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string dataDir = Path.Combine(runDir, "data");
        string tracePath = Path.Combine(runDir, "trace.jsonl");
        Directory.CreateDirectory(runDir);
        CopyFixture(fixture, dataDir);
        string dbPath = Path.Combine(dataDir, "pencil2.db");
        log.Info($"launch {route.PageId} students={students} iter={iteration}");

        PublishedSample sample = Launch(
            log, exe, publishDir, hook, dbPath, tracePath, dataDir, runDir, route, students, iteration, options.MeasureReturn, useHook: !options.SkipTraceHook);
        if (!options.SkipTraceHook && !sample.Ok && sample.ShellReadyMs is null && File.Exists(tracePath + ".hook-error.txt"))
        {
            log.Info("retrying without the trace hook");
            TryDelete(dataDir);
            CopyFixture(fixture, dataDir);
            sample = Launch(
                log, exe, publishDir, hook, dbPath, tracePath, dataDir, runDir, route, students, iteration, options.MeasureReturn, useHook: false);
            if (!sample.Ok)
            {
                sample.Error = "trace hook failed; " + sample.Error;
            }
        }

        if (sample.Ok)
        {
            TryDelete(dataDir);
        }

        File.WriteAllText(Path.Combine(runDir, "sample.json"), JsonSerializer.Serialize(sample, JsonOptions));
        return sample;
    }

    private static PublishedSample Launch(
        HarnessLog log,
        string exe,
        string publishDir,
        string hook,
        string dbPath,
        string tracePath,
        string dataDir,
        string runDir,
        PublishedRoute route,
        int students,
        int iteration,
        bool measureReturn,
        bool useHook)
    {
        var startInfo = new ProcessStartInfo(exe)
        {
            WorkingDirectory = publishDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--DbPath");
        startInfo.ArgumentList.Add(dbPath);
        startInfo.Environment["DbPath"] = dbPath;
        if (useHook)
        {
            startInfo.Environment["DOTNET_STARTUP_HOOKS"] = hook;
            startInfo.Environment["PENCIL2_NAVPERF_TRACE"] = tracePath;
        }

        DateTime processStart = DateTime.UtcNow;
        using Process process = new() { StartInfo = startInfo, EnableRaisingEvents = true };
        process.Start();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        log.Info("pid=" + process.Id + " hook=" + useHook);
        VisitResult visit = PublishedUiSession.Measure(
            process,
            route,
            measureReturn,
            dataDir,
            processStart,
            log.Info);
        string console = CombineConsole(stdout, stderr);
        if (!string.IsNullOrWhiteSpace(console))
        {
            File.WriteAllText(Path.Combine(runDir, "console.txt"), Redact(console));
        }

        IReadOnlyList<StageEvent> events = File.Exists(tracePath)
            ? PublishedTraceMath.Parse(File.ReadAllText(tracePath))
            : [];
        return BuildSample(route, students, iteration, runDir, tracePath, useHook, visit, events);
    }

    private static PublishedSample BuildSample(
        PublishedRoute route,
        int students,
        int iteration,
        string runDir,
        string tracePath,
        bool useHook,
        VisitResult visit,
        IReadOnlyList<StageEvent> events)
    {
        bool hookLoaded = useHook && events.Any(stage => stage.Name == "hook");
        TraceSummary? startup = !hookLoaded || visit.ShellReadyUtc is null
            ? null
            : PublishedTraceMath.Summarize(events, visit.ProcessStartUtc, visit.ShellReadyUtc.Value);
        TraceSummary? cold = hookLoaded
            ? Window(events, visit.ColdClickUtc, visit.ColdQuietUtc ?? visit.ColdUsefulUtc) : null;
        TraceSummary? warm = hookLoaded
            ? Window(events, visit.WarmClickUtc, visit.WarmQuietUtc ?? visit.WarmUsefulUtc) : null;
        double? coldLast = LastCommandOffset(events, visit.ColdClickUtc, visit.ColdQuietUtc ?? visit.ColdUsefulUtc);
        double? warmLast = LastCommandOffset(events, visit.WarmClickUtc, visit.WarmQuietUtc ?? visit.WarmUsefulUtc);
        double? coldQuiet = Milliseconds(visit.ColdClickUtc, visit.ColdQuietUtc);
        double? warmQuiet = Milliseconds(visit.WarmClickUtc, visit.WarmQuietUtc);
        return new PublishedSample
        {
            PageId = route.PageId,
            Students = students,
            Iteration = iteration,
            Ok = visit.Ok,
            Error = visit.Error,
            HookLoaded = hookLoaded,
            ExitedCleanly = visit.ExitedCleanly,
            ProcessToLoginWindowMs = Milliseconds(visit.ProcessStartUtc, visit.LoginWindowUtc),
            LoginSubmitToShellReadyMs = Milliseconds(visit.LoginSubmitUtc, visit.ShellReadyUtc),
            ProcessToShellReadyMs = Milliseconds(visit.ProcessStartUtc, visit.ShellReadyUtc),
            ShellReadyMs = Milliseconds(visit.ProcessStartUtc, visit.ShellReadyUtc),
            SidebarPrepMs = visit.SidebarPrepMs,
            ColdClickToUsefulMs = Milliseconds(visit.ColdClickUtc, visit.ColdUsefulUtc),
            ColdClickToQuietMs = coldQuiet,
            ColdClickToLastCommandMs = coldLast,
            ColdSecondaryMs = Later(coldQuiet, coldLast),
            ColdMaxStallMs = visit.ColdMaxStallMs,
            ColdStallsOver100 = visit.ColdStallsOver100,
            StartupMaxStallMs = visit.StartupMaxStallMs,
            StartupStallsOver100 = visit.StartupStallsOver100,
            ColdGridRows = visit.ColdGridRows,
            ColdOpenEnabled = visit.ColdOpenEnabled,
            ColdTextLength = visit.ColdTextLength,
            WarmClickToUsefulMs = Milliseconds(visit.WarmClickUtc, visit.WarmUsefulUtc),
            WarmClickToQuietMs = warmQuiet,
            WarmClickToLastCommandMs = warmLast,
            WarmSecondaryMs = Later(warmQuiet, warmLast),
            WarmMaxStallMs = visit.WarmMaxStallMs,
            WarmStallsOver100 = visit.WarmStallsOver100,
            WarmGridRows = visit.WarmGridRows,
            WarmOpenEnabled = visit.WarmOpenEnabled,
            WarmTextLength = visit.WarmTextLength,
            TabProbeMs = visit.TabProbeMs,
            TabProbeOk = visit.TabProbeOk,
            StartupTrace = startup,
            ColdTrace = cold,
            WarmTrace = warm,
            TracePath = File.Exists(tracePath) ? tracePath : null,
            RunDir = runDir,
            LogTail = visit.Ok ? null : visit.LogTail,
        };
    }

    private static TraceSummary? Window(IReadOnlyList<StageEvent> events, DateTime? start, DateTime? end)
    {
        if (start is null)
        {
            return null;
        }

        return PublishedTraceMath.Summarize(events, start.Value, end ?? start.Value.AddMinutes(2));
    }

    private static double? LastCommandOffset(IReadOnlyList<StageEvent> events, DateTime? start, DateTime? end)
    {
        if (start is null)
        {
            return null;
        }

        DateTime stop = end ?? start.Value.AddMinutes(2);
        DateTime? last = events
            .Where(stage => stage.Name == "CommandExecuted" && stage.Utc >= start.Value && stage.Utc <= stop)
            .Select(stage => (DateTime?)stage.Utc)
            .Max();
        return last is null ? null : (last.Value - start.Value).TotalMilliseconds;
    }

    private static double? Later(double? left, double? right)
    {
        if (left is null)
        {
            return right;
        }

        if (right is null)
        {
            return left;
        }

        return Math.Max(left.Value, right.Value);
    }

    private static double? Milliseconds(DateTime? start, DateTime? end)
    {
        if (start is null || end is null)
        {
            return null;
        }

        return (end.Value - start.Value).TotalMilliseconds;
    }

    private static void EnsureFixture(Options options, HarnessLog log, int students, string fixture, string exeHash)
    {
        string markerPath = Path.Combine(fixture, "fixture.json");
        string dbPath = Path.Combine(fixture, "pencil2.db");
        if (File.Exists(dbPath) && File.Exists(Path.Combine(fixture, "keys.json")) && File.Exists(markerPath))
        {
            using JsonDocument marker = JsonDocument.Parse(File.ReadAllText(markerPath));
            int markedStudents = marker.RootElement.GetProperty("students").GetInt32();
            string markedHash = marker.RootElement.GetProperty("appDllSha256").GetString() ?? string.Empty;
            if (markedStudents != students)
            {
                throw new InvalidOperationException("Fixture student count differs from its requested size.");
            }

            if (!options.FreshDb || string.Equals(markedHash, exeHash, StringComparison.OrdinalIgnoreCase))
            {
                log.Info("reusing synthetic fixture " + fixture + " from build " + markedHash);
                return;
            }
        }

        if (Directory.Exists(fixture) && !File.Exists(markerPath)
            && Directory.EnumerateFileSystemEntries(fixture).Any())
        {
            throw new InvalidOperationException("Expected an empty fixture directory or a NavPerf fixture marker.");
        }

        log.Info("provisioning synthetic encrypted fixture students=" + students);
        Options fixtureOptions = options.ForFixture(fixture, students, "fixture-" + students.ToString(System.Globalization.CultureInfo.InvariantCulture));
        HarnessHost host = HarnessHost.CreateAsync(fixtureOptions, log).GetAwaiter().GetResult();
        try
        {
            log.Info("fixture db=" + host.DbPath + " year=" + host.SchoolYear);
        }
        finally
        {
            host.Dispose();
        }

        File.WriteAllText(markerPath, JsonSerializer.Serialize(new { students, appDllSha256 = exeHash }, JsonOptions));
    }

    private static void CopyFixture(string source, string destination)
    {
        if (Directory.Exists(destination))
        {
            throw new InvalidOperationException("The measurement destination already exists. Choose a new output directory.");
        }

        Directory.CreateDirectory(destination);
        foreach (string name in new[] { "pencil2.db", "pencil2.db-wal", "pencil2.db-shm", "keys.json" })
        {
            string from = Path.Combine(source, name);
            if (File.Exists(from))
            {
                File.Copy(from, Path.Combine(destination, name));
            }
        }

        if (!File.Exists(Path.Combine(destination, "pencil2.db")) || !File.Exists(Path.Combine(destination, "keys.json")))
        {
            throw new InvalidOperationException("synthetic fixture is missing the encrypted database or key file");
        }
    }

    private static void TryDelete(string directory)
    {
        for (int attempt = 0; attempt < 5 && Directory.Exists(directory); attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                Thread.Sleep(200);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }
    }

    private static string ResolvePublishDir(Options options)
    {
        if (!string.IsNullOrWhiteSpace(options.PublishDir))
        {
            return options.PublishDir;
        }

        string repo = Path.Combine(
            options.WorkspaceRoot,
            "dotnet", "src", "Pencil2.App", "bin", "Release", "net10.0-windows", "publish", "win-x64");
        if (File.Exists(Path.Combine(repo, "Pencil2.App.exe")))
        {
            return repo;
        }

        throw new InvalidOperationException("No win-x64 publish was found. Pass --publish-dir.");
    }

    private static Dictionary<string, string> CaptureMachine(string exe, string publishDir)
    {
        string appDll = Path.Combine(publishDir, "Pencil2.App.dll");
        FileVersionInfo version = FileVersionInfo.GetVersionInfo(exe);
        string screen = "unknown";
        try
        {
            screen = System.Windows.SystemParameters.PrimaryScreenWidth.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)
                + "x"
                + System.Windows.SystemParameters.PrimaryScreenHeight.ToString("F0", System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (InvalidOperationException)
        {
        }

        return new Dictionary<string, string>
        {
            ["exe"] = exe,
            ["publishDir"] = publishDir,
            ["fileVersion"] = version.FileVersion ?? string.Empty,
            ["productVersion"] = version.ProductVersion ?? string.Empty,
            ["appDllSha256"] = File.Exists(appDll) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(appDll))) : string.Empty,
            ["os"] = Environment.OSVersion.VersionString,
            ["processor"] = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                "ProcessorNameString",
                string.Empty)?.ToString() ?? string.Empty,
            ["processors"] = Environment.ProcessorCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["memoryBytes"] = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["screen"] = screen,
            ["traceSource"] = "EF startup hook when enabled; runtime traces run separately",
        };
    }

    private static string CombineConsole(Task<string> stdout, Task<string> stderr)
    {
        try
        {
            return stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    private static string Redact(string text) =>
        text.Replace(SyntheticLogin.Password, "[redacted]", StringComparison.Ordinal);
}

internal sealed class PublishedSample
{
    public string PageId { get; set; } = string.Empty;

    public int Students { get; set; }

    public int Iteration { get; set; }

    public bool Ok { get; set; }

    public string? Error { get; set; }

    public bool HookLoaded { get; set; }

    public bool ExitedCleanly { get; set; }

    public double? ProcessToLoginWindowMs { get; set; }

    public double? LoginSubmitToShellReadyMs { get; set; }

    public double? ProcessToShellReadyMs { get; set; }

    public double? ShellReadyMs { get; set; }

    public double? SidebarPrepMs { get; set; }

    public double? ColdClickToUsefulMs { get; set; }

    public double? ColdClickToQuietMs { get; set; }

    public double? ColdClickToLastCommandMs { get; set; }

    public double? ColdSecondaryMs { get; set; }

    public double ColdMaxStallMs { get; set; }

    public int ColdStallsOver100 { get; set; }

    public double StartupMaxStallMs { get; set; }

    public int StartupStallsOver100 { get; set; }

    public int? ColdGridRows { get; set; }

    public bool? ColdOpenEnabled { get; set; }

    public int? ColdTextLength { get; set; }

    public double? WarmClickToUsefulMs { get; set; }

    public double? WarmClickToQuietMs { get; set; }

    public double? WarmClickToLastCommandMs { get; set; }

    public double? WarmSecondaryMs { get; set; }

    public double WarmMaxStallMs { get; set; }

    public int WarmStallsOver100 { get; set; }

    public int? WarmGridRows { get; set; }

    public bool? WarmOpenEnabled { get; set; }

    public int? WarmTextLength { get; set; }

    public double? TabProbeMs { get; set; }

    public bool? TabProbeOk { get; set; }

    public TraceSummary? StartupTrace { get; set; }

    public TraceSummary? ColdTrace { get; set; }

    public TraceSummary? WarmTrace { get; set; }

    public string? TracePath { get; set; }

    public string? RunDir { get; set; }

    public string? LogTail { get; set; }
}
