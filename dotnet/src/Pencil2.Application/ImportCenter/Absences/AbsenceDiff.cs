using Pencil2.Domain.Absences;

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Change kind for a single (student, month, type) absence item.
/// </summary>
public enum AbsenceChangeKind
{
    New,
    Changed,
    Unchanged,
    Cleared,
    SkippedBlank,
}

/// <summary>
/// A single difference between stored absence data and imported file data.
/// </summary>
public sealed record AbsenceChange(
    int RowNumber,
    string StudentCode,
    string? StudentName,
    string Month,
    AbsenceType AbsenceType,
    double? OldDays,
    double? OldHours,
    double? NewDays,
    double? NewHours,
    AbsenceChangeKind Kind);

/// <summary>
/// Absence import review diff (new / changed / unchanged / cleared / skipped-blank).
/// </summary>
public sealed record AbsenceDiff(
    int New,
    int Changed,
    int Unchanged,
    int Cleared,
    int SkippedBlank,
    IReadOnlyList<AbsenceChange> Changes)
{
    public int TotalChanges => New + Changed + Cleared;

    public string? Section { get; init; }

    public string? Month { get; init; }

    public string? Layout { get; init; }
}
