// Step 2b: raw→resolved→rule mapping report for human sign-off, plus the
// reviewed list (values routed to human review, never silently rejected).
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

/// <summary>One resolved cell: raw value → resolved code → rule applied.</summary>
public sealed record MappingReportEntry(
    string Table,
    string Column,
    string? LegacyKey,
    string RawValue,
    string? ResolvedCode,
    string Rule,
    string? SuggestedCanonical,
    double? Score,
    string? Note);

public static class MappingReportWriter
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    public const string JsonFileName = "mapping-report.json";
    public const string MarkdownFileName = "mapping-report.md";

    public static async Task WriteAsync(
        string directory,
        IReadOnlyList<MappingReportEntry> entries,
        IReadOnlyList<string> reviewedList,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        Dictionary<string, int> byRule = entries
            .GroupBy(e => e.Rule, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        object payload = new
        {
            generatedAtUtc = DateTimeOffset.UtcNow,
            totalEntries = entries.Count,
            byRule,
            reviewedList,
            entries,
        };
        await File.WriteAllTextAsync(
            Path.Combine(directory, JsonFileName),
            JsonSerializer.Serialize(payload, IndentedJson), ct).ConfigureAwait(false);

        var md = new StringBuilder();
        md.AppendLine("# Lookup mapping report");
        md.AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"- Entries: {entries.Count}");
        foreach (var (rule, count) in byRule.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"  - {rule}: {count}");
        }

        md.AppendLine();
        md.AppendLine("| Table | Column | Key | Raw value | Resolved | Rule | Suggested | Score |");
        md.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (MappingReportEntry entry in entries.Take(500))
        {
            md.AppendLine(CultureInfo.InvariantCulture,
                $"| {entry.Table} | {entry.Column} | {entry.LegacyKey ?? "?"} | {Escape(entry.RawValue)}" +
                $" | {entry.ResolvedCode ?? "NULL"} | {entry.Rule} | {entry.SuggestedCanonical ?? ""}" +
                $" | {(entry.Score?.ToString("F3", CultureInfo.InvariantCulture) ?? "")} |");
        }

        if (entries.Count > 500)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"- …and {entries.Count - 500} more (see JSON).");
        }

        md.AppendLine();
        md.AppendLine("## Reviewed list");
        if (reviewedList.Count == 0)
        {
            md.AppendLine();
            md.AppendLine("Empty — nothing routed to human review.");
        }
        else
        {
            md.AppendLine();
            foreach (string line in reviewedList)
            {
                md.AppendLine(CultureInfo.InvariantCulture, $"- {line}");
            }
        }

        await File.WriteAllTextAsync(Path.Combine(directory, MarkdownFileName), md.ToString(), ct).ConfigureAwait(false);
    }

    private static string Escape(string value) =>
        value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
}
