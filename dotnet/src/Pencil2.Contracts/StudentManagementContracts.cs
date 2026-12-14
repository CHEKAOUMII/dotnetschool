using System.Text.Json.Serialization;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.Contracts;

/// <summary>
/// Per-call authentication and academic scope headers for student management HTTP requests.
/// </summary>
public sealed record StudentManagementCallScope(
    string? SessionToken,
    string? CycleCode,
    string? SchoolYear,
    string? AppVersion = null)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}

// ---- students-register ----

public sealed record StudentRegisterDetailResponse(
    bool Found,
    StudentDto? Student,
    IReadOnlyList<StudentSectionLevelDto> SectionLevels,
    bool ExistsInAnyCycle = false);

public sealed record StudentCodeIndexResponse
{
    [JsonConstructor]
    public StudentCodeIndexResponse(
        IReadOnlyList<CodeIndexEntry> entries,
        bool studentExistsInAnyCycle = false)
    {
        Entries = entries;
        StudentExistsInAnyCycle = studentExistsInAnyCycle;
    }

    public IReadOnlyList<CodeIndexEntry> Entries { get; init; }

    public bool StudentExistsInAnyCycle { get; init; }

    [JsonIgnore]
    public IReadOnlyDictionary<string, string> CodeCycles { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public StudentCodeIndexResponse(
        IReadOnlyList<CodeIndexEntry> entries,
        IReadOnlyDictionary<string, string> _,
        bool studentExistsInAnyCycle = false)
        : this(entries, studentExistsInAnyCycle) { }
}

public sealed record StudentCodeCycleLookupRequest(
    string SchoolYear,
    IReadOnlyList<string> StudentCodes)
{
    public const int MaxCodes = 10_000;
}

public sealed record StudentCodeCycleLookupResponse(
    IReadOnlyList<string> CodesInOtherCycles);

public sealed record StudentRegisterSaveRequest(
    string SchoolYear,
    long? StudentId,
    IReadOnlyDictionary<string, string?> Fields,
    DateTime? ExpectedUpdatedAt = null,
    ConfirmedCorrectionEnvelope? ConfirmedCorrection = null);

public sealed record StudentRegisterSaveResponse(
    bool Success,
    string? Error,
    long StudentId,
    int Updated,
    DateTime? UpdatedAt,
    long ConfigVersion);

public sealed record StudentArchiveConflictError(
    string Code,
    string Message,
    string? FailureKind,
    string? TraceId,
    long MatchId,
    DateTime? ArchivedAt);

public sealed record StudentRegisterDeleteRequest(
    string SchoolYear,
    long StudentId);

public sealed record StudentRegisterDeleteResponse(
    bool Success,
    string? Error,
    int Deleted,
    long ConfigVersion);

// ---- students-movement ----

public sealed record StudentMovementsResponse(
    IReadOnlyList<StudentMovementRow> Rows,
    MovementStats Stats);

public sealed record StudentMovementRecordRequest(
    string SchoolYear,
    string StudentCode,
    string MovementType,
    string? FromSection,
    string? ToSection,
    string MovementDate,
    string? Notes);

public sealed record StudentMovementRecordResponse(
    bool Success,
    long ConfigVersion);

public sealed record StudentMovementCorrectionSnapshotResponse(
    StudentMovementCorrectionSnapshot Snapshot,
    IReadOnlyList<string> CanonicalSections);

public sealed record StudentMovementCorrectHttpRequest(
    int MovementId,
    int StudentId,
    string StudentCode,
    string SchoolYear,
    string CycleCode,
    MovementType ExpectedMovementType,
    string? ExpectedFromSection,
    string? ExpectedToSection,
    DateOnly ExpectedMovementDate,
    string? ExpectedNotes,
    DateTime? ExpectedMovementUpdatedAt,
    MovementType ProposedMovementType,
    string? ProposedFromSection,
    string? ProposedToSection,
    DateOnly ProposedMovementDate,
    string? ProposedNotes,
    string? ExpectedStudentSection,
    StudentStatus ExpectedStudentStatus,
    DateTime? ExpectedStudentUpdatedAt,
    string? ProposedStudentSection,
    StudentStatus ProposedStudentStatus,
    bool EnrollmentExplicitlyReviewed,
    string ExpectedTimelineHash,
    string ExpectedMovementHash,
    string ExpectedStudentHash,
    ConfirmedCorrectionEnvelope ConfirmedCorrection);

public sealed record StudentMovementCorrectResponse(
    bool Success,
    long ConfigVersion);

// ---- students-status ----

public sealed record StudentStatusQueryRequest(
    string SchoolYear,
    string? CycleCode = null,
    string? Status = null,
    string? Section = null,
    string? SearchTerm = null);

public sealed record StudentStatusBulkItemDto(
    long StudentId,
    string Status);

public sealed record StudentStatusBulkUpdateRequest(
    string SchoolYear,
    IReadOnlyList<StudentStatusBulkItemDto> Items);

public sealed record StudentStatusBulkUpdateResponse(
    int Updated,
    long ConfigVersion);

// ---- students-files ----

public sealed record StudentFilesResponse(
    IReadOnlyList<StudentFileRow> Rows);

public sealed record StudentFileToggleRequest(
    string SchoolYear,
    string StudentCode,
    string DocKey,
    bool IsPresent);

public sealed record StudentFileBulkUpsertRequest(
    string SchoolYear,
    IReadOnlyList<FileUpsertItem> Items);

public sealed record StudentFileMutationResponse(
    bool Success,
    long ConfigVersion);

public sealed record StudentFileCorrectHttpRequest(
    int StudentId,
    string StudentCode,
    string SchoolYear,
    string CycleCode,
    string DocKey,
    bool ProposedIsPresent,
    DateTime? ExpectedUpdatedAt,
    string ExpectedStateHash,
    ConfirmedCorrectionEnvelope ConfirmedCorrection);
