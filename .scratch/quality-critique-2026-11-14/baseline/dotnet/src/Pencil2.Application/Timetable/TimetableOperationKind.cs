namespace Pencil2.Application.Timetable;

/// <summary>
/// Atomic operation kinds for timetable modifications.
/// </summary>
public enum TimetableOperationKind
{
    AddLesson,
    EditLesson,
    DeleteLesson,
    MoveLesson,
    ClearLessons,
    RedistributionBatch,
    SchoolRules,
}
