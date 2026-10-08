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

/// <summary>Persistence port for correspondence letters (EF implementation in Infrastructure).</summary>
public interface ICorrespondenceRepository
{
    IReadOnlyList<CorrespondenceLetterDto> ListByYear(string schoolYear, string cycleCode);
    IReadOnlyList<CorrespondenceLetterDto> ListByStudent(long studentId, string cycleCode);
    long Insert(Domain.Absences.CorrespondenceLetter letter);
    void MarkPrinted(long id, string cycleCode);
}
