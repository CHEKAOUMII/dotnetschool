// Step 2a: stage grading profiles + year/cycle bindings. These are the EF-mapped
// row shapes; the Grading-namespace DTOs (CycleProfile/ProfileVersion:int) stay the
// in-memory resolver shapes. NOTE the int-vs-TEXT discrepancy: legacy
// profile_version is TEXT, so these entities keep it a string; a loader mapping
// EF rows to resolver DTOs is future work.

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Lookups;

/// <summary>Stage grading profile (cycle_profiles). Natural key (cycle_code, profile_version).</summary>
public sealed class CycleProfile : AuditableEntity
{
    public string CycleCode { get; set; } = string.Empty;

    public string ProfileVersion { get; set; } = string.Empty;

    public bool UsesCoefficients { get; set; } = true;

    public string AssessmentModel { get; set; } = "exams";

    public bool IsOfficial { get; set; } = true;
}

/// <summary>Year+cycle → profile+rule-set binding (cycle_profile_assignments).</summary>
public sealed class CycleProfileAssignment : AuditableEntity
{
    public string SchoolYear { get; set; } = string.Empty;

    public string CycleCode { get; set; } = string.Empty;

    public string ProfileVersion { get; set; } = string.Empty;

    public int? RuleSetId { get; set; }
}
