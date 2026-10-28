// Lookups: teaching assignment row (teacher_teaching_assignments). Adopted from
// the step-3 scratch shim at merge (the teachers module is otherwise unmapped).
// Lookup-bound dimensions are NULL-able (§4 empty-is-NULL: no '' defaults).
// Review fields mirror schema.final.sql L902 (decision_source / decided_by_user_id /
// decided_at / confidence) and drive the teachers-list assignment-review queue.

namespace Pencil2.Domain.Lookups;

/// <summary>Assignment confidence values (legacy CHECK constraint).</summary>
public static class AssignmentConfidence
{
    public const string Confirmed = "confirmed";
    public const string ReviewRequired = "review_required";
    public const string Rejected = "rejected";

    public static bool IsValid(string? value) =>
        value is Confirmed or ReviewRequired or Rejected;
}

/// <summary>Who made the current decision (legacy CHECK constraint).</summary>
public static class AssignmentDecisionSource
{
    public const string ImportSuggestion = "import_suggestion";
    public const string PrincipalDecision = "principal_decision";
    public const string AdminDecision = "admin_decision";
    public const string ManualAssignment = "manual_assignment";
}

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

    public string? SourceFileName { get; set; }

    public string DecisionSource { get; set; } = AssignmentDecisionSource.ImportSuggestion;

    public int? DecidedByUserId { get; set; }

    /// <summary>Legacy ISO timestamp (toISOString shape), null while unchanged from import.</summary>
    public string? DecidedAt { get; set; }

    public string Confidence { get; set; } = AssignmentConfidence.ReviewRequired;

    public bool IsActive { get; set; } = true;
}
