// M10 small domains: inspectors, school events, system tags, notifications.
// Spec: main/ipc/inspectors.js, main/repos/inspectors.js + school-events.js,
// main/ipc/system-tags.js + notifications.js. Notifications are local in-app only (§9.2.8).
// Inspectors and system tags are reshaped for the staff-section rebuild (§4.1):
// inspectors follow the legacy `inspectors` table (schema.final.sql L236) with soft
// delete + audit (Q5); system tags follow `system_tags_v3` (L844) — one general row
// per note plus one row per @mention sharing a note_group, hard-deleted by group.

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Teachers;

/// <summary>
/// Inspector (legacy <c>inspectors</c>). <see cref="FullName"/> stays computed
/// <c>last + " " + first</c> like the legacy list. Dates stay TEXT-shaped strings
/// for legacy parity; display only.
/// </summary>
public sealed class Inspector : AuditableEntity
{
    public string SchoolYear { get; set; } = string.Empty;

    public string LastName { get; set; } = string.Empty;

    public string FirstName { get; set; } = string.Empty;

    public string FullName => string.Concat(LastName, " ", FirstName);

    /// <summary>Legacy <c>specialty</c> (subject label; junk spreadsheet names are filtered in the service).</summary>
    public string Specialty { get; set; } = string.Empty;

    public string? Phone { get; set; }

    public string? Email { get; set; }

    /// <summary>Legacy values: 'نشط' / 'غير نشط'.</summary>
    public string Status { get; set; } = "نشط";

    public string? LastVisitDate { get; set; }

    public string? Notes { get; set; }
}

public sealed class SchoolEvent
{
    public int Id { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateOnly? Date { get; set; }
    public string? Description { get; set; }
}

/// <summary>
/// Daily-log tag/note row (legacy <c>system_tags_v3</c>). One note = one general row
/// (EntityType "general") plus one row per @mention (EntityType teacher/inspector/
/// section/subject) sharing the same <see cref="NoteGroup"/> UUID. Notes are
/// hard-deleted by group (audited via the audit interceptor), never soft-deleted.
/// </summary>
public sealed class SystemTag : AuditableEntity
{
    public DateOnly TagDate { get; set; }

    /// <summary>Legacy check constraint: teacher | section | general | inspector | subject.</summary>
    public string EntityType { get; set; } = "general";

    public int? EntityId { get; set; }

    public string EntityName { get; set; } = string.Empty;

    /// <summary>One of the 18 legacy tag keys (SystemTagTypes).</summary>
    public string TagKey { get; set; } = string.Empty;

    public string TagLabel { get; set; } = string.Empty;

    /// <summary>Contextual detail per TagDetailConfig; event time is encoded "time::HH:MM|title" for import compatibility.</summary>
    public string? Details { get; set; }

    public string SchoolYear { get; set; } = string.Empty;

    /// <summary>UUID string binding the general row to its mention rows.</summary>
    public string? NoteGroup { get; set; }

    public string? NoteText { get; set; }
}

public sealed class Notification
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Body { get; set; }
    public string? Mention { get; set; }
    public long? ActorUserId { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; }
}
