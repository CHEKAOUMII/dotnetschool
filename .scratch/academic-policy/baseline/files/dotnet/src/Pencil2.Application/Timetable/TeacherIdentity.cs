using System.Globalization;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Explicit teacher identity: canonical TeacherId, storage key, display name, and source metadata.
/// Unresolved teachers remain explicit. Storage keys like "dbteacher:123" are never shown as display name.
/// </summary>
public sealed record TeacherIdentity
{
    public string TeacherKey { get; }
    public int? TeacherId { get; }
    public string DisplayName { get; }
    public string? TeacherName { get; }
    public string? SourceName { get; }
    public string? SourceDisplayName { get; }
    public string MatchStatus { get; }
    public IReadOnlyList<int> CandidateTeacherIds { get; }

    public bool IsResolved => TeacherId.HasValue && TeacherId.Value > 0;

    public TeacherIdentity(
        string teacherKey,
        int? teacherId,
        string displayName,
        string? teacherName = null,
        string? sourceName = null,
        string? sourceDisplayName = null,
        string matchStatus = "unmatched",
        IReadOnlyList<int>? candidateTeacherIds = null)
    {
        TeacherKey = (teacherKey ?? string.Empty).Trim();
        TeacherId = teacherId is > 0 ? teacherId : null;
        DisplayName = (displayName ?? string.Empty).Trim();
        TeacherName = string.IsNullOrWhiteSpace(teacherName) ? null : teacherName.Trim();
        SourceName = string.IsNullOrWhiteSpace(sourceName) ? null : sourceName.Trim();
        SourceDisplayName = string.IsNullOrWhiteSpace(sourceDisplayName) ? null : sourceDisplayName.Trim();
        MatchStatus = string.IsNullOrWhiteSpace(matchStatus) ? "unmatched" : matchStatus.Trim();
        CandidateTeacherIds = candidateTeacherIds ?? [];
    }

    /// <summary>
    /// Returns a safe human-readable display name, ensuring internal storage keys
    /// like "dbteacher:123" or "tafwij:xyz" are never displayed when canonical or source names exist.
    /// </summary>
    public string GetSafeDisplayName()
    {
        if (!string.IsNullOrWhiteSpace(TeacherName))
        {
            return TeacherName;
        }

        if (!IsStorageKey(DisplayName) && !string.IsNullOrWhiteSpace(DisplayName))
        {
            return DisplayName;
        }

        if (!IsStorageKey(SourceDisplayName) && !string.IsNullOrWhiteSpace(SourceDisplayName))
        {
            return SourceDisplayName!;
        }

        if (!IsStorageKey(SourceName) && !string.IsNullOrWhiteSpace(SourceName))
        {
            return SourceName!;
        }

        // If DisplayName or Key is tafwij:XYZ, clean it up into a legible label
        string key = !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName : TeacherKey;
        if (key.StartsWith("tafwij:", StringComparison.OrdinalIgnoreCase))
        {
            return key[7..].Replace('_', ' ').Trim();
        }

        if (key.StartsWith("dbteacher:", StringComparison.OrdinalIgnoreCase))
        {
            return $"أستاذ {key[10..]}";
        }

        return key;
    }

    public static bool IsStorageKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim();
        return trimmed.StartsWith("dbteacher:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("tafwij:", StringComparison.OrdinalIgnoreCase);
    }

    public override string ToString() =>
        $"{GetSafeDisplayName()} [{TeacherKey}] (ID: {TeacherId?.ToString(CultureInfo.InvariantCulture) ?? "unresolved"})";
}
