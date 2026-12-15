using System.Globalization;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Timetable;

/// <summary>
/// Queries saved timetable data from <see cref="ITimetableDataStore"/> for downstream consumers
/// (e.g. Daily Absences) so they read saved schedules and do not observe uncommitted UI drafts.
/// </summary>
public sealed class JsonTimetableQuery(
    ITimetableDataStore dataStore,
    ISchoolYearProvider schoolYearProvider,
    ICycleProvider cycleProvider) : ITimetableQuery
{
    private readonly ITimetableDataStore _dataStore = dataStore ?? throw new ArgumentNullException(nameof(dataStore));
    private readonly ISchoolYearProvider _schoolYearProvider = schoolYearProvider ?? throw new ArgumentNullException(nameof(schoolYearProvider));
    private readonly ICycleProvider _cycleProvider = cycleProvider ?? throw new ArgumentNullException(nameof(cycleProvider));

    public async Task<IReadOnlyList<LessonCell>> GetLessonsAsync(
        TimetableViewKind view, string key, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return [];
        }

        string? year = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(year))
        {
            return [];
        }

        List<TimetableDataRow> rows = await LoadRowsAsync(view, year, ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return [];
        }

        string trimmedKey = key.Trim();
        string normalizedRoomKey = RoomIdentity.NormalizeRoomKey(trimmedKey);
        List<LessonCell> results = [];
        HashSet<int> matchedTeacherIds = [];

        foreach (TimetableDataRow row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.DataJson)
                || !TimetableDocumentCodec.TryDecode(row.DataJson, out TimetableDocument? doc, out _)
                || doc is null)
            {
                continue;
            }

            AppendDocumentLessons(doc, view, trimmedKey, normalizedRoomKey, results, matchedTeacherIds);
        }

        return view == TimetableViewKind.Teacher && matchedTeacherIds.Count > 1 ? [] : results;
    }

    private async Task<List<TimetableDataRow>> LoadRowsAsync(TimetableViewKind view, string year, CancellationToken ct)
    {
        List<TimetableDataRow> rows = [];
        string? cycle = await _cycleProvider.GetActiveAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(cycle))
        {
            TimetableDataRow? singleRow = await _dataStore.GetAsync(year, cycle, ct).ConfigureAwait(false);
            if (singleRow is not null && !string.IsNullOrWhiteSpace(singleRow.DataJson))
            {
                rows.Add(singleRow);
            }
        }

        if (view != TimetableViewKind.Class)
        {
            foreach (TimetableDataRow r in await _dataStore.ListByYearAsync(year, ct).ConfigureAwait(false))
            {
                if (!string.IsNullOrWhiteSpace(r.DataJson)
                    && rows.All(existing => !string.Equals(existing.CycleCode, r.CycleCode, StringComparison.OrdinalIgnoreCase)))
                {
                    rows.Add(r);
                }
            }
        }

        return rows;
    }

    private static void AppendDocumentLessons(
        TimetableDocument doc,
        TimetableViewKind view,
        string trimmedKey,
        string normalizedRoomKey,
        List<LessonCell> results,
        HashSet<int> matchedTeacherIds)
    {
        foreach (TimetableActivity activity in doc.Activities)
        {
            TeacherIdentity? teacher = view == TimetableViewKind.Teacher
                ? activity.Teacher ?? doc.ResolveTeacher(activity.TeacherKey)
                : null;

            bool isMatch = view switch
            {
                TimetableViewKind.Teacher => MatchesTeacher(activity.TeacherKey, teacher, trimmedKey),
                TimetableViewKind.Class => MatchesClass(activity, trimmedKey),
                TimetableViewKind.Room => !activity.Room.IsEmpty && (
                    string.Equals(activity.Room.NormalizedKey, normalizedRoomKey, StringComparison.Ordinal)
                    || string.Equals(activity.Room.OriginalLabel, trimmedKey, StringComparison.OrdinalIgnoreCase)),
                _ => false,
            };

            if (!isMatch)
            {
                continue;
            }

            if (view == TimetableViewKind.Teacher && teacher?.TeacherId is > 0 and var teacherId)
            {
                matchedTeacherIds.Add(teacherId);
            }

            int dayIndex = TimetableDays.DayIndex(activity.Span.Day);
            if (dayIndex is < 0 or > 5)
            {
                continue;
            }

            teacher ??= activity.Teacher ?? doc.ResolveTeacher(activity.TeacherKey);
            string teacherDisplayName = teacher?.GetSafeDisplayName() ?? activity.TeacherKey;
            string? roomLabel = activity.Room.IsEmpty ? null : activity.Room.OriginalLabel;
            IReadOnlyList<string>? jointSections = activity.StudentGroups.Count > 1
                ? [.. activity.StudentGroups.Select(g => g.FormattedLabel)]
                : null;

            IReadOnlyList<StudentGroupReference> groupsToEmit = view == TimetableViewKind.Class
                ? [.. activity.StudentGroups.Where(g => MatchesGroup(g, trimmedKey))]
                : activity.StudentGroups;

            for (int i = 0; i < activity.Span.Duration; i++)
            {
                int order = activity.Span.StartPeriodIndex + i;
                string slotKey = $"H{order}";
                if (groupsToEmit.Count > 0)
                {
                    foreach (StudentGroupReference group in groupsToEmit)
                    {
                        results.Add(CreateCell(activity, dayIndex, order, slotKey, teacherDisplayName, roomLabel, jointSections,
                            group.FormattedLabel, group.ClassName, group.Subgroup, group.OriginalLabel));
                    }
                }
                else
                {
                    results.Add(CreateCell(activity, dayIndex, order, slotKey, teacherDisplayName, roomLabel, jointSections,
                        activity.StudentsLabel, activity.StudentsLabel, null, activity.StudentsLabel));
                }
            }
        }
    }

    private static LessonCell CreateCell(
        TimetableActivity activity, int dayIndex, int order, string slotKey,
        string teacherDisplayName, string? roomLabel, IReadOnlyList<string>? jointSections,
        string section, string canonicalClassName, string? subgroup, string originalSourceSection) =>
        new(dayIndex, activity.Span.Period, slotKey, order, section, activity.Subject.SubjectName,
            teacherDisplayName, roomLabel, canonicalClassName, subgroup, originalSourceSection, jointSections, activity.Id);

    private static bool MatchesTeacher(string teacherKey, TeacherIdentity? teacher, string key) =>
        EqualsIgnoreCase(teacherKey, key)
        || (teacher is not null && (
            EqualsIgnoreCase(teacher.TeacherKey, key)
            || EqualsIgnoreCase(teacher.DisplayName, key)
            || EqualsIgnoreCase(teacher.TeacherName, key)
            || EqualsIgnoreCase(teacher.SourceName, key)
            || EqualsIgnoreCase(teacher.SourceDisplayName, key)
            || (teacher.TeacherId.HasValue && string.Equals(teacher.TeacherId.Value.ToString(CultureInfo.InvariantCulture), key, StringComparison.Ordinal))));

    private static bool MatchesClass(TimetableActivity activity, string key) =>
        activity.Classes.Any(c => EqualsIgnoreCase(c, key))
        || activity.StudentGroups.Any(g => MatchesGroup(g, key))
        || EqualsIgnoreCase(activity.StudentsLabel, key);

    private static bool MatchesGroup(StudentGroupReference group, string key) =>
        EqualsIgnoreCase(group.ClassName, key)
        || EqualsIgnoreCase(group.FormattedLabel, key)
        || EqualsIgnoreCase(group.OriginalLabel, key);

    private static bool EqualsIgnoreCase(string? left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
