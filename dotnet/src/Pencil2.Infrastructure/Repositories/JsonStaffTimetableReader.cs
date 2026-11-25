// Staff-section rebuild plan §4.2/§4.1: real IStaffTimetableReader over the interim
// timetable_data store (one JSON copy per school year and cycle, D-Q3). The JSON shape is the
// Electron timetable document: { timetables: { "<teacherKey>": { "<Arabic day name>":
// { morning: { H1..H8/h1..h8: lesson }, afternoon: {...} } } }, teacherMetaByKey: {...} }.
// Teacher resolution ports ttResolveTeacherKeys (id → exact → normalized → partial);
// Typed activities retain canonical group identities and simultaneous lessons.
// Absent or unparsable JSON means "no timetable" for legacy compatibility.
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using StaffTeacherIdentity = Pencil2.Application.Staff.TeacherIdentity;

namespace Pencil2.Infrastructure.Repositories;

public sealed class JsonStaffTimetableReader : IStaffTimetableReader
{
    private static readonly string[] DayNames =
    [
        "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت",
    ];

    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public JsonStaffTimetableReader(IDbContextFactory<Pencil2DbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    public async Task<bool> HasTimetableDataAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        JsonDocument? document = await LoadAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        if (document is null)
        {
            return false;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.TryGetProperty("activities", out JsonElement activities)
                && activities.ValueKind == JsonValueKind.Array
                && activities.GetArrayLength() > 0)
            {
                return true;
            }

            return root.TryGetProperty("timetables", out JsonElement timetables)
                && timetables.ValueKind == JsonValueKind.Object
                && timetables.EnumerateObject().Any();
        }
    }

    public async Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
        int? teacherId, string teacherName, string schoolYear, string cycleCode,
        CancellationToken ct = default)
    {
        StaffTeacherIdentity key = StaffTeacherIdentity.Normalize(teacherId, teacherName);
        IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> batch =
            await GetTeachersLessonsBatchAsync([key], schoolYear, cycleCode, ct).ConfigureAwait(false);
        return batch.TryGetValue(key, out IReadOnlyList<StaffLesson>? lessons) ? lessons : [];
    }

    public async Task<IReadOnlyDictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>>> GetTeachersLessonsBatchAsync(
        IReadOnlyCollection<StaffTeacherIdentity> teachers,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teachers);

        List<StaffTeacherIdentity> distinctTeachers = [];
        HashSet<StaffTeacherIdentity> seen = [];
        foreach (StaffTeacherIdentity teacher in teachers)
        {
            StaffTeacherIdentity key = StaffTeacherIdentity.Normalize(teacher.Id, teacher.Name);
            if (seen.Add(key))
            {
                distinctTeachers.Add(key);
            }
        }

        if (distinctTeachers.Count == 0)
        {
            return new Dictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>>();
        }

        JsonDocument? document = await LoadAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        if (document is null)
        {
            return BuildEmptyBatchResult(distinctTeachers);
        }

        using (document)
        {
            JsonElement root = document.RootElement;

            if (root.TryGetProperty("activities", out JsonElement activities)
                && activities.ValueKind == JsonValueKind.Array)
            {
                if (!TimetableDocumentCodec.TryDecode(root.GetRawText(), out TimetableDocument? typed, out string? error)
                    || typed is null)
                {
                    throw new InvalidOperationException($"The typed timetable cannot be read: {error}");
                }

                return ReadTypedBatch(typed, root, distinctTeachers, cycleCode);
            }

            if (!root.TryGetProperty("timetables", out JsonElement timetables)
                || timetables.ValueKind != JsonValueKind.Object)
            {
                return BuildEmptyBatchResult(distinctTeachers);
            }

            return ReadLegacyBatch(timetables, root, distinctTeachers, cycleCode);
        }
    }

    private static Dictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> BuildEmptyBatchResult(
        List<StaffTeacherIdentity> teachers)
    {
        Dictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> result = new(teachers.Count);
        foreach (StaffTeacherIdentity teacher in teachers)
        {
            result[teacher] = [];
        }

        return result;
    }

    private static Dictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> ReadTypedBatch(
        TimetableDocument typed,
        JsonElement root,
        List<StaffTeacherIdentity> teachers,
        string cycleCode)
    {
        List<string> allKeys = CollectTypedTeacherKeys(typed, root);
        Dictionary<string, (int? Id, string[] Names)> meta = BuildTypedTeacherMeta(typed, root, allKeys);
        Dictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> result = new(teachers.Count);

        foreach (StaffTeacherIdentity teacher in teachers)
        {
            if (teacher.Id is not > 0 && teacher.Name.Length == 0)
            {
                result[teacher] = [];
                continue;
            }

            List<string> keys = FilterTeacherKeys(allKeys, meta, teacher.Id, teacher.Name);
            result[teacher] = keys.Count == 0
                ? []
                : ReadActivities(typed, keys, cycleCode);
        }

        return result;
    }

    private static Dictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> ReadLegacyBatch(
        JsonElement timetables,
        JsonElement root,
        List<StaffTeacherIdentity> teachers,
        string cycleCode)
    {
        List<string> allKeys = [.. timetables.EnumerateObject().Select(p => p.Name)];
        Dictionary<string, (int? Id, string[] Names)> meta = TeacherMeta(root, allKeys);
        Dictionary<StaffTeacherIdentity, IReadOnlyList<StaffLesson>> result = new(teachers.Count);

        foreach (StaffTeacherIdentity teacher in teachers)
        {
            if (teacher.Id is not > 0 && teacher.Name.Length == 0)
            {
                result[teacher] = [];
                continue;
            }

            List<string> legacyKeys = FilterTeacherKeys(allKeys, meta, teacher.Id, teacher.Name);
            result[teacher] = legacyKeys.Count == 0
                ? []
                : ReadLegacyLessons(timetables, legacyKeys, cycleCode);
        }

        return result;
    }

    private static List<StaffLesson> ReadLegacyLessons(
        JsonElement timetables, List<string> legacyKeys, string cycleCode)
    {
        List<StaffLesson> lessons = [];
        foreach (string key in legacyKeys)
        {
            if (!timetables.TryGetProperty(key, out JsonElement entry)
                || entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            for (int day = 0; day < DayNames.Length; day++)
            {
                if (!entry.TryGetProperty(DayNames[day], out JsonElement dayData)
                    || dayData.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                lessons.AddRange(ReadPeriod(
                    dayData,
                    new StaffLessonReadContext((DayOfWeek)day, DayPeriod.Morning, key, cycleCode)));
                lessons.AddRange(ReadPeriod(
                    dayData,
                    new StaffLessonReadContext((DayOfWeek)day, DayPeriod.Afternoon, key, cycleCode)));
            }
        }

        return lessons;
    }

    private static List<StaffLesson> ReadActivities(
        TimetableDocument document, List<string> teacherKeys, string cycleCode)
    {
        var lessons = new List<StaffLesson>();
        var keySet = new HashSet<string>(teacherKeys, StringComparer.OrdinalIgnoreCase);

        foreach (TimetableActivity activity in document.Activities.Where(a => keySet.Contains(a.TeacherKey)))
        {
            if (!TimetableDays.TryNormalizeDay(activity.Span.Day, out _, out DayOfWeek day))
            {
                continue;
            }

            IEnumerable<string> sections = activity.StudentGroups.Count == 0
                ? [activity.StudentsLabel]
                : activity.StudentGroups.Select(group => group.FormattedLabel);
            foreach (string slot in activity.Span.SlotKeys)
            {
                foreach (string section in sections)
                {
                    lessons.Add(new StaffLesson(day, activity.Span.Period, slot, SlotOrder(slot),
                        section, activity.Subject.SubjectName, activity.TeacherKey, cycleCode, activity.Room.IsEmpty ? null : activity.Room.OriginalLabel, activity.Id));
                }
            }
        }

        return lessons;
    }

    private static List<StaffLesson> ReadPeriod(
        JsonElement dayData,
        StaffLessonReadContext context)
    {
        List<StaffLesson> lessons = [];
        string periodName = context.Period == DayPeriod.Morning ? "morning" : "afternoon";
        if (!dayData.TryGetProperty(periodName, out JsonElement hours)
            || hours.ValueKind != JsonValueKind.Object)
        {
            return lessons;
        }

        foreach (JsonProperty property in hours.EnumerateObject()
            .Where(item => IsSlotKey(item.Name))
            .OrderBy(item => SlotOrder(item.Name)))
        {
            StaffLesson? lesson = ReadLesson(property, context);
            if (lesson is not null)
            {
                lessons.Add(lesson);
            }
        }

        return lessons;
    }

    private static StaffLesson? ReadLesson(
        JsonProperty slotProperty,
        StaffLessonReadContext context)
    {
        if (slotProperty.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        JsonElement lesson = slotProperty.Value;
        string subject = ReadString(lesson, "subject");
        if (subject.Length == 0)
        {
            return null;
        }

        string students = ReadString(lesson, "students");
        string section = students.Length > 0 ? students : ReadString(lesson, "section");
        return new StaffLesson(
            context.Day,
            context.Period,
            slotProperty.Name,
            SlotOrder(slotProperty.Name),
            section,
            subject,
            context.TeacherKey,
            context.CycleCode,
            ReadString(lesson, "room") is { Length: > 0 } room ? room : null);
    }

    private readonly record struct StaffLessonReadContext(
        DayOfWeek Day,
        DayPeriod Period,
        string TeacherKey,
        string CycleCode);

    private static List<string> CollectTypedTeacherKeys(TimetableDocument typed, JsonElement root)
    {
        var keySet = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in typed.TeacherMetaByKey.Keys)
        {
            keySet.Add(key);
        }
        foreach (TimetableTeacherMeta t in typed.Teachers)
        {
            if (!string.IsNullOrWhiteSpace(t.Key))
            {
                keySet.Add(t.Key);
            }
        }
        foreach (TimetableActivity a in typed.Activities)
        {
            if (!string.IsNullOrWhiteSpace(a.TeacherKey))
            {
                keySet.Add(a.TeacherKey);
            }
        }
        if (root.TryGetProperty("timetables", out JsonElement timetables)
            && timetables.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in timetables.EnumerateObject())
            {
                keySet.Add(prop.Name);
            }
        }

        return [.. keySet];
    }

    private static Dictionary<string, (int? Id, string[] Names)> BuildTypedTeacherMeta(
        TimetableDocument typed, JsonElement root, List<string> keys)
    {
        Dictionary<string, (int?, string[])> result = new(StringComparer.Ordinal);

        foreach (string key in keys)
        {
            string displayName = key.Replace("tafwij:", string.Empty).Replace('_', ' ').Trim();
            result[key] = (null, [key, displayName]);
        }

        IReadOnlyDictionary<string, TimetableTeacherMeta> metaByKey = typed.TeacherMetaByKey;
        foreach (string key in keys)
        {
            if (metaByKey.TryGetValue(key, out TimetableTeacherMeta? meta))
            {
                int? id = meta.TeacherId > 0 ? meta.TeacherId : null;
                List<string> names = [
                    key,
                    meta.TeacherName ?? string.Empty,
                    meta.DisplayName ?? string.Empty,
                    meta.SourceName ?? string.Empty,
                    meta.SourceDisplayName ?? string.Empty
                ];
                result[key] = (id, [.. names.Where(n => !string.IsNullOrEmpty(n))]);
            }
        }

        foreach (TimetableActivity activity in typed.Activities)
        {
            if (activity.Teacher is { } teacher && teacher.TeacherId is > 0)
            {
                if (result.TryGetValue(activity.TeacherKey, out (int? Id, string[] Names) current))
                {
                    int? id = current.Id ?? teacher.TeacherId;
                    List<string> names = [
                        .. current.Names,
                        teacher.TeacherName ?? string.Empty,
                        teacher.DisplayName ?? string.Empty,
                        teacher.SourceName ?? string.Empty,
                        teacher.SourceDisplayName ?? string.Empty
                    ];
                    result[activity.TeacherKey] = (id, [.. names.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal)]);
                }
            }
        }

        if (root.TryGetProperty("teacherMetaByKey", out JsonElement rootMeta)
            && rootMeta.ValueKind == JsonValueKind.Object)
        {
            foreach (string key in keys)
            {
                if (!rootMeta.TryGetProperty(key, out JsonElement entry) || entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int? id = ReadTeacherId(entry) ?? result.GetValueOrDefault(key).Item1;

                string[] existingNames = result.GetValueOrDefault(key).Item2 ?? [];
                List<string> names = [
                    .. existingNames,
                    ReadString(entry, "teacherName"),
                    ReadString(entry, "displayName"),
                    ReadString(entry, "sourceDisplayName"),
                    ReadString(entry, "sourceName")
                ];

                result[key] = (id, [.. names.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal)]);
            }
        }

        return result;
    }

    /// <summary>Legacy ttResolveTeacherKeys: 1) id 2) exact 3) normalized 4) partial.</summary>
    private static List<string> FilterTeacherKeys(
        List<string> allKeys,
        Dictionary<string, (int? Id, string[] Names)> meta,
        int? teacherId,
        string target)
    {
        if (teacherId is > 0)
        {
            List<string> byId = [.. allKeys.Where(k => meta.GetValueOrDefault(k).Id == teacherId)];
            if (byId.Count > 0)
            {
                return byId;
            }

            if (target.Length > 0)
            {
                List<string> unmappedExact = [.. allKeys.Where(k =>
                    meta.GetValueOrDefault(k).Id == null
                    && meta.GetValueOrDefault(k).Names.Any(v => string.Equals(v?.Trim(), target, StringComparison.Ordinal)))];

                if (unmappedExact.Count > 0)
                {
                    return unmappedExact;
                }
            }

            return [];
        }

        if (target.Length == 0)
        {
            return [];
        }

        string[] Fields(string key) => meta.GetValueOrDefault(key).Names;

        List<string> exact = [.. allKeys.Where(k =>
            Fields(k).Any(v => string.Equals(v?.Trim(), target, StringComparison.Ordinal)))];
        if (exact.Count > 0)
        {
            return DisambiguateCandidateKeys(exact, meta);
        }

        string normalizedTarget = Normalize(target);
        List<string> normalized = [.. allKeys.Where(k =>
            Fields(k).Any(v => Normalize(v ?? string.Empty) == normalizedTarget))];
        if (normalized.Count > 0)
        {
            return DisambiguateCandidateKeys(normalized, meta);
        }

        List<string> partial = [.. allKeys.Where(k =>
            Fields(k).Any(v =>
            {
                string n = Normalize(v ?? string.Empty);
                return n.Length > 0 && (n.Contains(normalizedTarget, StringComparison.Ordinal)
                    || normalizedTarget.Contains(n, StringComparison.Ordinal));
            }))];

        if (partial.Count > 0)
        {
            return DisambiguateCandidateKeys(partial, meta);
        }

        return [];
    }

    private static List<string> DisambiguateCandidateKeys(
        List<string> candidates,
        Dictionary<string, (int? Id, string[] Names)> meta)
    {
        var distinctIds = candidates
            .Select(k => meta.GetValueOrDefault(k).Id)
            .Where(id => id.HasValue && id.Value > 0)
            .Distinct()
            .ToList();

        if (distinctIds.Count > 1)
        {
            return [];
        }

        return candidates;
    }

    private static Dictionary<string, (int? Id, string[] Names)> TeacherMeta(JsonElement root, List<string> keys)
    {
        Dictionary<string, (int?, string[])> result = new(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            string displayName = key.Replace("tafwij:", string.Empty).Replace('_', ' ').Trim();
            result[key] = (null, [key, displayName]);
        }

        if (root.TryGetProperty("teacherMetaByKey", out JsonElement meta)
            && meta.ValueKind == JsonValueKind.Object)
        {
            foreach (string key in keys)
            {
                if (!meta.TryGetProperty(key, out JsonElement entry) || entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int? id = ReadTeacherId(entry);
                List<string> names = [key, ReadString(entry, "teacherName"), ReadString(entry, "displayName"),
                    ReadString(entry, "sourceDisplayName"), ReadString(entry, "sourceName")];
                result[key] = (id, [.. names.Where(n => !string.IsNullOrEmpty(n))]);
            }
        }

        return result;
    }

    /// <summary>Legacy ttNormalizeName approximation: lowercase, trim, collapse spaces,
    /// drop leading «ال» article and common diacritic range.</summary>
    private static string Normalize(string value)
    {
        string trimmed = value.Trim().ToLowerInvariant();
        while (trimmed.Contains("  ", StringComparison.Ordinal))
        {
            trimmed = trimmed.Replace("  ", " ", StringComparison.Ordinal);
        }

        if (trimmed.Length > 2 && trimmed.StartsWith("ال", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }

        return trimmed.Normalize(NormalizationForm.FormKC);
    }

    /// <summary>
    /// Tolerant <c>teacherId</c> read: imported timetables store it as a number, a numeric
    /// string, or <c>null</c> for teachers not yet linked to the teachers table.
    /// <see cref="JsonElement.TryGetInt32(out int)"/> throws on non-number kinds, so the kind
    /// is checked first; missing, null, non-numeric and non-positive ids map to null.
    /// </summary>
    private static int? ReadTeacherId(JsonElement entry)
    {
        if (!entry.TryGetProperty("teacherId", out JsonElement idElement))
        {
            return null;
        }

        int parsed;
        bool ok = idElement.ValueKind switch
        {
            JsonValueKind.Number => idElement.TryGetInt32(out parsed),
            JsonValueKind.String => int.TryParse(
                idElement.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed),
            _ => (parsed = 0) != 0,
        };

        return ok && parsed > 0 ? parsed : null;
    }

    private static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    private static int SlotOrder(string slotKey) =>
        int.TryParse(slotKey.Length > 1 ? slotKey[1..] : string.Empty, out int order) ? order : 0;

    private static bool IsSlotKey(string slotKey) =>
        slotKey.Length == 2
        && (slotKey[0] is 'h' or 'H')
        && (slotKey[1] is >= '1' and <= '8');

    private async Task<JsonDocument?> LoadAsync(
        string schoolYear, string cycleCode, CancellationToken ct)
    {
        await using Pencil2DbContext context = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        TimetableDataRow? row = await context.TimetableData.AsNoTracking()
            .FirstOrDefaultAsync(t => t.SchoolYear == schoolYear && t.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);
        if (row is null || string.IsNullOrWhiteSpace(row.DataJson))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(row.DataJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
