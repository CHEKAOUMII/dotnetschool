using Pencil2.Domain.Common;

namespace Pencil2.Domain.Absences;

public sealed class SchoolHolidayRow : AuditableEntity, IAudited
{
    public string SchoolYear { get; set; } = string.Empty;

    public DateOnly HolidayDate { get; set; }

    public string Label { get; set; } = string.Empty;
}
