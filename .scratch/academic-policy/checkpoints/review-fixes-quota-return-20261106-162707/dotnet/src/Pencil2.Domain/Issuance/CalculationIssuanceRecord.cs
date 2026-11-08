using Pencil2.Domain.Common;

namespace Pencil2.Domain.Issuance;

/// <summary>
/// Status of an academic calculation issuance record across the print submission lifecycle.
/// </summary>
public static class CalculationIssuanceStatus
{
    public const string Prepared = "prepared";
    public const string Submitted = "submitted";
    public const string Cancelled = "cancelled";
    public const string Failed = "failed";
}

/// <summary>
/// Immutable durable evidence of academic calculations printed or issued for a student.
/// Captures minimal academic calculation snapshot and provenance without personal, health,
/// or socioeconomic tabs.
/// </summary>
public sealed class CalculationIssuanceRecord : AuditableEntity, IAudited
{
    public string IssuanceKey { get; set; } = string.Empty;
    public string DocumentSchoolYear { get; set; } = string.Empty;
    public string DataSchoolYear { get; set; } = string.Empty;
    public string CycleCode { get; set; } = string.Empty;
    public string StudentCode { get; set; } = string.Empty;
    public int? StudentId { get; set; }
    public string? StudentName { get; set; }

    public int? RuleSetId { get; set; }
    public int? RuleRevision { get; set; }
    public string? Algorithm { get; set; }

    public DateOnly? ReferenceDate { get; set; }
    public string? ReferenceDateSource { get; set; }
    public string? ReferenceDateLabel { get; set; }

    public string Status { get; set; } = CalculationIssuanceStatus.Prepared;
    public bool IsBlank { get; set; }
    public bool IsLegacy { get; set; }
    public bool IsProvisional { get; set; }

    public double? GeneralAverage { get; set; }
    public double? Term1Average { get; set; }
    public double? Term2Average { get; set; }
    public string? PassingText { get; set; }
    public string? Mention { get; set; }

    public string GradingSnapshotJson { get; set; } = "{}";
    public string GradingSnapshotHash { get; set; } = string.Empty;

    public string? Destination { get; set; }
    public string ActorUserId { get; set; } = string.Empty;
    public string? ActorName { get; set; }

    public DateTime PreparedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public string? FailureReason { get; set; }
}
