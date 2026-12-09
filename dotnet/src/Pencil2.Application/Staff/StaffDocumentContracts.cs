using Pencil2.Application.Teachers;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public interface IWorkCertificateRepository
{
    Task<IReadOnlyList<WorkCertificate>> ListAsync(string schoolYear, CancellationToken ct);
    Task<int> NextNumberAsync(string schoolYear, CancellationToken ct);
    Task<WorkCertificate> IssueAsync(WorkCertificate certificate, CancellationToken ct);
    Task RemoveAsync(string schoolYear, IReadOnlyList<int> ids, CancellationToken ct);
}

public sealed record WorkCertificateFrenchDetails(string? Name, string? Cadre, string? Function);

public sealed record IssueWorkCertificateRequest(
    string SchoolYear,
    int TeacherId,
    int Number,
    DateOnly IssueDate,
    WorkCertificateLanguage Language,
    WorkCertificateFrenchDetails? FrenchDetails = null);

public enum StaffMinutesKind
{
    TeachingEntry,
    AdministrationEntry,
    TeachingExit,
    AdministrationExit,
    Joining,
}

public enum StaffMinutesColumn
{
    Name,
    Ppr,
    Cin,
    Specialty,
    Function,
    Address,
    Phone,
    Signature,
    Notes,
}

public sealed record StaffMinutesLayout(IReadOnlyList<StaffMinutesColumn> Columns, bool BlankAddresses)
{
    private static StaffMinutesLayout AdministrationDefault { get; } = new(
        Array.AsReadOnly(Enum.GetValues<StaffMinutesColumn>()), false);

    private static StaffMinutesLayout TeachingDefault { get; } = new(
        Array.AsReadOnly(Enum.GetValues<StaffMinutesColumn>().Where(column => column != StaffMinutesColumn.Function).ToArray()),
        false);

    public static StaffMinutesLayout DefaultFor(StaffMinutesKind? kind) =>
        kind is StaffMinutesKind.TeachingEntry or StaffMinutesKind.TeachingExit ? TeachingDefault : AdministrationDefault;

    public bool IsValid =>
        Columns is { Count: > 0 } && Columns.Contains(StaffMinutesColumn.Name)
        && Columns.All(column => Enum.IsDefined(column))
        && Columns.Distinct().Count() == Columns.Count;
}

public static class StaffClassification
{
    public static bool IsTeachingStaff(Teacher teacher) =>
        !string.Equals(teacher.ScopeType, MinistryFunctionClassifier.ScopeTypes.InstitutionWide, StringComparison.OrdinalIgnoreCase)
        && MinistryFunctionClassifier.Classify(teacher.FunctionCode).ScopeType == TeacherScopeType.TeachingAssignment;
}
