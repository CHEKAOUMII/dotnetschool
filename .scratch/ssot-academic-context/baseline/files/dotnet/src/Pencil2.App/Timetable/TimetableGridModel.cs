using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

/// <summary>
/// Display details for a single lesson block within a timetable grid cell.
/// </summary>
public sealed class TimetableLessonBlock : ObservableObject
{
    public string ActivityId { get; init; } = string.Empty;
    public string SubjectName { get; init; } = string.Empty;
    public string SubjectCode { get; init; } = string.Empty;
    public string TeacherName { get; init; } = string.Empty;
    public string TeacherKey { get; init; } = string.Empty;
    public string ClassLabel { get; init; } = string.Empty;
    public string? GroupLabel { get; init; }
    public string? RoomLabel { get; init; }
    public int Duration { get; init; } = 1;
    public string DurationText { get; init; } = "1 س";
    public string FullTooltip { get; init; } = string.Empty;
    public bool IsSubgroup { get; init; }
    public bool HasConflict { get; init; }
}

/// <summary>
/// A positioned cell in the weekly timetable grid (placed via GridRow, GridColumn, RowSpan).
/// Supports single lesson, merged consecutive spans (RowSpan > 1), split subgroup cells,
/// and stacked conflict entries.
/// </summary>
public sealed class TimetableGridCell : ObservableObject
{
    public int DayIndex { get; init; }
    public string DayName { get; init; } = string.Empty;
    public DayPeriod Period { get; init; }
    public int StartPeriodIndex { get; init; }
    public int Duration { get; init; } = 1;

    /// <summary>
    /// Calculated row index in the WeeklyTimetableGrid (Morning H1..H4 -> Rows 1..4; Afternoon H1..H4 -> Rows 6..9).
    /// </summary>
    public int GridRow => Period == DayPeriod.Morning ? StartPeriodIndex : 5 + StartPeriodIndex;

    /// <summary>
    /// Calculated column index in the WeeklyTimetableGrid (Col 0 = Time, Col 1..6 = Days Monday..Saturday).
    /// </summary>
    public int GridColumn => 1 + DayIndex;

    /// <summary>
    /// Row span for merged consecutive periods.
    /// </summary>
    public int RowSpan => Duration;

    /// <summary>
    /// True when two or more parallel subgroup lessons (e.g. G1 and G2) run simultaneously.
    /// </summary>
    public bool IsSplitGroup { get; init; }

    /// <summary>
    /// True when two or more conflicting lessons share this cell.
    /// </summary>
    public bool HasConflict { get; init; }

    /// <summary>
    /// Badge text for conflict or special status.
    /// </summary>
    public string? ConflictBadgeText { get; init; }

    public IReadOnlyList<TimetableLessonBlock> Lessons { get; init; } = [];

    public TimetableLessonBlock? PrimaryLesson => Lessons.Count > 0 ? Lessons[0] : null;
    public TimetableLessonBlock? SecondaryLesson => Lessons.Count > 1 ? Lessons[1] : null;
    public bool HasSecondaryLesson => Lessons.Count > 1;
}

/// <summary>
/// Presentation model for the weekly timetable grid containing all positioned cells.
/// </summary>
public sealed class TimetableGridModel : ObservableObject
{
    public ObservableCollection<TimetableGridCell> Cells { get; } = new();

    public static TimetableGridModel Empty => new();

    public static TimetableGridModel FromTeacher(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document)
    {
        var model = new TimetableGridModel();
        var grouped = GroupByDayAndPeriod(activities);

        foreach (var (key, list) in grouped)
        {
            var clusters = ClusterOverlapping(list);
            foreach (var cluster in clusters)
            {
                int dayIndex = key.DayIndex;
                DayPeriod period = key.Period;
                int start = cluster.Min(a => a.Span.StartPeriodIndex);
                int end = cluster.Max(a => a.Span.EndPeriodIndex);
                int duration = Math.Clamp(end - start + 1, 1, 4);
                bool hasConflict = cluster.Count > 1;

                var blocks = cluster.Select(a => ToLessonBlock(a, document, hasConflict)).ToList();

                model.Cells.Add(new TimetableGridCell
                {
                    DayIndex = dayIndex,
                    DayName = TimetableDays.FromDayOfWeek(DayOfWeekFromIndex(dayIndex)),
                    Period = period,
                    StartPeriodIndex = start,
                    Duration = duration,
                    HasConflict = hasConflict,
                    ConflictBadgeText = hasConflict ? "تعارض: حجز مضاعف" : null,
                    IsSplitGroup = false,
                    Lessons = blocks,
                });
            }
        }

        return model;
    }

