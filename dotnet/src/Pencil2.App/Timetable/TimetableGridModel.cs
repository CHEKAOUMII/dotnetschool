using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

public sealed class TimetableGridModel
{
    public List<TimetableGridCell> Cells { get; } = [];
    public List<TimetableLegendItem> LegendItems { get; } = [];

    public static TimetableGridModel Empty => new();

    public static int PeriodToGridColumn(DayPeriod period, int startPeriodIndex) =>
        period == DayPeriod.Morning
            ? Math.Clamp(startPeriodIndex, 1, 4)
            : Math.Clamp(startPeriodIndex + 5, 6, 9);

    public static TimetableGridModel FromTeacher(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document,
        TimetableValidationResult? validationResult = null) =>
        Build(activities, document, validationResult, TimetableViewKind.Teacher);

    public static TimetableGridModel FromClass(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document,
        TimetableValidationResult? validationResult = null) =>
        Build(activities, document, validationResult, TimetableViewKind.Class);

    public static TimetableGridModel FromRoom(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document,
        TimetableValidationResult? validationResult = null) =>
        Build(activities, document, validationResult, TimetableViewKind.Room);

    private static TimetableGridModel Build(
        IReadOnlyList<TimetableActivity> activities, TimetableDocument document,
        TimetableValidationResult? validation, TimetableViewKind view)
    {
        if (activities.Count == 0)
        {
            return Empty;
        }

        var builder = new GridBuilder(document, view);
        builder.IndexViolations(validation);
        return builder.CreateGrid(activities);
    }

    private sealed class GridBuilder(TimetableDocument document, TimetableViewKind view)
    {
        private readonly HashSet<string> _conflicts = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _notices = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TimetableColorPair> _classColors = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _subjects = new(StringComparer.OrdinalIgnoreCase);
        private readonly TimetableGridModel _grid = new();

        public void IndexViolations(TimetableValidationResult? validation)
        {
            foreach (var violation in validation?.Violations ?? [])
            {
                var ids = violation.Kind switch
                {
                    TimetableViolationKind.TeacherOverlap or TimetableViolationKind.StudentGroupOverlap
                        or TimetableViolationKind.RoomOverlap => _conflicts,
                    TimetableViolationKind.UnresolvedIdentity or TimetableViolationKind.MissingRequiredValue => _notices,
                    _ => null,
                };
                if (violation.ActivityId is { Length: > 0 } id)
                {
                    ids?.Add(id);
                }
                if (violation.ConflictingActivityId is { Length: > 0 } other)
                {
                    ids?.Add(other);
                }
            }
        }

        public TimetableGridModel CreateGrid(IReadOnlyList<TimetableActivity> activities)
        {
            if (view != TimetableViewKind.Class)
            {
                AddClassLegend(activities);
            }

            var grouped = GroupByDayAndPeriod(activities);
            for (int day = 0; day < TimetableDays.StandardDays.Count; day++)
            {
                AddPeriod(day, grouped[day, (int)DayPeriod.Morning]);
                AddPeriod(day, grouped[day, (int)DayPeriod.Afternoon]);
            }

            foreach (string subject in _subjects.Order(StringComparer.OrdinalIgnoreCase))
            {
                _grid.LegendItems.Add(new(subject, TimetableCategoryPalette.GetSubjectColor(subject)));
            }
            return _grid;
        }

        private static string ClassKey(TimetableActivity activity) =>
            activity.Classes.Count > 0 ? activity.Classes[0] : activity.StudentsLabel;

        private void AddClassLegend(IEnumerable<TimetableActivity> activities)
        {
            var classes = activities.Select(ClassKey).Where(key => !string.IsNullOrWhiteSpace(key))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
            foreach (string key in classes)
            {
                var colors = TimetableCategoryPalette.GetDistinctPaletteColor(_classColors.Count);
                _classColors.Add(key, colors);
                _grid.LegendItems.Add(new(key, colors));
            }
        }

        private void AddPeriod(int day, List<TimetableActivity>? activities)
        {
            if (activities is null)
            {
                return;
            }

            var tracks = AssignTracks(activities, view);
            for (int index = 0; index < tracks.Count; index++)
            {
                foreach (var group in tracks[index])
                {
                    var lessons = new List<TimetableLessonBlock>(1 + (group.Parallel?.Count ?? 0)) { CreateLesson(group.Lead) };
                    if (group.Parallel is not null)
                    {
                        foreach (var activity in group.Parallel)
                        {
                            lessons.Add(CreateLesson(activity));
                        }
                    }
                    _grid.Cells.Add(CreateCell(group.Lead.Span, lessons, new(day, index, tracks.Count)));
                }
            }
        }

