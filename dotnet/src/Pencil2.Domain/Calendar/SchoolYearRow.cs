using Pencil2.Domain.Common;

namespace Pencil2.Domain.Calendar;

/// <summary>
/// Persistent audited entity for school_years table (D-SA1).
/// </summary>
public sealed class SchoolYearRow : AuditableEntity, IAudited
{
    public string SchoolYear { get; set; } = string.Empty;

    public SchoolYearState State { get; set; } = SchoolYearState.Preparing;

    public DateOnly StartDate { get; set; }

    public DateOnly EndDate { get; set; }

    public DateTime? ClosedAt { get; set; }

    public long? ReopenedByUserId { get; set; }

    public DateTime? ReopenedAt { get; set; }

    public DateTime? ReopenUntil { get; set; }

    public string? ReopenReason { get; set; }
}
