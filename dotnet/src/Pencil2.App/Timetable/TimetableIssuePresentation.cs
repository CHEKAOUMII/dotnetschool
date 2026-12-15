using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

public enum TimetableIssueCategory
{
    SchedulingClash,
    SchoolRule,
    MappingNotice,
}

public sealed class TimetableIssueItem
{
    public TimetableIssueCategory Category { get; init; }
    public TimetableViolationKind? Kind { get; init; }
    public ViolationSeverity Severity { get; init; }
    public string CategoryBadgeText { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string ActionableAdvice { get; init; } = string.Empty;
    public string ContextSummary { get; init; } = string.Empty;
    public string? ResourceKey { get; init; }
    public string? TeacherKey { get; init; }
    public string? ClassName { get; init; }
    public string? Subgroup { get; init; }
    public string? RoomKey { get; init; }
    public string? ActivityId { get; init; }
    public string? ConflictingActivityId { get; init; }
    public bool IsBaseline { get; init; }
    public bool IsWorsened { get; init; }

    public bool IsBlocking => Severity == ViolationSeverity.Blocking;
    public bool IsWarning => Severity == ViolationSeverity.Warning;
    public string StatusText => IsBaseline && !IsWorsened
        ? "ملاحظة موجودة في النسخة المحفوظة"
        : IsBlocking ? "مانع للحفظ — يتطلب التصحيح" : IsWarning ? "تنبيه للمراجعة" : "ملاحظة إعلامية";
}

public sealed class TimetableIssueReport
{
    public static readonly TimetableIssueReport Empty = new();

    // School-wide counts
    public int SchoolClashCount { get; init; }
    public int SchoolRuleFailureCount { get; init; }
    public int SchoolNoticeCount { get; init; }
    public bool HasSchoolClashes => SchoolClashCount > 0;
    public string SchoolClashSummaryText => SchoolClashCount == 0
        ? "لا توجد تعارضات جدولية في المؤسسة"
        : $"{SchoolClashCount} تعارضات جدولية في المؤسسة";

    // Selected resource counts
    public int SelectedResourceClashCount { get; init; }
    public int SelectedResourceRuleFailureCount { get; init; }
    public int SelectedResourceNoticeCount { get; init; }
    public int SelectedResourceTotalIssueCount => SelectedResourceClashCount + SelectedResourceRuleFailureCount + SelectedResourceNoticeCount;
    public bool HasSelectedResourceIssues => SelectedResourceTotalIssueCount > 0;

    public IReadOnlyList<TimetableIssueItem> SelectedResourceIssues { get; init; } = [];
    public IReadOnlyList<TimetableIssueItem> AllSchoolIssues { get; init; } = [];

    public static TimetableIssueReport Build(
        TimetableValidationResult? validationResult,
        TimetableDocument? document,
        TimetableTab activeTab,
        string selectedResourceKey)
    {
        if (validationResult is null)
        {
            return Empty;
        }

        List<TimetableIssueItem> allItems = MapIssues(validationResult);
        List<TimetableIssueItem> selectedIssues = SelectIssues(allItems, document, activeTab, selectedResourceKey);
        var school = CountIssues(allItems);
        var selected = CountIssues(selectedIssues);

        return new TimetableIssueReport
        {
            SchoolClashCount = school.Clashes,
            SchoolRuleFailureCount = school.Rules,
            SchoolNoticeCount = school.Notices,
            SelectedResourceClashCount = selected.Clashes,
            SelectedResourceRuleFailureCount = selected.Rules,
            SelectedResourceNoticeCount = selected.Notices,
            SelectedResourceIssues = selectedIssues,
            AllSchoolIssues = allItems,
        };
    }

    private static List<TimetableIssueItem> MapIssues(TimetableValidationResult validation)
    {
        List<TimetableIssueItem> issues = new(validation.Violations.Count + validation.Diagnostics.Count);
        foreach (var violation in validation.Violations)
        {
            issues.Add(MapViolationToIssue(violation));
        }

        foreach (var diagnostic in validation.Diagnostics)
        {
            issues.Add(MapDiagnostic(diagnostic));
        }

        return issues;
    }

