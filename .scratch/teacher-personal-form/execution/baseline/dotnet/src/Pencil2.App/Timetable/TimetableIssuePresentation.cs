using System;
using System.Collections.Generic;
using System.Linq;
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
    public bool IsInfo => Severity == ViolationSeverity.Info;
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
    public int SchoolTotalIssueCount => SchoolClashCount + SchoolRuleFailureCount + SchoolNoticeCount;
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

        var allItems = new List<TimetableIssueItem>();

        foreach (var violation in validationResult.Violations)
        {
            allItems.Add(MapViolationToIssue(violation));
        }

        foreach (var diag in validationResult.Diagnostics)
        {
            allItems.Add(new TimetableIssueItem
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
            });
        }

        int schoolClashes = allItems.Count(i => i.Category == TimetableIssueCategory.SchedulingClash);
        int schoolRules = allItems.Count(i => i.Category == TimetableIssueCategory.SchoolRule);
        int schoolNotices = allItems.Count(i => i.Category == TimetableIssueCategory.MappingNotice);

        // Filter for selected resource
        string trimmedKey = selectedResourceKey?.Trim() ?? string.Empty;
        var selectedIssues = new List<TimetableIssueItem>();

        if (!string.IsNullOrWhiteSpace(trimmedKey))
        {
            Dictionary<string, TimetableActivity>? activitiesById = null;
            if (document is not null)
            {
                activitiesById = new Dictionary<string, TimetableActivity>(document.Activities.Count, StringComparer.Ordinal);
                foreach (TimetableActivity act in document.Activities)
                {
                    if (!string.IsNullOrWhiteSpace(act.Id))
                    {
                        activitiesById.TryAdd(act.Id, act);
                    }
                }
            }

            foreach (var item in allItems)
            {
                if (IsIssueRelevantToResource(item, activeTab, trimmedKey, activitiesById))
                {
                    selectedIssues.Add(item);
                }
            }
        }

        int selectedClashes = selectedIssues.Count(i => i.Category == TimetableIssueCategory.SchedulingClash);
        int selectedRules = selectedIssues.Count(i => i.Category == TimetableIssueCategory.SchoolRule);
        int selectedNotices = selectedIssues.Count(i => i.Category == TimetableIssueCategory.MappingNotice);

        return new TimetableIssueReport
        {
            SchoolClashCount = schoolClashes,
            SchoolRuleFailureCount = schoolRules,
            SchoolNoticeCount = schoolNotices,
            SelectedResourceClashCount = selectedClashes,
            SelectedResourceRuleFailureCount = selectedRules,
            SelectedResourceNoticeCount = selectedNotices,
            SelectedResourceIssues = selectedIssues,
            AllSchoolIssues = allItems,
        };
    }

    private static TimetableIssueItem MapViolationToIssue(TimetableViolation v)
    {
        string periodDesc = v.Period == DayPeriod.Morning ? "صباحاً" : (v.Period == DayPeriod.Afternoon ? "مساءً" : string.Empty);
        string timeContext = $"{v.Day} {periodDesc} {v.SlotKey}".Trim();

        return v.Kind switch
        {
            TimetableViolationKind.TeacherOverlap => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.SchedulingClash,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "تعارض",
                Title = "تعارض أستاذ في نفس التوقيت",
                Message = $"تمت برمجة أكثر من حصة لنفس الأستاذ في نفس التوقيت ({timeContext}).",
                ActionableAdvice = "انقل إحدى الحصص المتعارضة إلى توقيت شاغر للأستاذ.",
                ContextSummary = $"{timeContext} — {v.TargetDescription} / {v.ConflictingDescription}",
                ResourceKey = v.TeacherKey,
                TeacherKey = v.TeacherKey,
                ActivityId = v.ActivityId,
                ConflictingActivityId = v.ConflictingActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },

            TimetableViolationKind.StudentGroupOverlap => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.SchedulingClash,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "تعارض",
                Title = "تعارض قسم أو فوج في نفس التوقيت",
                Message = $"يوجد تعارض في حصص القسم أو الفوج '{v.ClassName}{(string.IsNullOrEmpty(v.Subgroup) ? "" : ":" + v.Subgroup)}' ({timeContext}).",
                ActionableAdvice = "انقل إحدى الحصص المتعارضة للقسم أو الفوج لتفادي التداخل.",
                ContextSummary = $"{timeContext} — {v.ClassName} ({v.Subgroup}) — {v.TargetDescription} / {v.ConflictingDescription}",
                ResourceKey = v.ClassName,
                ClassName = v.ClassName,
                Subgroup = v.Subgroup,
                ActivityId = v.ActivityId,
                ConflictingActivityId = v.ConflictingActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },

            TimetableViolationKind.RoomOverlap => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.SchedulingClash,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "تعارض",
                Title = "تعارض قاعة في نفس التوقيت",
                Message = $"القاعة '{v.Room}' محجوزة لأكثر من حصة في نفس التوقيت ({timeContext}).",
                ActionableAdvice = "عيّن قاعة شاغرة أخرى لإحدى الحصص المتعارضة.",
                ContextSummary = $"{timeContext} — القاعة: {v.Room} — {v.TargetDescription} / {v.ConflictingDescription}",
                ResourceKey = v.Room,
                RoomKey = v.Room,
                TeacherKey = v.TeacherKey,
                ActivityId = v.ActivityId,
                ConflictingActivityId = v.ConflictingActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },

            TimetableViolationKind.UnresolvedIdentity => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.MappingNotice,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "ملاحظة",
                Title = "مطابقة هوية غير مكتملة",
                Message = !string.IsNullOrWhiteSpace(v.TeacherKey)
                    ? $"الأستاذ المرجعي '{v.TeacherKey}' غير مطابق مع قاعدة بيانات الأساتذة النشطة."
                    : "عنصر مرجعي (أستاذ أو مادة) غير مكتمل المطابقة مع قاعدة البيانات.",
                ActionableAdvice = "يرجى مراجعة مطابقة المواد والأساتذة في مركز الاستيراد.",
                ContextSummary = v.TeacherKey ?? v.ClassName ?? string.Empty,
                ResourceKey = v.TeacherKey,
                TeacherKey = v.TeacherKey,
                ClassName = v.ClassName,
                ActivityId = v.ActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },

            TimetableViolationKind.DurationOverflow => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.SchoolRule,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "قاعدة",
                Title = "تجاوز المدة القصوى لنصف اليوم",
                Message = "مدة الحصة تتجاوز الفترة المحددة لنصف اليوم (أقصاها 4 حصص).",
                ActionableAdvice = "قلّص مدة الحصة لتتلاءم مع فترة الصباح أو المساء.",
                ContextSummary = $"{timeContext} — {v.TargetDescription}",
                ResourceKey = v.TeacherKey ?? v.ClassName,
                TeacherKey = v.TeacherKey,
                ClassName = v.ClassName,
                ActivityId = v.ActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },

            TimetableViolationKind.MiddayCrossing => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.SchoolRule,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "قاعدة",
                Title = "تجاوز فترة الزوال",
                Message = "الحصة تمتد عبر استراحة الزوال بين الصباح والمساء.",
                ActionableAdvice = "قسّم الحصة بين الصباح والمساء أو انقلها لنصف يوم محدد.",
                ContextSummary = $"{timeContext} — {v.TargetDescription}",
                ResourceKey = v.TeacherKey ?? v.ClassName,
                TeacherKey = v.TeacherKey,
                ClassName = v.ClassName,
                ActivityId = v.ActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },

            TimetableViolationKind.MaxDailyWorkloadExceeded => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.SchoolRule,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "قاعدة",
                Title = "تجاوز الحد اليومي للحصص",
                Message = $"تجاوز عدد الحصص اليومية للقسم '{v.ClassName}' الحد المسموح ({v.OccupiedCount} حصة).",
                ActionableAdvice = "أعد توزيع بعض الحصص على أيام الأسبوع الأخرى لتفادي الإرهاق.",
                ContextSummary = $"{v.Day} — {v.ClassName} ({v.OccupiedCount} حصص)",
                ResourceKey = v.ClassName,
                ClassName = v.ClassName,
                Subgroup = v.Subgroup,
                ActivityId = v.ActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },

            TimetableViolationKind.InternalGap => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.SchoolRule,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "قاعدة",
                Title = "فراغ داخل نصف اليوم",
                Message = $"يوجد فراغ في جدول الحصص داخل نصف اليوم ({timeContext}).",
                ActionableAdvice = "قرّب الحصص لتجنب ساعات الفراغ في نصف اليوم.",
                ContextSummary = $"{timeContext} — {v.TargetDescription}",
                ResourceKey = v.TeacherKey ?? v.ClassName,
                TeacherKey = v.TeacherKey,
                ClassName = v.ClassName,
                ActivityId = v.ActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },

            TimetableViolationKind.DuplicateSubject => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.SchoolRule,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "قاعدة",
                Title = "تكرار المادة في نفس اليوم",
                Message = $"تمت برمجة نفس المادة أكثر من مرة في نفس اليوم للقسم '{v.ClassName}'.",
                ActionableAdvice = "وزع حصص المادة على أيام مختلفة وفق المعايير التربوية.",
                ContextSummary = $"{v.Day} — {v.ClassName} — {v.TargetDescription}",
                ResourceKey = v.ClassName,
                ClassName = v.ClassName,
                Subgroup = v.Subgroup,
                ActivityId = v.ActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },

            _ => new TimetableIssueItem
            {
                Category = TimetableIssueCategory.SchoolRule,
                Kind = v.Kind,
                Severity = v.Severity,
                CategoryBadgeText = "قاعدة",
                Title = "مخالفة معايير الجدولة",
                Message = v.Kind == TimetableViolationKind.InvalidPosition
                    ? "موضع الحصة غير صالح ضمن أيام وفترات الأسبوع الدراسي."
                    : "بعض بيانات الحصة المطلوبة غير مكتملة؛ راجع المادة والأستاذ والقسم والتوقيت.",
                ActionableAdvice = "تحقق من توزيع الحصص وفق المعايير المعتمدة.",
                ContextSummary = $"{timeContext} — {v.TargetDescription}",
                ResourceKey = v.TeacherKey ?? v.ClassName,
                TeacherKey = v.TeacherKey,
                ClassName = v.ClassName,
                ActivityId = v.ActivityId,
                IsBaseline = v.IsBaseline,
                IsWorsened = v.IsWorsened,
            },
        };
    }

    private static bool IsIssueRelevantToResource(
        TimetableIssueItem item,
        TimetableTab tab,
        string selectedKey,
        Dictionary<string, TimetableActivity>? activitiesById)
    {
        if (string.IsNullOrWhiteSpace(selectedKey))
        {
            return false;
        }

        string trimmedSelected = selectedKey.Trim();

        switch (tab)
        {
            case TimetableTab.Teachers:
            {
                if (!string.IsNullOrWhiteSpace(item.TeacherKey) &&
                    string.Equals(item.TeacherKey, trimmedSelected, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (activitiesById is not null)
                {
                    if (item.ActivityId is not null
                        && activitiesById.TryGetValue(item.ActivityId, out var act)
                        && string.Equals(act.TeacherKey, trimmedSelected, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    if (item.ConflictingActivityId is not null
                        && activitiesById.TryGetValue(item.ConflictingActivityId, out var confAct)
                        && string.Equals(confAct.TeacherKey, trimmedSelected, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;
            }

            case TimetableTab.Students:
            {
                var targetGroup = StudentGroupReference.Parse(trimmedSelected);

                if (!string.IsNullOrWhiteSpace(item.ClassName))
                {
                    var violationGroup = new StudentGroupReference(item.ClassName, item.Subgroup);
                    if (targetGroup.Overlaps(violationGroup))
                    {
                        return true;
                    }
                }

                if (activitiesById is not null)
                {
                    if (item.ActivityId is not null
                        && activitiesById.TryGetValue(item.ActivityId, out var act)
                        && act.StudentGroups.Any(g => g.Overlaps(targetGroup)))
                    {
                        return true;
                    }

                    if (item.ConflictingActivityId is not null
                        && activitiesById.TryGetValue(item.ConflictingActivityId, out var confAct)
                        && confAct.StudentGroups.Any(g => g.Overlaps(targetGroup)))
                    {
                        return true;
                    }
                }

                return false;
            }

            case TimetableTab.Rooms:
            {
                string normSelected = RoomIdentity.NormalizeRoomKey(trimmedSelected);

                if (!string.IsNullOrWhiteSpace(item.RoomKey) &&
                    RoomIdentity.NormalizeRoomKey(item.RoomKey) == normSelected)
                {
                    return true;
                }

                if (activitiesById is not null)
                {
                    if (item.ActivityId is not null
                        && activitiesById.TryGetValue(item.ActivityId, out var act)
                        && !act.Room.IsEmpty
                        && act.Room.NormalizedKey == normSelected)
                    {
                        return true;
                    }

                    if (item.ConflictingActivityId is not null
                        && activitiesById.TryGetValue(item.ConflictingActivityId, out var confAct)
                        && !confAct.Room.IsEmpty
                        && confAct.Room.NormalizedKey == normSelected)
                    {
                        return true;
                    }
                }

                return false;
            }

            default:
                return false;
        }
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

        // 1. Check if validation result has RoomOverlap for this room
        if (validationResult is not null && validationResult.Violations.Any(v =>
            v.Kind == TimetableViolationKind.RoomOverlap &&
            v.Room is not null &&
            RoomIdentity.NormalizeRoomKey(v.Room) == norm))
        {
            return true;
        }

        // 2. Cross-check for overlapping activity spans between non-joint activities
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
