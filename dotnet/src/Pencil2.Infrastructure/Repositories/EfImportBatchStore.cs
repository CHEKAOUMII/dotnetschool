// Import-boundary ticket 03: durable import-attempt metadata. CreateStarted is a
// short standalone operation so the Started row exists before academic writes;
// Complete joins the caller's data unit so a rolled-back import cannot leave a
// success marker behind. The status column is an EF concurrency token, making
// Started -> terminal a conditional update rather than a read-then-write race.

using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Importing;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="IImportBatchStore"/> over the
/// <c>import_batches</c> metadata table.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CreateStartedAsync"/> refuses to run inside an ambient data unit:
/// the Started row must commit on its own before any academic write begins.
/// </para>
/// <para>
/// <see cref="CompleteAsync"/> runs inside the ambient unit when one is active,
/// so the terminal outcome and the data writes commit or roll back together.
/// Outside a unit it owns a short context and transaction. The conditional
/// Started-to-terminal transition relies on the configured concurrency token and
/// returns <see langword="false"/> when the row is missing or another terminal
/// outcome already won.
/// </para>
/// </remarks>
public sealed class EfImportBatchStore : IImportBatchStore, IImportAttemptRecoveryStore
{
    private readonly AmbientDbScope _db;
    private readonly IUnitOfWork _unit;

    public EfImportBatchStore(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null,
        IUnitOfWork? unit = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _unit = unit ?? new EfUnitOfWork(_db);
    }

    public Task<long> CreateStartedAsync(ImportBatch batch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ValidateStarted(batch);
        if (_db.HasActiveUnit)
        {
            throw new InvalidOperationException(
                "CreateStartedAsync must commit the Started batch before an ambient data unit opens.");
        }

        batch.StartedAtUtc = NormalizeUtc(batch.StartedAtUtc);
        return _unit.ExecuteAsync(
            async token =>
            {
                await using DbContextLease lease = _db.Lease();
                Pencil2DbContext context = lease.Context;
                context.ImportBatches.Add(batch);
                await context.SaveChangesAsync(token).ConfigureAwait(false);
                return batch.Id;
            },
            ct);
    }

    public Task<bool> CompleteAsync(
        long batchId, ImportBatchCompletion completion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchId);

