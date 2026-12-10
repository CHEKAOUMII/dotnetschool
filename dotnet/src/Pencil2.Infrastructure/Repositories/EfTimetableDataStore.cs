using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Timetable;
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

    public async Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);

        using DbContextLease lease = _db.Lease();
        return await lease.Context.TimetableData.AsNoTracking()
            .Where(row => row.SchoolYear == schoolYear)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TimetableDataRow>> ListByYearAndCycleAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        using DbContextLease lease = _db.Lease();
        return await lease.Context.TimetableData.AsNoTracking()
            .Where(row => row.SchoolYear == schoolYear && row.CycleCode == cycleCode)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
        UpsertAsync(schoolYear, cycleCode, json, null, null, null, null, ct);

    public async Task UpsertAsync(
        string schoolYear,
        string cycleCode,
        string json,
        int? expectedRevision,
        string? expectedGenerationId = null,
        string? policyJson = null,
        string? newGenerationId = null,
        CancellationToken ct = default)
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
            if (expectedRevision.HasValue && expectedRevision.Value > 0)
            {
                throw new TimetableConcurrencyException(
                    $"Timetable row for '{schoolYear}' / '{cycleCode}' was not found, but expected revision was {expectedRevision.Value}.",
                    schoolYear, cycleCode, expectedRevision, actualRevision: null);
            }

            if (!string.IsNullOrWhiteSpace(expectedGenerationId))
            {
                throw new TimetableConcurrencyException(
                    $"Timetable row for '{schoolYear}' / '{cycleCode}' was not found, but expected generation was '{expectedGenerationId}'.",
                    schoolYear, cycleCode, expectedRevision, actualRevision: null, expectedGenerationId: expectedGenerationId, actualGenerationId: null);
            }

            row = new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                Revision = 1,
                GenerationId = !string.IsNullOrWhiteSpace(newGenerationId) ? newGenerationId : Guid.NewGuid().ToString(),
                DataJson = json,
                PolicyJson = policyJson,
                UpdatedAt = _clock.GetUtcNow().UtcDateTime,
            };
            context.TimetableData.Add(row);
        }
        else
        {
            if (expectedRevision.HasValue && (expectedRevision.Value == 0 || row.Revision != expectedRevision.Value))
            {
                throw new TimetableConcurrencyException(
                    $"Timetable revision mismatch for '{schoolYear}' / '{cycleCode}'. Expected {expectedRevision.Value}, actual {row.Revision}.",
                    schoolYear, cycleCode, expectedRevision, row.Revision, expectedGenerationId, row.GenerationId);
            }

            if (!string.IsNullOrWhiteSpace(expectedGenerationId)
                && !string.Equals(row.GenerationId, expectedGenerationId, StringComparison.Ordinal))
            {
                throw new TimetableConcurrencyException(
                    $"Timetable generation mismatch for '{schoolYear}' / '{cycleCode}'. Expected '{expectedGenerationId}', actual '{row.GenerationId}'.",
                    schoolYear, cycleCode, expectedRevision, row.Revision, expectedGenerationId, row.GenerationId);
            }

            row.Revision = (row.Revision <= 0 ? 1 : row.Revision) + 1;
            if (!string.IsNullOrWhiteSpace(newGenerationId))
            {
                row.GenerationId = newGenerationId;
            }
            else if (string.IsNullOrWhiteSpace(row.GenerationId))
            {
                row.GenerationId = Guid.NewGuid().ToString();
            }

            row.DataJson = json;
            if (policyJson is not null)
            {
                row.PolicyJson = policyJson;
            }
            row.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        }

        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(entry => entry.Entity == row))
        {
            throw new TimetableConcurrencyException("The timetable changed during the write.", ex);
        }
        catch (DbUpdateException ex) when (context.Entry(row).State == EntityState.Added
            && DbFailureClassifier.ClassifyChain(ex) == DbFailure.Duplicate)
        {
            throw new TimetableConcurrencyException("The timetable was created concurrently.", ex);
        }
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
        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.Any(entry => entry.Entity == row))
        {
            throw new TimetableConcurrencyException("The timetable changed during deletion.", ex);
        }
    }
}