        private TimetableLessonBlock CreateLesson(TimetableActivity activity)
        {
            bool hasNotice = _notices.Contains(activity.Id)
                || activity.TeacherKey.StartsWith("placeholder_", StringComparison.OrdinalIgnoreCase);
            return ToLessonBlock(activity, document, (_conflicts.Contains(activity.Id), hasNotice), ColorsFor(activity));
        }

        private TimetableColorPair ColorsFor(TimetableActivity activity)
        {
            if (view != TimetableViewKind.Class)
            {
                string key = ClassKey(activity);
                return _classColors.TryGetValue(key, out var colors) ? colors : TimetableCategoryPalette.GetClassColor(key);
            }

            string subject = string.IsNullOrWhiteSpace(activity.Subject.SubjectCode)
                ? activity.Subject.SubjectName : activity.Subject.SubjectCode;
            if (!string.IsNullOrWhiteSpace(subject))
            {
                _subjects.Add(subject);
            }
            return TimetableCategoryPalette.GetSubjectColor(subject);
        }

        private readonly record struct Position(int Day, int Track, int TrackCount);

        private TimetableGridCell CreateCell(TimetableSpan span, List<TimetableLessonBlock> lessons, Position position)
        {
            var first = lessons[0];
            bool split = lessons.Count > 1;
            bool stacked = position.TrackCount > 1;
            bool conflict = lessons.Exists(l => l.HasConflict);
            bool notice = lessons.Exists(l => l.HasNotice);
            var labels = CellLabels(lessons);

            return new TimetableGridCell
            {
                DayName = TimetableDays.StandardDays[position.Day],
                Period = span.Period,
                StartSlot = span.StartSlot,
                GridRow = position.Day + 1,
                GridColumn = PeriodToGridColumn(span.Period, span.StartPeriodIndex),
                ColumnSpan = Math.Max(1, Math.Min(span.Duration, 5 - span.StartPeriodIndex)),
                CellVerticalAlignment = stacked ? VerticalAlignment.Top : VerticalAlignment.Stretch,
                CellHeight = stacked ? 56 : null,
                CellMargin = stacked ? new Thickness(3, position.Track * 62 + 3, 3, 3) : new Thickness(3),
                BackgroundResourceKey = split ? TimetableCategoryPalette.NeutralBackgroundKey : first.BackgroundResourceKey,
                BorderResourceKey = split ? TimetableCategoryPalette.NeutralBorderKey : first.BorderResourceKey,
                TextResourceKey = split ? TimetableCategoryPalette.NeutralTextKey : first.TextResourceKey,
                AccessibleName = labels.Accessible,
                DurationBadgeText = first.Duration > 1 ? first.DurationText : null,
                HasConflict = conflict,
                ConflictBadgeText = conflict ? "تعارض" : null,
                HasNotice = notice,
                NoticeBadgeText = notice ? "ملاحظة" : null,
                HeaderPrimaryText = labels.Header,
                BodyText = labels.Body,
                HeaderSecondaryText = labels.Secondary,
                GroupBadgeText = split ? $"{lessons.Count} أفواج" : first.GroupLabel,
                IsSplitGroup = split,
                Lessons = lessons,
            };
        }

        private (string Header, string Body, string Secondary, string Accessible) CellLabels(
            List<TimetableLessonBlock> lessons)
        {
            if (lessons.Count > 1)
            {
                string subjects = string.Join(" / ", lessons.Select(l => l.SubjectName));
                string groups = string.Join(" / ", lessons.Select(l => $"{l.GroupLabel}: {l.SubjectName}"));
                return ("أفواج", subjects, "—", $"أفواج متوازية: {groups}");
            }

            var lesson = lessons[0];
            string room = lesson.RoomLabel ?? "بدون قاعة";
            return view switch
            {
                TimetableViewKind.Class => (lesson.SubjectName, lesson.TeacherName, lesson.RoomLabel ?? "—",
                    $"{lesson.SubjectName}، {lesson.TeacherName}، {room}"),
                TimetableViewKind.Room => (lesson.ClassLabel, lesson.TeacherName, lesson.SubjectName,
                    $"{lesson.SubjectName}، {lesson.ClassLabel}، {lesson.TeacherName}، {lesson.DurationText}"),
                _ => (lesson.ClassLabel, lesson.SubjectName, lesson.RoomLabel ?? "—",
                    $"{lesson.SubjectName}، {lesson.ClassLabel}، {room}، {lesson.DurationText}"),
            };
        }
    }

