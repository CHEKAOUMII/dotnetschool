using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

/// <summary>
/// M27: updates the entity column behind an accepted worklist suggestion. The
/// table/column pair must be one the resolve stage actually binds, so an
/// unresolved_reference row can never name an arbitrary SQL target.
///
/// EF-mapped tables go through the tracked entity so the audit interceptor sees
/// the change: the row is loaded live-only through the ambient lease, the column
/// is set only while empty, then saved. Tables the model does not map (for example
/// legacy import-only tables) keep the parameterized raw update; none of those
/// tables is an <see cref="Pencil2.Domain.Common.IAudited"/> entity.
/// </summary>
public sealed class EfUnresolvedEntityWriter : IUnresolvedEntityWriter
{
    private static readonly MethodInfo LoadLiveCoreMethod = typeof(EfUnresolvedEntityWriter)
        .GetMethod(nameof(LoadLiveCoreAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly AmbientDbScope _db;

    public EfUnresolvedEntityWriter(
        IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<int> ApplyAsync(
        string entityType, long entityRowId, string columnName, string canonical,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(columnName);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonical);

        if (!LookupResolveTables.BoundColumns.TryGetValue(entityType, out IReadOnlyList<BoundColumn>? columns)
            || !columns.Any(c => string.Equals(c.Column, columnName, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"No bound lookup column {entityType}.{columnName}; refusing to update the entity.");
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        IEntityType? mapped = db.Model.GetEntityTypes()
            .FirstOrDefault(e => string.Equals(e.GetTableName(), entityType, StringComparison.Ordinal));
        if (mapped is not null)
        {
            object? entity = await LoadLiveAsync(db, mapped, entityRowId, ct).ConfigureAwait(false);
            return entity is null
                ? 0
                : await SetIfEmptyAsync(db, entity, columnName, canonical, ct).ConfigureAwait(false);
        }

        // Unmapped import-only tables have no tracked entity and are not audited;
        // the identifiers still come from the bound-column whitelist and the
        // value/key travel as parameters.
        string table = Quote(entityType);
        string column = Quote(columnName);
#pragma warning disable EF1002 // identifiers come from the bound-column whitelist; values are parameters
        return await db.Database.ExecuteSqlRawAsync(
            $"UPDATE {table} SET {column} = {{0}} WHERE id = {{1}} AND ({column} IS NULL OR {column} = '');",
            [canonical, entityRowId], ct).ConfigureAwait(false);
#pragma warning restore EF1002
    }

    private static async Task<object?> LoadLiveAsync(
        Pencil2DbContext db, IEntityType metadata, long entityRowId, CancellationToken ct)
    {
        MethodInfo loader = LoadLiveCoreMethod.MakeGenericMethod(metadata.ClrType);
        return await ((Task<object?>)loader.Invoke(null, [db, entityRowId, ct])!).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads through the entity set so the global soft-delete filter applies:
    /// a deleted owner is invisible and must never be rewritten.
    /// </summary>
    private static async Task<object?> LoadLiveCoreAsync<TEntity>(
        Pencil2DbContext db, long entityRowId, CancellationToken ct)
        where TEntity : class
    {
        IEntityType metadata = db.Model.FindEntityType(typeof(TEntity))
            ?? throw new InvalidOperationException($"No EF mapping for {typeof(TEntity).Name}.");
        IProperty key = metadata.FindPrimaryKey()?.Properties.SingleOrDefault()
            ?? throw new InvalidOperationException(
                $"No single-column key for {typeof(TEntity).Name}; refusing the worklist write.");
        string keyName = key.Name;
        if (key.ClrType == typeof(long))
        {
            return await db.Set<TEntity>()
                .FirstOrDefaultAsync(e => EF.Property<long>(e, keyName) == entityRowId, ct)
                .ConfigureAwait(false);
        }

        if (key.ClrType == typeof(int))
        {
            if (entityRowId is < int.MinValue or > int.MaxValue)
            {
                return null;
            }

            int id = (int)entityRowId;
            return await db.Set<TEntity>()
                .FirstOrDefaultAsync(e => EF.Property<int>(e, keyName) == id, ct)
                .ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            $"Unsupported key type {key.ClrType.Name} for {typeof(TEntity).Name}; refusing the worklist write.");
    }

    private static async Task<int> SetIfEmptyAsync(
        Pencil2DbContext db, object entity, string columnName, string canonical, CancellationToken ct)
    {
        EntityEntry entry = db.Entry(entity);
        IProperty? property = entry.Metadata.GetProperties()
            .FirstOrDefault(p => string.Equals(p.GetColumnName(), columnName, StringComparison.Ordinal));
        if (property is null)
        {
            throw new InvalidOperationException(
                $"No mapped column {entry.Metadata.GetTableName()}.{columnName}; refusing the write.");
        }

        PropertyEntry target = entry.Property(property.Name);
        object? current = target.CurrentValue;
        if (current is not null
            && !string.Equals(current as string, string.Empty, StringComparison.Ordinal))
        {
            return 0;
        }

        target.CurrentValue = canonical;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return 1;
    }

    private static string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
