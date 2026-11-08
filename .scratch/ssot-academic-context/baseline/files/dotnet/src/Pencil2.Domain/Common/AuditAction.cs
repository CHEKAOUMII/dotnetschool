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
}