    public static (int UniqueOccupiedPeriods, int TotalBookings, double UtilizationPercentage) CalculateRoomUtilization(
        IEnumerable<TimetableActivity> activities)
    {
        var (occupied, bookings) = CountOccupiedPeriods(activities);
        return (occupied, bookings, Math.Min(100.0, (occupied / 48.0) * 100.0));
    }

    private static (int Occupied, int Bookings) CountOccupiedPeriods(IEnumerable<TimetableActivity> activities)
    {
        var occupiedSlots = new HashSet<(int DayIndex, DayPeriod Period, int SlotIndex)>();
        int totalBookings = 0;

        foreach (var activity in activities)
        {
            int dayIndex = (int)activity.Span.DayOfWeek - (int)DayOfWeek.Monday;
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

        return (occupiedSlots.Count, totalBookings);
    }

    public static (int UniqueOccupiedPeriods, int TotalLessons, int TeacherCount, int SubjectCount) CalculateStudentStats(
        IEnumerable<TimetableActivity> activities)
    {
        var list = activities as IReadOnlyCollection<TimetableActivity> ?? activities.ToList();
        int uniqueOccupied = CountOccupiedPeriods(list).Occupied;
        int totalLessons = list.Count;
        int teacherCount = list.Select(a => a.TeacherKey).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        int subjectCount = list.Select(a => a.Subject.SubjectCode).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        return (uniqueOccupied, totalLessons, teacherCount, subjectCount);
    }

    private static TimetableLessonBlock ToLessonBlock(
        TimetableActivity activity,
        TimetableDocument document,
        (bool HasConflict, bool HasNotice) flags,
        TimetableColorPair colors)
    {
        var (hasConflict, hasNotice) = flags;
        string subjectName = !string.IsNullOrWhiteSpace(activity.Subject.SubjectName)
            ? activity.Subject.SubjectName
            : (activity.Subject.SubjectCode ?? string.Empty);

        string teacherName = activity.Teacher?.GetSafeDisplayName()
            ?? document.ResolveTeacher(activity.TeacherKey).GetSafeDisplayName();

        string classLabel = activity.Classes switch
        {
            [] => activity.StudentsLabel,
            [var single] => single,
            _ => string.Join(", ", activity.Classes),
        };
        string? groupLabel = SubgroupLabel(activity.StudentGroups);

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
            IsSubgroup = groupLabel is not null,
            HasConflict = hasConflict,
            HasNotice = hasNotice,
            ConflictBadgeText = hasConflict ? "تعارض" : null,
            NoticeBadgeText = hasNotice ? "ملاحظة" : null,
            BackgroundResourceKey = colors.BackgroundKey,
            BorderResourceKey = colors.BorderKey,
            TextResourceKey = colors.TextKey,
        };
    }

    private static string? SubgroupLabel(IReadOnlyList<StudentGroupReference> groups)
    {
        if (groups.Count <= 1)
        {
            return groups.Count == 0 ? null : groups[0].Subgroup;
        }

        string label = string.Join(", ", groups.Where(g => !g.IsWholeClass).Select(g => g.Subgroup));
        return label.Length == 0 ? null : label;
    }

    private readonly record struct LessonGroup(TimetableActivity Lead, List<TimetableActivity>? Parallel = null);

    private static List<List<LessonGroup>> AssignTracks(List<TimetableActivity> activities, TimetableViewKind view)
    {
        var ordered = activities.OrderBy(a => a.Span.StartPeriodIndex).ThenByDescending(a => a.Span.Duration).ToList();
        var tracks = new List<List<LessonGroup>>();
        for (int i = 0; i < ordered.Count; i++)
        {
            var lead = ordered[i];
            var group = view == TimetableViewKind.Class && lead.StudentGroups.Any(g => !g.IsWholeClass)
                ? CollectParallelLessons(ordered, i) : new LessonGroup(lead);
            PlaceOnTrack(tracks, group);
        }
        return tracks;
    }

