using Pencil2.Domain.Common;

namespace Pencil2.Domain.Grades;

/// <summary>Persisted status values for an exam paper receipt record.</summary>
public static class ExamPaperReceiptStatus
{
    public const string Received = "received";
    public const string RevertedToPending = "reverted_to_pending";

    public static readonly IReadOnlyList<string> All = [Received, RevertedToPending];

    public static bool IsValid(string? status) =>
        status is Received or RevertedToPending;
}

/// <summary>
/// Persisted receipt state for one expected periodic exam paper (فرض) belonging to
/// a teaching assignment in a specific school year, cycle, semester, section, and subject.
/// Completely independent from grade entry or grade import.
/// </summary>
public sealed class ExamPaperReceipt : AuditableEntity, IAudited, ICycleScoped
{
    public string SchoolYear { get; set; } = string.Empty;

    public string? CycleCode { get; set; } = string.Empty;

    /// <summary>Term/semester code ("1" or "2").</summary>
    public string Semester { get; set; } = string.Empty;

    public string Section { get; set; } = string.Empty;

    public string? LevelCode { get; set; }

    public string SubjectCode { get; set; } = string.Empty;

    public string SubjectLabel { get; set; } = string.Empty;

    public int AssignmentId { get; set; }

    public int TeacherId { get; set; }

    public string TeacherNameSnapshot { get; set; } = string.Empty;

    /// <summary>1-based exam number (1..12).</summary>
    public int ExamNumber { get; set; }

    /// <summary>Expected exam count resolved at the time of recording/correction.</summary>
    public int ExpectedExamCountAtRecord { get; set; }

    public string Status { get; set; } = ExamPaperReceiptStatus.Received;

    public DateTime ReceivedAt { get; set; }

    public long RecordedByUserId { get; set; }

    public string RecordedByUserName { get; set; } = string.Empty;

    public DateTime? CorrectedAt { get; set; }

    public long? CorrectedByUserId { get; set; }

    public string? CorrectedByUserName { get; set; }

    public string? CorrectionReason { get; set; }
}
