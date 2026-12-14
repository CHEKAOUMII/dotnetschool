using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;

namespace Pencil2.Infrastructure.Data;

/// <summary>Snapshots live only as long as the verified operation.</summary>
internal sealed class TenantSchoolCalendar(TenantOperationScope scope,
    IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope ambient, TimeProvider clock) : ISchoolCalendar
{
    public ISchoolYearCalendarSnapshot Snapshot =>
        scope.RequireEntry().Calendar ?? new SchoolYearCalendarSnapshot([], clock);

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var entry = scope.RequireEntry();
        var repository = new EfSchoolYearCalendarRepository(factory, ambient);
        var years = await repository.ListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        bool refresh = false;
        foreach (var year in years)
        {
            if ((year.ReopenUntil.HasValue || !year.ClosedAt.HasValue)
                && SchoolYearStateEvaluator.EvaluateState(year, now) == SchoolYearState.Closed)
            {
                await repository.SettleExpiredAsync(year.SchoolYear, now, ct);
                refresh = true;
            }
        }

        if (refresh)
        {
            years = await repository.ListAsync(ct);
        }
        entry.Calendar = new SchoolYearCalendarSnapshot(years, clock);
    }
}
