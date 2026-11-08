// Step 2a: per-entity alias tables. One polymorphic table is rejected (it cannot
// carry a real FK); each entity keeps its own alias table with its §4 UNIQUE scope.

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Lookups;

/// <summary>Level alias (level_aliases). UNIQUE (cycle_code, normalized_alias).</summary>
public sealed class LevelAlias : AuditableEntity
{
    public string CycleCode { get; set; } = string.Empty;

    public string RawAlias { get; set; } = string.Empty;

    public string NormalizedAlias { get; set; } = string.Empty;

    public string LevelCode { get; set; } = string.Empty;

    public string? Source { get; set; }

    public int NormalizerVersion { get; set; }
}

/// <summary>
/// Subject alias (subject_aliases). Step 2a ADDS cycle_code with
/// UNIQUE (cycle_code, normalized_alias); legacy global rows are mapped to cycles
/// by usage in step 2b, so the column stays nullable until step 3 enforces NOT NULL.
/// </summary>
public sealed class SubjectAlias : AuditableEntity
{
    public string? CycleCode { get; set; }

    public string RawAlias { get; set; } = string.Empty;

    public string NormalizedAlias { get; set; } = string.Empty;

    public string SubjectCode { get; set; } = string.Empty;

    public string? Source { get; set; }

    public int NormalizerVersion { get; set; }
}

/// <summary>
/// Teacher alias (teacher_aliases). UNIQUE (teacher_id, school_year,
/// alias_normalized) — kept per-year pending step-1 audit evidence (§4).
/// </summary>
public sealed class TeacherAlias : AuditableEntity
{
    // int (not long): matches Teachers.Teacher.Id and every other TeacherId in
    // the domain so the future teacher_aliases -> teachers FK needs no conversion.
    public int TeacherId { get; set; }

    public string AliasName { get; set; } = string.Empty;

    public string AliasNormalized { get; set; } = string.Empty;

    public string? Source { get; set; }

    public string SchoolYear { get; set; } = string.Empty;

    public int NormalizerVersion { get; set; }
}
