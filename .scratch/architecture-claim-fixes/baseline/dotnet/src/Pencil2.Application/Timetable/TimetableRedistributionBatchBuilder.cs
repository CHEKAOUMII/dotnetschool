namespace Pencil2.Application.Timetable;

/// <summary>
/// Result of building and validating a timetable redistribution batch.
/// </summary>
public sealed record TimetableRedistributionBatchResult
{
    public bool Success { get; }
    public TimetableChangeSet? ChangeSet { get; }
    public TimetableValidationResult ValidationResult { get; }
    public IReadOnlyList<string> Conflicts { get; }
    public IReadOnlyList<TimetableActivity> BeforeActivities { get; }
    public IReadOnlyList<TimetableActivity> AfterActivities { get; }
    public TimetableDocument CandidateDocument { get; }

    private TimetableRedistributionBatchResult(
        bool success,
        TimetableChangeSet? changeSet,
        TimetableValidationResult validationResult,
        IReadOnlyList<string> conflicts,
        IReadOnlyList<TimetableActivity> beforeActivities,
        IReadOnlyList<TimetableActivity> afterActivities,
        TimetableDocument candidateDocument)
    {
        Success = success;
        ChangeSet = changeSet;
        ValidationResult = validationResult;
        Conflicts = conflicts;
        BeforeActivities = beforeActivities;
        AfterActivities = afterActivities;
        CandidateDocument = candidateDocument;
    }

    public static TimetableRedistributionBatchResult Accepted(
        TimetableChangeSet changeSet,
        TimetableValidationResult validationResult,
        IReadOnlyList<TimetableActivity> before,
        IReadOnlyList<TimetableActivity> after,
        TimetableDocument candidate) =>
        new(
            success: true,
            changeSet: changeSet,
            validationResult: validationResult,
            conflicts: [],
            beforeActivities: before,
            afterActivities: after,
            candidateDocument: candidate);

    public static TimetableRedistributionBatchResult Rejected(
        TimetableValidationResult validationResult,
        IReadOnlyList<string> conflicts,
        IReadOnlyList<TimetableActivity> before,
        IReadOnlyList<TimetableActivity> after,
        TimetableDocument candidate) =>
        new(
            success: false,
            changeSet: null,
            validationResult: validationResult,
            conflicts: conflicts,
            beforeActivities: before,
            afterActivities: after,
            candidateDocument: candidate);

    public static TimetableRedistributionBatchResult Empty(
        TimetableDocument document,
        TimetableValidationResult validationResult) =>
        new(
            success: true,
            changeSet: null,
            validationResult: validationResult,
            conflicts: [],
            beforeActivities: [],
            afterActivities: [],
            candidateDocument: document);
}

/// <summary>
/// Whole-week subgroup-aware redistribution batch builder.
/// 
/// Key fixes over legacy redistribution:
/// 1. Conceptually removes all affected original assignments BEFORE validating target teacher slots,
///    enabling valid simultaneous teacher swaps (Teacher A &lt;-&gt; Teacher B) to succeed.
/// 2. Treats subgroups (G1, G2) as distinct independent rows and validates parallel assignments,
///    rejecting collisions when both groups are reassigned to the same teacher without overwriting either group.
/// 3. Preserves all activity identities, student groups, subjects, spans, rooms, duration, and metadata.
/// </summary>
public static class TimetableRedistributionBatchBuilder
{
    public static TimetableRedistributionBatchResult BuildBatch(
        TimetableDocument draftDocument,
        IReadOnlyList<TimetableRedistributionRow> rows,
        IReadOnlyDictionary<string, RedistributionCandidateTeacher> reassignments,
        ITimetableValidator validator,
        TimetableDocument? baselineDocument = null,
        OtherCycleOccupancy? otherCycles = null,
        TimetableValidationPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(draftDocument);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(reassignments);
        ArgumentNullException.ThrowIfNull(validator);

        if (reassignments.Count == 0)
        {
            var initialValidation = validator.Validate(draftDocument, baselineDocument, otherCycles, policy);
            return TimetableRedistributionBatchResult.Empty(draftDocument, initialValidation);
        }

        var rowByRowKey = rows.ToDictionary(r => r.RowKey, StringComparer.OrdinalIgnoreCase);
        var activityById = draftDocument.Activities.ToDictionary(a => a.Id, StringComparer.Ordinal);

        var beforeActivities = new List<TimetableActivity>();
        var afterActivities = new List<TimetableActivity>();
        int changedRowsCount = 0;

        foreach (var (rowKey, targetTeacher) in reassignments)
        {
            if (!rowByRowKey.TryGetValue(rowKey, out var row))
            {
                continue;
            }

            // Check if this assignment actually changes the teacher
            if (row.PrimaryTeacherKey is not null
                && string.Equals(row.PrimaryTeacherKey, targetTeacher.TeacherKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            changedRowsCount++;
            var targetTeacherIdentity = new TeacherIdentity(
                teacherKey: targetTeacher.TeacherKey,
                teacherId: targetTeacher.TeacherId,
                displayName: targetTeacher.DisplayName,
                teacherName: targetTeacher.DisplayName,
                matchStatus: targetTeacher.TeacherId.HasValue ? "db" : "unmatched");

            foreach (string activityId in row.ActivityIds)
            {
                if (activityById.TryGetValue(activityId, out var originalActivity))
                {
                    beforeActivities.Add(originalActivity);
                    var updated = originalActivity.WithTeacher(targetTeacher.TeacherKey, targetTeacherIdentity);
                    afterActivities.Add(updated);
                }
            }
        }

        if (afterActivities.Count == 0)
        {
            var initialValidation = validator.Validate(draftDocument, baselineDocument, otherCycles, policy);
            return TimetableRedistributionBatchResult.Empty(draftDocument, initialValidation);
        }

        // Build candidate document by replacing all affected activities simultaneously.
        // Conceptually, this removes old teacher assignments and applies target teacher assignments
        // in ONE step before checking constraints, which allows valid simultaneous swaps to validate cleanly!
        var candidate = draftDocument.Clone();
        var candidateActivities = candidate.Activities.ToList();
        var updateMap = afterActivities.ToDictionary(a => a.Id, StringComparer.Ordinal);

        for (int i = 0; i < candidateActivities.Count; i++)
        {
            if (updateMap.TryGetValue(candidateActivities[i].Id, out var updated))
            {
                candidateActivities[i] = updated;
            }
        }

        candidate.Activities = candidateActivities;
        candidate.TeacherMetaByKey = candidate.TeacherMetadataWithResolvedActivities();
        candidate.Timetables = TimetableDocumentCodec.BuildTimetablesProjection(candidate);

        // Validate full candidate state against validator, baseline, other-cycle occupancy, and policy
        var validation = validator.Validate(candidate, baselineDocument ?? draftDocument, otherCycles, policy);

        if (!validation.IsValid)
        {
            var conflicts = validation.BlockingViolations
                .Select(v => v.Message)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            return TimetableRedistributionBatchResult.Rejected(
                validationResult: validation,
                conflicts: conflicts,
                before: beforeActivities,
                after: afterActivities,
                candidate: candidate);
        }

        var changeSet = TimetableChangeSet.Redistribution(
            beforeActivities: beforeActivities,
            afterActivities: afterActivities,
            resourceLabel: "Redistribution",
            description: $"Redistribute {afterActivities.Count} lessons across {changedRowsCount} assignments");

        return TimetableRedistributionBatchResult.Accepted(
            changeSet: changeSet,
            validationResult: validation,
            before: beforeActivities,
            after: afterActivities,
            candidate: candidate);
    }
}
