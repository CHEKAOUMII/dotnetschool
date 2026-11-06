using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pencil2.Application.Timetable;

public sealed record TimetableTeacherMeta
{
    public string Key { get; init; } = string.Empty;
    public string? Name { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string? SourceName { get; init; }
    public string? SourceDisplayName { get; init; }
    public int? TeacherId { get; init; }
    public string? TeacherName { get; init; }
    public string MatchStatus { get; init; } = "unmatched";
    public IReadOnlyList<int> CandidateTeacherIds { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public string GetSafeDisplayName()
    {
        if (!string.IsNullOrWhiteSpace(TeacherName))
        {
            return TeacherName;
        }

        if (!TeacherIdentity.IsStorageKey(DisplayName) && !string.IsNullOrWhiteSpace(DisplayName))
        {
            return DisplayName;
        }

        if (!TeacherIdentity.IsStorageKey(SourceDisplayName) && !string.IsNullOrWhiteSpace(SourceDisplayName))
        {
            return SourceDisplayName!;
        }

        if (!TeacherIdentity.IsStorageKey(SourceName) && !string.IsNullOrWhiteSpace(SourceName))
        {
            return SourceName!;
        }

        string key = !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName : Key;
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
}

public sealed record TimetableSubjectMeta
{
    public string SourceName { get; init; } = string.Empty;
    public string? SubjectCode { get; init; }
    public string MatchStatus { get; init; } = "unmatched";
    public string? SuggestedCode { get; init; }
    public int LessonCount { get; init; }
    public IReadOnlyList<string> TeacherKeys { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record TimetableSectionMeta
{
    public string SourceName { get; init; } = string.Empty;
    public string? SectionCode { get; init; }
    public string MatchStatus { get; init; } = "unmatched";
    public string? SuggestedCode { get; init; }
    public int LessonCount { get; init; }
    public IReadOnlyList<string> TeacherKeys { get; init; } = [];
    public IReadOnlyList<string> CandidateSectionCodes { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record TimetableSourceMetadata
{
    public string Format { get; init; } = "fet";
    public string SourceKind { get; init; } = "fet";
    public string? FetVersion { get; init; }
    public string? FileName { get; init; }
    public string? Sha256 { get; init; }
    public string? CompanionFileName { get; init; }
    public string? CompanionSha256 { get; init; }
    public string? SchoolCode { get; init; }
    public string? CycleCode { get; init; }
    public string? ImportedAt { get; init; }
    public long? ImportedBy { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record TimetableLegacyLesson
{
    public string Subject { get; init; } = string.Empty;
    public string Students { get; init; } = string.Empty;
    public string Room { get; init; } = string.Empty;
    public string? SubjectCode { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record DayScheduleProjection
{
    public Dictionary<string, TimetableLegacyLesson> Morning { get; init; } =
        new(StringComparer.Ordinal);

    public Dictionary<string, TimetableLegacyLesson> Afternoon { get; init; } =
        new(StringComparer.Ordinal);
}

public sealed record TimetableActivityDto
{
    public string Id { get; init; } = string.Empty;
    public string TeacherKey { get; init; } = string.Empty;
    public string Subject { get; init; } = string.Empty;
    public string? SubjectCode { get; init; }
    public string? SubjectSourceName { get; init; }
    public string Students { get; init; } = string.Empty;
    public IReadOnlyList<string> Classes { get; init; } = [];
    public IReadOnlyList<TimetableGroupDto> Groups { get; init; } = [];
    public string Room { get; init; } = string.Empty;
    public string? RoomNormalized { get; init; }
    public string Day { get; init; } = string.Empty;
    public string Period { get; init; } = string.Empty;
    public string StartSlot { get; init; } = string.Empty;
    public int Duration { get; init; } = 1;
    public string? SourceActivityId { get; init; }
    public string? SourceTag { get; init; }
    public string? SourceKind { get; init; }
    public Dictionary<string, JsonElement>? LegacyLessonExtensionData { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record TimetableGroupDto
{
    public string ClassName { get; init; } = string.Empty;
    public string? Subgroup { get; init; }
    public string OriginalLabel { get; init; } = string.Empty;
}
