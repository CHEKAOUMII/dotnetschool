// Shared staff/students reconstruction (§4): section-name normalization.
// Ports the inline `students.replace(/:[Gg]\d+$/g, '').trim()` used by
// staff-attendance.js, staff-daily-report.js and compensation-tracking.js to
// strip timetable grouping suffixes (":G1", ":g2") from section names.
using System.Text.RegularExpressions;

namespace Pencil2.Application.Staff;

public static partial class SectionNameNormalizer
{
    /// <summary>
    /// Strips a trailing timetable group suffix (<c>:G1</c>, <c>:g2</c>) and
    /// trims. Null-safe: null or whitespace yields <see cref="string.Empty"/>.
    /// </summary>
    public static string Normalize(string? section)
    {
        if (string.IsNullOrWhiteSpace(section))
        {
            return string.Empty;
        }

        return GroupSuffixRegex().Replace(section.Trim(), string.Empty).Trim();
    }

    [GeneratedRegex(@"(?::|\s+)[Gg]\d+$")]
    private static partial Regex GroupSuffixRegex();
}
