using Pencil2.Domain.Common;

namespace Pencil2.Application.Staff;

internal static class SchoolYearRequirement
{
    public static async Task<string> RequireActiveAsync(
        this ISchoolYearProvider schoolYears,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYears);
        string? year = await schoolYears.GetActiveAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(year))
        {
            throw new BusinessRuleException("الموسم الدراسي مطلوب");
        }

        return year.Trim();
    }
}
