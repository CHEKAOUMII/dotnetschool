namespace Pencil2.Application.Timetable;

/// <summary>
/// Provenance and source metadata for a timetable activity.
/// Keeps original FET activity IDs and tags when present without fabricating source IDs for manual or legacy entries.
/// </summary>
public sealed record ActivitySourceMetadata
{
    public static readonly ActivitySourceMetadata None = new(null, null, null);
    public static readonly ActivitySourceMetadata Manual = new(null, null, "manual");

    /// <summary>
    /// Original activity ID from external source (e.g. FET activity ID "42").
    /// Distinct from the internal activity ID; null for manual edits and legacy snapshots.
    /// </summary>
    public string? SourceActivityId { get; }

    /// <summary>
    /// Optional tag from FET (e.g. activity tag).
    /// </summary>
    public string? SourceTag { get; }

    /// <summary>
    /// Source kind: "fet", "massar", "manual", etc.
    /// </summary>
    public string? SourceKind { get; }

    public bool HasSourceActivityId => !string.IsNullOrWhiteSpace(SourceActivityId);

    public ActivitySourceMetadata(
        string? sourceActivityId,
        string? sourceTag = null,
        string? sourceKind = null)
    {
        SourceActivityId = string.IsNullOrWhiteSpace(sourceActivityId) ? null : sourceActivityId.Trim();
        SourceTag = string.IsNullOrWhiteSpace(sourceTag) ? null : sourceTag.Trim();
        SourceKind = string.IsNullOrWhiteSpace(sourceKind) ? null : sourceKind.Trim();
    }

    public static ActivitySourceMetadata FromFet(string? activityId, string? tag = null) =>
        new(activityId, tag, "fet");

    public override string ToString() =>
        HasSourceActivityId ? $"Source: {SourceKind ?? "fet"} #{SourceActivityId}" : "No source ID";
}
