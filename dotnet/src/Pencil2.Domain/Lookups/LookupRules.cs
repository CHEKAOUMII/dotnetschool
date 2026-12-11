// Step 2a: rule-set header + rule rows (EF-mapped row shapes). The `source`-in-UNIQUE
// key is the official/custom override mechanism (custom wins at read time via Best());
// the '*' wildcard stays a real sentinel in the catalogs so FK/UNIQUE hold (step 3).

using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.Domain.Lookups;

/// <summary>Versioned rule-set header (stage_rule_sets).</summary>
public sealed class RuleSet : AuditableEntity
{
    public string SchoolYear { get; set; } = string.Empty;

    public int Revision { get; set; }

    public string Status { get; set; } = "active";

    public string? CreatedBy { get; set; }

    public string Reason { get; set; } = string.Empty;

    /// <summary>Seed version its official rows were last provisioned from (null before first provisioning).</summary>
    public int? SeedVersion { get; set; }
}

/// <summary>Coefficient row (subject_coefficients). Wildcard '*' allowed for level/stream.</summary>
public sealed class CoefficientRule : AuditableEntity
{
    public int RuleSetId { get; set; }

    public string CycleCode { get; set; } = string.Empty;

    public string LevelCode { get; set; } = string.Empty;

    public string StreamCode { get; set; } = string.Empty;

    public string SubjectCode { get; set; } = string.Empty;

    public int Coefficient { get; set; }

    public RuleSource Source { get; set; } = RuleSource.Official;

    public string? UpdatedBy { get; set; }

    public string? Reason { get; set; }
}

/// <summary>Exam-count row (exam_count_rules). Wildcard '*' allowed for level.</summary>
public sealed class ExamCountRule : AuditableEntity
{
    public int RuleSetId { get; set; }

    public string CycleCode { get; set; } = string.Empty;

    public string LevelCode { get; set; } = string.Empty;

    public string SubjectCode { get; set; } = string.Empty;

    public int ExamCount { get; set; }

    public RuleSource Source { get; set; } = RuleSource.Official;

    public string? UpdatedBy { get; set; }

    public string? Reason { get; set; }
}

/// <summary>Subject weights in basis points, exam + activity = 10000 (subject_weight_rules). Wildcard '*' allowed for level.</summary>
public sealed class SubjectWeightRule : AuditableEntity
{
    public int RuleSetId { get; set; }

    public string CycleCode { get; set; } = string.Empty;

    public string LevelCode { get; set; } = "*";

    public string SubjectCode { get; set; } = string.Empty;

    public int ExamWeightBps { get; set; }

    public int ActivityWeightBps { get; set; }

    public RuleSource Source { get; set; } = RuleSource.Official;

    public string? UpdatedBy { get; set; }

    public string? Reason { get; set; }
}
