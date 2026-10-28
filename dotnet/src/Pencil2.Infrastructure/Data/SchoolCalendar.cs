using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Infrastructure adapter implementing <see cref="ISchoolCalendar"/> (D-SA1, Task 6).
/// Caches an immutable <see cref="ISchoolYearCalendarSnapshot"/> in memory and reloads on demand.
/// </summary>
public sealed class SchoolCalendar : ISchoolCalendar
{
    private readonly Func<ISchoolYearCalendarRepository> _repoFactory;
    private readonly TimeProvider _clock;
    private volatile ISchoolYearCalendarSnapshot _snapshot;

    public SchoolCalendar(Func<ISchoolYearCalendarRepository> repoFactory, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(repoFactory);
        _repoFactory = repoFactory;
        _clock = clock ?? TimeProvider.System;
        _snapshot = new SchoolYearCalendarSnapshot([], _clock);
    }

    public SchoolCalendar(ISchoolYearCalendarRepository repository, TimeProvider? clock = null)
        : this(() => repository ?? throw new ArgumentNullException(nameof(repository)), clock)
    {
    }

    public ISchoolYearCalendarSnapshot Snapshot => _snapshot;

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        ISchoolYearCalendarRepository repo = _repoFactory();
        List<SchoolYearCalendar> years = (await repo.ListAsync(ct).ConfigureAwait(false)).ToList();
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        for (int i = 0; i < years.Count; i++)
        {
            SchoolYearCalendar year = years[i];
            if (SchoolYearStateEvaluator.EvaluateState(year, now) != SchoolYearState.Closed)
            {
                continue;
            }

            if (!year.ReopenUntil.HasValue && year.ClosedAt.HasValue)
            {
                continue;
            }

            SchoolYearCalendar settled = year with
            {
                ClosedAt = year.ClosedAt ?? now,
                ReopenUntil = null,
                ReopenReason = null,
                ReopenedByUserId = null,
                ReopenedAt = null,
                PersistedState = SchoolYearState.Closed,
            };
            years[i] = await repo.SaveAsync(settled, ct).ConfigureAwait(false);
        }

        _snapshot = new SchoolYearCalendarSnapshot(years, _clock);
    }
}
