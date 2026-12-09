using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed record TransferInstitutionOption(TransferInstitution? Institution)
{
    public static TransferInstitutionOption All { get; } = new(Institution: null);

    public string Label => Institution is { } school
        ? string.Join(" · ", new[] { school.Name, school.Directorate, school.Academy }
            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct())
        : "كل المؤسسات";

    internal static TransferInstitutionOption[] From(IEnumerable<StudentTransferRow> rows) =>
        [All, .. rows.Select(row => row.OtherInstitution).Where(school => !string.IsNullOrWhiteSpace(school.Name))
            .Distinct().Select(school => new TransferInstitutionOption(school))
            .OrderBy(option => option.Label, StringComparer.CurrentCulture)];
}
