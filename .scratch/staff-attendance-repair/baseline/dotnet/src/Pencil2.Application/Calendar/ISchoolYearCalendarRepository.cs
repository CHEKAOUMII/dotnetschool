using Pencil2.Domain.Calendar;

namespace Pencil2.Application.Calendar;

/// <summary>
/// Persistence contract for school-year calendar boundaries, states, and reopen events (D-SA1).
/// </summary>
public interface ISchoolYearCalendarRepository
{
    Task<IReadOnlyList<SchoolYearCalendar>> ListAsync(CancellationToken ct = default);

    Task<SchoolYearCalendar?> GetByYearAsync(string schoolYear, CancellationToken ct = default);

    Task<SchoolYearCalendar> SaveAsync(SchoolYearCalendar calendar, CancellationToken ct = default);

    Task CloseAsync(string schoolYear, DateTime closedAt, CancellationToken ct = default);

    Task ReopenAsync(
        string schoolYear,
        long userId,
        DateTime reopenedAt,
        DateTime reopenUntil,
        string reason,
        CancellationToken ct = default);
}
