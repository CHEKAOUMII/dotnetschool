// F15: audit actions. Stored as TEXT in audit_log.action.

namespace Pencil2.Domain.Common;

public enum AuditAction
{
    Created = 0,
    Updated = 1,
    Deleted = 2,
    Restored = 3,
    Imported = 4,

    /// <summary>Task 21 / D-RF9: one row per retention purge, recording the deleted count.</summary>
    Purged = 5,

    /// <summary>
    /// A print queue accepted a job, or an export file finished writing.
    /// The stored name is "Output" (6 characters) and fits the existing action column.
    /// </summary>
    Output = 6,

    /// <summary>The roster row was archived. The stored name is "Archived" and fits the 16-character action column.</summary>
    Archived = 7,

    /// <summary>
    /// A Directeur ended every session of one account. The stored name is
    /// "SessionsRevoked" (15 characters) and fits the existing action column.
    /// </summary>
    SessionsRevoked = 8,
}
