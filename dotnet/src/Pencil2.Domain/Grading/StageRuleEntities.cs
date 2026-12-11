// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Table shapes mirror main/repos/stage-rules.js + grades.js. EF configuration
// and migrations belong to package data-security-core (see needs).
using System.ComponentModel.DataAnnotations.Schema;
using Pencil2.Domain.Common;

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

/// <summary>Subject weights in basis points, exam + activity = 10000 (subject_weight_rules). Wildcard '*' allowed for level.</summary>
public sealed class SubjectWeightRuleRow
{
    public int Id { get; set; }
    public int RuleSetId { get; set; }
    public string CycleCode { get; set; } = string.Empty;
    public string? LevelCode { get; set; } = "*";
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
    public string? CycleCode { get; set; } = string.Empty;
    public int ProfileVersion { get; set; }
    public int? RuleSetId { get; set; }
}

/// <summary>Grade record (grades). Native cycle scale (0–10 primary, 0–20 secondary); soft-delete + audit per P0.18 policy.
/// Teacher identity (Q6 decision, plan §5.7 step 0): teacher_id/teacher_name columns on
/// `grades`, populated from the Electron import; NULL for rows whose source DB predates
/// the columns. The performance page reads the teacher from grade rows, legacy-faithful.</summary>
public sealed class GradeRecord : IAudited, ISoftDeletable, ICycleScoped
{
    public int Id { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; } = string.Empty;
    public int? StudentId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string? Section { get; set; }
    public string Subject { get; set; } = string.Empty;
    public double? Grade { get; set; }
    public string? Semester { get; set; }

    /// <summary>Canonical subject code (SubjectCatalog); NULL for legacy suffix rows.</summary>
    public string? SubjectCode { get; set; }

    /// <summary>Assessment code (EXAM_1..4, ORAL, ACTIVITIES); NULL for legacy suffix rows.</summary>
    public string? Assessment { get; set; }

    /// <summary>NULL = present, "justified" = justified absence (no mark).</summary>
    public string? Absence { get; set; }

    /// <summary>Massar internal student id (column B), when the source file carried it.</summary>
    public long? MassarStudentId { get; set; }

    public string? SourceFileName { get; set; }

    public string? SourceSha256 { get; set; }

    /// <summary>Batch that wrote this row; NULL for rows outside the grade import.</summary>
    public int? ImportBatchId { get; set; }

    public int? TeacherId { get; set; }
    public string? TeacherName { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }

    /// <summary>
    /// Import-only flag: the source cell pair carried a value (mark or absence), so the
    /// store may write/clear both columns. Never persisted.
    /// </summary>
    [NotMapped]
    public bool HasCellValue { get; set; }

    /// <summary>
    /// Optimistic-concurrency expectation for a sheet save: the <see cref="UpdatedAt"/>
    /// stamp the caller saw when this grade record (سجل النقطة) was loaded. Null with
    /// <see cref="ExpectAbsent"/> false means the caller supplied no expectation and the
    /// store keeps its legacy upsert behaviour (imports). Never persisted.
    /// </summary>
    [NotMapped]
    public DateTime? ExpectedUpdatedAt { get; set; }

    /// <summary>
    /// Sheet-save expectation that no grade record existed for this cell at load time:
    /// a record created by another session in the meantime must conflict instead of
    /// being overwritten. Never persisted.
    /// </summary>
    [NotMapped]
    public bool ExpectAbsent { get; set; }

    /// <summary>
    /// Legacy grades.teacher_resolution: NULL for rows never reviewed, 'resolved' once a
    /// manager mapped the raw teacher name to a teacher (teachers:resolveAssignmentReview).
    /// </summary>
    public string? TeacherResolution { get; set; }
}
