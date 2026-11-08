using System.Runtime.CompilerServices;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Pure application service for timetable validation.
/// Implements the single authoritative validation pipeline for manual edits, moves,
/// redistribution, and final save. Zero WPF or UI dependencies.
/// </summary>
public sealed class TimetableValidator : ITimetableValidator
{
    private static readonly IReadOnlyList<DayPeriod> HalfDays = [DayPeriod.Morning, DayPeriod.Afternoon];
    private static readonly IReadOnlyList<string> HalfDaySlots = ["H1", "H2", "H3", "H4"];

    private sealed class BaselineCacheSlot
    {
        public readonly object SyncRoot = new();
        public OtherCycleOccupancy? OtherCycles;
        public TimetableValidationPolicy? Policy;
        public long Fingerprint;
        public IReadOnlyList<TimetableViolation>? Violations;
    }

    private static readonly ConditionalWeakTable<TimetableDocument, BaselineCacheSlot> BaselineCache = new();

    private sealed class TimetableDaySchedule
    {
        public required string Day { get; init; }
        public required List<TimetableActivity> DayActivities { get; init; }
        public required Dictionary<string, List<TimetableActivity>> ActivitiesByClass { get; init; }
        public required List<StudentGroupReference> StudentTracks { get; init; }
    }

    /// <summary>
    /// Validates a candidate timetable document against school policy, baseline snapshot, and other-cycle occupancy.
    /// Pure and idempotent; never mutates candidate or baseline documents.
    /// </summary>
    public TimetableValidationResult Validate(
        TimetableDocument candidate,
        TimetableDocument? baseline = null,
        OtherCycleOccupancy? otherCycles = null,
        TimetableValidationPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        policy ??= TimetableValidationPolicy.Default;
        otherCycles ??= OtherCycleOccupancy.Empty;

        return Validate(candidate, new TimetableValidationContext(baseline, otherCycles, policy, otherCycles));
    }

    public TimetableValidationResult Validate(TimetableDocument candidate, TimetableValidationContext context)
    {
        TimetableValidationPolicy policy = context.Policy;
        OtherCycleOccupancy otherCycles = context.OtherCycles;
        TimetableDocument? baseline = context.Baseline;

        // Step 1: Validate candidate activities and rules
        var (rawCandidateViolations, diagnostics) = ExecuteValidationRules(candidate, otherCycles, policy);

        // Step 2: If baseline is present, validate baseline to identify existing violations
        IReadOnlyList<TimetableViolation> baselineViolations = [];
        if (baseline is not null)
        {
            baselineViolations = GetOrValidateBaseline(baseline, context.BaselineOtherCycles, policy);
        }

        // Step 3: Match candidate violations against baseline to determine IsBaseline and IsWorsened
        var correlatedViolations = CorrelateWithBaseline(rawCandidateViolations, baselineViolations);
        AddIncompleteAvailabilityFailures(candidate, context, diagnostics, correlatedViolations);

        return new TimetableValidationResult(correlatedViolations, diagnostics);
    }

    private static IReadOnlyList<TimetableViolation> GetOrValidateBaseline(
        TimetableDocument baseline,
        OtherCycleOccupancy otherCycles,
        TimetableValidationPolicy policy)
    {
        long fingerprint = ComputeDocumentFingerprint(baseline);
        var slot = BaselineCache.GetOrCreateValue(baseline);

        lock (slot.SyncRoot)
        {
            if (slot.Violations is not null
                && slot.Fingerprint == fingerprint
                && ReferenceEquals(slot.OtherCycles, otherCycles)
                && Equals(slot.Policy, policy))
            {
                return slot.Violations;
            }

            var (baseViolations, _) = ExecuteValidationRules(baseline, otherCycles, policy);
            slot.Fingerprint = fingerprint;
            slot.OtherCycles = otherCycles;
            slot.Policy = policy;
            slot.Violations = baseViolations;
            return baseViolations;
        }
    }