    private static TimetableIssueItem MapDiagnostic(TimetableValidationDiagnostic diag) =>
        new()
        {
            Category = TimetableIssueCategory.MappingNotice,
            Severity = diag.IsIncompleteCheck ? ViolationSeverity.Warning : ViolationSeverity.Info,
            CategoryBadgeText = "ملاحظة",
            Title = "تنبيه تشخيصي",
            Message = "تعذر إتمام بعض فحوص توافر الأساتذة أو القاعات بسبب نقص البيانات المرجعية.",
            ActionableAdvice = "يرجى مراجعة مركز الاستيراد لتأكيد المطابقة.",
            ContextSummary = diag.Message,
            ResourceKey = diag.TeacherKey ?? diag.Room,
            TeacherKey = diag.TeacherKey,
            RoomKey = diag.Room,
        };

    private static (int Clashes, int Rules, int Notices) CountIssues(List<TimetableIssueItem> issues)
    {
        int clashes = 0, rules = 0, notices = 0;
        foreach (var issue in issues)
        {
            switch (issue.Category)
            {
                case TimetableIssueCategory.SchedulingClash: clashes++; break;
                case TimetableIssueCategory.SchoolRule: rules++; break;
                case TimetableIssueCategory.MappingNotice: notices++; break;
            }
        }

        return (clashes, rules, notices);
    }

