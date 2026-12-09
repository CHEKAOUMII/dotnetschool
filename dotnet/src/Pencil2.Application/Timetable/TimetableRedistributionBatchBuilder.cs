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

public sealed record RedistributionBatchRequest(
    TimetableDocument DraftDocument,
    IReadOnlyList<TimetableRedistributionRow> Rows,
    IReadOnlyDictionary<string, RedistributionCandidateTeacher> Reassignments,
    ITimetableValidator Validator,
    TimetableDocument? BaselineDocument = null,
    OtherCycleOccupancy? OtherCycles = null,
    TimetableValidationPolicy? Policy = null);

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
    public static TimetableRedistributionBatchResult BuildBatch(RedistributionBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.DraftDocument);
        ArgumentNullException.ThrowIfNull(request.Rows);
        ArgumentNullException.ThrowIfNull(request.Reassignments);
        ArgumentNullException.ThrowIfNull(request.Validator);

        if (request.Reassignments.Count == 0)
        {
            TimetableValidationResult initialValidation = request.Validator.Validate(
                request.DraftDocument, request.BaselineDocument, request.OtherCycles, request.Policy);
            return TimetableRedistributionBatchResult.Empty(request.DraftDocument, initialValidation);
        }

        var (beforeActivities, afterActivities, changedRowsCount) = CollectActivityUpdates(
            request.DraftDocument, request.Rows, request.Reassignments);
        if (afterActivities.Count == 0)
        {
            TimetableValidationResult initialValidation = request.Validator.Validate(
                request.DraftDocument, request.BaselineDocument, request.OtherCycles, request.Policy);
            return TimetableRedistributionBatchResult.Empty(request.DraftDocument, initialValidation);
        }

        TimetableDocument candidate = BuildCandidateDocument(request.DraftDocument, afterActivities);
        TimetableValidationResult validation = request.Validator.Validate(
            candidate,
            request.BaselineDocument ?? request.DraftDocument,
            request.OtherCycles,
            request.Policy);

        return CreateValidationResult(validation, beforeActivities, afterActivities, candidate, changedRowsCount);
    }

    private static (List<TimetableActivity> Before, List<TimetableActivity> After, int ChangedRowsCount) CollectActivityUpdates(
        TimetableDocument draftDocument,
        IReadOnlyList<TimetableRedistributionRow> rows,
        IReadOnlyDictionary<string, RedistributionCandidateTeacher> reassignments)
    {
        var rowByRowKey = rows.ToDictionary(r => r.RowKey, StringComparer.OrdinalIgnoreCase);
        var activityById = draftDocument.Activities.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var beforeActivities = new List<TimetableActivity>();
        var afterActivities = new List<TimetableActivity>();
        int changedRowsCount = 0;

        foreach (var (rowKey, targetTeacher) in reassignments)
        {
            if (!rowByRowKey.TryGetValue(rowKey, out TimetableRedistributionRow? row)
                || row.IsAssignedTo(targetTeacher))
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
                if (activityById.TryGetValue(activityId, out TimetableActivity? originalActivity))
                {
                    beforeActivities.Add(originalActivity);
                    afterActivities.Add(originalActivity.WithTeacher(targetTeacher.TeacherKey, targetTeacherIdentity));
                }
            }
        }

        return (beforeActivities, afterActivities, changedRowsCount);
    }

    private static TimetableDocument BuildCandidateDocument(
        TimetableDocument draftDocument,
        IReadOnlyList<TimetableActivity> afterActivities)
    {
        // Replacing all affected activities at once allows valid simultaneous swaps to validate cleanly.
        TimetableDocument candidate = draftDocument.Clone();
        var candidateActivities = candidate.Activities.ToList();
        var updateMap = afterActivities.ToDictionary(a => a.Id, StringComparer.Ordinal);

        for (int i = 0; i < candidateActivities.Count; i++)
        {
            if (updateMap.TryGetValue(candidateActivities[i].Id, out TimetableActivity? updated))
            {
                candidateActivities[i] = updated;
            }
        }

        candidate.Activities = candidateActivities;
        candidate.TeacherMetaByKey = candidate.TeacherMetadataWithResolvedActivities();
        candidate.Timetables = TimetableDocumentCodec.BuildTimetablesProjection(candidate);
        return candidate;
    }

    private static TimetableRedistributionBatchResult CreateValidationResult(
        TimetableValidationResult validation,
        List<TimetableActivity> beforeActivities,
        List<TimetableActivity> afterActivities,
        TimetableDocument candidate,
        int changedRowsCount)
    {
        if (!validation.IsValid)
        {
            var conflicts = validation.BlockingViolations
                .Where(v => !v.IsBaseline || v.IsWorsened)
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
