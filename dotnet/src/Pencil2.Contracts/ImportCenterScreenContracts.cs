using System.Text.Json.Serialization;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Common;

namespace Pencil2.Contracts;

/// <summary>Canonical server upload <c>targetKind</c> values per <see cref="ImportKind"/>.</summary>
public static class ImportTargetKinds
{
    public const string MassarRoster = "massar-roster";
    public const string PprTeachers = "ppr-teachers";
    public const string FetTimetable = "fet-timetable";
    public const string Grades = "grades";
    public const string Absences = "absences";
    public const string StudentStatus = "student-status";
    public const string StudentArrivals = "student-arrivals";
    public const string StudentDepartures = "student-departures";

    public static bool IsSupported(ImportKind kind) => kind is
        ImportKind.MassarStudents or
        ImportKind.PprTeachers or
        ImportKind.FetTimetable or
        ImportKind.Grades or
        ImportKind.Absences or
        ImportKind.StudentStatus or
        ImportKind.StudentArrivals or
        ImportKind.StudentDepartures;

    public static string ForKind(ImportKind kind) => kind switch
    {
        ImportKind.MassarStudents => MassarRoster,
        ImportKind.PprTeachers => PprTeachers,
        ImportKind.FetTimetable => FetTimetable,
        ImportKind.Grades => Grades,
        ImportKind.Absences => Absences,
        ImportKind.StudentStatus => StudentStatus,
        ImportKind.StudentArrivals => StudentArrivals,
        ImportKind.StudentDepartures => StudentDepartures,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Import kind is not supported on the server."),
    };
}

/// <summary>
/// Screen-level state snapshot for <c>settings-imports</c> scoped to the active
/// education cycle and session school year.
/// </summary>
public sealed record ImportCenterStateResponse(
    string CycleCode,
    string SchoolYear,
    string? InstitutionCode,
    string? InstitutionName,
    string SchoolYearState,
    DateTime? ReopenUntilUtc,
    int StudentsCount,
    int MinistryTeachersCount,
    bool IsFetTimetableLoaded,
    int? FetTeacherCount,
    int FetUnresolvedTeacherCount,
    int FetUnresolvedSubjectCount,
    int FetUnresolvedSectionCount,
    int GradesCount,
    int AbsencesCount,
    IReadOnlyList<ImportKind> AvailableKinds,
    IReadOnlyList<ImportBatchSummary> Attempts,
    IReadOnlyList<ImportAuditEntryDto> AuditLogs,
    IReadOnlyList<int> UndoableGradeBatchIds);

/// <summary>Projected audit log row returned to the Import Center screen.</summary>
public sealed record ImportAuditEntryDto(
    int Id,
    DateTime UtcAt,
    long? ActorUserId,
    AuditAction Action,
    string EntityType,
    string EntityId,
    string? CycleCode,
    string? AfterJson,
    string? Reason);

/// <summary>Request to run a server-side preview for a staged upload.</summary>
public sealed record ImportCenterStagedPreviewRequest(
    string UploadId,
    ImportKind Kind,
    string? InstitutionCode = null,
    string? InstitutionName = null,
    string? SchoolYear = null,
    string? CycleCode = null);

/// <summary>Server-side preview response for any supported single-file <see cref="ImportKind"/>.</summary>
public sealed record ImportCenterStagedPreviewResponse(
    string Outcome,
    string UploadId,
    ImportKind Kind,
    string FileName,
    string? SourceSha256,
    string CycleCode,
    string SchoolYear,
    string TargetKind,
    string StageToken,
    ImportReviewReport Review)
{
    public const string PreviewOutcome = "preview";

    /// <summary>
    /// Multi-school hosting only: official code of the tenant destination this
    /// preview was built for, so the client can show the destination identity
    /// before an authorized user confirms. Absent in single-school hosting.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DestinationSchoolCode { get; init; }

    /// <summary>
    /// Multi-school hosting only: display name of the tenant destination this
    /// preview was built for. Absent in single-school hosting.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DestinationSchoolName { get; init; }

    /// <summary>
    /// Multi-school hosting only: server destination guard verdict
    /// (<c>Allowed</c>, <c>ConfirmationRequired</c>, <c>BlockedExplicitMismatch</c>).
    /// Absent in single-school hosting.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DestinationStatus { get; init; }

    /// <summary>
    /// Multi-school hosting only: true when the destination's current document
    /// school name is provisional/temporary.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsDestinationSchoolNameProvisional { get; init; }

    /// <summary>
    /// Multi-school hosting only (Directeur): server-verified school document
    /// name suggestion extracted from a file whose official code matches the
    /// destination and whose sheets carry one consistent name. Never saved
    /// automatically during preview.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SchoolNameSuggestionDto? SchoolNameSuggestion { get; init; }
}