    private static long ComputeDocumentFingerprint(TimetableDocument doc)
    {
        unchecked
        {
            const ulong fnvOffsetBasis = 14695981039346656037UL;
            const ulong fnvPrime = 1099511628211UL;

            ulong hash = fnvOffsetBasis;

            void HashInt(int val)
            {
                hash = (hash ^ (ulong)(uint)val) * fnvPrime;
            }

            void HashString(string? str)
            {
                if (str is null)
                {
                    hash = (hash ^ 0xFF) * fnvPrime;
                    return;
                }

                for (int i = 0; i < str.Length; i++)
                {
                    hash = (hash ^ str[i]) * fnvPrime;
                }
            }

            HashInt(doc.Version);
            HashInt(doc.TeacherMetaByKey.Count);

            ulong metaXor = 0;
            foreach (var kvp in doc.TeacherMetaByKey)
            {
                ulong entryHash = fnvOffsetBasis;
                for (int i = 0; i < kvp.Key.Length; i++)
                {
                    entryHash = (entryHash ^ kvp.Key[i]) * fnvPrime;
                }

                entryHash = (entryHash ^ (ulong)(uint)(kvp.Value.TeacherId ?? -1)) * fnvPrime;
                string? status = kvp.Value.MatchStatus;
                if (status is not null)
                {
                    for (int i = 0; i < status.Length; i++)
                    {
                        entryHash = (entryHash ^ status[i]) * fnvPrime;
                    }
                }

                metaXor ^= entryHash;
            }

            hash = (hash ^ metaXor) * fnvPrime;
            HashInt(doc.Teachers.Count);
            foreach (TimetableTeacherMeta teacherMeta in doc.Teachers)
            {
                HashString(teacherMeta.Key);
                HashInt(teacherMeta.TeacherId ?? -1);
                HashString(teacherMeta.MatchStatus);
            }

            HashInt(doc.Activities.Count);

            foreach (TimetableActivity a in doc.Activities)
            {
                HashString(a.Id);
                HashString(a.TeacherKey);
                HashInt(a.Teacher?.TeacherId ?? -1);
                HashString(a.Subject?.SubjectCode);
                HashString(a.Subject?.SubjectName);
                HashString(a.StudentsLabel);
                HashInt(a.StudentGroups.Count);
                foreach (StudentGroupReference g in a.StudentGroups)
                {
                    HashString(g.ClassName);
                    HashString(g.Subgroup);
                }
                HashString(a.Room?.NormalizedKey);
                if (a.Span is not null)
                {
                    HashString(a.Span.Day);
                    HashInt((int)a.Span.Period);
                    HashString(a.Span.StartSlot);
                    HashInt(a.Span.Duration);
                }
                else
                {
                    HashInt(-1);
                }
            }

            return (long)hash;
        }
    }

    private static void AddIncompleteAvailabilityFailures(
        TimetableDocument candidate,
        TimetableValidationContext context,
        IReadOnlyList<TimetableValidationDiagnostic> diagnostics,
        List<TimetableViolation> violations)
    {
        if (!diagnostics.Any(d => d.IsIncompleteCheck))
        {
            return;
        }

        Dictionary<string, TimetableActivity> baseline = new(StringComparer.Ordinal);
        if (context.Baseline is not null)
        {
            foreach (TimetableActivity act in context.Baseline.Activities)
            {
                if (!string.IsNullOrWhiteSpace(act.Id))
                {
                    baseline.TryAdd(act.Id, act);
                }
            }
        }

        foreach (TimetableActivity activity in candidate.Activities)
        {
            baseline.TryGetValue(activity.Id, out TimetableActivity? previous);
            bool teacherChanged = previous is null || previous.TeacherKey != activity.TeacherKey
                || previous.Teacher?.TeacherId != activity.Teacher?.TeacherId || !SamePlacement(previous.Span, activity.Span);
            bool roomChanged = context.Policy.StrictRooms && (previous is null
                || !SamePlacement(previous.Span, activity.Span) || previous.Room.NormalizedKey != activity.Room.NormalizedKey);
            if ((teacherChanged || roomChanged) && context.OtherCycles.CannotProveAvailability(activity, diagnostics))
            {
                violations.Add(new TimetableViolation(TimetableViolationKind.UnresolvedIdentity,
                    ViolationSeverity.Blocking, "Availability is incomplete for this changed lesson. Resolve the other-cycle schedule or teacher identity first.",
                    day: activity.Span.Day, period: activity.Span.Period, slotKey: activity.Span.StartSlot,
                    teacherKey: activity.TeacherKey, activityId: activity.Id));
            }
        }
    }

    private static bool SamePlacement(TimetableSpan left, TimetableSpan right)
    {
        if (left is null || right is null)
        {
            return false;
        }

        return left.Day == right.Day && left.Period == right.Period
            && left.StartSlot == right.StartSlot && left.Duration == right.Duration;
    }

