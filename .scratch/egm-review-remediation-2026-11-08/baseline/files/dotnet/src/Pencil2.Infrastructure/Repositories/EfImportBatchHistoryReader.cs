// Import-boundary ticket 04 (metadata milestone): read-only SQLCipher projection
// over import_batches. Scope is pushed into the SQL WHERE clauses; results are
// bounded and deterministically ordered newest first. No raw columns exist on
// this table and none are read. Not a permission-free history endpoint:
// ImportBatchHistoryService authorizes before this port is called.

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Importing;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="IImportBatchHistoryReader"/>. Reads join the
/// ambient unit when one is active (the same lease pattern as every repository)
/// or lease a short context otherwise.
/// </summary>
public sealed class EfImportBatchHistoryReader : IImportBatchHistoryReader
{
    /// <summary>Hard ceiling applied even if the caller asks for more rows.</summary>
    public const int MaxHardLimit = 100;

    private static readonly Expression<Func<ImportBatch, ImportBatchSummary>> Projection =
        batch => new ImportBatchSummary(
            batch.Id,
            batch.Status,
            batch.StartedAtUtc,
            batch.FinishedAtUtc,
            batch.Kind,
            batch.SchoolYear,
            batch.CycleCode,
            batch.SourceFileName,
            batch.ErrorCode,
            batch.CommittedCount,
            batch.SkippedCount,
            batch.RejectedCount,
            batch.CountUnit,
            batch.GradeBatchId,
            batch.RawCoverage);

    private readonly AmbientDbScope _db;

    public EfImportBatchHistoryReader(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<ImportBatchSummary>> ListInScopeAsync(
        long actorUserId,
        string schoolYear,
        string cycleCode,
        int maxCount,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);

        string year = schoolYear.Trim();
        string cycle = cycleCode.Trim();
        int limit = Math.Clamp(maxCount, 1, MaxHardLimit);

        await using DbContextLease lease = _db.Lease();
        return await lease.Context.ImportBatches
            .AsNoTracking()
            .Where(batch => batch.ActorUserId == actorUserId
                && batch.SchoolYear == year
                && batch.CycleCode == cycle)
            .OrderByDescending(batch => batch.StartedAtUtc)
            .ThenByDescending(batch => batch.Id)
            .Take(limit)
            .Select(Projection)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<ImportBatchSummary?> FindOwnAsync(
        long batchId,
        long actorUserId,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);

        await using DbContextLease lease = _db.Lease();
        return await lease.Context.ImportBatches
            .AsNoTracking()
            .Where(batch => batch.Id == batchId && batch.ActorUserId == actorUserId)
            .Select(Projection)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
    }
}