/// <summary>
/// Server-verified school document name suggestion shown to an authorized
/// Directeur during preview.
/// </summary>
public sealed record SchoolNameSuggestionDto(
    string CurrentSchoolName,
    string ExtractedSchoolName,
    string SourceLabel,
    bool CanApply);

/// <summary>Explicit Directeur choice for updating the optional document school name at commit.</summary>
public enum SchoolNameUpdateAction
{
    KeepCurrent = 0,
    AdoptExtracted = 1,
    EditManually = 2,
}

/// <summary>Commit-time decision for updating the optional document school name.</summary>
public sealed record SchoolNameUpdateDecisionDto(
    SchoolNameUpdateAction Action,
    string? ManualSchoolName = null);

/// <summary>Request to commit a server-staged import preview.</summary>
public sealed record ImportCenterCommitRequest(
    string StageToken,
    ImportKind Kind,
    string? UploadId = null,
    bool ChangesConfirmed = false,
    ConfirmedCorrectionEnvelope? ConfirmedCorrection = null,
    string? SchoolYear = null,
    string? CycleCode = null,
    SchoolNameUpdateDecisionDto? SchoolNameDecision = null);

/// <summary>Request to commit a server-staged Massar roster preview (<c>students-roster-preview</c>).</summary>
public sealed record MassarRosterStagedCommitRequest(
    string StageToken,
    string? UploadId = null,
    bool ChangesConfirmed = false,
    ConfirmedCorrectionEnvelope? ConfirmedCorrection = null,
    string? SchoolYear = null,
    string? CycleCode = null,
    SchoolNameUpdateDecisionDto? SchoolNameDecision = null);

/// <summary>Server response after committing a staged import.</summary>
public sealed record ImportCenterCommitResponse(
    string Outcome,
    ImportCommitResult Result,
    IReadOnlyList<ImportDepartedStudentDto> DepartedStudents)
{
    public const string CommittedOutcome = "committed";

    /// <summary>New saved document school name when the commit also applied an explicit Directeur identity update.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UpdatedSchoolName { get; init; }
}

/// <summary>Active student present in a covered section whose code was absent from a Massar roster import.</summary>
public sealed record ImportDepartedStudentDto(
    int Id,
    string Code,
    string FullName,
    string? Section);

/// <summary>Structured error envelope carrying an <see cref="ImportFailure"/> for 422 import refusals.</summary>
public sealed record ImportFailureApiErrorResponse(
    string Code,
    string Message,
    string? FailureKind = null,
    string? TraceId = null,
    ImportFailure? Failure = null);

/// <summary>Outcome of a server-side preview call (either <see cref="Preview"/> or structured <see cref="Failure"/>).</summary>
public sealed record ImportCenterPreviewOutcome(
    ImportCenterStagedPreviewResponse? Preview,
    ImportFailure? Failure);

/// <summary>Outcome of a server-side commit call (either <see cref="Commit"/> or structured <see cref="Failure"/>).</summary>
public sealed record ImportCenterCommitOutcome(
    ImportCenterCommitResponse? Commit,
    ImportFailure? Failure);

/// <summary>Bulk departed-student status update request executed server-side after Massar roster commit.</summary>
public sealed record ImportDepartedStatusRequest(
    string SchoolYear,
    IReadOnlyList<ImportDepartedStatusItemDto> Items);

/// <summary>Single departed-student status update item.</summary>
public sealed record ImportDepartedStatusItemDto(
    long StudentId,
    string Status);

/// <summary>Result of applying bulk departed-student status updates.</summary>
public sealed record ImportDepartedStatusResponse(int UpdatedCount);