    public static TimetableGridModel FromClass(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document)
    {
        var model = new TimetableGridModel();
        var grouped = GroupByDayAndPeriod(activities);

        foreach (var (key, list) in grouped)
        {
            var clusters = ClusterOverlapping(list);
            foreach (var cluster in clusters)
            {
                int dayIndex = key.DayIndex;
                DayPeriod period = key.Period;
                int start = cluster.Min(a => a.Span.StartPeriodIndex);
                int end = cluster.Max(a => a.Span.EndPeriodIndex);
                int duration = Math.Clamp(end - start + 1, 1, 4);

                bool isSplit = false;
                bool hasConflict = false;

                if (cluster.Count > 1)
                {
                    // Check if all distinct pairs have disjoint student groups
                    bool allDisjoint = true;
                    for (int i = 0; i < cluster.Count && allDisjoint; i++)
                    {
                        for (int j = i + 1; j < cluster.Count && allDisjoint; j++)
                        {
                            if (cluster[i].OverlapsStudentGroups(cluster[j]))
                            {
                                allDisjoint = false;
                            }
                        }
                    }

                    if (allDisjoint)
                    {
                        isSplit = true;
                    }
                    else
                    {
                        hasConflict = true;
                    }
                }

                var blocks = cluster.Select(a => ToLessonBlock(a, document, hasConflict)).ToList();

                model.Cells.Add(new TimetableGridCell
                {
                    DayIndex = dayIndex,
                    DayName = TimetableDays.FromDayOfWeek(DayOfWeekFromIndex(dayIndex)),
                    Period = period,
                    StartPeriodIndex = start,
                    Duration = duration,
                    IsSplitGroup = isSplit,
                    HasConflict = hasConflict,
                    ConflictBadgeText = hasConflict ? "تعارض: تداخل في حصص القسم" : null,
                    Lessons = blocks,
                });
            }
        }

        return model;
    }

    public static TimetableGridModel FromRoom(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document)
    {
        var model = new TimetableGridModel();
        var grouped = GroupByDayAndPeriod(activities);

        foreach (var (key, list) in grouped)
        {
            var clusters = ClusterOverlapping(list);
            foreach (var cluster in clusters)
            {
                int dayIndex = key.DayIndex;
                DayPeriod period = key.Period;
                int start = cluster.Min(a => a.Span.StartPeriodIndex);
                int end = cluster.Max(a => a.Span.EndPeriodIndex);
                int duration = Math.Clamp(end - start + 1, 1, 4);
                bool hasConflict = cluster.Count > 1;

                var blocks = cluster.Select(a => ToLessonBlock(a, document, hasConflict)).ToList();

                model.Cells.Add(new TimetableGridCell
                {
                    DayIndex = dayIndex,
                    DayName = TimetableDays.FromDayOfWeek(DayOfWeekFromIndex(dayIndex)),
                    Period = period,
                    StartPeriodIndex = start,
                    Duration = duration,
                    HasConflict = hasConflict,
                    ConflictBadgeText = hasConflict ? "تعارض: حجز مضاعف بالقاعة" : null,
                    IsSplitGroup = false,
                    Lessons = blocks,
                });
            }
        }

        return model;
    }

    public static (int UniqueOccupiedPeriods, int TotalBookings, double UtilizationPercentage) CalculateRoomUtilization(
        IEnumerable<TimetableActivity> activities)
    {
        var occupiedSlots = new HashSet<(int DayIndex, DayPeriod Period, int SlotIndex)>();
        int totalBookings = 0;

        foreach (var activity in activities)
        {
            int dayIndex = TimetableDays.DayIndex(activity.Span.Day);
            if (dayIndex < 0 || dayIndex > 5)
            {
                continue;
            }

            totalBookings++;
            for (int i = 0; i < activity.Span.Duration; i++)
            {
                int slotIndex = activity.Span.StartPeriodIndex + i;
                if (slotIndex >= 1 && slotIndex <= 4)
                {
                    occupiedSlots.Add((dayIndex, activity.Span.Period, slotIndex));
                }
            }
        }

        int uniqueOccupied = occupiedSlots.Count;
        double percentage = Math.Min(100.0, (uniqueOccupied / 48.0) * 100.0);
        return (uniqueOccupied, totalBookings, percentage);
    }

    public static (int UniqueOccupiedPeriods, int TotalLessons, int TeacherCount, int SubjectCount) CalculateStudentStats(
        IEnumerable<TimetableActivity> activities)
    {
        var list = activities.ToList();
        var occupiedSlots = new HashSet<(int DayIndex, DayPeriod Period, int SlotIndex)>();

        foreach (var activity in list)
        {
            int dayIndex = TimetableDays.DayIndex(activity.Span.Day);
            if (dayIndex < 0 || dayIndex > 5)
            {
                continue;
            }

            for (int i = 0; i < activity.Span.Duration; i++)
            {
                int slotIndex = activity.Span.StartPeriodIndex + i;
                if (slotIndex >= 1 && slotIndex <= 4)
                {
                    occupiedSlots.Add((dayIndex, activity.Span.Period, slotIndex));
                }
            }
        }

        int uniqueOccupied = occupiedSlots.Count;
        int totalLessons = list.Count;
        int teacherCount = list.Select(a => a.TeacherKey).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        int subjectCount = list.Select(a => a.Subject.SubjectCode).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        return (uniqueOccupied, totalLessons, teacherCount, subjectCount);
    }

