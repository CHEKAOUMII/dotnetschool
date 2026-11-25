using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

public sealed class TimetableGridModel
{
    public List<TimetableGridCell> Cells { get; } = [];
    public List<TimetableLegendItem> LegendItems { get; } = [];

    public static TimetableGridModel Empty => new();

    public static int PeriodToGridColumn(DayPeriod period, int startPeriodIndex)
    {
        if (period == DayPeriod.Morning)
        {
            return Math.Clamp(startPeriodIndex, 1, 4);
        }
        else
        {
            return Math.Clamp(startPeriodIndex + 5, 6, 9);
        }
    }

    public static TimetableGridModel FromTeacher(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document,
        TimetableValidationResult? validationResult = null)
    {
        var model = new TimetableGridModel();
        if (activities.Count == 0)
        {
            return model;
        }

        var conflictActivityIds = validationResult is not null
            ? new HashSet<string>(
                validationResult.Violations
                    .Where(v => v.Kind == TimetableViolationKind.TeacherOverlap ||
                                v.Kind == TimetableViolationKind.StudentGroupOverlap ||
                                v.Kind == TimetableViolationKind.RoomOverlap)
                    .SelectMany(v => new[] { v.ActivityId, v.ConflictingActivityId }).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!),
                StringComparer.OrdinalIgnoreCase)
            : [];

