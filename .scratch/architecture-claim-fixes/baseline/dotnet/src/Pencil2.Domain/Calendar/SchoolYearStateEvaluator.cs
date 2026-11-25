namespace Pencil2.Domain.Calendar;

/// <summary>
/// Pure domain evaluator for school year states and calendar defaults (D-SA1).
/// Enforces:
/// 1. Preparing before StartDate; Active between StartDate and EndDate; Closed after EndDate or once ClosedAt is set.
/// 2. Clock rollback protection: once ClosedAt is set, moving system clock back stays Closed.
/// 3. Reopen window: while ReopenUntil is in the future, state is Reopened; when it passes, returns to Closed.
/// 4. August rollover: in August, sessions move to the preparing year once the previous year closes.
/// </summary>
public static class SchoolYearStateEvaluator
{
    /// <summary>
    /// Evaluates the state of a school year calendar at a given calendar date and UTC timestamp.
    /// </summary>
    public static SchoolYearState EvaluateState(SchoolYearCalendar calendar, DateOnly today, DateTime? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(calendar);

        DateTime effectiveUtc = utcNow ?? today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        // 1. Reopened while ReopenUntil is in the future
        if (calendar.ReopenUntil.HasValue)
        {
            if (effectiveUtc < calendar.ReopenUntil.Value)
            {
                return SchoolYearState.Reopened;
            }

            // Reopen expired -> returns to Closed
            return SchoolYearState.Closed;
        }

        // 2. Closed once ClosedAt is set (clock rollback protection)
        if (calendar.ClosedAt.HasValue)
        {
            return SchoolYearState.Closed;
        }

        // 3. Evaluated against snapshot dates (e.g. app left open across 31 July and 1 August)
        if (today > calendar.EndDate)
        {
            return SchoolYearState.Closed;
        }

        if (today < calendar.StartDate)
        {
            return SchoolYearState.Preparing;
        }

        return SchoolYearState.Active;
    }

    /// <summary>
    /// Evaluates state using a DateTimeOffset timestamp.
    /// </summary>
    public static SchoolYearState EvaluateState(SchoolYearCalendar calendar, DateTimeOffset now)
    {
        DateOnly today = DateOnly.FromDateTime(now.LocalDateTime);
        return EvaluateState(calendar, today, now.UtcDateTime);
    }

    /// <summary>
    /// Evaluates state using TimeProvider clock.
    /// </summary>
    public static SchoolYearState EvaluateState(SchoolYearCalendar calendar, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return EvaluateState(calendar, clock.GetLocalNow());
    }

    /// <summary>
    /// Writes to Preparing, Active, and Reopened years are allowed; writes to a Closed year are refused with YEAR_CLOSED.
    /// </summary>
    public static bool IsWritable(SchoolYearState state) =>
        state is SchoolYearState.Preparing or SchoolYearState.Active or SchoolYearState.Reopened;

    /// <summary>
    /// Resolves the default academic year for a session at sign-in (D-SA1).
    /// Algorithm:
    /// 1. If calendar is empty, fallback to fallbackYear (e.g. ComputeCurrentAcademicYear).
    /// 2. If stored active year is Closed, and calendar has a following year that is Preparing or Active,
    ///    move to that following year (August rollover rule).
    /// 3. If stored active year is Preparing, Active, or Reopened, keep stored year.
    /// 4. If stored active year is null/empty or not in calendar:
    ///    - Pick Active year if any;
    ///    - Else pick next Preparing year;
    ///    - Else pick most recently closed year;
    ///    - Else fallbackYear.
    /// </summary>
    public static string ResolveDefaultYear(
        string? storedYear,
        IReadOnlyCollection<SchoolYearCalendar> calendarYears,
        DateOnly today,
        string fallbackYear,
        DateTime? utcNow = null)
    {
        if (calendarYears == null || calendarYears.Count == 0)
        {
            return fallbackYear;
        }

        var calendarMap = new Dictionary<string, SchoolYearCalendar>(StringComparer.OrdinalIgnoreCase);
        foreach (SchoolYearCalendar yr in calendarYears)
        {
            calendarMap[yr.SchoolYear] = yr;
        }

        string? trimmedStored = storedYear?.Trim();
        if (!string.IsNullOrEmpty(trimmedStored))
        {
            if (calendarMap.TryGetValue(trimmedStored, out SchoolYearCalendar? storedCal))
            {
                SchoolYearState storedState = EvaluateState(storedCal, today, utcNow);

                if (storedState == SchoolYearState.Closed)
                {
                    // Stored year is Closed: check for following year in calendar
                    try
                    {
                        string followingYear = SchoolYearCalendar.GetFollowingYear(storedCal.SchoolYear);
                        if (calendarMap.TryGetValue(followingYear, out SchoolYearCalendar? followingCal))
                        {
                            SchoolYearState followingState = EvaluateState(followingCal, today, utcNow);
                            if (followingState is SchoolYearState.Preparing or SchoolYearState.Active)
                            {
                                return followingCal.SchoolYear;
                            }
                        }
                    }
                    catch (ArgumentException)
                    {
                        // Invalid stored year format; proceed to standard fallback
                    }
                }
                else
                {
                    // Stored year is Preparing, Active, or Reopened: keep it
                    return storedCal.SchoolYear;
                }
            }
        }

        // With nothing stored or stored year closed without following preparing year:
        // Priority 1: Active year
        SchoolYearCalendar? activeYear = calendarYears
            .Where(y => EvaluateState(y, today, utcNow) == SchoolYearState.Active)
            .OrderByDescending(y => y.StartDate)
            .FirstOrDefault();

        if (activeYear != null)
        {
            return activeYear.SchoolYear;
        }

        // Priority 2: Next Preparing year (chronologically earliest preparing year)
        SchoolYearCalendar? nextPreparingYear = calendarYears
            .Where(y => EvaluateState(y, today, utcNow) == SchoolYearState.Preparing)
            .OrderBy(y => y.StartDate)
            .FirstOrDefault();

        if (nextPreparingYear != null)
        {
            return nextPreparingYear.SchoolYear;
        }

        // Priority 3: Most recently closed year
        SchoolYearCalendar? mostRecentlyClosedYear = calendarYears
            .Where(y => EvaluateState(y, today, utcNow) == SchoolYearState.Closed)
            .OrderByDescending(y => y.EndDate)
            .FirstOrDefault();

        if (mostRecentlyClosedYear != null)
        {
            return mostRecentlyClosedYear.SchoolYear;
        }

        return fallbackYear;
    }

    /// <summary>
    /// Overload for DateTimeOffset.
    /// </summary>
    public static string ResolveDefaultYear(
        string? storedYear,
        IReadOnlyCollection<SchoolYearCalendar> calendarYears,
        DateTimeOffset now,
        string fallbackYear)
    {
        DateOnly today = DateOnly.FromDateTime(now.LocalDateTime);
        return ResolveDefaultYear(storedYear, calendarYears, today, fallbackYear, now.UtcDateTime);
    }
}
