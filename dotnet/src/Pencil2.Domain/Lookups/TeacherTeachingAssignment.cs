// Lookups: teaching assignment row (teacher_teaching_assignments). Adopted from
// the step-3 scratch shim at merge (the teachers module is otherwise unmapped).
// Lookup-bound dimensions are NULL-able (§4 empty-is-NULL: no '' defaults).

namespace Pencil2.Domain.Lookups;

/// <summary>Teaching assignment row (teacher_teaching_assignments).</summary>
public sealed class TeacherTeachingAssignment
{
    public int Id { get; set; }

    public int TeacherId { get; set; }

    public string SchoolYear { get; set; } = string.Empty;

    public string CycleCode { get; set; } = string.Empty;

    public string? LevelCode { get; set; }

    public string? Section { get; set; }

    public string? SubjectCode { get; set; }

    public string? SubjectLabel { get; set; }

    public string Source { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;
}
