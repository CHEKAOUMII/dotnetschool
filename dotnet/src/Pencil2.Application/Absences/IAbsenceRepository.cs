using Pencil2.Domain.Absences;

namespace Pencil2.Application.Absences;

/// <summary>
/// Persistence port for absences. Implemented by Infrastructure (EF).
/// All operations are scoped to (schoolYear, cycleCode); soft-deleted rows are excluded.
/// </summary>
public interface IAbsenceRepository
{
    IReadOnlyList<AbsenceDto> ListByYear(string schoolYear, string cycleCode);
    IReadOnlyList<AbsenceDto> GetByStudentId(long studentId, string schoolYear, string cycleCode);
    IReadOnlyList<AbsenceDto> GetByStudentCode(string studentCode, string schoolYear, string cycleCode);
    IReadOnlyList<AbsenceDto> GetBySection(string section, string schoolYear, string cycleCode);

    /// <returns>1 when applied, 0 when the stored row's cycle drifted (upsert guard → skip).</returns>
    int Upsert(Absence row);

    int DeleteById(long id, string cycleCode);
    int DeleteByYear(string schoolYear, string cycleCode);
    AbsenceStatsDto GetStats(string schoolYear, string cycleCode);
    IReadOnlyList<StudentAbsenceSummaryDto> GetSummaryByStudent(string schoolYear, string cycleCode);

    /// <summary>Distinct (student_code, month, absence_type) keys for the coverage guard.</summary>
    IReadOnlyList<(string StudentCode, string Month, string AbsenceType)> DistinctKeysByYear(
        string schoolYear, string cycleCode);

    void RunInTransaction(Action work);
}
