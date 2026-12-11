using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;

namespace Pencil2.Server.Persistence;

/// <summary>
/// Durable EF Core-backed <see cref="IOperationIdempotencyStore"/> enforcing atomic claim
/// insertion via primary-key uniqueness on (UserId, RouteKey, OperationId) across PostgreSQL and SQLite.
/// </summary>
public sealed class DbOperationIdempotencyStore(
    IDbContextFactory<ServerOperationalDbContext> contextFactory,
    TimeProvider clock,
    AmbientDbScope ambient) : IOperationIdempotencyStore
{
    private readonly IDbContextFactory<ServerOperationalDbContext> _contextFactory =
        contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly AmbientDbScope _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));

    public async Task<IdempotencyClaimResult> TryBeginAsync(
        string operationId,
        long userId,
        string routeKey,
        string requestHash,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeKey);
        ArgumentNullException.ThrowIfNull(requestHash);

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            await using ServerOperationalDbContext db = await CreateContextAsync(ct).ConfigureAwait(false);

            ServerIdempotencyRow row = new()
            {
                UserId = userId,
                RouteKey = routeKey,
                OperationId = operationId,
                RequestHash = requestHash,
                IsInFlight = true,
                StatusCode = 0,
                ContentType = string.Empty,
                ResponseBodyJson = string.Empty,
                RecordedAtUtc = FormatUtc(_clock.GetUtcNow()),
            };

            db.IdempotencyOutcomes.Add(row);

            try
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                return new IdempotencyClaimResult(IdempotencyLookupStatus.NotFound, null);
            }
            catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) == DbFailure.Duplicate)
            {
                db.ChangeTracker.Clear();

                ServerIdempotencyRow? existing = await db.IdempotencyOutcomes
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.UserId == userId && x.RouteKey == routeKey && x.OperationId == operationId,
                        ct)
                    .ConfigureAwait(false);

                if (existing is null)
                {
                    // A concurrent AbandonAsync removed the in-flight row before we could read it; retry claim.
                    continue;
                }

                if (existing.IsInFlight)
                {
                    return new IdempotencyClaimResult(IdempotencyLookupStatus.InFlight, null);
                }

                if (string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
                {
                    StoredIdempotentOutcome outcome = new(
                        OperationId: existing.OperationId,
                        UserId: existing.UserId,
                        RouteKey: existing.RouteKey,
                        RequestHash: existing.RequestHash,
                        StatusCode: existing.StatusCode,
                        ContentType: existing.ContentType,
                        ResponseBodyJson: existing.ResponseBodyJson,
                        RecordedAtUtc: ParseUtc(existing.RecordedAtUtc));

                    return new IdempotencyClaimResult(IdempotencyLookupStatus.Hit, outcome);
                }

                return new IdempotencyClaimResult(IdempotencyLookupStatus.PayloadMismatch, null);
            }
        }
    }

    public async Task CompleteAsync(
        string operationId,
        long userId,
        string routeKey,
        StoredIdempotentOutcome outcome,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeKey);
        ArgumentNullException.ThrowIfNull(outcome);
        ct.ThrowIfCancellationRequested();

        DateTimeOffset recordedAtUtc = outcome.RecordedAtUtc == default
            ? _clock.GetUtcNow().ToUniversalTime()
            : outcome.RecordedAtUtc.ToUniversalTime();
        string recordedAtText = FormatUtc(recordedAtUtc);

        await using ServerOperationalDbContext db = await CreateContextAsync(ct).ConfigureAwait(false);

        int updated = await db.IdempotencyOutcomes
            .Where(x => x.UserId == userId && x.RouteKey == routeKey && x.OperationId == operationId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.RequestHash, outcome.RequestHash)
                    .SetProperty(x => x.IsInFlight, false)
                    .SetProperty(x => x.StatusCode, outcome.StatusCode)
                    .SetProperty(x => x.ContentType, outcome.ContentType)
                    .SetProperty(x => x.ResponseBodyJson, outcome.ResponseBodyJson)
                    .SetProperty(x => x.RecordedAtUtc, recordedAtText),
                ct)
            .ConfigureAwait(false);

        if (updated > 0)
        {
            return;
        }

        ServerIdempotencyRow row = new()
        {
            UserId = userId,
            RouteKey = routeKey,
            OperationId = operationId,
            RequestHash = outcome.RequestHash,
            IsInFlight = false,
            StatusCode = outcome.StatusCode,
            ContentType = outcome.ContentType,
            ResponseBodyJson = outcome.ResponseBodyJson,
            RecordedAtUtc = recordedAtText,
        };

        db.IdempotencyOutcomes.Add(row);

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) == DbFailure.Duplicate)
        {
            db.ChangeTracker.Clear();

            await db.IdempotencyOutcomes
                .Where(x => x.UserId == userId && x.RouteKey == routeKey && x.OperationId == operationId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(x => x.RequestHash, outcome.RequestHash)
                        .SetProperty(x => x.IsInFlight, false)
                        .SetProperty(x => x.StatusCode, outcome.StatusCode)
                        .SetProperty(x => x.ContentType, outcome.ContentType)
                        .SetProperty(x => x.ResponseBodyJson, outcome.ResponseBodyJson)
                        .SetProperty(x => x.RecordedAtUtc, recordedAtText),
                    ct)
                .ConfigureAwait(false);
        }
    }

    public async Task AbandonAsync(
        string operationId,
        long userId,
        string routeKey,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(routeKey);
        ct.ThrowIfCancellationRequested();

        await using ServerOperationalDbContext db = await CreateContextAsync(ct).ConfigureAwait(false);

        await db.IdempotencyOutcomes
            .Where(x => x.UserId == userId && x.RouteKey == routeKey && x.OperationId == operationId && x.IsInFlight)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);
    }

    private async Task<ServerOperationalDbContext> CreateContextAsync(CancellationToken ct)
    {
        ServerOperationalDbContext context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (!_ambient.HasActiveUnit)
        {
            return context;
        }

        try
        {
            await using DbContextLease lease = _ambient.Lease();
            context.Database.SetDbConnection(lease.Context.Database.GetDbConnection());
            await context.Database.UseTransactionAsync(
                lease.Context.Database.CurrentTransaction!.GetDbTransaction(), ct).ConfigureAwait(false);
            return context;
        }
        catch
        {
            await context.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
