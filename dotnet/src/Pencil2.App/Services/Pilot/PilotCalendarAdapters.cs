using Pencil2.Application.Absences;
using Pencil2.Application.Calendar;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Immutable school-year calendar snapshot hydrated from <c>GET /api/v1/calendar/years</c>.
/// </summary>
public sealed class PilotSchoolYearCalendarSnapshot : ISchoolYearCalendarSnapshot
{
    private readonly Dictionary<string, (SchoolYearCalendar Calendar, SchoolYearState State)> _byYear;
    private readonly TimeProvider _clock;

    public PilotSchoolYearCalendarSnapshot(
        IEnumerable<SchoolYearSummaryDto> years,
        string? activeSchoolYear,
        TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _byYear = new Dictionary<string, (SchoolYearCalendar, SchoolYearState)>(StringComparer.OrdinalIgnoreCase);

        List<SchoolYearCalendar> list = [];
        foreach (SchoolYearSummaryDto dto in years ?? [])
        {
            if (string.IsNullOrWhiteSpace(dto.SchoolYear))
            {
                continue;
            }

            SchoolYearCalendar defaults = SchoolYearCalendar.CreateDefault(dto.SchoolYear);
            SchoolYearState state = ParseState(dto.State);
            SchoolYearCalendar cal = defaults with
            {
                StartDate = dto.StartDate ?? defaults.StartDate,
                EndDate = dto.EndDate ?? defaults.EndDate,
                ClosedAt = state == SchoolYearState.Closed ? DateTime.UnixEpoch : null,
                PersistedState = state,
            };

            _byYear[cal.SchoolYear] = (cal, state);
            list.Add(cal);
        }

        Years = list;
        ActiveSchoolYear = activeSchoolYear;
    }

    public IReadOnlyList<SchoolYearCalendar> Years { get; }

    public string? ActiveSchoolYear { get; }

    public SchoolYearCalendar? FindYear(string schoolYear)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return null;
        }

        return _byYear.TryGetValue(schoolYear.Trim(), out var entry) ? entry.Calendar : null;
    }

    public SchoolYearState GetState(string schoolYear, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return SchoolYearState.Closed;
        }

        if (_byYear.TryGetValue(schoolYear.Trim(), out var entry))
        {
            return entry.State;
        }

        try
        {
            SchoolYearCalendar defaults = SchoolYearCalendar.CreateDefault(schoolYear);
            return SchoolYearStateEvaluator.EvaluateState(defaults, now ?? _clock.GetLocalNow());
        }
        catch (ArgumentException)
        {
            return SchoolYearState.Closed;
        }
    }

    public bool IsWritable(string schoolYear, DateTimeOffset? now = null) =>
        SchoolYearStateEvaluator.IsWritable(GetState(schoolYear, now));

    public bool IsClosed(string schoolYear) =>
        GetState(schoolYear) == SchoolYearState.Closed;

    public string ResolveDefaultYear(string? storedYear, DateTimeOffset? now = null, string? fallbackYear = null)
    {
        if (!string.IsNullOrWhiteSpace(ActiveSchoolYear))
        {
            return ActiveSchoolYear;
        }

        DateTimeOffset effective = now ?? _clock.GetLocalNow();
        string fallback = fallbackYear ?? SchoolYearCalendar.FromDateTime(effective);
        return SchoolYearStateEvaluator.ResolveDefaultYear(storedYear, Years, effective, fallback);
    }

    public static SchoolYearState ParseState(string? rawState) =>
        (rawState ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "preparing" => SchoolYearState.Preparing,
            "active" => SchoolYearState.Active,
            "closed" => SchoolYearState.Closed,
            "reopened" => SchoolYearState.Reopened,
            _ => SchoolYearState.Preparing,
        };
}

/// <summary>
/// Server-backed <see cref="IHolidayProvider"/> updated from <c>GET /api/v1/calendar/years</c>
/// and <c>GET /api/v1/absences/daily-screen</c>. Never queries local SQLite.
/// </summary>
public sealed class PilotHolidayProvider : IHolidayProvider
{
    private readonly object _sync = new();
    private HashSet<DateOnly> _holidays = [];
    private Dictionary<DateOnly, string> _holidayNames = [];

    public void ReplaceFromCalendar(IEnumerable<CalendarHolidayDto>? holidays)
    {
        HashSet<DateOnly> dates = [];
        Dictionary<DateOnly, string> names = [];
        if (holidays is not null)
        {
            foreach (CalendarHolidayDto holiday in holidays)
            {
                DateOnly current = holiday.StartDate;
                DateOnly end = holiday.EndDate >= holiday.StartDate ? holiday.EndDate : holiday.StartDate;
                while (current <= end)
                {
                    dates.Add(current);
                    if (!string.IsNullOrWhiteSpace(holiday.Name))
                    {
                        names[current] = holiday.Name.Trim();
                    }

                    current = current.AddDays(1);
                }
            }
        }

        lock (_sync)
        {
            _holidays = dates;
            _holidayNames = names;
        }
    }

    public void MarkHoliday(DateOnly date, string? name = null)
    {
        lock (_sync)
        {
            _holidays.Add(date);
            if (!string.IsNullOrWhiteSpace(name))
            {
                _holidayNames[date] = name.Trim();
            }
        }
    }

    public bool IsHoliday(DateOnly targetDate)
    {
        lock (_sync)
        {
            return _holidays.Contains(targetDate);
        }
    }

    public string? GetHolidayName(DateOnly targetDate)
    {
        lock (_sync)
        {
            return _holidayNames.GetValueOrDefault(targetDate);
        }
    }

    public ISet<DateOnly> GetHolidays()
    {
        lock (_sync)
        {
            return new HashSet<DateOnly>(_holidays);
        }
    }
}

/// <summary>
/// Server-backed <see cref="ISchoolCalendar"/> calling <c>GET /api/v1/calendar/years</c>.
/// </summary>
public sealed class PilotSchoolCalendar(
    PilotSessionState sessionState,
    PilotHolidayProvider holidayProvider,
    TimeProvider? clock = null) : ISchoolCalendar
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotHolidayProvider _holidays = holidayProvider ?? throw new ArgumentNullException(nameof(holidayProvider));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private volatile ISchoolYearCalendarSnapshot _snapshot = new PilotSchoolYearCalendarSnapshot([], null, clock);

    public ISchoolYearCalendarSnapshot Snapshot => _snapshot;

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (!_sessionState.IsAuthenticated)
        {
            _snapshot = new PilotSchoolYearCalendarSnapshot([], null, _clock);
            _holidays.ReplaceFromCalendar(null);
            return;
        }

        if (string.IsNullOrWhiteSpace(_sessionState.RequireClient().ActiveCycleCode))
        {
            // Calendar endpoint requires X-Cycle-Code; keep current empty snapshot until a cycle is active.
            return;
        }

        CalendarYearsOverviewResponse overview = await _sessionState
            .ExecuteAsync(static (client, token) => client.GetCalendarYearsAsync(token), ct)
            .ConfigureAwait(false);

        _snapshot = new PilotSchoolYearCalendarSnapshot(overview.Years, overview.ActiveSchoolYear, _clock);
        _holidays.ReplaceFromCalendar(overview.Holidays);
        _sessionState.CalendarOverview = overview;
    }
}