        var noticeActivityIds = validationResult is not null
            ? new HashSet<string>(
                validationResult.Violations
                    .Where(v => v.Kind == TimetableViolationKind.UnresolvedIdentity ||
                                v.Kind == TimetableViolationKind.MissingRequiredValue)
                    .SelectMany(v => new[] { v.ActivityId, v.ConflictingActivityId }).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!),
                StringComparer.OrdinalIgnoreCase)
            : [];

        var grouped = GroupByDayAndPeriod(activities);
        var distinctClasses = activities
            .Select(a => a.Classes.Count > 0 ? a.Classes[0] : a.StudentsLabel)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var classColorMap = new Dictionary<string, TimetableColorPair>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < distinctClasses.Count; i++)
        {
            classColorMap[distinctClasses[i]] = TimetableCategoryPalette.GetDistinctPaletteColor(i);
        }

        for (int dayIndex = 0; dayIndex < 6; dayIndex++)
        {
            int gridRow = dayIndex + 1;
            string dayName = TimetableDays.StandardDays[dayIndex];

            foreach (var period in new[] { DayPeriod.Morning, DayPeriod.Afternoon })
            {
                if (!grouped.TryGetValue((dayIndex, period), out var acts) || acts.Count == 0)
                {
                    continue;
                }

                var tracks = AssignActivitiesToTracks(acts);
                int trackCount = tracks.Count;

                for (int t = 0; t < tracks.Count; t++)
                {
                    var track = tracks[t];
                    foreach (var act in track)
                    {
                        string classKey = act.Classes.Count > 0 ? act.Classes[0] : act.StudentsLabel;
                        var colors = !string.IsNullOrWhiteSpace(classKey) && classColorMap.TryGetValue(classKey, out var mappedColor)
                            ? mappedColor
                            : TimetableCategoryPalette.GetClassColor(classKey);
                        bool hasConflict = conflictActivityIds.Contains(act.Id);
                        bool hasNotice = noticeActivityIds.Contains(act.Id) ||
                                         (!string.IsNullOrWhiteSpace(act.TeacherKey) &&
                                          act.TeacherKey.StartsWith("placeholder_", StringComparison.OrdinalIgnoreCase));
                        var lessonBlock = ToLessonBlock(act, document, hasConflict, hasNotice, colors);

                        int gridCol = PeriodToGridColumn(act.Span.Period, act.Span.StartPeriodIndex);
                        int colSpan = Math.Min(act.Span.Duration, 4 - act.Span.StartPeriodIndex + 1);
                        if (colSpan < 1)
                        {
                            colSpan = 1;
                        }

                        VerticalAlignment vAlign = trackCount > 1 ? VerticalAlignment.Top : VerticalAlignment.Stretch;
                        double? cellHeight = trackCount > 1 ? 56 : null;
                        Thickness cellMargin = trackCount > 1 ? new Thickness(3, t * 62 + 3, 3, 3) : new Thickness(3);

                        string a11y = $"{lessonBlock.SubjectName}، {lessonBlock.ClassLabel}، {lessonBlock.RoomLabel ?? "بدون قاعة"}، {lessonBlock.DurationText}";

                        var cell = new TimetableGridCell
                        {
                            DayName = dayName,
                            Period = act.Span.Period,
                            StartSlot = act.Span.StartSlot,
                            GridRow = gridRow,
                            GridColumn = gridCol,
                            ColumnSpan = colSpan,
                            CellVerticalAlignment = vAlign,
                            CellHeight = cellHeight,
                            CellMargin = cellMargin,
                            BackgroundResourceKey = colors.BackgroundKey,
                            BorderResourceKey = colors.BorderKey,
                            TextResourceKey = colors.TextKey,
                            AccessibleName = a11y,
                            DurationBadgeText = lessonBlock.Duration > 1 ? lessonBlock.DurationText : null,
                            HasConflict = hasConflict,
                            ConflictBadgeText = hasConflict ? "تعارض" : null,
                            HasNotice = hasNotice,
                            NoticeBadgeText = hasNotice ? "ملاحظة" : null,
                            HeaderPrimaryText = lessonBlock.ClassLabel,
                            BodyText = lessonBlock.SubjectName,
                            HeaderSecondaryText = lessonBlock.RoomLabel ?? "—",
                            GroupBadgeText = lessonBlock.GroupLabel,
                            IsSplitGroup = false,
                            Lessons = [lessonBlock],
                        };

                        model.Cells.Add(cell);
                    }
                }
            }
        }

        foreach (string cls in distinctClasses)
        {
            model.LegendItems.Add(new TimetableLegendItem(cls, classColorMap[cls]));
        }

        return model;
    }

    public static TimetableGridModel FromClass(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document,
        TimetableValidationResult? validationResult = null)
    {
        var model = new TimetableGridModel();
        if (activities.Count == 0)
        {
            return model;
        }

        var conflictActivityIds = validationResult is not null
            ? new HashSet<string>(
                validationResult.Violations
                    .Where(v => v.Kind == TimetableViolationKind.TeacherOverlap ||
                                v.Kind == TimetableViolationKind.StudentGroupOverlap ||
                                v.Kind == TimetableViolationKind.RoomOverlap)
                    .SelectMany(v => new[] { v.ActivityId, v.ConflictingActivityId }).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!),
                StringComparer.OrdinalIgnoreCase)
            : [];

        var noticeActivityIds = validationResult is not null
            ? new HashSet<string>(
                validationResult.Violations
                    .Where(v => v.Kind == TimetableViolationKind.UnresolvedIdentity ||
                                v.Kind == TimetableViolationKind.MissingRequiredValue)
                    .SelectMany(v => new[] { v.ActivityId, v.ConflictingActivityId }).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!),
                StringComparer.OrdinalIgnoreCase)
            : [];

        var grouped = GroupByDayAndPeriod(activities);
        var distinctSubjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int dayIndex = 0; dayIndex < 6; dayIndex++)
        {
            int gridRow = dayIndex + 1;
            string dayName = TimetableDays.StandardDays[dayIndex];

            foreach (var period in new[] { DayPeriod.Morning, DayPeriod.Afternoon })
            {
                if (!grouped.TryGetValue((dayIndex, period), out var acts) || acts.Count == 0)
                {
                    continue;
                }

                var items = BuildClassGridItems(acts);
                var tracks = AssignItemsToTracks(items);
                int trackCount = tracks.Count;

                for (int t = 0; t < tracks.Count; t++)
                {
                    var track = tracks[t];
                    foreach (var item in track)
                    {
                        VerticalAlignment vAlign = trackCount > 1 ? VerticalAlignment.Top : VerticalAlignment.Stretch;
                        double? cellHeight = trackCount > 1 ? 56 : null;
                        Thickness cellMargin = trackCount > 1 ? new Thickness(3, t * 62 + 3, 3, 3) : new Thickness(3);

                        int gridCol = PeriodToGridColumn(item.Span.Period, item.Span.StartPeriodIndex);
                        int colSpan = Math.Min(item.Span.Duration, 4 - item.Span.StartPeriodIndex + 1);
                        if (colSpan < 1)
                        {
                            colSpan = 1;
                        }

                        if (item.IsSplitGroup)
                        {
                            var lessonBlocks = new List<TimetableLessonBlock>();
                            bool clusterHasConflict = false;
                            bool clusterHasNotice = false;

                            foreach (var act in item.Activities)
                            {
                                string subjectKey = !string.IsNullOrWhiteSpace(act.Subject.SubjectCode)
                                    ? act.Subject.SubjectCode
                                    : act.Subject.SubjectName;
                                if (!string.IsNullOrWhiteSpace(subjectKey))
                                {
                                    distinctSubjects.Add(subjectKey);
                                }

                                var colors = TimetableCategoryPalette.GetSubjectColor(subjectKey);
                                bool hasConflict = conflictActivityIds.Contains(act.Id);
                                bool hasNotice = noticeActivityIds.Contains(act.Id) ||
                                                 (!string.IsNullOrWhiteSpace(act.TeacherKey) &&
                                                  act.TeacherKey.StartsWith("placeholder_", StringComparison.OrdinalIgnoreCase));
                                if (hasConflict)
                                {
                                    clusterHasConflict = true;
                                }
                                if (hasNotice)
                                {
                                    clusterHasNotice = true;
                                }

                                lessonBlocks.Add(ToLessonBlock(act, document, hasConflict, hasNotice, colors));
                            }

                            var firstAct = item.Activities[0];
                            string a11y = $"أفواج متوازية: {string.Join(" / ", lessonBlocks.Select(l => $"{l.GroupLabel}: {l.SubjectName}"))}";

                            var cell = new TimetableGridCell
                            {
                                DayName = dayName,
                                Period = firstAct.Span.Period,
                                StartSlot = firstAct.Span.StartSlot,
                                GridRow = gridRow,
                                GridColumn = gridCol,
                                ColumnSpan = colSpan,
                                CellVerticalAlignment = vAlign,
                                CellHeight = cellHeight,
                                CellMargin = cellMargin,
                                BackgroundResourceKey = TimetableCategoryPalette.NeutralBackgroundKey,
                                BorderResourceKey = TimetableCategoryPalette.NeutralBorderKey,
                                TextResourceKey = TimetableCategoryPalette.NeutralTextKey,
                                AccessibleName = a11y,
                                DurationBadgeText = firstAct.Span.Duration > 1 ? $"{firstAct.Span.Duration} س" : null,
                                HasConflict = clusterHasConflict,
                                ConflictBadgeText = clusterHasConflict ? "تعارض" : null,
                                HasNotice = clusterHasNotice,
                                NoticeBadgeText = clusterHasNotice ? "ملاحظة" : null,
                                HeaderPrimaryText = "أفواج",
                                BodyText = string.Join(" / ", lessonBlocks.Select(l => l.SubjectName)),
                                HeaderSecondaryText = "—",
                                GroupBadgeText = $"{lessonBlocks.Count} أفواج",
                                IsSplitGroup = true,
                                Lessons = lessonBlocks,
                            };

                            model.Cells.Add(cell);
                        }
                        else
                        {
                            var act = item.Activities[0];
                            string subjectKey = !string.IsNullOrWhiteSpace(act.Subject.SubjectCode)
                                ? act.Subject.SubjectCode
                                : act.Subject.SubjectName;
                            if (!string.IsNullOrWhiteSpace(subjectKey))
                            {
                                distinctSubjects.Add(subjectKey);
                            }

                            var colors = TimetableCategoryPalette.GetSubjectColor(subjectKey);
                            bool hasConflict = conflictActivityIds.Contains(act.Id);
                            bool hasNotice = noticeActivityIds.Contains(act.Id) ||
                                             (!string.IsNullOrWhiteSpace(act.TeacherKey) &&
                                              act.TeacherKey.StartsWith("placeholder_", StringComparison.OrdinalIgnoreCase));
                            var lessonBlock = ToLessonBlock(act, document, hasConflict, hasNotice, colors);

                            string a11y = $"{lessonBlock.SubjectName}، {lessonBlock.TeacherName}، {lessonBlock.RoomLabel ?? "بدون قاعة"}";

                            var cell = new TimetableGridCell
                            {
                                DayName = dayName,
                                Period = act.Span.Period,
                                StartSlot = act.Span.StartSlot,
                                GridRow = gridRow,
                                GridColumn = gridCol,
                                ColumnSpan = colSpan,
                                CellVerticalAlignment = vAlign,
                                CellHeight = cellHeight,
                                CellMargin = cellMargin,
                                BackgroundResourceKey = colors.BackgroundKey,
                                BorderResourceKey = colors.BorderKey,
                                TextResourceKey = colors.TextKey,
                                AccessibleName = a11y,
                                DurationBadgeText = lessonBlock.Duration > 1 ? lessonBlock.DurationText : null,
                                HasConflict = hasConflict,
                                ConflictBadgeText = hasConflict ? "تعارض" : null,
                                HasNotice = hasNotice,
                                NoticeBadgeText = hasNotice ? "ملاحظة" : null,
                                HeaderPrimaryText = lessonBlock.SubjectName,
                                BodyText = lessonBlock.TeacherName,
                                HeaderSecondaryText = lessonBlock.RoomLabel ?? "—",
                                GroupBadgeText = lessonBlock.GroupLabel,
                                IsSplitGroup = false,
                                Lessons = [lessonBlock],
                            };

                            model.Cells.Add(cell);
                        }
                    }
                }
            }
        }

        foreach (string sub in distinctSubjects.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            model.LegendItems.Add(new TimetableLegendItem(sub, TimetableCategoryPalette.GetSubjectColor(sub)));
        }

        return model;
    }

    public static TimetableGridModel FromRoom(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document,
        TimetableValidationResult? validationResult = null)
    {
        var model = new TimetableGridModel();
        if (activities.Count == 0)
        {
            return model;
        }

        var conflictActivityIds = validationResult is not null
            ? new HashSet<string>(
                validationResult.Violations
                    .Where(v => v.Kind == TimetableViolationKind.TeacherOverlap ||
                                v.Kind == TimetableViolationKind.StudentGroupOverlap ||
                                v.Kind == TimetableViolationKind.RoomOverlap)
                    .SelectMany(v => new[] { v.ActivityId, v.ConflictingActivityId }).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!),
                StringComparer.OrdinalIgnoreCase)
            : [];

        var noticeActivityIds = validationResult is not null
            ? new HashSet<string>(
                validationResult.Violations
                    .Where(v => v.Kind == TimetableViolationKind.UnresolvedIdentity ||
                                v.Kind == TimetableViolationKind.MissingRequiredValue)
                    .SelectMany(v => new[] { v.ActivityId, v.ConflictingActivityId }).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!),
                StringComparer.OrdinalIgnoreCase)
            : [];

        var grouped = GroupByDayAndPeriod(activities);
        var distinctClasses = activities
            .Select(a => a.Classes.Count > 0 ? a.Classes[0] : a.StudentsLabel)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var classColorMap = new Dictionary<string, TimetableColorPair>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < distinctClasses.Count; i++)
        {
            classColorMap[distinctClasses[i]] = TimetableCategoryPalette.GetDistinctPaletteColor(i);
        }

        for (int dayIndex = 0; dayIndex < 6; dayIndex++)
        {
            int gridRow = dayIndex + 1;
            string dayName = TimetableDays.StandardDays[dayIndex];

            foreach (var period in new[] { DayPeriod.Morning, DayPeriod.Afternoon })
            {
                if (!grouped.TryGetValue((dayIndex, period), out var acts) || acts.Count == 0)
                {
                    continue;
                }

                var tracks = AssignActivitiesToTracks(acts);
                int trackCount = tracks.Count;

                for (int t = 0; t < tracks.Count; t++)
                {
                    var track = tracks[t];
                    foreach (var act in track)
                    {
                        string classKey = act.Classes.Count > 0 ? act.Classes[0] : act.StudentsLabel;
                        var colors = !string.IsNullOrWhiteSpace(classKey) && classColorMap.TryGetValue(classKey, out var mappedColor)
                            ? mappedColor
                            : TimetableCategoryPalette.GetClassColor(classKey);
                        bool hasConflict = conflictActivityIds.Contains(act.Id);
                        bool hasNotice = noticeActivityIds.Contains(act.Id) ||
                                         (!string.IsNullOrWhiteSpace(act.TeacherKey) &&
                                          act.TeacherKey.StartsWith("placeholder_", StringComparison.OrdinalIgnoreCase));
                        var lessonBlock = ToLessonBlock(act, document, hasConflict, hasNotice, colors);

                        int gridCol = PeriodToGridColumn(act.Span.Period, act.Span.StartPeriodIndex);
                        int colSpan = Math.Min(act.Span.Duration, 4 - act.Span.StartPeriodIndex + 1);
                        if (colSpan < 1)
                        {
                            colSpan = 1;
                        }

                        VerticalAlignment vAlign = trackCount > 1 ? VerticalAlignment.Top : VerticalAlignment.Stretch;
                        double? cellHeight = trackCount > 1 ? 56 : null;
                        Thickness cellMargin = trackCount > 1 ? new Thickness(3, t * 62 + 3, 3, 3) : new Thickness(3);

                        string a11y = $"{lessonBlock.SubjectName}، {lessonBlock.ClassLabel}، {lessonBlock.TeacherName}، {lessonBlock.DurationText}";

                        var cell = new TimetableGridCell
                        {
                            DayName = dayName,
                            Period = act.Span.Period,
                            StartSlot = act.Span.StartSlot,
                            GridRow = gridRow,
                            GridColumn = gridCol,
                            ColumnSpan = colSpan,
                            CellVerticalAlignment = vAlign,
                            CellHeight = cellHeight,
                            CellMargin = cellMargin,
                            BackgroundResourceKey = colors.BackgroundKey,
                            BorderResourceKey = colors.BorderKey,
                            TextResourceKey = colors.TextKey,
                            AccessibleName = a11y,
                            DurationBadgeText = lessonBlock.Duration > 1 ? lessonBlock.DurationText : null,
                            HasConflict = hasConflict,
                            ConflictBadgeText = hasConflict ? "تعارض" : null,
                            HasNotice = hasNotice,
                            NoticeBadgeText = hasNotice ? "ملاحظة" : null,
                            HeaderPrimaryText = lessonBlock.ClassLabel,
                            BodyText = lessonBlock.TeacherName,
                            HeaderSecondaryText = lessonBlock.SubjectName,
                            GroupBadgeText = lessonBlock.GroupLabel,
                            IsSplitGroup = false,
                            Lessons = [lessonBlock],
                        };

                        model.Cells.Add(cell);
                    }
                }
            }
        }

        foreach (string cls in distinctClasses)
        {
            model.LegendItems.Add(new TimetableLegendItem(cls, classColorMap[cls]));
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
        bool hasConflict,
        bool hasNotice,
        TimetableColorPair colors)
    {
        string subjectName = !string.IsNullOrWhiteSpace(activity.Subject.SubjectName)
            ? activity.Subject.SubjectName
            : (activity.Subject.SubjectCode ?? string.Empty);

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

        string tooltip = $"{subjectName}\n" +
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
            HasNotice = hasNotice,
            ConflictBadgeText = hasConflict ? "تعارض" : null,
            NoticeBadgeText = hasNotice ? "ملاحظة" : null,
            BackgroundResourceKey = colors.BackgroundKey,
            BorderResourceKey = colors.BorderKey,
            TextResourceKey = colors.TextKey,
        };
    }

    private sealed class ClassGridItem
    {
        public required TimetableSpan Span { get; init; }
        public required List<TimetableActivity> Activities { get; init; }
        public bool IsSplitGroup => Activities.Count > 1;
    }

    private static List<ClassGridItem> BuildClassGridItems(List<TimetableActivity> acts)
    {
        var items = new List<ClassGridItem>();
        var unassigned = acts.OrderBy(a => a.Span.StartPeriodIndex).ThenByDescending(a => a.Span.Duration).ToList();

        while (unassigned.Count > 0)
        {
            var lead = unassigned[0];
            unassigned.RemoveAt(0);

            var cluster = new List<TimetableActivity> { lead };

            for (int i = unassigned.Count - 1; i >= 0; i--)
            {
                var candidate = unassigned[i];
                if (candidate.Span.StartPeriodIndex == lead.Span.StartPeriodIndex &&
                    candidate.Span.Duration == lead.Span.Duration &&
                    candidate.StudentGroups.Any(g => !g.IsWholeClass) &&
                    lead.StudentGroups.Any(g => !g.IsWholeClass))
                {
                    bool overlapsAny = cluster.Any(c => c.OverlapsStudentGroups(candidate));
                    if (!overlapsAny)
                    {
                        cluster.Add(candidate);
                        unassigned.RemoveAt(i);
                    }
                }
            }

            items.Add(new ClassGridItem
            {
                Span = lead.Span,
                Activities = cluster,
            });
        }

        return items;
    }

    private static List<List<ClassGridItem>> AssignItemsToTracks(List<ClassGridItem> items)
    {
        var sorted = items.OrderBy(i => i.Span.StartPeriodIndex).ThenByDescending(i => i.Span.Duration).ToList();
        var tracks = new List<List<ClassGridItem>>();

        foreach (var item in sorted)
        {
            bool placed = false;
            foreach (var track in tracks)
            {
                if (!track.Any(existing => existing.Span.Overlaps(item.Span)))
                {
                    track.Add(item);
                    placed = true;
                    break;
                }
            }
            if (!placed)
            {
                tracks.Add([item]);
            }
        }

        return tracks;
    }

    private static List<List<TimetableActivity>> AssignActivitiesToTracks(List<TimetableActivity> list)
    {
        var sorted = list.OrderBy(a => a.Span.StartPeriodIndex).ThenByDescending(a => a.Span.Duration).ToList();
        var tracks = new List<List<TimetableActivity>>();

        foreach (var act in sorted)
        {
            bool placed = false;
            foreach (var track in tracks)
            {
                if (!track.Any(existing => existing.Span.Overlaps(act.Span)))
                {
                    track.Add(act);
                    placed = true;
                    break;
                }
            }
            if (!placed)
            {
                tracks.Add([act]);
            }
        }

        return tracks;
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
}

