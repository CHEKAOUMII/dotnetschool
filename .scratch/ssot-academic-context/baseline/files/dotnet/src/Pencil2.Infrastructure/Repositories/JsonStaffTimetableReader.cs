// Staff-section rebuild plan §4.2/§4.1: real IStaffTimetableReader over the interim
// timetable_data store (one JSON copy per school year and cycle, D-Q3). The JSON shape is the
// Electron timetable document: { timetables: { "<teacherKey>": { "<Arabic day name>":
// { morning: { H1..H8/h1..h8: lesson }, afternoon: {...} } } }, teacherMetaByKey: {...} }.
// Teacher resolution ports ttResolveTeacherKeys (id → exact → normalized → partial);
// lessons keep the raw section (group suffix removed later by SectionNameNormalizer).
// Absent or unparsable data means "no timetable" — the legacy fallback, never a throw.
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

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
            return document.RootElement.TryGetProperty("timetables", out JsonElement timetables)
                && timetables.ValueKind == JsonValueKind.Object
                && timetables.EnumerateObject().Any();
        }
    }

    public async Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
        int? teacherId, string teacherName, string schoolYear, string cycleCode,
        CancellationToken ct = default)
    {
        JsonDocument? document = await LoadAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        if (document is null)
        {
            return [];
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (!root.TryGetProperty("timetables", out JsonElement timetables)
                || timetables.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            List<string> keys = ResolveTeacherKeys(timetables, root, teacherId, teacherName);
            if (keys.Count == 0)
            {
                return [];
            }

            List<StaffLesson> lessons = [];
            foreach (string key in keys)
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
            context.CycleCode);
    }

    private readonly record struct StaffLessonReadContext(
        DayOfWeek Day,
        DayPeriod Period,
        string TeacherKey,
        string CycleCode);

    /// <summary>Legacy ttResolveTeacherKeys: 1) id 2) exact 3) normalized 4) partial.</summary>
    private static List<string> ResolveTeacherKeys(
        JsonElement timetables, JsonElement root, int? teacherId, string teacherName)
    {
        string target = (teacherName ?? string.Empty).Trim();
        if (teacherId is not > 0 && target.Length == 0)
        {
            return [];
        }

        List<string> allKeys = [.. timetables.EnumerateObject().Select(p => p.Name)];
        Dictionary<string, (int? Id, string[] Names)> meta = TeacherMeta(root, allKeys);

        if (teacherId is > 0)
        {
            List<string> byId = [.. allKeys.Where(k => meta.GetValueOrDefault(k).Id == teacherId)];
            if (byId.Count > 0)
            {
                return byId;
            }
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
            return exact;
        }

        string normalizedTarget = Normalize(target);
        List<string> normalized = [.. allKeys.Where(k =>
            Fields(k).Any(v => Normalize(v ?? string.Empty) == normalizedTarget))];
        if (normalized.Count > 0)
        {
            return normalized;
        }

        return [.. allKeys.Where(k =>
            Fields(k).Any(v =>
            {
                string n = Normalize(v ?? string.Empty);
                return n.Length > 0 && (n.Contains(normalizedTarget, StringComparison.Ordinal)
                    || normalizedTarget.Contains(n, StringComparison.Ordinal));
            }))];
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

                int? id = entry.TryGetProperty("teacherId", out JsonElement idElement)
                    && idElement.TryGetInt32(out int parsed) ? parsed : null;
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
