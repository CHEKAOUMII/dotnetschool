// Pencil2 — grade-import review diff (design §5.2). Counts are per cell, not per
// row, so one rejected cell never hides a student's other marks.
namespace Pencil2.Application.ImportCenter;

public sealed record GradeDiff(
    string Destination,
    IReadOnlyList<string> Assessments,
    int New,
    int Changed,
    int Unchanged,
    int Kept,
    int RejectedCells,
    IReadOnlyList<GradeChange> Changes);

public sealed record GradeChange(
    int RowNumber,
    string StudentCode,
    string StudentName,
    string Assessment,
    double? OldGrade,
    string? OldAbsence,
    double? NewGrade,
    string? NewAbsence);