    private static void PlaceOnTrack(List<List<LessonGroup>> tracks, LessonGroup group)
    {
        // Each track is ordered by start time and contains no overlapping lessons.
        foreach (var track in tracks)
        {
            if (!track[^1].Lead.Span.Overlaps(group.Lead.Span))
            {
                track.Add(group);
                return;
            }
        }
        tracks.Add([group]);
    }

    private static LessonGroup CollectParallelLessons(List<TimetableActivity> ordered, int index)
    {
        var lead = ordered[index];
        List<TimetableActivity>? parallel = null;
        // Preserve the displayed order of simultaneous subgroups, with the lead first.
        for (int i = ordered.Count - 1; i > index; i--)
        {
            var candidate = ordered[i];
            if (candidate.Span.StartPeriodIndex == lead.Span.StartPeriodIndex &&
                candidate.Span.Duration == lead.Span.Duration &&
                candidate.StudentGroups.Any(g => !g.IsWholeClass) &&
                !lead.OverlapsStudentGroups(candidate) &&
                parallel?.Exists(other => other.OverlapsStudentGroups(candidate)) != true)
            {
                (parallel ??= []).Add(candidate);
                ordered.RemoveAt(i);
            }
        }
        return new LessonGroup(lead, parallel);
    }

    private static List<TimetableActivity>?[,] GroupByDayAndPeriod(IEnumerable<TimetableActivity> activities)
    {
        var grouped = new List<TimetableActivity>?[TimetableDays.StandardDays.Count, 2];
        foreach (var activity in activities)
        {
            int day = (int)activity.Span.DayOfWeek - (int)DayOfWeek.Monday;
            if (day >= 0 && activity.Span.Period is DayPeriod.Morning or DayPeriod.Afternoon)
            {
                (grouped[day, (int)activity.Span.Period] ??= []).Add(activity);
            }
        }
        return grouped;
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
        if (s == "mat" || s.StartsWith("math", StringComparison.Ordinal) || s.StartsWith("mat_", StringComparison.Ordinal) || s.Contains("رياضيات", StringComparison.Ordinal))
        {
            return MathColor;
        }
        if (s == "fr" || s.StartsWith("fr_", StringComparison.Ordinal) || s.StartsWith("fr-", StringComparison.Ordinal) || s.StartsWith("franc", StringComparison.Ordinal) || s.Contains("فرنس", StringComparison.Ordinal) ||
            s == "eng" || s == "ang" || s.StartsWith("eng_", StringComparison.Ordinal) || s.StartsWith("ang_", StringComparison.Ordinal) || s.StartsWith("english", StringComparison.Ordinal) || s.Contains("انجل", StringComparison.Ordinal) || s.Contains("إنجل", StringComparison.Ordinal))
        {
            return FrenchColor;
        }
        if (s.StartsWith("snv", StringComparison.Ordinal) || s.StartsWith("phys", StringComparison.Ordinal) || s.Contains("علوم", StringComparison.Ordinal) || s.Contains("علم", StringComparison.Ordinal) || s.Contains("فيزي", StringComparison.Ordinal))
        {
            return ScienceColor;
        }
        if (s == "hg" || s.StartsWith("hist", StringComparison.Ordinal) || s.StartsWith("geo", StringComparison.Ordinal) || s.Contains("تاريخ", StringComparison.Ordinal) || s.Contains("جغراف", StringComparison.Ordinal))
        {
            return HistoryColor;
        }
        if (s.StartsWith("isla", StringComparison.Ordinal) || s.Contains("إسلام", StringComparison.Ordinal) || s.Contains("اسلام", StringComparison.Ordinal) || s.Contains("مدنية", StringComparison.Ordinal))
        {
            return IslamicColor;
        }
        if (s.StartsWith("eps", StringComparison.Ordinal) || s.StartsWith("sport", StringComparison.Ordinal) || s.Contains("بدن", StringComparison.Ordinal) || s.Contains("رياضة", StringComparison.Ordinal) || s.Contains("رسم", StringComparison.Ordinal) || s.Contains("موسيق", StringComparison.Ordinal))
        {
            return SportColor;
        }

        int hash = DeterministicHash(subjectIdentifier);
        return RotationPalette[hash % RotationPalette.Length];
    }
}
