namespace Pencil2.Application.Absences;

public sealed record CorrespondenceLetterDto(
    long Id,
    long? StudentId,
    string? StudentCode,
    string? FullName,
    string? Section,
    string LetterType,
    DateOnly? LetterDate,
    double TotalHours,
    string SchoolYear,
    string CycleCode,
    bool Printed);

public sealed record CorrespondenceRecordYear(long LetterId, string SchoolYear);

/// <summary>
/// Persistence port for correspondence letters (EF implementation in
/// Infrastructure). Operations lease the ambient unit-of-work context so a
/// letter write commits or rolls back with the service transaction.
/// </summary>
public interface ICorrespondenceRepository
{
    Task<IReadOnlyList<CorrespondenceLetterDto>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<CorrespondenceLetterDto>> ListByStudentAsync(
        long studentId, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<CorrespondenceRecordYear>> ListRecordYearsByIdsAsync(
        IReadOnlyCollection<long> letterIds, string cycleCode, CancellationToken ct = default);
    Task<long> InsertAsync(Domain.Absences.CorrespondenceLetter letter, CancellationToken ct = default);
    Task MarkPrintedAsync(
        long id, string schoolYear, string cycleCode, CancellationToken ct = default);
}
