// Step 2b: unresolved_reference persistence (contract C3). The upsert is
// status-preserving: inserts land pending; re-runs refresh the evidence columns
// ONLY while still pending — accepted/rejected/withdrawn rows are frozen, so
// re-runs never duplicate rows or resurrect reviewed rejections. Withdraw flips
// pending rows when the owner is soft-deleted (reviewed rows stay as audit).
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

/// <summary>Detached unresolved_reference row (store ↔ stage ↔ worklist).</summary>
public sealed record UnresolvedReferenceRow(
    string EntityType,
    long EntityRowId,
    string ColumnName,
    string RawText,
    string? SuggestedCanonical,
    double? Score,
    string Status,
    string? ReviewedBy,
    DateTime? ReviewedAt);

public interface IUnresolvedReferenceSink
{
    Task UpsertAsync(UnresolvedReferenceRow row, CancellationToken ct = default);

    /// <summary>
    /// Batched upsert. The EF store overrides this to use one context and one
    /// transaction for the whole batch (M37); other sinks may keep the simple loop.
    /// </summary>
    async Task UpsertBatchAsync(IReadOnlyList<UnresolvedReferenceRow> rows, CancellationToken ct = default)
    {
        foreach (UnresolvedReferenceRow row in rows)
        {
            await UpsertAsync(row, ct).ConfigureAwait(false);
        }
    }

    Task WithdrawForOwnerAsync(string entityType, long entityRowId, CancellationToken ct = default);

    /// <summary>
    /// Withdraws pending rows for many owners at once. The EF store overrides this
    /// with one set-based UPDATE per chunk; other sinks may keep the simple loop.
    /// </summary>
    async Task WithdrawForOwnersAsync(
        string entityType, IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        foreach (long id in ids)
        {
            await WithdrawForOwnerAsync(entityType, id, ct).ConfigureAwait(false);
        }
    }

    Task<long> CountAsync(string? status = null, CancellationToken ct = default);
    Task<IReadOnlyList<UnresolvedReferenceRow>> ListAsync(string? status = null, int take = 200, CancellationToken ct = default);
    Task<UnresolvedReferenceRow?> GetAsync(string entityType, long entityRowId, string columnName, CancellationToken ct = default);
    Task MarkReviewedAsync(
        string entityType, long entityRowId, string columnName,
        string status, string? reviewedBy, DateTime reviewedAt, CancellationToken ct = default);
}

public sealed class EfUnresolvedReferenceStore : IUnresolvedReferenceSink
{
    private readonly AmbientDbScope _db;
    private readonly TimeProvider _clock;

