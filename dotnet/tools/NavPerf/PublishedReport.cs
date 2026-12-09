using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NavPerf;

internal static class PublishedReport
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static void Write(
        string markdownPath,
        string jsonPath,
        Options options,
        IReadOnlyDictionary<string, string> machine,
        IReadOnlyList<PublishedSample> samples,
        string publishDir)
    {
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(new
        {
            label = options.Label,
            protocol = "published-fresh-process",
            publishDir,
            machine,
            samples,
        }, JsonOptions));

        var markdown = new StringBuilder();
        markdown.AppendLine("# Published fresh-process baseline");
        markdown.AppendLine();
        markdown.AppendLine("Each sample is one new `Pencil2.App.exe` process. The process logs in, the product opens home, then the harness clicks one route. There is no NavPerf SQL or view warmup before that click. The return sample is a later click on the same route after home, in that same process.");
        markdown.AppendLine();
        markdown.AppendLine("## Machine");
        markdown.AppendLine();
        foreach (KeyValuePair<string, string> entry in machine.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            markdown.Append("- `").Append(entry.Key).Append("`: ").AppendLine(entry.Value);
        }

        markdown.AppendLine();
        markdown.AppendLine("## Samples");
        markdown.AppendLine();
        markdown.AppendLine("| Students | Route | Cold useful ms | Cold secondary ms | Cold max stall ms | Warm useful ms | Shell ready ms | Logical opens (cold) | EF opens ≥50 ms (cold) | Commands (cold) | Reads (cold) |");
        markdown.AppendLine("|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (PublishedSample sample in samples)
        {
            markdown.Append("| ").Append(sample.Students.ToString(CultureInfo.InvariantCulture));
            markdown.Append(" | ").Append(sample.PageId);
            markdown.Append(" | ").Append(Format(sample.ColdClickToUsefulMs));
            markdown.Append(" | ").Append(Format(sample.ColdSecondaryMs));
            markdown.Append(" | ").Append(sample.ColdMaxStallMs.ToString("F0", CultureInfo.InvariantCulture));
            markdown.Append(" | ").Append(Format(sample.WarmClickToUsefulMs));
            markdown.Append(" | ").Append(Format(sample.ProcessToShellReadyMs));
            markdown.Append(" | ").Append(sample.ColdTrace?.LogicalOpens.ToString(CultureInfo.InvariantCulture) ?? "");
            markdown.Append(" | ").Append(sample.ColdTrace?.SlowLogicalOpens.ToString(CultureInfo.InvariantCulture) ?? "");
            markdown.Append(" | ").Append(sample.ColdTrace?.Commands.ToString(CultureInfo.InvariantCulture) ?? "");
            markdown.Append(" | ").Append(sample.ColdTrace?.Reads.ToString(CultureInfo.InvariantCulture) ?? "");
            markdown.AppendLine(" |");
        }

        markdown.AppendLine();
        markdown.AppendLine("## What these clocks are");
        markdown.AppendLine();
        markdown.AppendLine("- **Shell ready** is process start until the shell window answers `SendMessageTimeout` promptly. It includes automated login. Login-window and post-submit splits are in the JSON.");
        markdown.AppendLine("- **Cold useful** is the sidebar page click until the external UI signal: school-name field has text, the student grid has a row and an enabled open-record button, or the coefficient grid has a row. Personal values are not stored; text is recorded as a length only.");
        markdown.AppendLine("- **Secondary** is the later of UI-thread quiet and the last EF command-completed event in that click window. Those two are not added together.");
        markdown.AppendLine("- **Logical opens** count EF `ConnectionOpened` events. The 50 ms column counts diagnostic intervals at or above that threshold. Native pool reuse and application interceptor setup require separate measurements.");
        markdown.AppendLine("- **Reads** prefer EF `DataReaderDisposing.ReadCount`. Command duration sum is stored in JSON and is not a wall-clock figure.");
        markdown.AppendLine();
        markdown.AppendLine("## Per sample");
        markdown.AppendLine();
        foreach (PublishedSample sample in samples)
        {
            markdown.Append("### ").Append(sample.Students.ToString(CultureInfo.InvariantCulture));
            markdown.Append(" / ").Append(sample.PageId);
            markdown.AppendLine(sample.Ok ? "" : " (failed)");
            markdown.AppendLine();
            if (!string.IsNullOrWhiteSpace(sample.Error))
            {
                markdown.AppendLine(sample.Error);
                markdown.AppendLine();
            }

            markdown.Append("- Hook loaded: ").AppendLine(sample.HookLoaded ? "yes" : "no");
            markdown.Append("- Open-record control enabled: ").AppendLine(sample.ColdOpenEnabled?.ToString() ?? "not applicable");
            markdown.Append("- Grid rows / text length: ")
                .Append(sample.ColdGridRows?.ToString(CultureInfo.InvariantCulture) ?? "-")
                .Append(" / ")
                .AppendLine(sample.ColdTextLength?.ToString(CultureInfo.InvariantCulture) ?? "-");
            markdown.Append("- Startup max stall: ")
                .Append(sample.StartupMaxStallMs.ToString("F0", CultureInfo.InvariantCulture))
                .Append(" ms, samples ≥ 100 ms: ")
                .AppendLine(sample.StartupStallsOver100.ToString(CultureInfo.InvariantCulture));
            AppendTrace(markdown, "Startup window", sample.StartupTrace);
            AppendTrace(markdown, "Cold click window", sample.ColdTrace);
            AppendTrace(markdown, "Warm click window", sample.WarmTrace);
            if (sample.TabProbeMs is not null)
            {
                markdown.Append("- Post-sample tab probe: ")
                    .Append(sample.TabProbeMs.Value.ToString("F0", CultureInfo.InvariantCulture))
                    .Append(" ms, ok=")
                    .AppendLine(sample.TabProbeOk == true ? "yes" : "no");
            }

            if (!string.IsNullOrWhiteSpace(sample.RunDir))
            {
                markdown.Append("- Run directory: `").Append(sample.RunDir).AppendLine("`");
            }

            markdown.AppendLine();
            markdown.AppendLine(Attribute(sample));
            markdown.AppendLine();
        }

        markdown.AppendLine("## Gaps");
        markdown.AppendLine();
        markdown.AppendLine("- The database gate's wait and hold times are outside this report.");
        markdown.AppendLine("- XAML parse, row publish, and layout are not separate events. The UI signal is after all of them.");
        markdown.AppendLine("- The runner emits JSONL events. Collect a separate runtime trace for JIT and GC attribution.");
        markdown.AppendLine("- EF diagnostic durations do not establish whether an open reused a native connection.");
        markdown.AppendLine("- The product itself navigates home before the measured click. That startup is in the shell-ready window. The harness does not run its older SQL or view warmups first.");
        markdown.AppendLine("- Virtualized row-container count is not available externally. The student signal is grid row count plus an enabled open-record button, and the button name is not recorded.");
        markdown.AppendLine("- The app can emit separate opt-in diagnostics for connection initialization and dispatcher lag.");
        markdown.AppendLine();
        markdown.AppendLine("## Artifacts");
        markdown.AppendLine();
        markdown.Append("- Report: `").Append(markdownPath).AppendLine("`");
        markdown.Append("- JSON: `").Append(jsonPath).AppendLine("`");
        markdown.Append("- Raw log: `").Append(Path.Combine(options.OutputDir, "raw-" + options.Label + ".txt")).AppendLine("`");
        File.WriteAllText(markdownPath, markdown.ToString());
    }

    private static void AppendTrace(StringBuilder markdown, string title, TraceSummary? trace)
    {
        if (trace is null)
        {
            return;
        }

        markdown.Append("- ").Append(title).Append(": logical opens ")
            .Append(trace.LogicalOpens.ToString(CultureInfo.InvariantCulture))
            .Append(" (at least 50 ms: ").Append(trace.SlowLogicalOpens.ToString(CultureInfo.InvariantCulture))
            .Append(", below 50 ms: ").Append(trace.FastLogicalOpens.ToString(CultureInfo.InvariantCulture))
            .Append("), first open ").Append((trace.FirstOpenMs ?? 0).ToString("F1", CultureInfo.InvariantCulture))
            .Append(" ms, max open ").Append(trace.MaxOpenMs.ToString("F1", CultureInfo.InvariantCulture))
            .Append(" ms, commands ").Append(trace.Commands.ToString(CultureInfo.InvariantCulture))
            .Append(", command wall ").Append(trace.CommandWallMs.ToString("F0", CultureInfo.InvariantCulture))
            .Append(" ms, reads ").Append(trace.Reads.ToString(CultureInfo.InvariantCulture))
            .Append(", query compilations ").Append(trace.QueryCompilations.ToString(CultureInfo.InvariantCulture))
            .Append(", contexts ").Append(trace.ContextInitializations.ToString(CultureInfo.InvariantCulture))
            .Append(", JIT events ").Append(trace.JitEvents.ToString(CultureInfo.InvariantCulture))
            .Append(", GC suspensions ").Append(trace.GcSuspends.ToString(CultureInfo.InvariantCulture))
            .AppendLine(".");
    }

    private static string Attribute(PublishedSample sample)
    {
        if (sample.ColdTrace is null || sample.ColdClickToUsefulMs is null)
        {
            return "No cold click window was recorded, so the page wait cannot be split.";
        }

        var text = new StringBuilder("Attribution from this process only: ");
        text.Append(CultureInfo.InvariantCulture, $"the click-to-useful wait is {sample.ColdClickToUsefulMs:F0} ms and the UI-thread stall peaked at {sample.ColdMaxStallMs:F0} ms. ");
        text.Append(CultureInfo.InvariantCulture, $"EF command wall inside the click window is {sample.ColdTrace.CommandWallMs:F0} ms across {sample.ColdTrace.Commands} commands and {sample.ColdTrace.Reads} reads. ");
        if (sample.ColdTrace.SlowLogicalOpens == 0 && sample.ColdTrace.LogicalOpens > 0)
        {
            text.Append("Every recorded EF open in the click window was below 50 ms. ");
        }
        else if (sample.ColdTrace.SlowLogicalOpens > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"{sample.ColdTrace.SlowLogicalOpens} EF open(s) in the click window took at least 50 ms. ");
        }

        if (sample.StartupTrace is { SlowLogicalOpens: > 0 })
        {
            text.Append(CultureInfo.InvariantCulture, $"Startup, before the click, had {sample.StartupTrace.SlowLogicalOpens} EF open interval(s) of at least 50 ms. ");
        }

        if (sample.ColdClickToUsefulMs is not null
            && sample.ColdMaxStallMs >= sample.ColdClickToUsefulMs.Value * 0.7)
        {
            text.Append("The stall covers most of the click, and it overlaps the command wall, so the dispatcher was blocked for most of what the user would feel. Those two durations are not added. ");
        }
        else if (sample.ColdMaxStallMs + 50 < sample.ColdClickToUsefulMs)
        {
            text.Append("The longest UI stall is much shorter than the click wait, so most of that wait is off the UI thread or between samples. ");
        }

        return text.ToString().TrimEnd();
    }

    private static string Format(double? value) =>
        value?.ToString("F0", CultureInfo.InvariantCulture) ?? "";
}
