// Pencil2 — parsing the NotesCC reader's metadata lists (design §2.2).
// Markers and row-16 headers travel as `G:#1#;I:#2#;...`; the preflight and the
// validator pair them by column letter. Kept in Application so both can share it.

namespace Pencil2.Application.ImportCenter.NotesCc;

/// <summary>One assessment block: its column, row-15 marker and row-16 header.</summary>
public sealed record NotesCcAssessmentColumn(string Column, string Marker, string? Header);

public static class NotesCcMetadata
{
    /// <summary>True when the metadata came from a NotesCC reader (<c>massar.*</c> keys).</summary>
    public static bool IsNotesCc(IReadOnlyDictionary<string, string?>? metadata) =>
        metadata is not null
        && metadata.Keys.Any(key => key.StartsWith("massar.", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Pairs <c>massar.markers</c> with <c>massar.assessmentHeaders</c> by column.
    /// Malformed or duplicate entries are skipped rather than guessed.
    /// </summary>
    public static IReadOnlyList<NotesCcAssessmentColumn> ReadAssessmentColumns(
        IReadOnlyDictionary<string, string?> metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        IReadOnlyList<(string Column, string Value)> markers =
            ParsePairs(Value(metadata, NotesCcMetadataKeys.Markers));
        if (markers.Count == 0)
        {
            return Array.Empty<NotesCcAssessmentColumn>();
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string column, string value) in ParsePairs(
            Value(metadata, NotesCcMetadataKeys.AssessmentHeaders)))
        {
            headers.TryAdd(column, value);
        }

        var columns = new List<NotesCcAssessmentColumn>(markers.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string column, string marker) in markers)
        {
            if (!seen.Add(column))
            {
                continue;
            }

            columns.Add(new NotesCcAssessmentColumn(
                column,
                marker,
                headers.TryGetValue(column, out string? header) ? header : null));
        }

        return columns;
    }

    /// <summary>Parses <c>COL:VALUE;COL:VALUE</c>, splitting on the first colon only.</summary>
    public static IReadOnlyList<(string Column, string Value)> ParsePairs(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<(string, string)>();
        }

        var pairs = new List<(string Column, string Value)>();
        foreach (string segment in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = segment.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            string column = segment[..separator].Trim().ToUpperInvariant();
            string value = segment[(separator + 1)..].Trim();
            if (column.Length > 0 && value.Length > 0)
            {
                pairs.Add((column, value));
            }
        }

        return pairs;
    }

    private static string? Value(
        IReadOnlyDictionary<string, string?> metadata,
        string key) =>
        metadata.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;
}