    private static (List<TimetableViolation> Violations, List<TimetableValidationDiagnostic> Diagnostics) ExecuteValidationRules(
        TimetableDocument document,
        OtherCycleOccupancy otherCycles,
        TimetableValidationPolicy policy)
    {
        var violations = new List<TimetableViolation>();
        var diagnostics = new List<TimetableValidationDiagnostic>();

        // Include incomplete check diagnostics from other cycles
        diagnostics.AddRange(otherCycles.IncompleteCheckDiagnostics);

        var activities = document.Activities;

        // Rule 1: Validate individual activity bounds, spans, and required values
        foreach (TimetableActivity activity in activities)
        {
            ValidateActivityFields(activity, document, otherCycles, violations, diagnostics);
        }

        // Rule 2: Pairwise conflict detection within document (Teacher, Class/Group, Room)
        ValidatePairwiseConflicts(activities, document, policy, violations);

        // Rule 3: Cross-cycle collisions (Teacher and Room)
        ValidateCrossCycleCollisions(activities, document, otherCycles, policy, violations, diagnostics);

        // Build pre-grouped day schedules once for secondary rules
        var daySchedules = BuildDaySchedules(activities);

        // Rule 4: Maximum daily workload per class/group
        ValidateDailyWorkload(daySchedules, policy, violations);

        // Rule 5: Internal half-day gaps (checked separately for Morning and Afternoon)
        if (policy.InternalGapSeverity != ViolationSeverity.Ignore)
        {
            ValidateInternalGaps(daySchedules, document, policy, violations);
        }

        // Rule 6: Duplicate subject on the same day for a class/group
        if (policy.DuplicateSubjectSeverity != ViolationSeverity.Ignore)
        {
            ValidateDuplicateSubjects(daySchedules, policy, violations);
        }

        return (violations, diagnostics);
    }

