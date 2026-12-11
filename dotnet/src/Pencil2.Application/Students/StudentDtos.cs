// M1 Students — data-transfer records shared by commands, queries and viewmodels.

using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed record PagedResult<T>(
    IReadOnlyList<T> Rows, int Total, int Page, int PageSize, int TotalPages);

public sealed record StudentDto(
    long Id,
    string Code,
    string FullName,
    string? FamilyName,
    string? BirthDate,
    string BirthPlace,
    string? Gender,
    string? Section,
    string Level,
    string SchoolName,
    string SchoolYear,
    string Status,
    string RegistrationType,
    string CycleCode,
    DateTime? UpdatedAt = null)
{
    /// <summary>Renderer aliases (Electron mapStudentAliases).</summary>
    public string MassarCode => Code;
    public string? ClassName => Section;
}

public sealed record CreateStudentRequest(
    string Code,
    string FullName,
    string? FamilyName,
    string? BirthDate,
    string? BirthPlace,
    string? Gender,
    string? Section,
    string? Level,
    string? SchoolName,
    string SchoolYear,
    string? Status,
    string? RegistrationType);

public sealed record SkippedRow(
    string Code, string SchoolYear, int? RowNumber = null, string? Reason = null, long? MatchId = null, DateTime? ArchivedAt = null);

/// <summary>
/// H10: one bulk-upsert row. <c>Status</c> is null when the caller did not provide
/// a status, so the repository can tell "leave unchanged" from "explicitly Active".
/// </summary>
public sealed record StudentBulkUpsert(Student Student, StudentStatus? Status, int? RowNumber = null);

public sealed record BulkUpsertResult(int Applied, IReadOnlyList<SkippedRow> Skipped)
{
    public int SkippedOtherCycle => Skipped.Count(row => string.IsNullOrEmpty(row.Reason));
}

public sealed record StatusSummary(
    int Total, int Dropouts, int Expelled, int NotEnrolled, int TransferredIn, int TotalStudents);

public sealed record StudentWithStatus(StudentDto Student, string? StatusDate, string? StatusNotes);

public sealed record StudentsByStatusResult(
    IReadOnlyList<StudentWithStatus> Rows, StatusSummary Summary);

public sealed record CodeIndexEntry(long Id, string Code)
{
    public StudentStatus? Status { get; init; }
}

public sealed record StudentMovementRow(
    long Id, long StudentId, string? StudentCode, string? StudentFullName,
    string MovementType, string? FromSection, string? ToSection,
    string MovementDate, string? Notes, string SchoolYear)
{
    public string? CurrentSection { get; init; }
    public string? Level { get; init; }
    public string MovementLabel => LabelFor(MovementType);

    public static string LabelFor(string code) => code switch
    {
        MovementTypeCodes.Arrival => "وافد",
        MovementTypeCodes.Departure => "مغادر",
        MovementTypeCodes.Internal => "تغيير القسم",
        MovementTypeCodes.Dropout => "منقطع",
        MovementTypeCodes.Expulsion => "مطرود",
        MovementTypeCodes.NotEnrolled => "غير ملتحق",
        MovementTypeCodes.TransferredIn => "منتقل إلى المؤسسة",
        _ => code,
    };
}

public sealed record MovementStats(int Arrival, int Departure, int Internal, int Dropout);

public sealed record AddMovementRequest(
    string StudentCode,
    string MovementType,
    string? FromSection,
    string? ToSection,
    string MovementDate,
    string? Notes,
    string SchoolYear);

public sealed record StudentFileRow(
    StudentDto Student, IReadOnlyDictionary<string, bool> Docs, int DocsCount);

public sealed record FileUpsertItem(
    string StudentCode, string SchoolYear, string DocKey, bool IsPresent);

public sealed record FilesBulkResult(int Applied, IReadOnlyList<SkippedRow> SkippedRows)
{
    public int SkippedOtherCycle => SkippedRows.Count;
}

public static class StudentMapper
{
    public static StudentDto ToDto(Student s) => new(
        s.Id, s.Code, s.FullName, s.FamilyName,
        s.BirthDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), s.BirthPlace, s.Gender, s.Section,
        s.Level, s.SchoolName, s.SchoolYear, StudentStatusCodes.ToCode(s.Status),
        s.RegistrationType, s.CycleCode, s.UpdatedAt);
}