        return _unit.ExecuteAsync(
            async token =>
            {
                await using DbContextLease lease = _db.Lease();
                Pencil2DbContext context = lease.Context;
                ImportBatch? batch = await context.ImportBatches
                    .FirstOrDefaultAsync(row => row.Id == batchId, token).ConfigureAwait(false);
                if (batch is null || batch.Status != ImportBatchStatus.Started)
                {
                    return false;
                }

                ApplyCompletion(batch, completion);
                try
                {
                    await context.SaveChangesAsync(token).ConfigureAwait(false);
                    return true;
                }
                catch (DbUpdateConcurrencyException exception)
                    when (exception.Entries.All(entry => ReferenceEquals(entry.Entity, batch)))
                {
                    // Another completion won the Started -> terminal transition.
                    // Detach so the losing update cannot poison the ambient unit.
                    context.Entry(batch).State = EntityState.Detached;
                    return false;
                }
            },
            ct);
    }

    public async Task<ImportBatch?> FindAsync(long batchId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.ImportBatches
            .AsNoTracking()
            .FirstOrDefaultAsync(batch => batch.Id == batchId, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ImportAttemptRecoveryRow>> ListStartedAsync(CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.ImportBatches
            .AsNoTracking()
            .Where(batch => batch.Status == ImportBatchStatus.Started)
            .OrderBy(batch => batch.Id)
            .Select(batch => new ImportAttemptRecoveryRow(
                batch.Id,
                batch.Status,
                batch.ExecutorInstanceId,
                batch.CommittedCount,
                batch.SkippedCount,
                batch.RejectedCount,
                batch.GradeBatchId,
                batch.FinishedAtUtc,
                batch.ErrorCode))
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<ImportAttemptRecoveryRow?> FindRecoveryAsync(long batchId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchId);
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.ImportBatches
            .AsNoTracking()
            .Where(batch => batch.Id == batchId)
            .Select(batch => new ImportAttemptRecoveryRow(
                batch.Id,
                batch.Status,
                batch.ExecutorInstanceId,
                batch.CommittedCount,
                batch.SkippedCount,
                batch.RejectedCount,
                batch.GradeBatchId,
                batch.FinishedAtUtc,
                batch.ErrorCode))
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
    }

    public Task<bool> TryMarkInterruptedAsync(
        long batchId,
        DateTime finishedAtUtc,
        string reasonCode,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        if (finishedAtUtc == default)
        {
            throw new ArgumentOutOfRangeException(
                nameof(finishedAtUtc), "An interruption needs a finish timestamp.");
        }

        if (_db.HasActiveUnit)
        {
            throw new InvalidOperationException(
                "TryMarkInterruptedAsync commits outside any ambient data unit.");
        }

        string reason = reasonCode.Trim();
        return _unit.ExecuteAsync(
            async token =>
            {
                await using DbContextLease lease = _db.Lease();
                Pencil2DbContext context = lease.Context;
                ImportBatch? batch = await context.ImportBatches
                    .FirstOrDefaultAsync(row => row.Id == batchId, token).ConfigureAwait(false);
                if (!IsCleanStarted(batch))
                {
                    return false;
                }

                DateTime startedAtUtc = NormalizeUtc(batch!.StartedAtUtc);
                DateTime finished = NormalizeUtc(finishedAtUtc);
                if (finished < startedAtUtc)
                {
                    throw new ArgumentException(
                        "An interruption cannot finish before the attempt started.", nameof(finishedAtUtc));
                }

                batch.Status = ImportBatchStatus.Interrupted;
                batch.FinishedAtUtc = finished;
                batch.ErrorCode = reason;
                try
                {
                    await context.SaveChangesAsync(token).ConfigureAwait(false);
                    return true;
                }
                catch (DbUpdateConcurrencyException exception)
                    when (exception.Entries.All(entry => ReferenceEquals(entry.Entity, batch)))
                {
                    context.Entry(batch).State = EntityState.Detached;
                    return false;
                }
            },
            ct);
    }

    private static bool IsCleanStarted(ImportBatch? batch) =>
        batch is not null
        && batch.Status == ImportBatchStatus.Started
        && batch.FinishedAtUtc is null
        && batch.CommittedCount == 0
        && batch.SkippedCount == 0
        && batch.RejectedCount == 0
        && batch.GradeBatchId is null;

    private static void ValidateStarted(ImportBatch batch)
    {
        if (batch.Id != 0)
        {
            throw new ArgumentException(
                "A new import batch must not carry an identity.", nameof(batch));
        }

        if (batch.Status != ImportBatchStatus.Started)
        {
            throw new ArgumentException(
                "A new import batch must start in the Started status.", nameof(batch));
        }

        if (batch.FinishedAtUtc is not null)
        {
            throw new ArgumentException(
                "A started import batch cannot already have a completion timestamp.", nameof(batch));
        }

        if (batch.StartedAtUtc == default)
        {
            throw new ArgumentException(
                "A new import batch must carry a start timestamp.", nameof(batch));
        }

        if (batch.CommittedCount != 0 || batch.SkippedCount != 0 || batch.RejectedCount != 0)
        {
            throw new ArgumentException(
                "A started import batch cannot already report completed work.", nameof(batch));
        }

        if (string.IsNullOrWhiteSpace(batch.ExecutorInstanceId))
        {
            throw new ArgumentException(
                "A new import batch must identify the executor instance.", nameof(batch));
        }

        if (string.IsNullOrWhiteSpace(batch.RawCoverage))
        {
            throw new ArgumentException(
                "A new import batch must state its raw-coverage marker.", nameof(batch));
        }
    }

    private static void ApplyCompletion(
        ImportBatch batch, ImportBatchCompletion completion)
    {
        DateTime startedAtUtc = NormalizeUtc(batch.StartedAtUtc);
        DateTime finishedAtUtc = NormalizeUtc(completion.FinishedAtUtc);
        if (finishedAtUtc < startedAtUtc)
        {
            throw new ArgumentException(
                "A completion cannot finish before the batch started.", nameof(completion));
        }

        batch.Status = completion.Status;
        batch.FinishedAtUtc = finishedAtUtc;
        batch.CommittedCount = completion.CommittedCount;
        batch.SkippedCount = completion.SkippedCount;
        batch.RejectedCount = completion.RejectedCount;
        batch.ErrorCode = completion.ErrorCode;
        batch.GradeBatchId = completion.GradeBatchId;
        batch.CountUnit = completion.CountUnit;
    }

    /// <summary>
    /// Normalizes an instant to the UTC text representation's millisecond
    /// precision, so values read back from the database compare equal.
    /// </summary>
    private static DateTime NormalizeUtc(DateTime value)
    {
        DateTime utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
        return new DateTime(
            utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
    }
}
