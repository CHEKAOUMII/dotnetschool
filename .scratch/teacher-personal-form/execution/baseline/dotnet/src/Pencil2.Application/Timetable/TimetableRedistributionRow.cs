using Pencil2.Application.Levels;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Domain model for a whole-week redistribution row representing a complete-week assignment
/// of a subject for a class or subgroup.
/// </summary>
public sealed record TimetableRedistributionRow
{
    public string RowKey { get; init; } = string.Empty;
    public string ClassName { get; init; } = string.Empty;
    public string? Subgroup { get; init; }
    public bool IsWholeClass => string.IsNullOrWhiteSpace(Subgroup);
    public string FormattedGroup => IsWholeClass ? ClassName : $"{ClassName}:{Subgroup}";
    public string SubjectCode { get; init; } = string.Empty;
    public string SubjectName { get; init; } = string.Empty;
    public string Level { get; init; } = string.Empty;
    public IReadOnlyList<string> OriginalTeacherKeys { get; init; } = [];
    public IReadOnlyList<string> OriginalTeacherNames { get; init; } = [];
    public string OriginalTeacherLabel { get; init; } = string.Empty;
    public string? PrimaryTeacherKey => OriginalTeacherKeys.Count == 1 ? OriginalTeacherKeys[0] : null;
    public string? AssignedTeacherKey { get; init; }
    public string? AssignedTeacherName { get; init; }
    public RedistributionCandidateTeacher? TargetTeacher { get; init; }
    public int WeeklyPeriodsCount { get; init; }
    public IReadOnlyList<string> TimeChips { get; init; } = [];
    public IReadOnlyList<string> ActivityIds { get; init; } = [];

    /// <summary>
    /// Builds all complete-week redistribution rows from a timetable document.
    /// Distinguishes whole-class lessons from subgroups (e.g. G1 vs G2) into independent rows.
    /// </summary>
    public static IReadOnlyList<TimetableRedistributionRow> BuildRows(TimetableDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var activities = document.Activities;
        if (activities.Count == 0)
        {
            return [];
        }

        // Group activities by Class + Subgroup + Subject
        var groups = new Dictionary<string, List<TimetableActivity>>(StringComparer.OrdinalIgnoreCase);

        foreach (TimetableActivity activity in activities)
        {
            var (className, subgroup) = ExtractClassAndSubgroup(activity);
            string subjectCode = activity.Subject.SubjectCode ?? string.Empty;
            string subjectName = activity.Subject.SubjectName ?? string.Empty;
            string subjectKey = !string.IsNullOrEmpty(subjectCode) ? subjectCode : subjectName;
            string subgroupKey = string.IsNullOrWhiteSpace(subgroup) ? "ALL" : subgroup.Trim().ToUpperInvariant();

            string rowKey = $"{className}__{subgroupKey}__{subjectKey}";

            if (!groups.TryGetValue(rowKey, out var list))
            {
                list = [];
                groups[rowKey] = list;
            }
            list.Add(activity);
        }

        var result = new List<TimetableRedistributionRow>(groups.Count);

        foreach (var (rowKey, actList) in groups)
        {
            var first = actList[0];
            var (className, subgroup) = ExtractClassAndSubgroup(first);
            string subjectCode = first.Subject.SubjectCode ?? string.Empty;
            string subjectName = first.Subject.SubjectName ?? string.Empty;

            // Level derivation
            string level = QualifiantLevels.MatchLevelFromSection(className).Name;
            if (string.IsNullOrWhiteSpace(level) || string.Equals(level, className, StringComparison.OrdinalIgnoreCase))
            {
                level = QualifiantLevels.MatchLevelFromSection(className).Code;
            }
            if (string.IsNullOrWhiteSpace(level))
            {
                level = className;
            }

            // Teachers
            var teacherKeys = actList
                .Select(a => a.TeacherKey)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var teacherNames = actList
                .Select(a =>
                {
                    TeacherIdentity teacher = a.Teacher ?? document.ResolveTeacher(a.TeacherKey);
                    return teacher.GetSafeDisplayName();
                })
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            string originalTeacherLabel = teacherNames.Count > 0
                ? string.Join(" + ", teacherNames)
                : string.Join(" + ", teacherKeys);

            // Weekly periods
            int weeklyPeriods = actList.Sum(a => a.Span.Duration);

            // Time chips
            var chips = actList
                .OrderBy(a => TimetableDays.DayIndex(a.Span.Day))
                .ThenBy(a => a.Span.Period)
                .ThenBy(a => a.Span.StartPeriodIndex)
                .Select(a => FormatTimeChip(a.Span))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var activityIds = actList.Select(a => a.Id).ToList();

            result.Add(new TimetableRedistributionRow
            {
                RowKey = rowKey,
                ClassName = className,
                Subgroup = subgroup,
                SubjectCode = subjectCode,
                SubjectName = subjectName,
                Level = level,
                OriginalTeacherKeys = teacherKeys,
                OriginalTeacherNames = teacherNames,
                OriginalTeacherLabel = originalTeacherLabel,
                WeeklyPeriodsCount = weeklyPeriods,
                TimeChips = chips,
                ActivityIds = activityIds,
            });
        }

        return result
            .OrderBy(r => r.Level, StringComparer.Ordinal)
            .ThenBy(r => r.ClassName, StringComparer.Ordinal)
            .ThenBy(r => r.Subgroup ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(r => r.SubjectName, StringComparer.Ordinal)
            .ToList();
    }

    private static (string ClassName, string? Subgroup) ExtractClassAndSubgroup(TimetableActivity activity)
    {
        if (activity.StudentGroups.Count == 1)
        {
            var g = activity.StudentGroups[0];
            return (g.ClassName, g.Subgroup);
        }

        if (activity.StudentGroups.Count > 1)
        {
            // Joint class activity
            string className = activity.StudentsLabel;
            bool sameSubgroup = activity.StudentGroups
                .All(g => string.Equals(g.Subgroup, activity.StudentGroups[0].Subgroup, StringComparison.OrdinalIgnoreCase));
            string? subgroup = sameSubgroup ? activity.StudentGroups[0].Subgroup : null;
            return (className, subgroup);
        }

        var parsed = StudentGroupReference.Parse(activity.StudentsLabel);
        return (parsed.ClassName, parsed.Subgroup);
    }

    private static string FormatTimeChip(TimetableSpan span)
    {
        string day = TimetableDays.NormalizeDay(span.Day);
        string slotLabel = TimetableSlots.SlotLabel(span.StartSlot, span.Period);
        string startTime = slotLabel.Contains('-') ? slotLabel.Split('-')[0] : slotLabel;
        return $"{day} {startTime}..";
    }
}
