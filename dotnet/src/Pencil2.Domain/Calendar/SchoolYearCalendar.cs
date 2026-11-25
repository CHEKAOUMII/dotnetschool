using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Pencil2.Domain.Calendar;

/// <summary>
/// Lifecycle state of a school year (D-SA1).
/// </summary>
public enum SchoolYearState
{
    Preparing,
    Active,
    Closed,
    Reopened,
}

/// <summary>
/// Domain record representing calendar boundaries and closing/reopen state for a school year.
/// Default dates: 1 August of the first calendar year to 31 July of the second.
/// </summary>
public sealed partial record SchoolYearCalendar(
    string SchoolYear,
    DateOnly StartDate,
    DateOnly EndDate,
    DateTime? ClosedAt = null,
    long? ReopenedByUserId = null,
    DateTime? ReopenedAt = null,
    DateTime? ReopenUntil = null,
    string? ReopenReason = null,
    long Id = 0,
    SchoolYearState? PersistedState = null)
{
    public const int AcademicStartMonth = 8;

    [GeneratedRegex(@"^\d{4}/\d{4}$")]
    private static partial Regex SchoolYearRegex();

    /// <summary>
    /// Validates and parses a school year string in the format YYYY/YYYY (e.g., 2026/2027).
    /// Enforces that the end year is strictly the start year + 1.
    /// </summary>
    public static (int StartYear, int EndYear) ParseYears(string schoolYear)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            throw new ArgumentException("School year cannot be empty.", nameof(schoolYear));
        }

        string trimmed = schoolYear.Trim();
        if (!SchoolYearRegex().IsMatch(trimmed))
        {
            throw new ArgumentException(
                $"Invalid school year format: '{schoolYear}'. Expected YYYY/YYYY (e.g. 2026/2027).",
                nameof(schoolYear));
        }

        string[] parts = trimmed.Split('/');
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int startYear)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int endYear))
        {
            throw new ArgumentException($"Failed to parse numeric years from '{schoolYear}'.", nameof(schoolYear));
        }

        if (endYear != startYear + 1)
        {
            throw new ArgumentException(
                $"Invalid school year span in '{schoolYear}'. End year must be start year + 1.",
                nameof(schoolYear));
        }

        return (startYear, endYear);
    }

    /// <summary>
    /// Validates school year format, throwing <see cref="ArgumentException"/> if invalid.
    /// </summary>
    public static string ValidateSchoolYear(string schoolYear)
    {
        ParseYears(schoolYear);
        return schoolYear.Trim();
    }

    /// <summary>
    /// Computes the following school year (e.g., 2026/2027 -> 2027/2028).
    /// </summary>
    public static string GetFollowingYear(string schoolYear)
    {
        var (startYear, endYear) = ParseYears(schoolYear);
        return $"{startYear + 1}/{endYear + 1}";
    }

    /// <summary>
    /// Computes the previous school year (e.g., 2026/2027 -> 2025/2026).
    /// </summary>
    public static string GetPreviousYear(string schoolYear)
    {
        var (startYear, endYear) = ParseYears(schoolYear);
        return $"{startYear - 1}/{endYear - 1}";
    }

    /// <summary>
    /// Computes the academic school year for a given calendar date.
    /// School year runs from 1 August through 31 July inclusive (e.g. 01/08/2026 -> 2026/2027, 31/07/2027 -> 2026/2027).
    /// </summary>
    public static string FromDate(DateOnly date)
    {
        int startYear = date.Month >= AcademicStartMonth ? date.Year : date.Year - 1;
        return $"{startYear}/{startYear + 1}";
    }

    /// <summary>
    /// Attempts to format a 1-based month (1..12) within the given school year as <c>YYYY-MM</c>
    /// using the August school-year boundary.
    /// </summary>
    public static bool TryToYearMonth(string? schoolYear, int month, [NotNullWhen(true)] out string? yearMonth)
    {
        yearMonth = null;
        if (month is < 1 or > 12)
        {
            return false;
        }
        try
        {
            var (startYear, endYear) = ParseYears(schoolYear!);
            int calendarYear = month >= AcademicStartMonth ? startYear : endYear;
            yearMonth = string.Create(CultureInfo.InvariantCulture, $"{calendarYear:D4}-{month:D2}");
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Uses the date at the supplied offset without converting it to the machine's zone.
    /// </summary>
    public static string FromDateTime(DateTimeOffset localInstant) =>
        FromDate(DateOnly.FromDateTime(localInstant.DateTime));

    /// <summary>
    /// Uses the clock's local time zone, including custom zones supplied by callers.
    /// </summary>
    public static string FromTimeProvider(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return FromDateTime(clock.GetLocalNow());
    }

    /// <summary>
    /// Creates default calendar dates derived from the school year name:
    /// 1 August of start year through 31 July of end year.
    /// </summary>
    public static SchoolYearCalendar CreateDefault(string schoolYear)
    {
        var (startYear, endYear) = ParseYears(schoolYear);
        var startDate = new DateOnly(startYear, AcademicStartMonth, 1);
        var endDate = new DateOnly(endYear, 7, 31);
        return new SchoolYearCalendar(
            SchoolYear: schoolYear.Trim(),
            StartDate: startDate,
            EndDate: endDate);
    }

    /// <summary>
    /// Evaluates the current state for this school year at a given date/time.
    /// </summary>
    public SchoolYearState EvaluateState(DateOnly today, DateTime? utcNow = null) =>
        SchoolYearStateEvaluator.EvaluateState(this, today, utcNow);
}