    private static TimetableIssueItem MapViolationToIssue(TimetableViolation v)
    {
        string periodDesc = v.Period switch { DayPeriod.Morning => "صباحاً", DayPeriod.Afternoon => "مساءً", _ => string.Empty };
        string timeContext = $"{v.Day} {periodDesc} {v.SlotKey}".Trim();

        (TimetableIssueCategory Category, string Title, string Message, string Advice, string ContextSummary,
            string? ResourceKey, string? TeacherKey, string? ClassName, string? Subgroup, string? RoomKey, string? ConflictingId) spec =
            v.Kind switch
            {
                TimetableViolationKind.TeacherOverlap => (
                    TimetableIssueCategory.SchedulingClash,
                    "تعارض أستاذ في نفس التوقيت",
                    $"تمت برمجة أكثر من حصة لنفس الأستاذ في نفس التوقيت ({timeContext}).",
                    "انقل إحدى الحصص المتعارضة إلى توقيت شاغر للأستاذ.",
                    $"{timeContext} — {v.TargetDescription} / {v.ConflictingDescription}",
                    v.TeacherKey, v.TeacherKey, null, null, null, v.ConflictingActivityId),

                TimetableViolationKind.StudentGroupOverlap => (
                    TimetableIssueCategory.SchedulingClash,
                    "تعارض قسم أو فوج في نفس التوقيت",
                    $"يوجد تعارض في حصص القسم أو الفوج '{v.ClassName}{(string.IsNullOrEmpty(v.Subgroup) ? "" : ":" + v.Subgroup)}' ({timeContext}).",
                    "انقل إحدى الحصص المتعارضة للقسم أو الفوج لتفادي التداخل.",
                    $"{timeContext} — {v.ClassName} ({v.Subgroup}) — {v.TargetDescription} / {v.ConflictingDescription}",
                    v.ClassName, null, v.ClassName, v.Subgroup, null, v.ConflictingActivityId),

                TimetableViolationKind.RoomOverlap => (
                    TimetableIssueCategory.SchedulingClash,
                    "تعارض قاعة في نفس التوقيت",
                    $"القاعة '{v.Room}' محجوزة لأكثر من حصة في نفس التوقيت ({timeContext}).",
                    "عيّن قاعة شاغرة أخرى لإحدى الحصص المتعارضة.",
                    $"{timeContext} — القاعة: {v.Room} — {v.TargetDescription} / {v.ConflictingDescription}",
                    v.Room, v.TeacherKey, null, null, v.Room, v.ConflictingActivityId),

                TimetableViolationKind.UnresolvedIdentity => (
                    TimetableIssueCategory.MappingNotice,
                    "مطابقة هوية غير مكتملة",
                    !string.IsNullOrWhiteSpace(v.TeacherKey)
                        ? $"الأستاذ المرجعي '{v.TeacherKey}' غير مطابق مع قاعدة بيانات الأساتذة النشطة."
                        : "عنصر مرجعي (أستاذ أو مادة) غير مكتمل المطابقة مع قاعدة البيانات.",
                    "يرجى مراجعة مطابقة المواد والأساتذة في مركز الاستيراد.",
                    v.TeacherKey ?? v.ClassName ?? string.Empty,
                    v.TeacherKey, v.TeacherKey, v.ClassName, null, null, null),

                TimetableViolationKind.DurationOverflow => (
                    TimetableIssueCategory.SchoolRule,
                    "تجاوز المدة القصوى لنصف اليوم",
                    "مدة الحصة تتجاوز الفترة المحددة لنصف اليوم (أقصاها 4 حصص).",
                    "قلّص مدة الحصة لتتلاءم مع فترة الصباح أو المساء.",
                    $"{timeContext} — {v.TargetDescription}",
                    v.TeacherKey ?? v.ClassName, v.TeacherKey, v.ClassName, null, null, null),

                TimetableViolationKind.MiddayCrossing => (
                    TimetableIssueCategory.SchoolRule,
                    "تجاوز فترة الزوال",
                    "الحصة تمتد عبر استراحة الزوال بين الصباح والمساء.",
                    "قسّم الحصة بين الصباح والمساء أو انقلها لنصف يوم محدد.",
                    $"{timeContext} — {v.TargetDescription}",
                    v.TeacherKey ?? v.ClassName, v.TeacherKey, v.ClassName, null, null, null),

                TimetableViolationKind.MaxDailyWorkloadExceeded => (
                    TimetableIssueCategory.SchoolRule,
                    "تجاوز الحد اليومي للحصص",
                    $"تجاوز عدد الحصص اليومية للقسم '{v.ClassName}' الحد المسموح ({v.OccupiedCount} حصة).",
                    "أعد توزيع بعض الحصص على أيام الأسبوع الأخرى لتفادي الإرهاق.",
                    $"{v.Day} — {v.ClassName} ({v.OccupiedCount} حصص)",
                    v.ClassName, null, v.ClassName, v.Subgroup, null, null),

                TimetableViolationKind.InternalGap => (
                    TimetableIssueCategory.SchoolRule,
                    "فراغ داخل نصف اليوم",
                    $"يوجد فراغ في جدول الحصص داخل نصف اليوم ({timeContext}).",
                    "قرّب الحصص لتجنب ساعات الفراغ في نصف اليوم.",
                    $"{timeContext} — {v.TargetDescription}",
                    v.TeacherKey ?? v.ClassName, v.TeacherKey, v.ClassName, null, null, null),

                TimetableViolationKind.DuplicateSubject => (
                    TimetableIssueCategory.SchoolRule,
                    "تكرار المادة في نفس اليوم",
                    $"تمت برمجة نفس المادة أكثر من مرة في نفس اليوم للقسم '{v.ClassName}'.",
                    "وزع حصص المادة على أيام مختلفة وفق المعايير التربوية.",
                    $"{v.Day} — {v.ClassName} — {v.TargetDescription}",
                    v.ClassName, null, v.ClassName, v.Subgroup, null, null),

                _ => (
                    TimetableIssueCategory.SchoolRule,
                    "مخالفة معايير الجدولة",
                    v.Kind == TimetableViolationKind.InvalidPosition
                        ? "موضع الحصة غير صالح ضمن أيام وفترات الأسبوع الدراسي."
                        : "بعض بيانات الحصة المطلوبة غير مكتملة؛ راجع المادة والأستاذ والقسم والتوقيت.",
                    "تحقق من توزيع الحصص وفق المعايير المعتمدة.",
                    $"{timeContext} — {v.TargetDescription}",
                    v.TeacherKey ?? v.ClassName, v.TeacherKey, v.ClassName, null, null, null),
            };

        return new TimetableIssueItem
        {
            Category = spec.Category,
            Kind = v.Kind,
            Severity = v.Severity,
            CategoryBadgeText = spec.Category switch
            {
                TimetableIssueCategory.SchedulingClash => "تعارض",
                TimetableIssueCategory.MappingNotice => "ملاحظة",
                _ => "قاعدة",
            },
            Title = spec.Title,
            Message = spec.Message,
            ActionableAdvice = spec.Advice,
            ContextSummary = spec.ContextSummary,
            ResourceKey = spec.ResourceKey,
            TeacherKey = spec.TeacherKey,
            ClassName = spec.ClassName,
            Subgroup = spec.Subgroup,
            RoomKey = spec.RoomKey,
            ActivityId = v.ActivityId,
            ConflictingActivityId = spec.ConflictingId,
            IsBaseline = v.IsBaseline,
            IsWorsened = v.IsWorsened,
        };
    }

