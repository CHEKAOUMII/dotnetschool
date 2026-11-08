// Step 2b: unresolved-reference worklist entity (doc §4, contract C3).
// One row per (entity_type, entity_row_id, column_name); the store upsert is
// status-preserving (re-runs never duplicate or resurrect reviewed rows).
// No raw_* columns on entity tables — unmatched raw text lives here.
using Pencil2.Domain.Common;

namespace Pencil2.Domain.Lookups;

/// <summary>Review statuses for <see cref="UnresolvedReference"/>.</summary>
public static class UnresolvedStatus
{
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
}

/// <summary>
/// A lookup reference that failed to resolve during import. The owner entity row
/// still loads (reference NULL); fact rows meaningless without the lookup are
/// quarantined and recorded here too. UNIQUE(entity_type, entity_row_id, column_name).
/// </summary>
public sealed class UnresolvedReference : AuditableEntity
{
    public string EntityType { get; set; } = string.Empty;

    public long EntityRowId { get; set; }

    public string ColumnName { get; set; } = string.Empty;

    public string RawText { get; set; } = string.Empty;

    public string? SuggestedCanonical { get; set; }

    public double? Score { get; set; }

    public string Status { get; set; } = UnresolvedStatus.Pending;

    public string? ReviewedBy { get; set; }

    public DateTime? ReviewedAt { get; set; }
}