    public EfUnresolvedReferenceStore(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task UpsertAsync(UnresolvedReferenceRow row, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        await UpsertCoreAsync(lease.Context, row, ct).ConfigureAwait(false);
    }

    public async Task UpsertBatchAsync(IReadOnlyList<UnresolvedReferenceRow> rows, CancellationToken ct = default)
    {
        if (rows.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        // Inside a unit the batch joins its transaction; outside it keeps its own
        // short transaction so a partial batch can never land.
        await using IDbContextTransaction? transaction = _db.HasActiveUnit
            ? null
            : await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (UnresolvedReferenceRow row in rows)
        {
            await UpsertCoreAsync(db, row, ct).ConfigureAwait(false);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task UpsertCoreAsync(Pencil2DbContext db, UnresolvedReferenceRow row, CancellationToken ct)
    {
        string now = UtcTextValueConverter.ToText(_clock.GetUtcNow().UtcDateTime);
        object[] parameters =
        [
            P(db, row.EntityType, SqliteType.Text, NpgsqlDbType.Text),
            P(db, row.EntityRowId, SqliteType.Integer, NpgsqlDbType.Bigint),
            P(db, row.ColumnName, SqliteType.Text, NpgsqlDbType.Text),
            P(db, row.RawText, SqliteType.Text, NpgsqlDbType.Text),
            P(db, row.SuggestedCanonical, SqliteType.Text, NpgsqlDbType.Text),
            P(db, row.Score, SqliteType.Real, NpgsqlDbType.Double),
            P(db, now, SqliteType.Text, NpgsqlDbType.Text),
        ];
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO unresolved_reference
              (entity_type, entity_row_id, column_name, raw_text, suggested_canonical, score,
               status, reviewed_by, reviewed_at, created_at, updated_at)
            VALUES ({0}, {1}, {2}, {3}, {4}, {5}, 'pending', NULL, NULL, {6}, {6})
            ON CONFLICT (entity_type, entity_row_id, column_name)
            WHERE deleted_at IS NULL DO UPDATE SET
              raw_text = excluded.raw_text,
              suggested_canonical = excluded.suggested_canonical,
              score = excluded.score,
              updated_at = excluded.updated_at
            WHERE unresolved_reference.status = 'pending';
            """,
            parameters, ct).ConfigureAwait(false);
    }

    public Task WithdrawForOwnerAsync(string entityType, long entityRowId, CancellationToken ct = default) =>
        WithdrawForOwnersAsync(entityType, [entityRowId], ct);

    public async Task WithdrawForOwnersAsync(
        string entityType, IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        string now = UtcTextValueConverter.ToText(_clock.GetUtcNow().UtcDateTime);
        foreach (long[] chunk in ids.Distinct().Chunk(500))
        {
            object[] parameters = new object[chunk.Length + 2];
            parameters[0] = P(db, entityType, SqliteType.Text, NpgsqlDbType.Text);
            parameters[1] = P(db, now, SqliteType.Text, NpgsqlDbType.Text);
            for (int index = 0; index < chunk.Length; index++)
            {
                parameters[index + 2] = P(db, chunk[index], SqliteType.Integer, NpgsqlDbType.Bigint);
            }

            string idList = string.Join(
                ", ",
                Enumerable.Range(0, chunk.Length).Select(
                    index => "{" + (index + 2).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}"));
            string sql = "UPDATE unresolved_reference SET status = 'withdrawn', updated_at = {1}\n"
                + "WHERE entity_type = {0} AND status = 'pending' AND entity_row_id IN (" + idList + ");";
            await db.Database.ExecuteSqlRawAsync(sql, parameters, ct).ConfigureAwait(false);
        }
    }

    public async Task<long> CountAsync(string? status = null, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        IQueryable<UnresolvedReference> query = db.UnresolvedReferences.AsNoTracking();
        if (status is not null)
        {
            query = query.Where(e => e.Status == status);
        }

        return await query.LongCountAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UnresolvedReferenceRow>> ListAsync(
        string? status = null, int take = 200, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        IQueryable<UnresolvedReference> query = db.UnresolvedReferences.AsNoTracking();
        if (status is not null)
        {
            query = query.Where(e => e.Status == status);
        }

        List<UnresolvedReference> rows = await query.OrderBy(e => e.Id).Take(take).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(ToRow).ToList();
    }

    public async Task<UnresolvedReferenceRow?> GetAsync(
        string entityType, long entityRowId, string columnName, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        UnresolvedReference? found = await db.UnresolvedReferences.AsNoTracking().SingleOrDefaultAsync(
            e => e.EntityType == entityType && e.EntityRowId == entityRowId && e.ColumnName == columnName, ct)
            .ConfigureAwait(false);
        return found is null ? null : ToRow(found);
    }

    public async Task MarkReviewedAsync(
        string entityType, long entityRowId, string columnName,
        string status, string? reviewedBy, DateTime reviewedAt, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        string now = UtcTextValueConverter.ToText(_clock.GetUtcNow().UtcDateTime);
        object[] parameters =
        [
            P(db, entityType, SqliteType.Text, NpgsqlDbType.Text),
            P(db, entityRowId, SqliteType.Integer, NpgsqlDbType.Bigint),
            P(db, columnName, SqliteType.Text, NpgsqlDbType.Text),
            P(db, status, SqliteType.Text, NpgsqlDbType.Text),
            P(db, reviewedBy, SqliteType.Text, NpgsqlDbType.Text),
            P(db, UtcTextValueConverter.ToText(reviewedAt), SqliteType.Text, NpgsqlDbType.Text),
            P(db, now, SqliteType.Text, NpgsqlDbType.Text),
        ];
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE unresolved_reference
            SET status = {3}, reviewed_by = {4}, reviewed_at = {5}, updated_at = {6}
            WHERE entity_type = {0} AND entity_row_id = {1} AND column_name = {2} AND status = 'pending';
            """,
            parameters, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Typed parameter (explicit store type): the provider has no mapping for
    /// bare DBNull, so nulls travel as typed parameters with a DBNull value.
    /// </summary>
    private static DbParameter P(
        Pencil2DbContext db, object? value, SqliteType sqliteType, NpgsqlDbType npgsqlType) =>
        db.Database.IsNpgsql()
            ? new NpgsqlParameter { Value = value ?? DBNull.Value, NpgsqlDbType = npgsqlType }
            : new SqliteParameter { Value = value ?? DBNull.Value, SqliteType = sqliteType };

    private static UnresolvedReferenceRow ToRow(UnresolvedReference entity) => new(
        entity.EntityType, entity.EntityRowId, entity.ColumnName, entity.RawText,
        entity.SuggestedCanonical, entity.Score, entity.Status,
        entity.ReviewedBy, entity.ReviewedAt);
}

/// <summary>Same status-preserving semantics, in memory (dry-run + tests).</summary>
public sealed class InMemoryUnresolvedReferenceStore : IUnresolvedReferenceSink
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, UnresolvedReferenceRow> _rows = new(StringComparer.Ordinal);

    private static string Key(string entityType, long entityRowId, string columnName) =>
        entityType + "\0" + entityRowId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0" + columnName;

    public Task UpsertAsync(UnresolvedReferenceRow row, CancellationToken ct = default)
    {
        lock (_gate)
        {
            string key = Key(row.EntityType, row.EntityRowId, row.ColumnName);
            if (_rows.TryGetValue(key, out UnresolvedReferenceRow? existing))
            {
                if (string.Equals(existing.Status, UnresolvedStatus.Pending, StringComparison.Ordinal))
                {
                    _rows[key] = existing with
                    {
                        RawText = row.RawText,
                        SuggestedCanonical = row.SuggestedCanonical,
                        Score = row.Score,
                    };
                }
            }
            else
            {
                _rows[key] = row with { Status = UnresolvedStatus.Pending, ReviewedBy = null, ReviewedAt = null };
            }
        }

        return Task.CompletedTask;
    }

    public Task WithdrawForOwnerAsync(string entityType, long entityRowId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            foreach (string key in _rows.Keys.Where(
                k => k.StartsWith(entityType + "\0" + entityRowId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0",
                    StringComparison.Ordinal)).ToList())
            {
                if (string.Equals(_rows[key].Status, UnresolvedStatus.Pending, StringComparison.Ordinal))
                {
                    _rows[key] = _rows[key] with { Status = UnresolvedStatus.Withdrawn };
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<long> CountAsync(string? status = null, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(status is null
                ? (long)_rows.Count
                : _rows.Values.LongCount(r => string.Equals(r.Status, status, StringComparison.Ordinal)));
        }
    }

    public Task<IReadOnlyList<UnresolvedReferenceRow>> ListAsync(
        string? status = null, int take = 200, CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyList<UnresolvedReferenceRow> rows = (status is null
                ? _rows.Values
                : _rows.Values.Where(r => string.Equals(r.Status, status, StringComparison.Ordinal)))
                .Take(take).ToList();
            return Task.FromResult(rows);
        }
    }

    public Task<UnresolvedReferenceRow?> GetAsync(
        string entityType, long entityRowId, string columnName, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _rows.TryGetValue(Key(entityType, entityRowId, columnName), out UnresolvedReferenceRow? row);
            return Task.FromResult(row);
        }
    }

    public Task MarkReviewedAsync(
        string entityType, long entityRowId, string columnName,
        string status, string? reviewedBy, DateTime reviewedAt, CancellationToken ct = default)
    {
        lock (_gate)
        {
            string key = Key(entityType, entityRowId, columnName);
            if (_rows.TryGetValue(key, out UnresolvedReferenceRow? existing)
                && string.Equals(existing.Status, UnresolvedStatus.Pending, StringComparison.Ordinal))
            {
                _rows[key] = existing with { Status = status, ReviewedBy = reviewedBy, ReviewedAt = reviewedAt };
            }
        }

        return Task.CompletedTask;
    }
}
