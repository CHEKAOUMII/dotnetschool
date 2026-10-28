using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>EF persistence adapter for timetable JSON documents scoped by year and cycle.</summary>
public sealed class EfTimetableDataStore : ITimetableDataStore
{
    private readonly AmbientDbScope _db;
    private readonly TimeProvider _clock;

    public EfTimetableDataStore(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<TimetableDataRow?> GetAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        using DbContextLease lease = _db.Lease();
        return await lease.Context.TimetableData.AsNoTracking()
            .FirstOrDefaultAsync(row => row.SchoolYear == schoolYear && row.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);
    }

    public async Task UpsertAsync(
        string schoolYear, string cycleCode, string json, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentNullException.ThrowIfNull(json);

        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        TimetableDataRow? row = await context.TimetableData
            .FirstOrDefaultAsync(existing =>
                existing.SchoolYear == schoolYear && existing.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);

        if (row is null)
        {
            row = new TimetableDataRow { SchoolYear = schoolYear, CycleCode = cycleCode };
            context.TimetableData.Add(row);
        }

        row.DataJson = json;
        row.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        TimetableDataRow? row = await context.TimetableData
            .FirstOrDefaultAsync(existing =>
                existing.SchoolYear == schoolYear && existing.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);
        if (row is null)
        {
            return;
        }

        context.TimetableData.Remove(row);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