    private static List<TimetableIssueItem> SelectIssues(
        List<TimetableIssueItem> issues, TimetableDocument? document, TimetableTab tab, string selectedResourceKey)
    {
        if (string.IsNullOrWhiteSpace(selectedResourceKey))
        {
            return [];
        }

        string key = selectedResourceKey.Trim();
        var activities = IndexActivities(document);
        return tab switch
        {
            TimetableTab.Teachers => issues.FindAll(ForTeacher(key, activities)),
            TimetableTab.Students => issues.FindAll(ForGroup(StudentGroupReference.Parse(key), activities)),
            TimetableTab.Rooms => issues.FindAll(ForRoom(RoomIdentity.NormalizeRoomKey(key), activities)),
            _ => [],
        };
    }

    private static Dictionary<string, TimetableActivity>? IndexActivities(TimetableDocument? document)
    {
        if (document is null)
        {
            return null;
        }

        Dictionary<string, TimetableActivity> activities = new(document.Activities.Count, StringComparer.Ordinal);
        foreach (var activity in document.Activities)
        {
            if (!string.IsNullOrWhiteSpace(activity.Id))
            {
                activities.TryAdd(activity.Id, activity);
            }
        }

        return activities;
    }

    private static Predicate<TimetableIssueItem> ForTeacher(
        string key, Dictionary<string, TimetableActivity>? activities) =>
        MatchResource(activities,
            issue => string.Equals(issue.TeacherKey, key, StringComparison.OrdinalIgnoreCase),
            activity => string.Equals(activity.TeacherKey, key, StringComparison.OrdinalIgnoreCase));

    private static Predicate<TimetableIssueItem> ForGroup(
        StudentGroupReference group, Dictionary<string, TimetableActivity>? activities) =>
        MatchResource(activities,
            issue => !string.IsNullOrWhiteSpace(issue.ClassName)
                && group.Overlaps(new StudentGroupReference(issue.ClassName, issue.Subgroup)),
            activity => activity.StudentGroups.Any(candidate => candidate.Overlaps(group)));

    private static Predicate<TimetableIssueItem> ForRoom(
        string key, Dictionary<string, TimetableActivity>? activities) =>
        MatchResource(activities,
            issue => !string.IsNullOrWhiteSpace(issue.RoomKey) && RoomIdentity.NormalizeRoomKey(issue.RoomKey) == key,
            activity => !activity.Room.IsEmpty && activity.Room.NormalizedKey == key);

    private static Predicate<TimetableIssueItem> MatchResource(
        Dictionary<string, TimetableActivity>? activities,
        Predicate<TimetableIssueItem> matchesIssue,
        Predicate<TimetableActivity> matchesActivity)
    {
        bool MatchesId(string? id) => id is not null && activities is not null
            && activities.TryGetValue(id, out var activity) && matchesActivity(activity);

        return issue => matchesIssue(issue) || MatchesId(issue.ActivityId) || MatchesId(issue.ConflictingActivityId);
    }

    public static bool HasRoomOverlapClash(
        TimetableValidationResult? validationResult,
        string roomLabel,
        IReadOnlyList<TimetableActivity> roomActivities)
    {
        if (string.IsNullOrWhiteSpace(roomLabel) || roomActivities.Count <= 1)
        {
            return false;
        }

        string norm = RoomIdentity.NormalizeRoomKey(roomLabel);

        if (validationResult is not null && validationResult.Violations.Any(v =>
            v.Kind == TimetableViolationKind.RoomOverlap &&
            v.Room is not null &&
            RoomIdentity.NormalizeRoomKey(v.Room) == norm))
        {
            return true;
        }

        for (int i = 0; i < roomActivities.Count; i++)
        {
            for (int j = i + 1; j < roomActivities.Count; j++)
            {
                if (!roomActivities[i].IsSameJointActivity(roomActivities[j]) &&
                    roomActivities[i].Span.Overlaps(roomActivities[j].Span))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
