using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Optional per-tenant seam deciding whether refreshing the tenant calendar
/// may persist an expired-reopen settlement to the school database. The
/// server registers an implementation backed by the subscription write gate
/// (review #9): a read-only/expired subscription must not write school rows
/// merely because a read refreshed the calendar, so the settlement is then
/// computed for the snapshot only. When no implementation is registered the
/// calendar keeps its previous behaviour and always persists. Implementations
/// must be keyed by the tenant resolved for the current operation, never by
/// client-supplied data.
/// </summary>
public interface ITenantCalendarSettlementPolicy
{
    /// <summary>
    /// True when this tenant may persist settlement of an expired reopened
    /// school year right now; false to compute the settled snapshot in
    /// memory without writing any row.
    /// </summary>
    Task<bool> MayPersistExpiredYearSettlementAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>Snapshots live only as long as the verified operation.</summary>
internal sealed class TenantSchoolCalendar(TenantOperationScope scope,
    IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope ambient, TimeProvider clock,
    ITenantCalendarSettlementPolicy? settlementPolicy = null) : ISchoolCalendar
{
    public ISchoolYearCalendarSnapshot Snapshot =>
        scope.RequireEntry().Calendar ?? new SchoolYearCalendarSnapshot([], clock);

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var entry = scope.RequireEntry();
        var repository = new EfSchoolYearCalendarRepository(factory, ambient);
        var years = await repository.ListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;

        bool hasExpired = years.Any(year => RequiresExpiredSettlement(year, now));
        if (hasExpired && await MayPersistSettlementAsync(entry.Destination.TenantId, ct).ConfigureAwait(false))
        {
            foreach (var year in years)
            {
                if (RequiresExpiredSettlement(year, now))
                {
                    await repository.SettleExpiredAsync(year.SchoolYear, now, ct);
                }
            }

            years = await repository.ListAsync(ct);
        }
        else if (hasExpired)
        {
            // Read-only subscription (review #9): a read must not write. The
            // persisted row keeps its expired reopen fields until a writable
            // request settles it; this snapshot already reports the year
            // closed, exactly as the persisted settlement would.
            years = ApplyExpiredSettlementForSnapshot(years, now);
        }

        entry.Calendar = new SchoolYearCalendarSnapshot(years, clock);
    }

    private async Task<bool> MayPersistSettlementAsync(Guid tenantId, CancellationToken ct)
    {
        if (settlementPolicy is null)
        {
            return true;
        }

        try
        {
            return await settlementPolicy.MayPersistExpiredYearSettlementAsync(tenantId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail closed for persistence only: the snapshot below is still
            // computed (virtually settled), so a registry hiccup cannot turn
            // a read into a school-database write or a failed request.
            return false;
        }
    }

    /// <summary>
    /// The settlement candidates, identical to the predicate the persisted
    /// path has always used: an expired reopen, or a year that evaluates
    /// closed without a persisted close, but never an explicitly closed year.
    /// </summary>
    internal static bool RequiresExpiredSettlement(SchoolYearCalendar year, DateTime now) =>
        (year.ReopenUntil.HasValue || !year.ClosedAt.HasValue)
        && SchoolYearStateEvaluator.EvaluateState(year, now) == SchoolYearState.Closed;

    /// <summary>
    /// The settled shape of one year, mirroring what the persisted settlement
    /// (and the single-school <c>SchoolCalendar</c>) stores: closed at the
    /// original close instant when there was one, all reopen fields cleared.
    /// </summary>
    internal static SchoolYearCalendar SettleExpiredYearForSnapshot(SchoolYearCalendar year, DateTime now) =>
        year with
        {
            ClosedAt = year.ClosedAt ?? now,
            ReopenUntil = null,
            ReopenReason = null,
            ReopenedByUserId = null,
            ReopenedAt = null,
            PersistedState = SchoolYearState.Closed,
        };

    /// <summary>Applies <see cref="SettleExpiredYearForSnapshot"/> to every settlement candidate; other years pass through untouched.</summary>
    internal static IReadOnlyList<SchoolYearCalendar> ApplyExpiredSettlementForSnapshot(
        IReadOnlyList<SchoolYearCalendar> years, DateTime now) =>
        years.Select(year => RequiresExpiredSettlement(year, now) ? SettleExpiredYearForSnapshot(year, now) : year).ToList();
}
