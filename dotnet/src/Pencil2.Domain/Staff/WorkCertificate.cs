using System.Globalization;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;

namespace Pencil2.Domain.Staff;

public enum WorkCertificateLanguage
{
    Arabic,
    French,
}

public sealed class WorkCertificate : AuditableEntity, IAudited
{
    public const int MaxNumber = 999_999_999;

    public required string SchoolYear { get; init; }
    public required int Number { get; init; }
    public required WorkCertificateLanguage Language { get; init; }
    public required DateOnly IssueDate { get; init; }
    public required int TeacherId { get; init; }
    public required string EmployeeName { get; init; }
    public string? Gender { get; init; }
    public string? Ppr { get; init; }
    public string? Cin { get; init; }
    public string? Cadre { get; init; }
    public string? Function { get; init; }
    public string? HireDate { get; init; }

    public string Reference
    {
        get
        {
            string year = SchoolYear;
            try
            {
                (int start, int end) = SchoolYearCalendar.ParseYears(SchoolYear);
                year = $"{start % 100:00}x{end % 100:00}";
            }
            catch (ArgumentException)
            {
                // Preserve non-standard school-year identifiers verbatim.
            }

            return $"{year}/{Number.ToString(CultureInfo.InvariantCulture)}";
        }
    }
}
