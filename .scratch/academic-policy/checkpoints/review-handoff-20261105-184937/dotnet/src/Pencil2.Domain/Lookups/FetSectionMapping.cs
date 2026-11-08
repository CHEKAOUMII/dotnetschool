using Pencil2.Domain.Common;

namespace Pencil2.Domain.Lookups;

/// <summary>
/// Confirmed annual FET section mapping scoped by school year and education cycle.
/// Links source FET class names to canonical institution section codes without renaming canonical sections.
/// </summary>
public sealed class FetSectionMapping : AuditableEntity
{
    public string SchoolYear { get; set; } = string.Empty;

    public string CycleCode { get; set; } = string.Empty;

    public string SourceName { get; set; } = string.Empty;

    public string SectionCode { get; set; } = string.Empty;
}
