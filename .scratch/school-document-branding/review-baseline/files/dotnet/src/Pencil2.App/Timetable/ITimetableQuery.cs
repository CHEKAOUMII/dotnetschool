namespace Pencil2.App.Timetable;

/// <summary>
/// Which timetable projection to query.
/// </summary>
public enum TimetableViewKind
{
    Teacher,
    Room,
    Class
}

/// <summary>
/// Timetable read port querying saved timetable data.
/// Consumers such as Daily Absences read saved data without observing uncommitted UI drafts.
/// </summary>
public interface ITimetableQuery
{
    Task<IReadOnlyList<Pencil2.Application.Timetable.LessonCell>> GetLessonsAsync(
        TimetableViewKind view, string key, CancellationToken ct = default);
}
