namespace Pencil2.Domain.Grades;

/// <summary>Action kinds for exam paper receipt provenance events.</summary>
public static class ExamPaperReceiptEventActions
{
    public const string Recorded = "recorded";
    public const string Corrected = "corrected";

    public static readonly IReadOnlyList<string> All = [Recorded, Corrected];

    public static bool IsValid(string? action) =>
        action is Recorded or Corrected;
}

/// <summary>
/// Immutable append-only event capturing each receipt recording or correction
/// (timestamp, actor, previous/new status, and reason).
/// </summary>
public sealed class ExamPaperReceiptEvent
{
    public int Id { get; set; }

    public int ReceiptId { get; set; }

    public string SchoolYear { get; set; } = string.Empty;

    public string CycleCode { get; set; } = string.Empty;

    public string Action { get; set; } = ExamPaperReceiptEventActions.Recorded;

    public string? PreviousStatus { get; set; }

    public string NewStatus { get; set; } = string.Empty;

    public long ActorUserId { get; set; }

    public string ActorUserName { get; set; } = string.Empty;

    public DateTime OccurredAt { get; set; }

    public string? Reason { get; set; }
}
