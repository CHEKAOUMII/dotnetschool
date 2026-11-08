namespace Pencil2.Application.Calendar;

/// <summary>
/// Application port providing access to the current school calendar snapshot (D-SA1, Task 6).
/// Refreshed whenever school calendar state changes.
/// </summary>
public interface ISchoolCalendar
{
    /// <summary>Gets the current immutable calendar snapshot.</summary>
    ISchoolYearCalendarSnapshot Snapshot { get; }

    /// <summary>Alias for <see cref="Snapshot"/> matching Task 9 blueprint specification.</summary>
    ISchoolYearCalendarSnapshot CurrentSnapshot => Snapshot;

    /// <summary>Refreshes the cached calendar snapshot from storage.</summary>
    Task RefreshAsync(CancellationToken ct = default);
}
