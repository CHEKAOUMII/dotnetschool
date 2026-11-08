// Step 2a: lookup catalog masters. The DB is the runtime source; the C# catalogs
// (CycleCodes, SubjectCatalog, QualifiantLevels) are the SEED source only.
// Natural keys per §4 key rule; surrogate ids stay row-identity only.

using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.Domain.Lookups;

/// <summary>
/// Education cycle master (cycles). Replaces institution_cycles as the master table
/// (step-2a decision: ADOPT rows, new name); legacy rows migrate via the importer
/// rename institution_cycles → cycles. Step-3 FKs target cycles(code).
/// </summary>
public sealed class Cycle : ISoftDeletable
{
    public string Code { get; set; } = string.Empty;

    public string LabelAr { get; set; } = string.Empty;

    public string? LabelFr { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Official seed vs admin custom; null = legacy-imported, not yet adopted.</summary>
    public RuleSource? Source { get; set; }

    public int? SeedVersion { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }
}

/// <summary>Level catalog (education_levels). Natural PK (level_code, cycle_code).</summary>
public sealed class EducationLevel : ISoftDeletable
{
    public string LevelCode { get; set; } = string.Empty;

    public string CycleCode { get; set; } = string.Empty;

    public string LabelAr { get; set; } = string.Empty;

    public string? LabelFr { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>True only for the '*' rule-sentinel rows; filtered from lookups/dropdowns.</summary>
    public bool IsWildcard { get; set; }

    public RuleSource? Source { get; set; }

    public int? SeedVersion { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }
}

/// <summary>Subject catalog (education_subjects). Natural PK (subject_code).</summary>
public sealed class EducationSubject : ISoftDeletable
{
    public string SubjectCode { get; set; } = string.Empty;

    public string LabelAr { get; set; } = string.Empty;

    public string? LabelFr { get; set; }

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    public RuleSource? Source { get; set; }

    public int? SeedVersion { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }
}

/// <summary>
/// Stream master (stream_master). NEW table (no legacy counterpart); natural PK
/// (cycle_code, stream_code). Rule stream_code values gain an FK target in step 3.
/// </summary>
public sealed class StreamMaster : ISoftDeletable
{
    public string CycleCode { get; set; } = string.Empty;

    public string StreamCode { get; set; } = string.Empty;

    public string LabelAr { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    /// <summary>True only for the '*' rule-sentinel rows; filtered from lookups/dropdowns.</summary>
    public bool IsWildcard { get; set; }

    public RuleSource? Source { get; set; }

    public int? SeedVersion { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }
}
