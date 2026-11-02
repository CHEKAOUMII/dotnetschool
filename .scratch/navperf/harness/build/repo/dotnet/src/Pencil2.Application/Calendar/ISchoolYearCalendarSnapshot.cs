using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;

namespace Pencil2.Application.Calendar;

/// <summary>
/// Immutable snapshot of the school calendar used to evaluate write permissions and session defaults (D-SA1, D-SA11).
/// </summary>
public interface ISchoolYearCalendarSnapshot
{
    IReadOnlyList<SchoolYearCalendar> Years => [];

    SchoolYearCalendar? FindYear(string schoolYear) => null;

    [ReadOnlyOperation("Pure calendar state evaluation from snapshot")]
    SchoolYearState GetState(string schoolYear, DateTimeOffset? now = null) =>
        IsClosed(schoolYear) ? SchoolYearState.Closed : SchoolYearState.Active;

    [ReadOnlyOperation("Pure write availability query from snapshot")]
    bool IsWritable(string schoolYear, DateTimeOffset? now = null) =>
        !IsClosed(schoolYear);

    /// <summary>
    /// Returns true when the specified school year is closed for academic modifications (D-SA1).
    /// </summary>
    [ReadOnlyOperation("Pure closed year query from snapshot")]
    bool IsClosed(string schoolYear);

    [ReadOnlyOperation("Pure default year resolution from snapshot")]
    string ResolveDefaultYear(string? storedYear, DateTimeOffset? now = null, string? fallbackYear = null) =>
        storedYear ?? fallbackYear ?? string.Empty;
}

/// <summary>
/// Default immutable implementation of <see cref="ISchoolYearCalendarSnapshot"/>.
/// </summary>
public sealed record SchoolYearCalendarSnapshot : ISchoolYearCalendarSnapshot
{
    private readonly Dictionary<string, SchoolYearCalendar> _yearsByCode;
    private readonly TimeProvider _clock;

    public SchoolYearCalendarSnapshot(IEnumerable<SchoolYearCalendar> years, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        Years = years?.ToList() ?? [];
        _yearsByCode = new Dictionary<string, SchoolYearCalendar>(StringComparer.OrdinalIgnoreCase);
        foreach (SchoolYearCalendar yr in Years)
        {
            _yearsByCode[yr.SchoolYear] = yr;
        }
    }

    public IReadOnlyList<SchoolYearCalendar> Years { get; init; }

    public SchoolYearCalendar? FindYear(string schoolYear)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return null;
        }

        return _yearsByCode.GetValueOrDefault(schoolYear.Trim());
    }

    [ReadOnlyOperation("Pure calendar state evaluation from snapshot")]
    public SchoolYearState GetState(string schoolYear, DateTimeOffset? now = null)
    {
        SchoolYearCalendar? cal = FindYear(schoolYear);
        if (cal == null)
        {
            try
            {
                cal = SchoolYearCalendar.CreateDefault(schoolYear);
            }
            catch (ArgumentException)
            {
                return SchoolYearState.Closed;
            }
        }

        DateTimeOffset effective = now ?? _clock.GetLocalNow();
        return SchoolYearStateEvaluator.EvaluateState(cal, effective);
    }

    [ReadOnlyOperation("Pure write availability query from snapshot")]
    public bool IsWritable(string schoolYear, DateTimeOffset? now = null) =>
        SchoolYearStateEvaluator.IsWritable(GetState(schoolYear, now));

    [ReadOnlyOperation("Pure closed year query from snapshot")]
    public bool IsClosed(string schoolYear) =>
        GetState(schoolYear) == SchoolYearState.Closed;

    [ReadOnlyOperation("Pure default year resolution from snapshot")]
    public string ResolveDefaultYear(string? storedYear, DateTimeOffset? now = null, string? fallbackYear = null)
    {
        DateTimeOffset effective = now ?? _clock.GetLocalNow();
        string fallback = fallbackYear ?? AppSessionFallbackYear(effective);
        return SchoolYearStateEvaluator.ResolveDefaultYear(storedYear, Years, effective, fallback);
    }

    private static string AppSessionFallbackYear(DateTimeOffset now)
    {
        int year = now.Year;
        int startYear = now.Month >= 9 ? year : year - 1;
        return $"{startYear}/{startYear + 1}";
    }
}