    private static void ValidateActivityFields(
        TimetableActivity activity,
        TimetableDocument document,
        OtherCycleOccupancy otherCycles,
        List<TimetableViolation> violations,
        List<TimetableValidationDiagnostic> diagnostics)
    {
        // Required values
        if (string.IsNullOrWhiteSpace(activity.TeacherKey))
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.MissingRequiredValue,
                ViolationSeverity.Blocking,
                "Activity is missing a teacher assignment.",
                activityId: activity.Id));
        }

        if (activity.Subject is null
            || (string.IsNullOrWhiteSpace(activity.Subject.SubjectCode) && string.IsNullOrWhiteSpace(activity.Subject.SubjectName)))
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.MissingRequiredValue,
                ViolationSeverity.Blocking,
                "Activity is missing a subject.",
                activityId: activity.Id));
        }

        if (string.IsNullOrWhiteSpace(activity.StudentsLabel) && activity.StudentGroups.Count == 0)
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.MissingRequiredValue,
                ViolationSeverity.Blocking,
                "Activity is missing student class or group.",
                activityId: activity.Id));
        }

        if (activity.Span is null)
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.MissingRequiredValue,
                ViolationSeverity.Blocking,
                "Activity is missing timetable span.",
                activityId: activity.Id));
            return;
        }

        TimetableSpan span = activity.Span;

        // Day validity
        if (!TimetableDays.IsKnownDay(span.Day))
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.InvalidPosition,
                ViolationSeverity.Blocking,
                $"Activity day '{span.Day}' is not a recognized school day.",
                day: span.Day,
                period: span.Period,
                slotKey: span.StartSlot,
                activityId: activity.Id));
        }

        // Duration / bounds
        if (span.Duration <= 0)
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.DurationOverflow,
                ViolationSeverity.Blocking,
                $"Activity duration must be at least 1 period, but was {span.Duration}.",
                day: span.Day,
                period: span.Period,
                slotKey: span.StartSlot,
                activityId: activity.Id));
        }
        else if (span.EndPeriodIndex > 4)
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.DurationOverflow,
                ViolationSeverity.Blocking,
                $"Activity starting at {span.StartSlot} with duration {span.Duration} overflows past H4 ({span.EndSlot}). Lessons cannot exceed 4 periods per half-day.",
                day: span.Day,
                period: span.Period,
                slotKey: span.StartSlot,
                activityId: activity.Id));
        }

        // Midday crossing
        if (span.StartPeriodIndex is < 1 or > 4
            || (span.Period == DayPeriod.Morning && span.StartSlot is "H5" or "H6" or "H7" or "H8"))
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.MiddayCrossing,
                ViolationSeverity.Blocking,
                $"Activity starting at '{span.StartSlot}' crosses midday or has invalid half-day period alignment.",
                day: span.Day,
                period: span.Period,
                slotKey: span.StartSlot,
                activityId: activity.Id));
        }

        // Unresolved reference notices
        TeacherIdentity teacher = activity.Teacher ?? document.ResolveTeacher(activity.TeacherKey);
        if (!teacher.IsResolved)
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.UnresolvedIdentity,
                ViolationSeverity.Info,
                $"Teacher '{teacher.GetSafeDisplayName()}' ({activity.TeacherKey}) is not resolved to an active database teacher.",
                teacherKey: activity.TeacherKey,
                activityId: activity.Id));

            if (otherCycles.HasOtherCycles)
            {
                diagnostics.Add(TimetableValidationDiagnostic.IncompleteCheck(
                    "UNRESOLVED_TEACHER_CROSS_CYCLE",
                    $"Cross-cycle availability check for teacher '{teacher.GetSafeDisplayName()}' ({activity.TeacherKey}) is incomplete because the teacher identity is unresolved.",
                    teacherKey: activity.TeacherKey));
            }
        }

        if (activity.Subject is not null && !activity.Subject.IsResolved)
        {
            violations.Add(new TimetableViolation(
                TimetableViolationKind.UnresolvedIdentity,
                ViolationSeverity.Info,
                $"Subject '{activity.Subject.SubjectName}' is not resolved to a catalog subject code.",
                activityId: activity.Id));
        }
    }

    private static void ValidatePairwiseConflicts(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document,
        TimetableValidationPolicy policy,
        List<TimetableViolation> violations)
    {
        // Bucket activities with non-null spans by (Day, Period)
        var buckets = new Dictionary<(string Day, DayPeriod Period), List<(int Index, TimetableActivity Activity)>>();
        for (int idx = 0; idx < activities.Count; idx++)
        {
            TimetableActivity a = activities[idx];
            if (a.Span is null)
            {
                continue;
            }

            var key = (a.Span.Day, a.Span.Period);
            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = [];
                buckets[key] = bucket;
            }
            bucket.Add((idx, a));
        }

        var pairwiseViolations = new List<(int I, int J, int Order, TimetableViolation Violation)>();
        int orderCounter = 0;

        foreach (var bucket in buckets.Values)
        {
            for (int bi = 0; bi < bucket.Count; bi++)
            {
                var (i, a1) = bucket[bi];
                for (int bj = bi + 1; bj < bucket.Count; bj++)
                {
                    var (j, a2) = bucket[bj];

                    if (!a1.Span.Overlaps(a2.Span))
                    {
                        continue;
                    }

                    // Check proven joint activity exemption: if both activities share a confirmed external source activity ID, they are exempt
                    bool isJoint = a1.IsSameJointActivity(a2);

                    // Check Teacher Overlap
                    if (!isJoint && SharesTeacher(a1, a2, document))
                    {
                        foreach (string slot in a1.Span.SlotKeys)
                        {
                            if (a2.Span.SlotKeys.Contains(slot, StringComparer.OrdinalIgnoreCase))
                            {
                                TeacherIdentity t = a1.Teacher ?? document.ResolveTeacher(a1.TeacherKey);
                                pairwiseViolations.Add((i, j, orderCounter++, new TimetableViolation(
                                    TimetableViolationKind.TeacherOverlap,
                                    ViolationSeverity.Blocking,
                                    $"Teacher '{t.GetSafeDisplayName()}' has overlapping lessons at {a1.Span.Day} {a1.Span.Period} {slot}.",
                                    day: a1.Span.Day,
                                    period: a1.Span.Period,
                                    slotKey: slot,
                                    teacherKey: a1.TeacherKey,
                                    teacherId: t.TeacherId,
                                    activityId: a1.Id,
                                    conflictingActivityId: a2.Id,
                                    targetDescription: $"{a1.Subject.SubjectName} ({a1.StudentsLabel})",
                                    conflictingDescription: $"{a2.Subject.SubjectName} ({a2.StudentsLabel})")));
                            }
                        }
                    }

                    // Check Student Group / Class Overlap
                    if (!isJoint && a1.OverlapsStudentGroups(a2))
                    {
                        StudentGroupReference? overlappingGroup = FindFirstOverlappingGroup(a1, a2);

                        foreach (string slot in a1.Span.SlotKeys)
                        {
                            if (a2.Span.SlotKeys.Contains(slot, StringComparer.OrdinalIgnoreCase))
                            {
                                pairwiseViolations.Add((i, j, orderCounter++, new TimetableViolation(
                                    TimetableViolationKind.StudentGroupOverlap,
                                    ViolationSeverity.Blocking,
                                    $"Student group '{overlappingGroup?.FormattedLabel ?? a1.StudentsLabel}' has overlapping lessons at {a1.Span.Day} {a1.Span.Period} {slot}.",
                                    day: a1.Span.Day,
                                    period: a1.Span.Period,
                                    slotKey: slot,
                                    className: overlappingGroup?.ClassName,
                                    subgroup: overlappingGroup?.Subgroup,
                                    activityId: a1.Id,
                                    conflictingActivityId: a2.Id,
                                    targetDescription: $"{a1.TeacherKey} - {a1.Subject.SubjectName}",
                                    conflictingDescription: $"{a2.TeacherKey} - {a2.Subject.SubjectName}")));
                            }
                        }
                    }

                    // Check Room Overlap
                    if (!isJoint && !a1.Room.IsEmpty && a1.Room.Matches(a2.Room))
                    {
                        foreach (string slot in a1.Span.SlotKeys)
                        {
                            if (a2.Span.SlotKeys.Contains(slot, StringComparer.OrdinalIgnoreCase))
                            {
                                pairwiseViolations.Add((i, j, orderCounter++, new TimetableViolation(
                                    TimetableViolationKind.RoomOverlap,
                                    policy.RoomOverlapSeverity,
                                    $"Room '{a1.Room.OriginalLabel}' has overlapping bookings at {a1.Span.Day} {a1.Span.Period} {slot}.",
                                    day: a1.Span.Day,
                                    period: a1.Span.Period,
                                    slotKey: slot,
                                    room: a1.Room.NormalizedKey,
                                    activityId: a1.Id,
                                    conflictingActivityId: a2.Id,
                                    targetDescription: $"{a1.TeacherKey} ({a1.StudentsLabel})",
                                    conflictingDescription: $"{a2.TeacherKey} ({a2.StudentsLabel})")));
                            }
                        }
                    }
                }
            }
        }

        pairwiseViolations.Sort((x, y) =>
        {
            int cmpI = x.I.CompareTo(y.I);
            if (cmpI != 0)
            {
                return cmpI;
            }
            int cmpJ = x.J.CompareTo(y.J);
            if (cmpJ != 0)
            {
                return cmpJ;
            }
            return x.Order.CompareTo(y.Order);
        });

        foreach (var item in pairwiseViolations)
        {
            violations.Add(item.Violation);
        }
    }

    private static bool SharesTeacher(TimetableActivity a1, TimetableActivity a2, TimetableDocument document)
    {
        TeacherIdentity t1 = a1.Teacher ?? document.ResolveTeacher(a1.TeacherKey);
        TeacherIdentity t2 = a2.Teacher ?? document.ResolveTeacher(a2.TeacherKey);

        if (t1.IsResolved && t2.IsResolved && t1.TeacherId == t2.TeacherId)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(a1.TeacherKey)
            && string.Equals(a1.TeacherKey.Trim(), a2.TeacherKey.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static StudentGroupReference? FindFirstOverlappingGroup(TimetableActivity a1, TimetableActivity a2)
    {
        foreach (StudentGroupReference g1 in a1.StudentGroups)
        {
            foreach (StudentGroupReference g2 in a2.StudentGroups)
            {
                if (g1.Overlaps(g2))
                {
                    return g1;
                }
            }
        }

        return null;
    }

    private static void ValidateCrossCycleCollisions(
        IReadOnlyList<TimetableActivity> activities,
        TimetableDocument document,
        OtherCycleOccupancy otherCycles,
        TimetableValidationPolicy policy,
        List<TimetableViolation> violations,
        List<TimetableValidationDiagnostic> diagnostics)
    {
        _ = diagnostics;

        foreach (TimetableActivity activity in activities)
        {
            if (activity.Span is null)
            {
                continue;
            }

            TeacherIdentity teacher = activity.Teacher ?? document.ResolveTeacher(activity.TeacherKey);

            foreach (string slot in activity.Span.SlotKeys)
            {
                // Cross-cycle teacher check
                var teacherCollisions = otherCycles.FindTeacherOccupancy(
                    teacher,
                    activity.TeacherKey,
                    activity.Span.Day,
                    activity.Span.Period,
                    slot);

                foreach (var collision in teacherCollisions)
                {
                    // If both share confirmed SourceActivityId, exempt joint activity
                    if (otherCycles.IsProvenJointActivity(activity, document, collision))
                    {
                        continue;
                    }

                    violations.Add(new TimetableViolation(
                        TimetableViolationKind.TeacherOverlap,
                        ViolationSeverity.Blocking,
                        $"Teacher '{teacher.GetSafeDisplayName()}' is already occupied in cycle '{collision.CycleCode}' at {activity.Span.Day} {activity.Span.Period} {slot}.",
                        day: activity.Span.Day,
                        period: activity.Span.Period,
                        slotKey: slot,
                        teacherKey: activity.TeacherKey,
                        teacherId: teacher.TeacherId,
                        cycleCode: collision.CycleCode,
                        activityId: activity.Id,
                        conflictingActivityId: collision.ActivityId,
                        targetDescription: $"{activity.Subject.SubjectName} ({activity.StudentsLabel})",
                        conflictingDescription: $"Cycle: {collision.CycleCode}, Subject: {collision.SubjectName}, Class: {collision.ClassName}"));
                }

                // Cross-cycle room check (unrelated classes across cycles DO NOT conflict, but shared rooms do)
                if (!activity.Room.IsEmpty)
                {
                    var roomCollisions = otherCycles.FindRoomOccupancy(
                        activity.Room,
                        activity.Span.Day,
                        activity.Span.Period,
                        slot);

                    foreach (var collision in roomCollisions)
                    {
                        violations.Add(new TimetableViolation(
                            TimetableViolationKind.RoomOverlap,
                            policy.RoomOverlapSeverity,
                            $"Room '{activity.Room.OriginalLabel}' is occupied in cycle '{collision.CycleCode}' at {activity.Span.Day} {activity.Span.Period} {slot}.",
                            day: activity.Span.Day,
                            period: activity.Span.Period,
                            slotKey: slot,
                            room: activity.Room.NormalizedKey,
                            cycleCode: collision.CycleCode,
                            activityId: activity.Id,
                            conflictingActivityId: collision.ActivityId,
                            targetDescription: $"{activity.TeacherKey} ({activity.StudentsLabel})",
                            conflictingDescription: $"Cycle: {collision.CycleCode}, Teacher: {collision.TeacherKey}, Subject: {collision.SubjectName}"));
                    }
                }
            }
        }
    }

    private static List<TimetableDaySchedule> BuildDaySchedules(IReadOnlyList<TimetableActivity> activities)
    {
        var allStudentTracks = GetStudentTracks(activities);
        var dayOrder = new List<string>();
        var dayGroups = new Dictionary<string, List<TimetableActivity>>(StringComparer.Ordinal);

        foreach (TimetableActivity act in activities)
        {
            if (act.Span is null)
            {
                continue;
            }

            string day = act.Span.Day;
            if (!dayGroups.TryGetValue(day, out var list))
            {
                list = [];
                dayGroups[day] = list;
                dayOrder.Add(day);
            }
            list.Add(act);
        }

        var result = new List<TimetableDaySchedule>(dayOrder.Count);
        foreach (string day in dayOrder)
        {
            var dayActivities = dayGroups[day];
            var activitiesByClass = new Dictionary<string, List<TimetableActivity>>(StringComparer.OrdinalIgnoreCase);

            foreach (TimetableActivity act in dayActivities)
            {
                HashSet<string>? seenInActivity = null;
                foreach (StudentGroupReference group in act.StudentGroups)
                {
                    if (string.IsNullOrWhiteSpace(group.ClassName))
                    {
                        continue;
                    }

                    seenInActivity ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (seenInActivity.Add(group.ClassName))
                    {
                        if (!activitiesByClass.TryGetValue(group.ClassName, out var classActs))
                        {
                            classActs = [];
                            activitiesByClass[group.ClassName] = classActs;
                        }
                        classActs.Add(act);
                    }
                }
            }

            result.Add(new TimetableDaySchedule
            {
                Day = day,
                DayActivities = dayActivities,
                ActivitiesByClass = activitiesByClass,
                StudentTracks = allStudentTracks,
            });
        }

        return result;
    }

    private static void ValidateDailyWorkload(
        IReadOnlyList<TimetableDaySchedule> daySchedules,
        TimetableValidationPolicy policy,
        List<TimetableViolation> violations)
    {
        foreach (TimetableDaySchedule daySchedule in daySchedules)
        {
            string day = daySchedule.Day;

            foreach (StudentGroupReference track in daySchedule.StudentTracks)
            {
                var occupiedSlots = new HashSet<(DayPeriod Period, string Slot)>();

                if (daySchedule.ActivitiesByClass.TryGetValue(track.ClassName, out var classActs))
                {
                    foreach (TimetableActivity act in classActs)
                    {
                        if (act.StudentGroups.Any(g => g.Overlaps(track)))
                        {
                            foreach (string slot in act.Span.SlotKeys)
                            {
                                occupiedSlots.Add((act.Span.Period, slot.ToUpperInvariant()));
                            }
                        }
                    }
                }

                if (occupiedSlots.Count > policy.MaxDailyPeriodsPerClass)
                {
                    violations.Add(new TimetableViolation(
                        TimetableViolationKind.MaxDailyWorkloadExceeded,
                        ViolationSeverity.Blocking,
                        $"Class '{track.FormattedLabel}' has {occupiedSlots.Count} occupied periods on {day}, exceeding the maximum daily workload of {policy.MaxDailyPeriodsPerClass} periods.",
                        day: day,
                        className: track.ClassName,
                        subgroup: track.Subgroup,
                        occupiedCount: occupiedSlots.Count));
                }
            }
        }
    }

    private static void ValidateInternalGaps(
        IReadOnlyList<TimetableDaySchedule> daySchedules,
        TimetableDocument document,
        TimetableValidationPolicy policy,
        List<TimetableViolation> violations)
    {
        foreach (TimetableDaySchedule daySchedule in daySchedules)
        {
            string day = daySchedule.Day;

            foreach (DayPeriod period in HalfDays)
            {
                var halfDayActivities = daySchedule.DayActivities
                    .Where(a => a.Span.Period == period)
                    .ToList();

                if (halfDayActivities.Count == 0)
                {
                    continue;
                }

                // 1. Check teacher internal gaps
                var teacherBuckets = new Dictionary<string, List<TimetableActivity>>(StringComparer.OrdinalIgnoreCase);
                var teacherOrder = new List<string>();

                foreach (TimetableActivity act in halfDayActivities)
                {
                    if (string.IsNullOrWhiteSpace(act.TeacherKey))
                    {
                        continue;
                    }

                    if (!teacherBuckets.TryGetValue(act.TeacherKey, out var list))
                    {
                        list = [];
                        teacherBuckets[act.TeacherKey] = list;
                        teacherOrder.Add(act.TeacherKey);
                    }
                    list.Add(act);
                }

                foreach (string teacherKey in teacherOrder)
                {
                    var teacherActs = teacherBuckets[teacherKey];

                    bool[] occupancy = BuildHalfDayOccupancy(teacherActs);
                    if (TimetableMoveLogic.HasInternalGap(occupancy))
                    {
                        TeacherIdentity t = teacherActs[0].Teacher ?? document.ResolveTeacher(teacherKey);
                        var gaps = FindGapSlotIndices(occupancy);

                        foreach (int gapIndex in gaps)
                        {
                            string slot = HalfDaySlots[gapIndex];
                            violations.Add(new TimetableViolation(
                                TimetableViolationKind.InternalGap,
                                policy.InternalGapSeverity,
                                $"Teacher '{t.GetSafeDisplayName()}' has an internal schedule gap at {day} {period} {slot}.",
                                day: day,
                                period: period,
                                slotKey: slot,
                                teacherKey: teacherKey,
                                teacherId: t.TeacherId,
                                targetDescription: $"Teacher '{t.GetSafeDisplayName()}'"));
                        }
                    }
                }

                // 2. Check student group internal gaps
                var halfDayClassBuckets = new Dictionary<string, List<TimetableActivity>>(StringComparer.OrdinalIgnoreCase);

                foreach (TimetableActivity act in halfDayActivities)
                {
                    HashSet<string>? seenClasses = null;
                    foreach (StudentGroupReference group in act.StudentGroups)
                    {
                        if (string.IsNullOrWhiteSpace(group.ClassName))
                        {
                            continue;
                        }

                        seenClasses ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (seenClasses.Add(group.ClassName))
                        {
                            if (!halfDayClassBuckets.TryGetValue(group.ClassName, out var list))
                            {
                                list = [];
                                halfDayClassBuckets[group.ClassName] = list;
                            }
                            list.Add(act);
                        }
                    }
                }

                foreach (StudentGroupReference track in daySchedule.StudentTracks)
                {
                    if (!halfDayClassBuckets.TryGetValue(track.ClassName, out var classActs))
                    {
                        continue;
                    }

                    var trackActs = classActs
                        .Where(a => a.StudentGroups.Any(g => g.Overlaps(track)))
                        .ToList();

                    bool[] occupancy = BuildHalfDayOccupancy(trackActs);
                    if (TimetableMoveLogic.HasInternalGap(occupancy))
                    {
                        var gaps = FindGapSlotIndices(occupancy);

                        foreach (int gapIndex in gaps)
                        {
                            string slot = HalfDaySlots[gapIndex];
                            violations.Add(new TimetableViolation(
                                TimetableViolationKind.InternalGap,
                                policy.InternalGapSeverity,
                                $"Class '{track.FormattedLabel}' has an internal schedule gap at {day} {period} {slot}.",
                                day: day,
                                period: period,
                                slotKey: slot,
                                className: track.ClassName,
                                subgroup: track.Subgroup,
                                targetDescription: $"Class '{track.FormattedLabel}'"));
                        }
                    }
                }
            }
        }
    }

    private static void ValidateDuplicateSubjects(
        IReadOnlyList<TimetableDaySchedule> daySchedules,
        TimetableValidationPolicy policy,
        List<TimetableViolation> violations)
    {
        foreach (TimetableDaySchedule daySchedule in daySchedules)
        {
            string day = daySchedule.Day;

            foreach (StudentGroupReference track in daySchedule.StudentTracks)
            {
                if (!daySchedule.ActivitiesByClass.TryGetValue(track.ClassName, out var classActs))
                {
                    continue;
                }

                var trackActs = classActs
                    .Where(a => a.StudentGroups.Any(g => g.Overlaps(track)))
                    .ToList();

                // Group by normalized subject identity
                var subjectGroups = trackActs
                    .GroupBy(a => !string.IsNullOrWhiteSpace(a.Subject.SubjectCode)
                        ? a.Subject.SubjectCode.Trim().ToUpperInvariant()
                        : a.Subject.SubjectName.Trim().ToLowerInvariant(),
                        StringComparer.Ordinal);

                foreach (var group in subjectGroups)
                {
                    // Deduplicate joint activities that represent the same lesson
                    var distinctLessons = group
                        .DistinctBy(a => a.SourceMetadata.HasSourceActivityId
                            ? a.SourceMetadata.SourceActivityId
                            : a.Id)
                        .ToList();

                    if (distinctLessons.Count > 1)
                    {
                        string subjectName = distinctLessons[0].Subject.SubjectName;
                        violations.Add(new TimetableViolation(
                            TimetableViolationKind.DuplicateSubject,
                            policy.DuplicateSubjectSeverity,
                            $"Class '{track.FormattedLabel}' has {distinctLessons.Count} separate sessions of subject '{subjectName}' on {day}.",
                            day: day,
                            className: track.ClassName,
                            subgroup: track.Subgroup,
                            targetDescription: subjectName));
                    }
                }
            }
        }
    }

    private static bool[] BuildHalfDayOccupancy(IReadOnlyList<TimetableActivity> activities)
    {
        bool[] occupancy = new bool[4];

        foreach (TimetableActivity act in activities)
        {
            if (act.Span is null)
            {
                continue;
            }

            foreach (string slot in act.Span.SlotKeys)
            {
                int index = slot.Trim().ToUpperInvariant() switch
                {
                    "H1" => 0,
                    "H2" => 1,
                    "H3" => 2,
                    "H4" => 3,
                    _ => -1,
                };

                if (index is >= 0 and < 4)
                {
                    occupancy[index] = true;
                }
            }
        }

        return occupancy;
    }

    private static List<int> FindGapSlotIndices(bool[] occupancy)
    {
        int firstIndex = -1;
        for (int i = 0; i < occupancy.Length; i++)
        {
            if (occupancy[i])
            {
                firstIndex = i;
                break;
            }
        }

        int lastIndex = -1;
        for (int i = occupancy.Length - 1; i >= 0; i--)
        {
            if (occupancy[i])
            {
                lastIndex = i;
                break;
            }
        }

        var gaps = new List<int>();
        if (firstIndex < 0 || lastIndex <= firstIndex)
        {
            return gaps;
        }

        for (int i = firstIndex + 1; i < lastIndex; i++)
        {
            if (!occupancy[i])
            {
                gaps.Add(i);
            }
        }

        return gaps;
    }

    private static List<StudentGroupReference> GetStudentTracks(IReadOnlyList<TimetableActivity> activities)
    {
        var classOrder = new List<string>();
        var subgroupsByClass = new Dictionary<string, (List<string> Subgroups, HashSet<string> Seen)>(StringComparer.OrdinalIgnoreCase);

        foreach (TimetableActivity act in activities)
        {
            foreach (StudentGroupReference g in act.StudentGroups)
            {
                if (string.IsNullOrWhiteSpace(g.ClassName))
                {
                    continue;
                }

                if (!subgroupsByClass.TryGetValue(g.ClassName, out var entry))
                {
                    entry = ([], new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    subgroupsByClass[g.ClassName] = entry;
                    classOrder.Add(g.ClassName);
                }

                if (!g.IsWholeClass && !string.IsNullOrWhiteSpace(g.Subgroup) && entry.Seen.Add(g.Subgroup))
                {
                    entry.Subgroups.Add(g.Subgroup);
                }
            }
        }

        var tracks = new List<StudentGroupReference>(classOrder.Count);
        foreach (string cls in classOrder)
        {
            var subgroups = subgroupsByClass[cls].Subgroups;
            if (subgroups.Count == 0)
            {
                tracks.Add(new StudentGroupReference(cls, null));
            }
            else
            {
                foreach (string sg in subgroups)
                {
                    tracks.Add(new StudentGroupReference(cls, sg));
                }
            }
        }

        return tracks;
    }

    private static List<TimetableViolation> CorrelateWithBaseline(
        List<TimetableViolation> candidateViolations,
        IReadOnlyList<TimetableViolation> baselineViolations)
    {
        var baselineMap = baselineViolations
            .GroupBy(v => v.Fingerprint, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var result = new List<TimetableViolation>(candidateViolations.Count);

        foreach (TimetableViolation cv in candidateViolations)
        {
            if (baselineMap.TryGetValue(cv.Fingerprint, out TimetableViolation? bv))
            {
                // Violation existed in baseline
                bool isWorsened = false;

                if (cv.Kind == TimetableViolationKind.MaxDailyWorkloadExceeded)
                {
                    if (cv.OccupiedCount.HasValue && bv.OccupiedCount.HasValue && cv.OccupiedCount.Value > bv.OccupiedCount.Value)
                    {
                        isWorsened = true;
                    }
                }

                result.Add(cv.WithBaselineStatus(isBaseline: true, isWorsened: isWorsened));
            }
            else
            {
                // New violation not present in baseline
                bool isWorsened = cv.Severity == ViolationSeverity.Blocking;
                result.Add(cv.WithBaselineStatus(isBaseline: false, isWorsened: isWorsened));
            }
        }

        return result;
    }
}
