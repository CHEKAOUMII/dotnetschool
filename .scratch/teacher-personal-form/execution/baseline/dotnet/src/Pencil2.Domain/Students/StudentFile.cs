// M1 Students — administrative-file checklist entity.
// Electron behavior ported from: main/repos/student-files.js, main/db/schema.js.
// Unique key: (student_id, doc_key, school_year); writes are upserts guarded by
// owner-cycle: a row whose student belongs to another cycle is skipped, never moved.

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Students;

/// <summary>
/// One checklist cell: whether document <see cref="DocKey"/> is present for a student.
/// Well-known doc keys come from the renderer checklist; the domain stores them opaque.
/// </summary>
public sealed class StudentFile : AuditableEntity, IAudited
{
    public int StudentId { get; set; }
    public string DocKey { get; set; } = string.Empty;
    public bool IsPresent { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string CycleCode { get; set; } = string.Empty;
}