public sealed class TimetableGridCell : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isMoveSource;
    private bool _isMoveTarget;
    private bool _isMoveBlocked;

    public required string DayName { get; init; }
    public required DayPeriod Period { get; init; }
    public required string StartSlot { get; init; }
    public required int GridRow { get; init; }
    public required int GridColumn { get; init; }
    public int NavigationRow => GridRow - 1;
    public int NavigationColumn => GridColumn <= 4 ? GridColumn - 1 : GridColumn - 2;
    public required int ColumnSpan { get; init; }
    public required VerticalAlignment CellVerticalAlignment { get; init; }
    public required double? CellHeight { get; init; }
    public required Thickness CellMargin { get; init; }
    public required string BackgroundResourceKey { get; init; }
    public required string BorderResourceKey { get; init; }
    public required string TextResourceKey { get; init; }
    public required string AccessibleName { get; init; }
    public string? DurationBadgeText { get; init; }
    public bool HasConflict { get; init; }
    public string? ConflictBadgeText { get; init; }
    public bool HasNotice { get; init; }
    public string? NoticeBadgeText { get; init; }
    public required string HeaderPrimaryText { get; init; }
    public required string BodyText { get; init; }
    public required string HeaderSecondaryText { get; init; }
    public string? GroupBadgeText { get; init; }
    public bool IsSplitGroup { get; init; }
    public required List<TimetableLessonBlock> Lessons { get; init; }
    public TimetableLessonBlock PrimaryLesson => Lessons.Count > 0 ? Lessons[0] : TimetableLessonBlock.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public bool IsMoveSource
    {
        get => _isMoveSource;
        set => SetField(ref _isMoveSource, value);
    }

    public bool IsMoveTarget
    {
        get => _isMoveTarget;
        set => SetField(ref _isMoveTarget, value);
    }

    public bool IsMoveBlocked
    {
        get => _isMoveBlocked;
        set => SetField(ref _isMoveBlocked, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}

public sealed class TimetableLessonBlock
{
    public static readonly TimetableLessonBlock Empty = new()
    {
        ActivityId = string.Empty,
        SubjectName = string.Empty,
        SubjectCode = string.Empty,
        TeacherName = string.Empty,
        TeacherKey = string.Empty,
        ClassLabel = string.Empty,
        Duration = 1,
        DurationText = "1 س",
        FullTooltip = string.Empty,
        BackgroundResourceKey = "Pencil.Timetable.Neutral.Background",
        BorderResourceKey = "Pencil.Timetable.Neutral.Border",
        TextResourceKey = "Pencil.Timetable.Neutral.Text",
    };

    public required string ActivityId { get; init; }
    public required string SubjectName { get; init; }
    public required string SubjectCode { get; init; }
    public required string TeacherName { get; init; }
    public required string TeacherKey { get; init; }
    public required string ClassLabel { get; init; }
    public string? GroupLabel { get; init; }
    public string? RoomLabel { get; init; }
    public required int Duration { get; init; }
    public required string DurationText { get; init; }
    public required string FullTooltip { get; init; }
    public bool IsSubgroup { get; init; }
    public bool HasConflict { get; init; }
    public bool HasNotice { get; init; }
    public string? ConflictBadgeText { get; init; }
    public string? NoticeBadgeText { get; init; }
    public required string BackgroundResourceKey { get; init; }
    public required string BorderResourceKey { get; init; }
    public required string TextResourceKey { get; init; }
}

public sealed record TimetableColorPair(
    string BackgroundKey,
    string BorderKey,
    string TextKey);

public sealed record TimetableLegendItem(
    string SubjectName,
    TimetableColorPair Colors);

public static class TimetableCategoryPalette
{
    public const string NeutralBackgroundKey = "Pencil.Timetable.Neutral.Background";
    public const string NeutralBorderKey = "Pencil.Timetable.Neutral.Border";
    public const string NeutralTextKey = "Pencil.Timetable.Neutral.Text";

    private static readonly TimetableColorPair ArabicColor = Pair("Amber");
    private static readonly TimetableColorPair MathColor = Pair("Blue");
    private static readonly TimetableColorPair FrenchColor = Pair("Violet");
    private static readonly TimetableColorPair ScienceColor = Pair("Green");
    private static readonly TimetableColorPair HistoryColor = Pair("Rose");
    private static readonly TimetableColorPair IslamicColor = Pair("Teal");
    private static readonly TimetableColorPair SportColor = Pair("Orange");
    private static readonly TimetableColorPair DefaultColor = new(NeutralBackgroundKey, NeutralBorderKey, NeutralTextKey);

    // Ordered for maximum hue contrast between consecutive indices (Purple, Green, Amber, Blue, Rose, Teal, Orange, Pink...)
    private static readonly TimetableColorPair[] RotationPalette =
    [
        Pair("Purple"),
        Pair("Green"),
        Pair("Amber"),
        Pair("Blue"),
        Pair("Rose"),
        Pair("Teal"),
        Pair("Orange"),
        Pair("Pink"),
        Pair("Indigo"),
        Pair("Yellow"),
        Pair("Cyan"),
        Pair("Violet"),
    ];

    private static TimetableColorPair Pair(string name) => new(
        $"Pencil.Timetable.{name}.Background",
        $"Pencil.Timetable.{name}.Border",
        $"Pencil.Timetable.{name}.Text");

    public static TimetableColorPair GetDistinctPaletteColor(int index) =>
        RotationPalette[Math.Abs(index) % RotationPalette.Length];

    private static int DeterministicHash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text.Trim().ToLowerInvariant())
        {
            hash ^= c;
            hash *= 16777619;
        }
        // Murmur3 avalanche finalizer so consecutive last digits (-1, -2, -3, -4) spread across distinct hues
        hash ^= hash >> 16;
        hash *= 0x85ebca6b;
        hash ^= hash >> 13;
        hash *= 0xc2b2ae35;
        hash ^= hash >> 16;
        return (int)(hash & 0x7FFFFFFF);
    }

    public static TimetableColorPair GetColor(string? key) => GetSubjectColor(key);

    public static TimetableColorPair GetClassColor(string? classIdentifier)
    {
        if (string.IsNullOrWhiteSpace(classIdentifier))
        {
            return DefaultColor;
        }

        int hash = DeterministicHash(classIdentifier);
        return RotationPalette[hash % RotationPalette.Length];
    }

    public static TimetableColorPair GetSubjectColor(string? subjectIdentifier)
    {
        if (string.IsNullOrWhiteSpace(subjectIdentifier))
        {
            return DefaultColor;
        }

        string s = subjectIdentifier.Trim().ToLowerInvariant();

        if (s == "ar" || s.StartsWith("ar_", StringComparison.Ordinal) || s.StartsWith("ar-", StringComparison.Ordinal) || s.StartsWith("arab", StringComparison.Ordinal) || s.Contains("عرب", StringComparison.Ordinal))
        {
            return ArabicColor;
        }
        if (s == "mat" || s == "math" || s.StartsWith("math", StringComparison.Ordinal) || s.StartsWith("mat_", StringComparison.Ordinal) || s.Contains("رياضيات", StringComparison.Ordinal))
        {
            return MathColor;
        }
        if (s == "fr" || s.StartsWith("fr_", StringComparison.Ordinal) || s.StartsWith("fr-", StringComparison.Ordinal) || s.StartsWith("franc", StringComparison.Ordinal) || s.Contains("فرنس", StringComparison.Ordinal) ||
            s == "eng" || s == "ang" || s.StartsWith("eng_", StringComparison.Ordinal) || s.StartsWith("ang_", StringComparison.Ordinal) || s.StartsWith("english", StringComparison.Ordinal) || s.Contains("انجل", StringComparison.Ordinal) || s.Contains("إنجل", StringComparison.Ordinal))
        {
            return FrenchColor;
        }
        if (s == "snv" || s == "phys" || s.StartsWith("snv", StringComparison.Ordinal) || s.StartsWith("phys", StringComparison.Ordinal) || s.Contains("علوم", StringComparison.Ordinal) || s.Contains("علم", StringComparison.Ordinal) || s.Contains("فيزي", StringComparison.Ordinal))
        {
            return ScienceColor;
        }
        if (s == "hist" || s == "geo" || s == "hg" || s.StartsWith("hist", StringComparison.Ordinal) || s.StartsWith("geo", StringComparison.Ordinal) || s.Contains("تاريخ", StringComparison.Ordinal) || s.Contains("جغراف", StringComparison.Ordinal))
        {
            return HistoryColor;
        }
        if (s == "isla" || s.StartsWith("isla", StringComparison.Ordinal) || s.Contains("إسلام", StringComparison.Ordinal) || s.Contains("اسلام", StringComparison.Ordinal) || s.Contains("مدنية", StringComparison.Ordinal))
        {
            return IslamicColor;
        }
        if (s == "eps" || s == "sport" || s.StartsWith("eps", StringComparison.Ordinal) || s.StartsWith("sport", StringComparison.Ordinal) || s.Contains("بدن", StringComparison.Ordinal) || s.Contains("رياضة", StringComparison.Ordinal) || s.Contains("رسم", StringComparison.Ordinal) || s.Contains("موسيق", StringComparison.Ordinal))
        {
            return SportColor;
        }

        int hash = DeterministicHash(subjectIdentifier);
        return RotationPalette[hash % RotationPalette.Length];
    }
}
