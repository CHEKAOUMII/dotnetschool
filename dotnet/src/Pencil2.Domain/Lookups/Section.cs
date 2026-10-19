// Step 2a: sections + section aliases. Sections keep the legacy surrogate id with the
// natural key (section_code, cycle_code, school_year) as the FK target in step 3.
// Section aliases are year-less with lookup-time resolution and NO FK (§4).

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Lookups;

/// <summary>Teaching section / class group (sections).</summary>
public sealed class Section : AuditableEntity
{
    public string SectionCode { get; set; } = string.Empty;

    public string RawName { get; set; } = string.Empty;

    public string NormalizedName { get; set; } = string.Empty;

    public string CycleCode { get; set; } = string.Empty;

    /// <summary>Backfilled by matchers during migration (step 2b); NOT NULL + FK in step 3.</summary>
    public string? LevelCode { get; set; }

    /// <summary>Null when the section has no stream (empty-is-NULL, §4).</summary>
    public string? StreamCode { get; set; }

    public string SchoolYear { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public int NormalizerVersion { get; set; }
}

/// <summary>
/// Year-less section alias (section_aliases). NEW table. UNIQUE (cycle_code,
/// normalized_alias) with section_code as the non-key target; no FK — a 2-column
/// key cannot reference the 3-column section key, and including section_code in
/// the UNIQUE would let one alias point at two sections (§4).
/// </summary>
public sealed class SectionAlias : AuditableEntity
{
    public string CycleCode { get; set; } = string.Empty;

    public string? RawAlias { get; set; }

    public string NormalizedAlias { get; set; } = string.Empty;

    public string SectionCode { get; set; } = string.Empty;

    public string? Source { get; set; }

    public int NormalizerVersion { get; set; }
}