    private static TimetableLessonBlock ToLessonBlock(
        TimetableActivity activity,
        TimetableDocument document,
        bool hasConflict)
    {
        string subjectName = !string.IsNullOrWhiteSpace(activity.Subject.SubjectName) ? activity.Subject.SubjectName : (activity.Subject.SubjectCode ?? string.Empty);

        string teacherName = activity.Teacher?.GetSafeDisplayName()
            ?? document.ResolveTeacher(activity.TeacherKey).GetSafeDisplayName();

        string classLabel = activity.Classes.Count > 0
            ? string.Join(", ", activity.Classes)
            : activity.StudentsLabel;

        var subGroups = activity.StudentGroups.Where(g => !g.IsWholeClass).ToList();
        string? groupLabel = subGroups.Count > 0
            ? string.Join(", ", subGroups.Select(g => g.Subgroup))
            : null;

        string? roomLabel = !activity.Room.IsEmpty ? activity.Room.OriginalLabel : null;
        int duration = activity.Span.Duration;
        string durationText = duration > 1 ? $"{duration} س" : "1 س";
        string periodText = activity.Span.Period == DayPeriod.Morning ? "الصباح" : "المساء";

        string tooltip = $"المادة: {subjectName}\n" +
                         $"الأستاذ: {teacherName}\n" +
                         $"القسم: {classLabel}{(groupLabel != null ? $" ({groupLabel})" : "")}\n" +
                         $"القاعة: {(roomLabel ?? "غير محددة")}\n" +
                         $"التوقيت: {activity.Span.Day} ({periodText} {activity.Span.StartSlot}) — المدة: {durationText}";

        if (hasConflict)
        {
            tooltip += "\n⚠️ تنبيه: توجد حصة أخرى متداخلة في نفس التوقيت!";
        }

        return new TimetableLessonBlock
        {
            ActivityId = activity.Id,
            SubjectName = subjectName,
            SubjectCode = activity.Subject.SubjectCode ?? string.Empty,
            TeacherName = teacherName,
            TeacherKey = activity.TeacherKey,
            ClassLabel = classLabel,
            GroupLabel = groupLabel,
            RoomLabel = roomLabel,
            Duration = duration,
            DurationText = durationText,
            FullTooltip = tooltip,
            IsSubgroup = subGroups.Count > 0,
            HasConflict = hasConflict,
        };
    }

    private static Dictionary<(int DayIndex, DayPeriod Period), List<TimetableActivity>> GroupByDayAndPeriod(
        IEnumerable<TimetableActivity> activities)
    {
        var dict = new Dictionary<(int DayIndex, DayPeriod Period), List<TimetableActivity>>();

        foreach (var activity in activities)
        {
            int dayIndex = TimetableDays.DayIndex(activity.Span.Day);
            if (dayIndex < 0 || dayIndex > 5)
            {
                continue;
            }

            var key = (dayIndex, activity.Span.Period);
            if (!dict.TryGetValue(key, out var list))
            {
                list = [];
                dict[key] = list;
            }
            list.Add(activity);
        }

        return dict;
    }

    private static List<List<TimetableActivity>> ClusterOverlapping(List<TimetableActivity> list)
    {
        var sorted = list.OrderBy(a => a.Span.StartPeriodIndex).ToList();
        var clusters = new List<List<TimetableActivity>>();

        foreach (var activity in sorted)
        {
            // Find existing cluster that overlaps with this activity
            var matchedCluster = clusters.FirstOrDefault(c =>
                c.Any(existing => existing.Span.StartPeriodIndex <= activity.Span.EndPeriodIndex
                               && activity.Span.StartPeriodIndex <= existing.Span.EndPeriodIndex));

            if (matchedCluster is not null)
            {
                matchedCluster.Add(activity);
            }
            else
            {
                clusters.Add([activity]);
            }
        }

        return clusters;
    }

    private static DayOfWeek DayOfWeekFromIndex(int dayIndex) =>
        dayIndex switch
        {
            0 => DayOfWeek.Monday,
            1 => DayOfWeek.Tuesday,
            2 => DayOfWeek.Wednesday,
            3 => DayOfWeek.Thursday,
            4 => DayOfWeek.Friday,
            5 => DayOfWeek.Saturday,
            _ => DayOfWeek.Monday,
        };
}
