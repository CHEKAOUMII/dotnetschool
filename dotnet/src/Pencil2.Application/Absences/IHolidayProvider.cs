using Pencil2.Application.Auth;

namespace Pencil2.Application.Absences;

/// <summary>
/// Provides holiday dates to validate absence recording and avoid mutable global state.
/// </summary>
public interface IHolidayProvider
{
    bool IsHoliday(DateOnly targetDate);
    ISet<DateOnly> GetHolidays();
}

/// <summary>
/// Configured collection of school holiday dates.
/// </summary>
public sealed class ConfiguredHolidayProvider : IHolidayProvider
{
    private readonly HashSet<DateOnly> _holidays;

    public ConfiguredHolidayProvider(IEnumerable<DateOnly>? holidays = null)
    {
        _holidays = holidays != null ? new HashSet<DateOnly>(holidays) : [];
    }

    [ReadOnlyOperation]
    public bool IsHoliday(DateOnly targetDate) => _holidays.Contains(targetDate);

    public ISet<DateOnly> GetHolidays() => _holidays;
}
