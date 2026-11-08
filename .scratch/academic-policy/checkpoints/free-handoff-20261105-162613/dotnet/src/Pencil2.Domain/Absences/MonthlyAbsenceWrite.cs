using Pencil2.Domain.Common;

namespace Pencil2.Domain.Absences;

/// <summary>
/// A single student/month/type aggregate write from an import file or recalculation.
/// When <see cref="IsCleared"/> is true or both <see cref="Days"/> and <see cref="Hours"/> are 0,
/// the existing row is soft-deleted.
/// </summary>
public sealed record MonthlyAbsenceWrite(
    string StudentCode,
    string Month,
    AbsenceType AbsenceType,
    double Days,
    double Hours,
    bool IsCleared = false
)
{
    public MonthlyAbsenceWrite() : this(string.Empty, string.Empty, AbsenceType.Unjustified, 0, 0) { }
}

/// <summary>
/// Summary of applied monthly absence import writes.
/// </summary>
public sealed record MonthlyAbsenceImportResult(
    int Applied,
    int Cleared,
    int Skipped
);
