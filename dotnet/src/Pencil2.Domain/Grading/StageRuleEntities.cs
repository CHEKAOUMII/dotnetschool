// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Table shapes mirror main/repos/stage-rules.js + grades.js. EF configuration
// and migrations belong to package data-security-core (see needs).
namespace Pencil2.Domain.Grading;

/// <summary>Versioned rule-set header (stage_rule_sets).</summary>
public sealed class StageRuleSet
{
    public int Id { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public int Revision { get; set; }
    public string Status { get; set; } = RuleSetStatuses.Active;
    public string? CreatedBy { get; set; }
    public string? Reason { get; set; }

    public bool IsActive => string.Equals(Status, RuleSetStatuses.Active, StringComparison.OrdinalIgnoreCase);
}

public static class RuleSetStatuses
{
    public const string Active = "active";
    public const string Closed = "closed";
}

/// <summary>Coefficient row (subject_coefficients). Wildcard '*' allowed for level/stream.</summary>
public sealed class CoefficientRuleRow
{
    public int Id { get; set; }
    public int RuleSetId { get; set; }
    public string CycleCode { get; set; } = string.Empty;
    public string? LevelCode { get; set; }
    public string? StreamCode { get; set; }
    public string? SubjectCode { get; set; }
    public int Coefficient { get; set; }
    public RuleSource Source { get; set; } = RuleSource.Official;
    public string? UpdatedBy { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Exam-count row (exam_count_rules). Wildcard '*' allowed for level.</summary>
public sealed class ExamCountRuleRow
{
    public int Id { get; set; }
    public int RuleSetId { get; set; }
    public string CycleCode { get; set; } = string.Empty;
    public string? LevelCode { get; set; }
    public string? SubjectCode { get; set; }
    public int ExamCount { get; set; }
    public RuleSource Source { get; set; } = RuleSource.Official;
    public string? UpdatedBy { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Subject weights in basis points, exam + activity = 10000 (subject_weight_rules).</summary>
public sealed class SubjectWeightRuleRow
{
    public int Id { get; set; }
    public int RuleSetId { get; set; }
    public string CycleCode { get; set; } = string.Empty;
    public string? SubjectCode { get; set; }
    public int ExamWeightBps { get; set; }
    public int ActivityWeightBps { get; set; }
    public RuleSource Source { get; set; } = RuleSource.Official;
    public string? UpdatedBy { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Stage grading profile (cycle_profiles).</summary>
public sealed class CycleProfile
{
    public string CycleCode { get; set; } = string.Empty;
    public int ProfileVersion { get; set; }
    public bool UsesCoefficients { get; set; }
}

/// <summary>Year+cycle → profile+rule-set binding (cycle_profile_assignments).</summary>
public sealed class CycleProfileAssignment
{
    public string SchoolYear { get; set; } = string.Empty;
    public string CycleCode { get; set; } = string.Empty;
    public int ProfileVersion { get; set; }
    public int? RuleSetId { get; set; }
}

/// <summary>Grade record (grades). 0–20 scale; soft-delete + audit per P0.18 policy.
/// Teacher identity (Q6 decision, plan §5.7 step 0): teacher_id/teacher_name columns on
/// `grades`, populated from the Electron import; NULL for rows whose source DB predates
/// the columns. The performance page reads the teacher from grade rows, legacy-faithful.</summary>
public sealed class GradeRecord
{
    public int Id { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string CycleCode { get; set; } = string.Empty;
    public int? StudentId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string? Section { get; set; }
    public string Subject { get; set; } = string.Empty;
    public double? Grade { get; set; }
    public string? Semester { get; set; }
    public int? TeacherId { get; set; }
    public string? TeacherName { get; set; }
}
