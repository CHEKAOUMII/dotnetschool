namespace Pencil2.Application.Calendar;

/// <summary>
/// Permissive calendar snapshot for tests and default service fallbacks where no year is closed.
/// </summary>
public sealed class PermissiveSchoolYearCalendarSnapshot : ISchoolYearCalendarSnapshot
{
    public static PermissiveSchoolYearCalendarSnapshot Instance { get; } = new();

    public bool IsClosed(string schoolYear) => false;
}
