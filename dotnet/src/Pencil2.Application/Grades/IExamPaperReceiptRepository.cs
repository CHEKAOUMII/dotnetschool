using Pencil2.Domain.Grades;

namespace Pencil2.Application.Grades;

/// <summary>Teaching assignment projection used for exam paper receipt tracking.</summary>
public sealed record ExamPaperTrackingAssignmentSource(
    int AssignmentId,
    int TeacherId,
    string TeacherName,
    string SchoolYear,
    string CycleCode,
    string? LevelCode,
    string? LevelLabel,
    string? Section,
    string? SubjectCode,
    string? SubjectLabel,
    string Confidence,
    bool IsActive);

/// <summary>Active section projection used to detect sections without assignments.</summary>
public sealed record ExamPaperTrackingSectionInfo(
    string SectionCode,
    string? LevelCode,
    string? LevelLabel);

/// <summary>Read-model snapshot loaded for a single (schoolYear, cycleCode, semester) scope.</summary>
public sealed record ExamPaperTrackingSnapshotData(
    IReadOnlyList<ExamPaperTrackingAssignmentSource> Assignments,
    IReadOnlyList<ExamPaperTrackingSectionInfo> ActiveSections,
    IReadOnlyList<ExamPaperReceipt> Receipts,
    IReadOnlyDictionary<int, IReadOnlyList<ExamPaperReceiptEvent>> EventsByReceiptId);

/// <summary>Command to record initial (or re-received after revert) exam paper receipt.</summary>
public sealed record RecordExamPaperReceiptCommand(
    string SchoolYear,
    string CycleCode,
    string Semester,
    string Section,
    string? LevelCode,
    string SubjectCode,
    string SubjectLabel,
    int AssignmentId,
    int TeacherId,
    string TeacherNameSnapshot,
    int ExamNumber,
    int ExpectedExamCount,
    long ActorUserId,
    string ActorUserName,
    DateTime? ExpectedUpdatedAt);

/// <summary>Command to correct an existing exam paper receipt with mandatory reason.</summary>
public sealed record CorrectExamPaperReceiptCommand(
    int ReceiptId,
    string SchoolYear,
    string CycleCode,
    string TargetStatus,
    string Reason,
    int CurrentExpectedExamCount,
    long ActorUserId,
    string ActorUserName,
    DateTime ExpectedUpdatedAt);

/// <summary>Outcome of recording or correcting an exam paper receipt.</summary>
public sealed record ExamPaperReceiptMutationResult(
    bool Ok,
    bool IsConflict,
    string? ErrorCode,
    string? ErrorMessage,
    ExamPaperReceipt? Receipt,
    IReadOnlyList<ExamPaperReceiptEvent> Events);

/// <summary>Persistence port for exam paper receipt tracking (implemented in Infrastructure).</summary>
public interface IExamPaperReceiptRepository
{
    Task<ExamPaperTrackingSnapshotData> LoadScopeDataAsync(
        string schoolYear,
        string cycleCode,
        string semester,
        CancellationToken ct = default);

    Task<ExamPaperReceiptMutationResult> RecordReceiptAsync(
        RecordExamPaperReceiptCommand command,
        CancellationToken ct = default);

    Task<ExamPaperReceiptMutationResult> CorrectReceiptAsync(
        CorrectExamPaperReceiptCommand command,
        CancellationToken ct = default);
}
