using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed record StudentTransferRow(StudentTransfer Transfer, string Section, string Gender)
{
    public string FullName => $"{Transfer.GivenName} {Transfer.FamilyName}".Trim();
    public string OtherSchool => Transfer.Direction == MovementType.Arrival ? Transfer.OriginSchool : Transfer.ReceivingSchool;
    public TransferInstitution OtherInstitution => new(OtherSchool, Transfer.OtherDirectorate, Transfer.OtherAcademy);
    public bool IsPending => Transfer.MovementId is null;
    public bool HasSection => !string.IsNullOrWhiteSpace(Section);
    public string LinkStatus => IsPending ? "في انتظار المطابقة" : "مسجل في سجل الحركة";
    public string ShortLinkStatus => IsPending ? "في الانتظار" : "مسجل في سجل الحركة";
    public string SchoolLocation => string.Join(" · ",
        new[] { Transfer.OtherDirectorate, Transfer.OtherAcademy }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.CurrentCulture));
    public string FormattedDate => Transfer.TransferDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    public string ShortDate => Transfer.TransferDate.ToString("dd/MM", CultureInfo.InvariantCulture);
    public bool HasCertificate => !string.IsNullOrWhiteSpace(Transfer.CertificateNumber) || Transfer.CertificateDate.HasValue;
    public string CertificateSummary => string.IsNullOrWhiteSpace(Transfer.CertificateNumber)
        ? ""
        : Transfer.CertificateDate is { } date
            ? $"شهادة {Transfer.CertificateNumber} ({date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)})"
            : $"شهادة {Transfer.CertificateNumber}";
}

public sealed record TransferInstitution(string Name, string Directorate, string Academy);

public sealed record StudentTransferDocuments(string CertificateNumber, DateOnly? CertificateDate, string RequestNumber, DateOnly? RequestDate);

public interface IStudentTransferStore
{
    Task<IReadOnlyList<StudentTransferRow>> ListAsync(string year, string cycle, MovementType direction, CancellationToken ct);
    Task<int> SaveAsync(IReadOnlyList<StudentTransfer> transfers, string year, string cycle, CancellationToken ct);
    Task<bool> SaveDocumentsAsync(int id, string year, string cycle, StudentTransferDocuments documents, CancellationToken ct);
    Task<int> LinkPendingAsync(string year, string cycle, MovementType direction, CancellationToken ct);
}

public interface IStudentTransferOperations
{
    Task<IReadOnlyList<StudentTransferRow>> ListAsync(string year, MovementType direction, CancellationToken ct);
    bool CanWrite(string year, Capability capability);
    Task SaveDocumentsAsync(int id, string year, MovementType direction, StudentTransferDocuments documents, CancellationToken ct);
    Task<int> LinkPendingAsync(string year, MovementType direction, CancellationToken ct);
}

public sealed class StudentTransferService(IStudentTransferStore store, IActorProvider actor, IAcademicWriteGuard guard)
    : IStudentTransferOperations
{
    Task IStudentTransferOperations.SaveDocumentsAsync(int id, string year, MovementType direction,
        StudentTransferDocuments documents, CancellationToken ct) => SaveDocumentsAsync(id, year, documents, ct);

    public Task<IReadOnlyList<StudentTransferRow>> ListAsync(string year, MovementType direction, CancellationToken ct)
    {
        string cycle = AccessPolicy.RequireCycle(actor.Current);
        return store.ListAsync(StudentValidation.RequireSchoolYear(year), cycle, direction, ct);
    }

    [ReadOnlyOperation]
    public bool CanWrite(string year, Capability capability) =>
        !string.IsNullOrWhiteSpace(year) && !guard.Evaluate(AcademicWriteIntent.ForYear(capability, year)).IsRefused;

    public async Task SaveDocumentsAsync(int id, string year, StudentTransferDocuments documents, CancellationToken ct)
    {
        string cycle = guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, year));
        if (!ValidDocument(documents.CertificateNumber, documents.CertificateDate))
        {
            throw new StudentValidationException("أدخل رقم شهادة المغادرة وتاريخها معًا.");
        }
        if (!ValidDocument(documents.RequestNumber, documents.RequestDate))
        {
            throw new StudentValidationException("أدخل رقم طلب التحويل وتاريخه معًا.");
        }
        if (!await store.SaveDocumentsAsync(id, year, cycle, documents, ct).ConfigureAwait(false))
        {
            throw new StudentValidationException("تعذر العثور على سجل التحويل في السنة والسلك المحددين.");
        }
    }

    private static bool ValidDocument(string number, DateOnly? date) =>
        number.Trim().Length <= 80 && (!string.IsNullOrWhiteSpace(number)) == date.HasValue;

    public Task<int> LinkPendingAsync(string year, MovementType direction, CancellationToken ct)
    {
        string cycle = guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, year));
        return store.LinkPendingAsync(year, cycle, direction, ct);
    }
}

public static class StudentTransferImportKinds
{
    public static MovementType Direction(ImportKind kind) => kind switch
    {
        ImportKind.StudentArrivals => MovementType.Arrival,
        ImportKind.StudentDepartures => MovementType.Departure,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
