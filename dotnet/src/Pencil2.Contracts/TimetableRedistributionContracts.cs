namespace Pencil2.Contracts;

/// <summary>Explicit per-request session headers copied from the active pilot session.</summary>
public sealed record TimetableRedistributionCallScope(
    string? SessionToken,
    string? CycleCode,
    string? SchoolYear,
    string AppVersion)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}

/// <summary>
/// Single-round-trip redistribution workspace payload scoped to the active education cycle
/// and session school year, including raw timetable JSON, concurrency tokens, cross-cycle
/// occupancy, active cycle-eligible candidate teachers, and write-guard status.
/// </summary>
public sealed record TimetableRedistributionWorkspaceResponse(
    string CycleCode,
    string SchoolYear,
    bool HasTimetable,
    string? DataJson,
    string? PolicyJson,
    int Revision,
    string? GenerationId,
    OtherCycleOccupancyDto OtherCycleOccupancy,
    IReadOnlyList<RedistributionCandidateTeacherDto> CandidateTeachers,
    bool IsReadOnly,
    string? ReadOnlyReason,
    bool CanSyncGrades);

/// <summary>Teacher slot occupancy record from another education cycle in the same school year.</summary>
public sealed record OtherCycleTeacherSlotDto(
    string CycleCode,
    string Day,
    int Period,
    string SlotKey,
    int? TeacherId,
    string TeacherKey,
    string? TeacherDisplayName = null,
    string? ActivityId = null,
    string? SourceActivityId = null,
    string? SubjectName = null,
    string? ClassName = null,
    string? Room = null,
    string? SourceDocumentHash = null);

/// <summary>Room slot occupancy record from another education cycle in the same school year.</summary>
public sealed record OtherCycleRoomSlotDto(
    string CycleCode,
    string Day,
    int Period,
    string SlotKey,
    string NormalizedRoomKey,
    string OriginalRoomLabel,
    string? ActivityId = null,
    string? TeacherKey = null,
    string? SubjectName = null,
    string? ClassName = null);

/// <summary>Structured timetable validation diagnostic emitted during cross-cycle occupancy inspection.</summary>
public sealed record TimetableDiagnosticDto(
    string Code,
    string Message,
    bool IsIncompleteCheck = false,
    string? CycleCode = null,
    string? TeacherKey = null,
    string? Room = null);

/// <summary>Serializable cross-cycle teacher and room occupancy snapshot.</summary>
public sealed record OtherCycleOccupancyDto(
    IReadOnlyList<OtherCycleTeacherSlotDto> TeacherSlots,
    IReadOnlyList<OtherCycleRoomSlotDto> RoomSlots,
    IReadOnlyList<TimetableDiagnosticDto> IncompleteCheckDiagnostics,
    IReadOnlyList<string> ActiveCycleCodes);

/// <summary>Candidate teacher eligible for redistribution in the active cycle and school year.</summary>
public sealed record RedistributionCandidateTeacherDto(
    int? TeacherId,
    string TeacherKey,
    string DisplayName,
    string? SpecialtySubject,
    bool IsAlternativeSpecialty,
    string? Warning = null);

/// <summary>Student group reference participating in a candidate redistribution row.</summary>
public sealed record TimetableStudentGroupDto(
    string ClassName,
    string? Subgroup,
    string OriginalLabel);

/// <summary>One candidate row reassignment submitted for server-side grade impact evaluation.</summary>
public sealed record GradeImpactCandidateDto(
    string ClassName,
    string SubjectCode,
    string? SubjectName,
    string OldTeacherKey,
    int? OldTeacherId,
    string? OldTeacherName,
    string NewTeacherKey,
    int? NewTeacherId,
    string? NewTeacherName,
    IReadOnlyList<TimetableStudentGroupDto>? StudentGroups,
    IReadOnlyList<string>? AttributableStudentCodes,
    IReadOnlyList<int> SelectedSemesters);

/// <summary>Batch request evaluating grade reassignment impact for pending redistribution rows.</summary>
public sealed record TimetableGradeImpactRequest(
    string SchoolYear,
    string? CycleCode,
    IReadOnlyList<GradeImpactCandidateDto> Candidates);

/// <summary>Evaluated grade synchronization eligibility and previewed record IDs for one row.</summary>
public sealed record GradeSyncReviewItemDto(
    string ClassName,
    string SubjectCode,
    string? SubjectName,
    string OldTeacherKey,
    int? OldTeacherId,
    string? OldTeacherName,
    string NewTeacherKey,
    int? NewTeacherId,
    string? NewTeacherName,
    IReadOnlyList<int> SelectedSemesters,
    int MatchedRecordsCount,
    IReadOnlyList<int> PreviewedGradeIds,
    bool CanSync,
    bool IsSubgroupAmbiguous,
    bool IsPermissionDenied,
    string? Reason,
    IReadOnlyList<string>? AttributableStudentCodes = null);

/// <summary>Response containing evaluated grade-impact items scoped to the active cycle and school year.</summary>
public sealed record TimetableGradeImpactResponse(
    string CycleCode,
    string SchoolYear,
    IReadOnlyList<GradeSyncReviewItemDto> Items);

/// <summary>Reviewed grade synchronization intent transmitted with a redistribution save request.</summary>
public sealed record TimetableGradeSyncIntentDto(
    string Id,
    string ClassName,
    string SubjectCode,
    string OldTeacherKey,
    string NewTeacherKey,
    IReadOnlyList<int> Semesters,
    int RecordsCount,
    DateTimeOffset Timestamp,
    string? SubjectName = null,
    string? OldTeacherName = null,
    string? NewTeacherName = null,
    string? Details = null,
    int? OldTeacherId = null,
    int? NewTeacherId = null,
    IReadOnlyList<int>? PreviewedGradeIds = null,
    IReadOnlyList<string>? AttributableStudentCodes = null,
    bool IsSubgroupExcluded = false,
    string? ExclusionReason = null);

/// <summary>Idempotent, optimistic-concurrency-checked redistribution save payload.</summary>
public sealed record TimetableRedistributionSaveRequest(
    string SchoolYear,
    string? CycleCode,
    string DataJson,
    int? ExpectedRevision,
    string? ExpectedGenerationId,
    string? PolicyJson = null,
    bool UpdateSchoolPolicy = false,
    bool IsRedistribution = true,
    string? ChangeSummary = null,
    IReadOnlyList<TimetableGradeSyncIntentDto>? GradeSyncIntents = null,
    OtherCycleOccupancyDto? BaselineOtherCycles = null,
    ConfirmedCorrectionEnvelope? ConfirmedCorrection = null);

/// <summary>Response returned on a committed redistribution save (or idempotent replay).</summary>
public sealed record TimetableRedistributionSaveResponse(
    int NewRevision,
    string NewGenerationId,
    string OperationId,
    long ConfigVersion);
