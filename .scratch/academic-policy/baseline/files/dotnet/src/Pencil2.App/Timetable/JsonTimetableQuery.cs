using Pencil2.App.Common.Session;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Timetable;

/// <summary>
/// Queries saved timetable data from <see cref="ITimetableDataStore"/> for downstream consumers
/// (e.g. Daily Absences) so they read saved schedules and do not observe uncommitted UI drafts.
/// </summary>
public sealed class JsonTimetableQuery : ITimetableQuery
{
    private readonly ITimetableDataStore _dataStore;
    private readonly ISchoolYearProvider _schoolYearProvider;
    private readonly ICycleProvider _cycleProvider;

    public JsonTimetableQuery(
        ITimetableDataStore dataStore,
        ISchoolYearProvider schoolYearProvider,
        ICycleProvider cycleProvider)
    {
        _dataStore = dataStore ?? throw new ArgumentNullException(nameof(dataStore));
        _schoolYearProvider = schoolYearProvider ?? throw new ArgumentNullException(nameof(schoolYearProvider));
        _cycleProvider = cycleProvider ?? throw new ArgumentNullException(nameof(cycleProvider));
    }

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

        string? cycle = await _cycleProvider.GetActiveAsync(ct).ConfigureAwait(false);
        List<TimetableDataRow> rows = [];

        if (!string.IsNullOrWhiteSpace(cycle))
        {
            var singleRow = await _dataStore.GetAsync(year, cycle, ct).ConfigureAwait(false);
            if (singleRow is not null && !string.IsNullOrWhiteSpace(singleRow.DataJson))
            {
                rows.Add(singleRow);
            }
        }

        if (view != TimetableViewKind.Class)
        {
            var allRows = await _dataStore.ListByYearAsync(year, ct).ConfigureAwait(false);
            foreach (var r in allRows)
            {
                if (rows.All(existing => !string.Equals(existing.CycleCode, r.CycleCode, StringComparison.OrdinalIgnoreCase))
                    && !string.IsNullOrWhiteSpace(r.DataJson))
                {
                    rows.Add(r);
                }
            }
        }

        if (rows.Count == 0)
        {
            return [];
        }

        string trimmedKey = key.Trim();
        string normalizedRoomKey = RoomIdentity.NormalizeRoomKey(trimmedKey);
        List<LessonCell> results = [];

        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.DataJson)
                || !TimetableDocumentCodec.TryDecode(row.DataJson, out var doc, out _)
                || doc is null)
            {
                continue;
            }

            IEnumerable<TimetableActivity> matched = view switch
            {
                TimetableViewKind.Teacher => doc.Activities.Where(a =>
                    string.Equals(a.TeacherKey, trimmedKey, StringComparison.OrdinalIgnoreCase)
                    || (a.Teacher is not null && (
                        string.Equals(a.Teacher.TeacherKey, trimmedKey, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(a.Teacher.DisplayName, trimmedKey, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(a.Teacher.TeacherName, trimmedKey, StringComparison.OrdinalIgnoreCase)))),

                TimetableViewKind.Class => doc.Activities.Where(a =>
                    a.Classes.Any(c => string.Equals(c, trimmedKey, StringComparison.OrdinalIgnoreCase))
                    || a.StudentGroups.Any(g => string.Equals(g.ClassName, trimmedKey, StringComparison.OrdinalIgnoreCase)
                                             || string.Equals(g.OriginalLabel, trimmedKey, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(a.StudentsLabel, trimmedKey, StringComparison.OrdinalIgnoreCase)),

                TimetableViewKind.Room => doc.Activities.Where(a =>
                    !a.Room.IsEmpty && (
                        string.Equals(a.Room.NormalizedKey, normalizedRoomKey, StringComparison.Ordinal)
                        || string.Equals(a.Room.OriginalLabel, trimmedKey, StringComparison.OrdinalIgnoreCase))),

                _ => []
            };

            foreach (var activity in matched)
            {
                int dayIndex = TimetableDays.DayIndex(activity.Span.Day);
                if (dayIndex < 0 || dayIndex > 5)
                {
                    continue;
                }

                for (int i = 0; i < activity.Span.Duration; i++)
                {
                    int order = activity.Span.StartPeriodIndex + i;
                    string slotKey = $"H{order}";
                    results.Add(new LessonCell(
                        DayIndex: dayIndex,
                        Period: activity.Span.Period,
                        SlotKey: slotKey,
                        SlotOrder: order,
                        Section: activity.StudentsLabel,
                        Subject: activity.Subject.SubjectName,
                        TeacherKey: activity.Teacher?.GetSafeDisplayName() ?? activity.TeacherKey,
                        Room: activity.Room.IsEmpty ? null : activity.Room.OriginalLabel));
                }
            }
        }

        return results;
    }
}
