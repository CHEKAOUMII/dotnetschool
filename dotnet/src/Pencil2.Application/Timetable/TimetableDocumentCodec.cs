using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Codec for reading existing timetable formats (v1, v2, v3) and writing version 4 additive metadata.
/// Preserves legacy projections, teacher/subject metadata, unresolved lists, source provenance,
/// and unknown JSON fields via extension data.
/// </summary>
public static class TimetableDocumentCodec
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Decodes a timetable JSON string into a typed <see cref="TimetableDocument"/>.
    /// Supports legacy v1, v2, v3 and typed v4 formats.
    /// </summary>
    /// <summary>
    /// Attempts to decode a timetable JSON string into a typed <see cref="TimetableDocument"/>.
    /// </summary>
    public static bool TryDecode(string? json, out TimetableDocument? document, out string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            document = null;
            errorMessage = "بيانات جدول الحصص فارغة.";
            return false;
        }

        try
        {
            document = Decode(json);
            errorMessage = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or TimetableDocumentException or TimetableSpanException or TimetableSlotException)
        {
            document = null;
            errorMessage = ex switch
            {
                TimetableSpanException => "يتضمن جدول الحصص مدة أو يومًا غير صالح.",
                TimetableSlotException => "يتضمن جدول الحصص فترة زمنية غير صالحة.",
                _ => "تعذر قراءة بيانات جدول الحصص المحفوظة.",
            };
            return false;
        }
    }

    /// <summary>
    /// Decodes a timetable JSON string into a typed <see cref="TimetableDocument"/>.
    /// Supports legacy v1, v2, v3 and typed v4 formats.
    /// </summary>
    public static TimetableDocument Decode(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new TimetableDocumentException("Timetable JSON cannot be null or empty.");
        }

        RawTimetableDocument? raw;
        try
        {
            raw = JsonSerializer.Deserialize<RawTimetableDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new TimetableDocumentException("Failed to parse timetable JSON.", ex);
        }

        if (raw is null)
        {
            throw new TimetableDocumentException("Parsed timetable document is null.");
        }

        var document = new TimetableDocument
        {
            Version = raw.Version ?? 1,
            Teachers = raw.Teachers ?? [],
            TeacherMetaByKey = raw.TeacherMetaByKey ?? new Dictionary<string, TimetableTeacherMeta>(StringComparer.Ordinal),
            SubjectMetaBySource = raw.SubjectMetaBySource ?? new Dictionary<string, TimetableSubjectMeta>(StringComparer.Ordinal),
            SectionMetaBySource = raw.SectionMetaBySource ?? new Dictionary<string, TimetableSectionMeta>(StringComparer.Ordinal),
            UnresolvedTeacherKeys = raw.UnresolvedTeacherKeys ?? [],
            UnresolvedSubjectSources = raw.UnresolvedSubjectSources ?? [],
            UnresolvedSectionSources = raw.UnresolvedSectionSources ?? [],
            Subjects = raw.Subjects ?? [],
            Classes = raw.Classes ?? [],
            Source = raw.Source,
            Timetables = raw.Timetables ?? new Dictionary<string, Dictionary<string, DayScheduleProjection>>(StringComparer.Ordinal),
            ExtensionData = raw.ExtensionData,
        };

        // Populate activities
        if (raw.Activities is { Count: > 0 })
        {
            document.Activities = DecodeActivitiesFromDtos(raw.Activities, document);
        }
        else if (raw.Timetables is { Count: > 0 })
        {
            document.Activities = DecodeActivitiesFromLegacyTimetables(raw.Timetables, document);
        }
        else
        {
            document.Activities = [];
        }

        // Ensure Classes catalog is populated if initially empty
        if (document.Classes.Count == 0 && document.Activities.Count > 0)
        {
            document.Classes = document.Activities
                .SelectMany(a => a.Classes)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal)
                .ToList();
        }

        // Ensure Subjects contains the resolved SubjectNames (translating any raw.Subjects
        // entry with a resolved SubjectCode to its canonical SubjectCatalog label, deduplicated and ordered)
        var resolvedSubjects = new HashSet<string>(StringComparer.Ordinal);
        if (raw.Subjects is { Count: > 0 })
        {
            foreach (string rawSubject in raw.Subjects)
            {
                if (!string.IsNullOrWhiteSpace(rawSubject))
                {
                    resolvedSubjects.Add(document.ResolveSubject(rawSubject).SubjectName);
                }
            }
        }

        foreach (TimetableActivity activity in document.Activities)
        {
            if (!string.IsNullOrWhiteSpace(activity.Subject.SubjectName))
            {
                resolvedSubjects.Add(activity.Subject.SubjectName);
            }
        }

        if (resolvedSubjects.Count > 0)
        {
            document.Subjects = resolvedSubjects.Order(StringComparer.Ordinal).ToList();
        }

        return document;
    }

    /// <summary>
    /// Encodes a <see cref="TimetableDocument"/> into a Version 4 JSON string with additive metadata
    /// and backward-compatible projection.
    /// </summary>
    public static string Encode(TimetableDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var raw = new RawTimetableDocument
        {
            Version = TimetableDocument.CurrentVersion,
            Teachers = document.Teachers.ToList(),
            TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta>(document.TeacherMetadataWithResolvedActivities(), StringComparer.Ordinal),
            Subjects = document.Subjects.ToList(),
            Classes = document.Classes.ToList(),
            Timetables = BuildTimetablesProjection(document),
            UnresolvedTeacherKeys = document.UnresolvedTeacherKeys.ToList(),
            SubjectMetaBySource = new Dictionary<string, TimetableSubjectMeta>(document.SubjectMetaBySource, StringComparer.Ordinal),
            SectionMetaBySource = new Dictionary<string, TimetableSectionMeta>(document.SectionMetaBySource, StringComparer.Ordinal),
            UnresolvedSubjectSources = document.UnresolvedSubjectSources.ToList(),
            UnresolvedSectionSources = document.UnresolvedSectionSources.ToList(),
            Source = document.Source,
            Activities = MapActivitiesToDtos(document.Activities),
            ExtensionData = document.ExtensionData is not null
                ? new Dictionary<string, JsonElement>(document.ExtensionData, StringComparer.Ordinal)
                : null,
        };

        return JsonSerializer.Serialize(raw, JsonOptions);
    }

    private static List<TimetableActivity> DecodeActivitiesFromDtos(
        List<TimetableActivityDto> dtos,
        TimetableDocument document)
    {
        var activities = new List<TimetableActivity>(dtos.Count);

        foreach (TimetableActivityDto dto in dtos)
        {
            DayPeriod period = string.Equals(dto.Period, "afternoon", StringComparison.OrdinalIgnoreCase)
                ? DayPeriod.Afternoon
                : DayPeriod.Morning;

            TimetableSpan span = TimetableSpan.Create(dto.Day, period, dto.StartSlot, dto.Duration);

            string subjectSource = !string.IsNullOrWhiteSpace(dto.SubjectSourceName)
                ? dto.SubjectSourceName
                : dto.Subject;
            SubjectIdentity subject = document.ResolveSubject(subjectSource, dto.SubjectCode);
            TeacherIdentity teacher = document.ResolveTeacher(dto.TeacherKey);
            RoomIdentity room = RoomIdentity.Create(dto.Room);

            IReadOnlyList<StudentGroupReference> groups;
            if (dto.Groups is { Count: > 0 })
            {
                groups = dto.Groups.Select(g => new StudentGroupReference(g.ClassName, g.Subgroup, g.OriginalLabel)).ToList();
            }
            else
            {
                groups = StudentGroupReference.ParseAll(dto.Students);
            }

            var sourceMeta = new ActivitySourceMetadata(dto.SourceActivityId, dto.SourceTag, dto.SourceKind);

            activities.Add(new TimetableActivity(
                dto.Id,
                dto.TeacherKey,
                subject,
                dto.Students,
                room,
                span,
                teacher,
                groups,
                sourceMeta, dto.ExtensionData, dto.LegacyLessonExtensionData));
        }

        return activities;
    }

    private static List<TimetableActivity> DecodeActivitiesFromLegacyTimetables(
        Dictionary<string, Dictionary<string, DayScheduleProjection>> timetables,
        TimetableDocument document)
    {
        var activities = new List<TimetableActivity>();

        foreach (var (teacherKey, dayMap) in timetables)
        {
            TeacherIdentity teacher = document.ResolveTeacher(teacherKey);

            foreach (var (dayName, schedule) in dayMap)
            {
                string normalizedDay = TimetableDays.NormalizeDay(dayName);

                if (schedule.Morning is not null)
                {
                    foreach (var (slotKey, lesson) in schedule.Morning)
                    {
                        if (string.IsNullOrWhiteSpace(lesson.Subject))
                        {
                            continue;
                        }

                        NormalizedSlot normSlot = TimetableSlotNormalizer.Normalize(slotKey, DayPeriod.Morning);
                        TimetableSpan span = TimetableSpan.Create(normalizedDay, normSlot.Period, normSlot.SlotKey, duration: 1);
                        SubjectIdentity subject = document.ResolveSubject(lesson.Subject, lesson.SubjectCode);
                        RoomIdentity room = RoomIdentity.Create(lesson.Room);
                        string students = lesson.Students;

                        activities.Add(new TimetableActivity(
                            id: LegacyId(teacherKey, dayName, slotKey, normSlot.Period),
                            teacherKey: teacherKey,
                            subject: subject,
                            studentsLabel: students,
                            room: room,
                            span: span,
                            teacher: teacher,
                            studentGroups: null,
                            sourceMetadata: LegacySource(lesson),
                            legacyLessonExtensionData: lesson.ExtensionData));
                    }
                }

                if (schedule.Afternoon is not null)
                {
                    foreach (var (slotKey, lesson) in schedule.Afternoon)
                    {
                        if (string.IsNullOrWhiteSpace(lesson.Subject))
                        {
                            continue;
                        }

                        NormalizedSlot normSlot = TimetableSlotNormalizer.Normalize(slotKey, DayPeriod.Afternoon);
                        TimetableSpan span = TimetableSpan.Create(normalizedDay, normSlot.Period, normSlot.SlotKey, duration: 1);
                        SubjectIdentity subject = document.ResolveSubject(lesson.Subject, lesson.SubjectCode);
                        RoomIdentity room = RoomIdentity.Create(lesson.Room);
                        string students = lesson.Students;

                        activities.Add(new TimetableActivity(
                            id: LegacyId(teacherKey, dayName, slotKey, normSlot.Period),
                            teacherKey: teacherKey,
                            subject: subject,
                            studentsLabel: students,
                            room: room,
                            span: span,
                            teacher: teacher,
                            studentGroups: null,
                            sourceMetadata: LegacySource(lesson),
                            legacyLessonExtensionData: lesson.ExtensionData));
                    }
                }
            }
        }

        return activities;
    }

    private static string LegacyId(string teacher, string day, string slot, DayPeriod period)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new object[] { teacher, day, slot, period }));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static ActivitySourceMetadata LegacySource(TimetableLegacyLesson lesson)
    {
        string? Read(string name) => lesson.ExtensionData is not null
            && lesson.ExtensionData.TryGetValue(name, out JsonElement field)
            && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        return new ActivitySourceMetadata(Read("sourceActivityId"), Read("sourceTag"), Read("sourceKind"));
    }

    public static Dictionary<string, Dictionary<string, DayScheduleProjection>> BuildTimetablesProjection(
        TimetableDocument document)
    {
        var result = new Dictionary<string, Dictionary<string, DayScheduleProjection>>(StringComparer.Ordinal);

        // Ensure all registered teachers exist in projection
        foreach (string teacherKey in document.TeacherMetaByKey.Keys)
        {
            if (!result.ContainsKey(teacherKey))
            {
                result[teacherKey] = new Dictionary<string, DayScheduleProjection>(StringComparer.Ordinal);
            }
        }

        foreach (TimetableTeacherMeta teacher in document.Teachers)
        {
            if (!result.ContainsKey(teacher.Key))
            {
                result[teacher.Key] = new Dictionary<string, DayScheduleProjection>(StringComparer.Ordinal);
            }
        }

        // Project every activity into its slot spans
        foreach (TimetableActivity activity in document.Activities)
        {
            string teacherKey = activity.TeacherKey;
            if (!result.TryGetValue(teacherKey, out var dayMap))
            {
                dayMap = new Dictionary<string, DayScheduleProjection>(StringComparer.Ordinal);
                result[teacherKey] = dayMap;
            }

            string day = activity.Span.Day;
            if (!dayMap.TryGetValue(day, out var schedule))
            {
                schedule = new DayScheduleProjection();
                dayMap[day] = schedule;
            }

            Dictionary<string, TimetableLegacyLesson> targetMap = activity.Span.Period == DayPeriod.Morning
                ? schedule.Morning
                : schedule.Afternoon;

            var legacyLesson = new TimetableLegacyLesson
            {
                Subject = activity.Subject.SubjectName,
                Students = activity.StudentsLabel,
                Room = activity.Room.OriginalLabel,
                SubjectCode = activity.Subject.SubjectCode,
                ExtensionData = activity.LegacyLessonExtensionData,
            };

            foreach (string slotKey in activity.Span.SlotKeys)
            {
                // Slot multiplicity: if multiple lessons exist for this teacher at this slot,
                // do not overwrite if already set; activities collection remains the SSOT
                targetMap.TryAdd(slotKey, legacyLesson);
            }
        }

        return result;
    }

    private static List<TimetableActivityDto> MapActivitiesToDtos(IReadOnlyList<TimetableActivity> activities)
    {
        var dtos = new List<TimetableActivityDto>(activities.Count);

        foreach (TimetableActivity a in activities)
        {
            dtos.Add(new TimetableActivityDto
            {
                Id = a.Id,
                TeacherKey = a.TeacherKey,
                Subject = a.Subject.SubjectName,
                SubjectCode = a.Subject.SubjectCode,
                SubjectSourceName = a.Subject.SourceName,
                Students = a.StudentsLabel,
                Classes = a.Classes.ToList(),
                Groups = a.StudentGroups.Select(g => new TimetableGroupDto
                {
                    ClassName = g.ClassName,
                    Subgroup = g.Subgroup,
                    OriginalLabel = g.OriginalLabel,
                }).ToList(),
                Room = a.Room.OriginalLabel,
                RoomNormalized = a.Room.NormalizedKey,
                Day = a.Span.Day,
                Period = a.Span.Period == DayPeriod.Morning ? "morning" : "afternoon",
                StartSlot = a.Span.StartSlot,
                Duration = a.Span.Duration,
                SourceActivityId = a.SourceMetadata.SourceActivityId,
                SourceTag = a.SourceMetadata.SourceTag,
                SourceKind = a.SourceMetadata.SourceKind,
                ExtensionData = a.ExtensionData,
                LegacyLessonExtensionData = a.LegacyLessonExtensionData,
            });
        }

        return dtos;
    }

    private sealed class RawTimetableDocument
    {
        public int? Version { get; set; }
        public List<TimetableTeacherMeta>? Teachers { get; set; }
        public Dictionary<string, TimetableTeacherMeta>? TeacherMetaByKey { get; set; }
        public List<string>? Subjects { get; set; }
        public List<string>? Classes { get; set; }
        public Dictionary<string, Dictionary<string, DayScheduleProjection>>? Timetables { get; set; }
        public List<string>? UnresolvedTeacherKeys { get; set; }
        public Dictionary<string, TimetableSubjectMeta>? SubjectMetaBySource { get; set; }
        public Dictionary<string, TimetableSectionMeta>? SectionMetaBySource { get; set; }
        public List<string>? UnresolvedSubjectSources { get; set; }
        public List<string>? UnresolvedSectionSources { get; set; }
        public TimetableSourceMetadata? Source { get; set; }
        public List<TimetableActivityDto>? Activities { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }
}
