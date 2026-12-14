using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;

namespace Pencil2.Infrastructure.Data;

public sealed class EfSchoolYearCalendarRepository : ISchoolYearCalendarRepository
{
    private readonly AmbientDbScope _db;

    public EfSchoolYearCalendarRepository(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<SchoolYearCalendar>> ListAsync(CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        List<SchoolYearRow> rows = await db.SchoolYears.AsNoTracking()
            .OrderBy(r => r.StartDate)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows.Select(MapToDomain).ToList();
    }

    public async Task<SchoolYearCalendar?> GetByYearAsync(string schoolYear, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return null;
        }

        string normalized = schoolYear.Trim();
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        SchoolYearRow? row = await db.SchoolYears.AsNoTracking()
            .FirstOrDefaultAsync(r => r.SchoolYear == normalized, ct)
            .ConfigureAwait(false);

        return row == null ? null : MapToDomain(row);
    }

    public async Task<SchoolYearCalendar> SaveAsync(SchoolYearCalendar calendar, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(calendar);

        string normalizedYear = calendar.SchoolYear.Trim();
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        SchoolYearCalendar? saved = null;
        await ExecuteWithExclusiveYearLockAsync(db, normalizedYear, async () =>
        {
            SchoolYearRow? existing = await db.SchoolYears
                .FirstOrDefaultAsync(r => r.SchoolYear == normalizedYear, ct)
                .ConfigureAwait(false);

            if (existing == null)
            {
                existing = new SchoolYearRow
                {
                    SchoolYear = normalizedYear,
                    StartDate = calendar.StartDate,
                    EndDate = calendar.EndDate,
                    ClosedAt = calendar.ClosedAt,
                    ReopenedByUserId = calendar.ReopenedByUserId,
                    ReopenedAt = calendar.ReopenedAt,
                    ReopenUntil = calendar.ReopenUntil,
                    ReopenReason = calendar.ReopenReason,
                    State = calendar.PersistedState ?? SchoolYearState.Preparing,
                };
                db.SchoolYears.Add(existing);
            }
            else
            {
                existing.StartDate = calendar.StartDate;
                existing.EndDate = calendar.EndDate;
                existing.ClosedAt = calendar.ClosedAt;
                existing.ReopenedByUserId = calendar.ReopenedByUserId;
                existing.ReopenedAt = calendar.ReopenedAt;
                existing.ReopenUntil = calendar.ReopenUntil;
                existing.ReopenReason = calendar.ReopenReason;
                if (calendar.PersistedState.HasValue)
                {
                    existing.State = calendar.PersistedState.Value;
                }
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            saved = MapToDomain(existing);
        }, ct).ConfigureAwait(false);

        return saved!;
    }

    public async Task CloseAsync(string schoolYear, DateTime closedAt, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);

        string normalized = schoolYear.Trim();
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        await ExecuteWithExclusiveYearLockAsync(db, normalized, async () =>
        {
            SchoolYearRow? existing = await db.SchoolYears
                .FirstOrDefaultAsync(r => r.SchoolYear == normalized, ct)
                .ConfigureAwait(false);

            if (existing == null)
            {
                var def = SchoolYearCalendar.CreateDefault(normalized);
                existing = new SchoolYearRow
                {
                    SchoolYear = normalized,
                    StartDate = def.StartDate,
                    EndDate = def.EndDate,
                    ClosedAt = closedAt,
                    State = SchoolYearState.Closed,
                };
                db.SchoolYears.Add(existing);
            }
            else
            {
                existing.ClosedAt = closedAt;
                existing.State = SchoolYearState.Closed;
                existing.ReopenUntil = null;
                existing.ReopenedAt = null;
                existing.ReopenedByUserId = null;
                existing.ReopenReason = null;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    public async Task ReopenAsync(
        string schoolYear,
        long userId,
        DateTime reopenedAt,
        DateTime reopenUntil,
        string reason,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        string normalized = schoolYear.Trim();
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        await ExecuteWithExclusiveYearLockAsync(db, normalized, async () =>
        {
            SchoolYearRow? existing = await db.SchoolYears
                .FirstOrDefaultAsync(r => r.SchoolYear == normalized, ct)
                .ConfigureAwait(false);

            if (existing == null)
            {
                var def = SchoolYearCalendar.CreateDefault(normalized);
                existing = new SchoolYearRow
                {
                    SchoolYear = normalized,
                    StartDate = def.StartDate,
                    EndDate = def.EndDate,
                    ClosedAt = reopenedAt,
                    ReopenedByUserId = userId,
                    ReopenedAt = reopenedAt,
                    ReopenUntil = reopenUntil,
                    ReopenReason = reason,
                    State = SchoolYearState.Reopened,
                };
                db.SchoolYears.Add(existing);
            }
            else
            {
                existing.ReopenedByUserId = userId;
                existing.ReopenedAt = reopenedAt;
                existing.ReopenUntil = reopenUntil;
                existing.ReopenReason = reason;
                existing.State = SchoolYearState.Reopened;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    internal async Task SettleExpiredAsync(string year, DateTime now, CancellationToken ct)
    {
        await using var lease = _db.Lease();
        var db = lease.Context;
        await ExecuteWithExclusiveYearLockAsync(db, year, async () =>
        {
            // A director may have extended the reopening since the initial scan.
            var row = await db.SchoolYears.SingleOrDefaultAsync(x => x.SchoolYear == year, ct);
            if (row is null || SchoolYearStateEvaluator.EvaluateState(MapToDomain(row), now) != SchoolYearState.Closed
                || (row.ReopenUntil is null && row.ClosedAt.HasValue))
            {
                return;
            }

            row.ClosedAt ??= now;
            row.State = SchoolYearState.Closed;
            row.ReopenUntil = null;
            row.ReopenedAt = null;
            row.ReopenedByUserId = null;
            row.ReopenReason = null;
            await db.SaveChangesAsync(ct);
        }, ct);
    }

    private static async Task ExecuteWithExclusiveYearLockAsync(
        Pencil2DbContext db,
        string normalizedYear,
        Func<Task> action,
        CancellationToken ct)
    {
        if (!db.Database.IsNpgsql())
        {
            await action().ConfigureAwait(false);
            return;
        }

        if (db.Database.CurrentTransaction is not null)
        {
            await PostgresAdvisoryLocks.AcquireExclusiveYearLockAsync(db, normalizedYear, ct).ConfigureAwait(false);
            await action().ConfigureAwait(false);
            return;
        }

        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx =
            await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await PostgresAdvisoryLocks.AcquireExclusiveYearLockAsync(db, normalizedYear, ct).ConfigureAwait(false);
        await action().ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static SchoolYearCalendar MapToDomain(SchoolYearRow row)
    {
        return new SchoolYearCalendar(
            SchoolYear: row.SchoolYear,
            StartDate: row.StartDate,
            EndDate: row.EndDate,
            ClosedAt: row.ClosedAt,
            ReopenedByUserId: row.ReopenedByUserId,
            ReopenedAt: row.ReopenedAt,
            ReopenUntil: row.ReopenUntil,
            ReopenReason: row.ReopenReason,
            Id: row.Id,
            PersistedState: row.State);
    }
}
