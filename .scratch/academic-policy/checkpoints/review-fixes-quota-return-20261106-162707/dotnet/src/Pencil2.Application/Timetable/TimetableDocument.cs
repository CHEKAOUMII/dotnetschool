using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Typed application-level timetable document.
/// Represents a complete school timetable with typed activities, metadata, and backward-compatible projections.
/// </summary>
public sealed class TimetableDocument
{
    public const int CurrentVersion = 4;

    public int Version { get; set; } = CurrentVersion;

    public IReadOnlyList<TimetableTeacherMeta> Teachers { get; set; } = [];

    public IReadOnlyDictionary<string, TimetableTeacherMeta> TeacherMetaByKey { get; set; } =
        new Dictionary<string, TimetableTeacherMeta>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, TimetableSubjectMeta> SubjectMetaBySource { get; set; } =
        new Dictionary<string, TimetableSubjectMeta>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, TimetableSectionMeta> SectionMetaBySource { get; set; } =
        new Dictionary<string, TimetableSectionMeta>(StringComparer.Ordinal);

    public IReadOnlyList<string> UnresolvedTeacherKeys { get; set; } = [];

    public IReadOnlyList<string> UnresolvedSubjectSources { get; set; } = [];

    public IReadOnlyList<string> UnresolvedSectionSources { get; set; } = [];

    public IReadOnlyList<string> Subjects { get; set; } = [];

    public IReadOnlyList<string> Classes { get; set; } = [];

    public TimetableSourceMetadata? Source { get; set; }

    public IReadOnlyList<TimetableActivity> Activities { get; set; } = [];

    /// <summary>
    /// Legacy teacher/day/period/slot projection retained for downstream readers:
    /// timetables[teacherKey][dayAr][morning/afternoon][slotKey] = lesson
    /// </summary>
    public Dictionary<string, Dictionary<string, DayScheduleProjection>> Timetables { get; set; } =
        new(StringComparer.Ordinal);

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>
    /// Resolves a teacher by their storage key.
    /// </summary>
    public TeacherIdentity ResolveTeacher(string teacherKey)
    {
        if (TeacherMetaByKey.TryGetValue(teacherKey, out TimetableTeacherMeta? meta))
        {
            return new TeacherIdentity(
                meta.Key,
                meta.TeacherId,
                meta.DisplayName,
                meta.TeacherName,
                meta.SourceName,
                meta.SourceDisplayName,
                meta.MatchStatus,
                meta.CandidateTeacherIds);
        }

        // Check in Teachers list
        TimetableTeacherMeta? fromList = Teachers.FirstOrDefault(t =>
            string.Equals(t.Key, teacherKey, StringComparison.Ordinal));
        if (fromList is not null)
        {
            return new TeacherIdentity(
                fromList.Key,
                fromList.TeacherId,
                fromList.DisplayName,
                fromList.TeacherName,
                fromList.SourceName,
                fromList.SourceDisplayName,
                fromList.MatchStatus,
                fromList.CandidateTeacherIds);
        }

        // Unresolved / unknown teacher
        string displayName = teacherKey;
        if (displayName.StartsWith("tafwij:", StringComparison.OrdinalIgnoreCase))
        {
            displayName = displayName[7..].Replace('_', ' ').Trim();
        }

        return new TeacherIdentity(
            teacherKey,
            null,
            displayName,
            matchStatus: "unmatched");
    }

    /// <summary>
    /// Resolves a subject by its source name.
    /// </summary>
    public SubjectIdentity ResolveSubject(string sourceName, string? explicitSubjectCode = null)
    {
        if (SubjectMetaBySource.TryGetValue(sourceName, out TimetableSubjectMeta? meta))
        {
            return new SubjectIdentity(
                explicitSubjectCode ?? meta.SubjectCode,
                sourceName,
                meta.SourceName,
                meta.MatchStatus,
                meta.SuggestedCode);
        }

        return new SubjectIdentity(
            explicitSubjectCode,
            sourceName,
            sourceName,
            explicitSubjectCode is not null ? "catalog" : "unmatched");
    }

    /// <summary>
    /// Resolves a section canonical code by its source name.
    /// </summary>
    public string? ResolveSectionCode(string sourceName)
    {
        if (SectionMetaBySource.TryGetValue(sourceName, out TimetableSectionMeta? meta)
            && !string.IsNullOrWhiteSpace(meta.SectionCode))
        {
            return meta.SectionCode;
        }

        return null;
    }

    internal IReadOnlyDictionary<string, TimetableTeacherMeta> TeacherMetadataWithResolvedActivities()
    {
        var metadata = new Dictionary<string, TimetableTeacherMeta>(TeacherMetaByKey, StringComparer.Ordinal);
        foreach (var activity in Activities)
        {
            var teacher = activity.Teacher;
            if (teacher?.IsResolved != true)
            {
                continue;
            }
            metadata.TryGetValue(activity.TeacherKey, out TimetableTeacherMeta? existing);
            if (existing?.TeacherId is > 0)
            {
                continue;
            }
            metadata[activity.TeacherKey] = (existing ?? new TimetableTeacherMeta()) with
            {
                Key = activity.TeacherKey, TeacherId = teacher.TeacherId,
                DisplayName = teacher.DisplayName, TeacherName = teacher.TeacherName,
                SourceName = teacher.SourceName ?? existing?.SourceName,
                SourceDisplayName = teacher.SourceDisplayName ?? existing?.SourceDisplayName,
                MatchStatus = teacher.MatchStatus, CandidateTeacherIds = teacher.CandidateTeacherIds,
            };
        }
        return metadata;
    }

    /// <summary>
    /// Creates a deep clone of this document, preserving all activities, metadata, legacy projections, and extension data.
    /// </summary>
    public TimetableDocument Clone()
    {
        var clone = new TimetableDocument
        {
            Version = Version,
            Teachers = Teachers.ToList(),
            TeacherMetaByKey = TeacherMetadataWithResolvedActivities(),
            SubjectMetaBySource = new Dictionary<string, TimetableSubjectMeta>(SubjectMetaBySource, StringComparer.Ordinal),
            SectionMetaBySource = new Dictionary<string, TimetableSectionMeta>(SectionMetaBySource, StringComparer.Ordinal),
            UnresolvedTeacherKeys = UnresolvedTeacherKeys.ToList(),
            UnresolvedSubjectSources = UnresolvedSubjectSources.ToList(),
            UnresolvedSectionSources = UnresolvedSectionSources.ToList(),
            Subjects = Subjects.ToList(),
            Classes = Classes.ToList(),
            Source = Source,
            Activities = Activities.ToList(),
            Timetables = TimetableDocumentCodec.BuildTimetablesProjection(this),
            ExtensionData = ExtensionData is not null
                ? new Dictionary<string, JsonElement>(ExtensionData, StringComparer.Ordinal)
                : null,
        };

        return clone;
    }
}
