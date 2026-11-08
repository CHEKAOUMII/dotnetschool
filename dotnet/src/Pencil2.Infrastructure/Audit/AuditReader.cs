// F15: admin audit viewer queries + generic restore-deleted (supports soft-deletable entity
// types with single-column string/numeric primary keys; unsupported composite keys return false;
// audited entity types record the restoration as Restored).

using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Audit;

public interface IAuditReader
{
    Task<AuditLogEntry?> GetAsync(int id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AuditLogEntry>> ListAsync(
        string? entityType = null,
        string? entityId = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int page = 1,
        int pageSize = 50,
        AuditAction? action = null,
        CancellationToken cancellationToken = default);

    /// <summary>Lists entries of several entity types (design §9: Student + Grade).</summary>
    Task<IReadOnlyList<AuditLogEntry>> ListAsync(
        IReadOnlyCollection<string> entityTypes,
        string? entityId = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int page = 1,
        int pageSize = 50,
        AuditAction? action = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears DeletedAt on a soft-deleted entity with a single-column string or numeric primary key.
    /// Returns false when not found, not deleted, or when the entity uses an unsupported primary key (such as composite keys).
    /// </summary>
    Task<bool> RestoreAsync(string entityType, string entityId, string? reason, CancellationToken cancellationToken = default);
}

public sealed class AuditReader : IAuditReader
{
    private readonly AmbientDbScope _db;

    public AuditReader(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<AuditLogEntry?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.AuditLog
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<AuditLogEntry>> ListAsync(
        string? entityType = null,
        string? entityId = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int page = 1,
        int pageSize = 50,
        AuditAction? action = null,
        CancellationToken cancellationToken = default) =>
        ListCoreAsync(
            string.IsNullOrWhiteSpace(entityType) ? null : [entityType],
            entityId,
            fromUtc,
            toUtc,
            page,
            pageSize,
            cancellationToken,
            action);

    public Task<IReadOnlyList<AuditLogEntry>> ListAsync(
        IReadOnlyCollection<string> entityTypes,
        string? entityId = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int page = 1,
        int pageSize = 50,
        AuditAction? action = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entityTypes);
        List<string> types = [.. entityTypes
            .Select(type => (type ?? string.Empty).Trim())
            .Where(type => type.Length > 0)
            .Distinct(StringComparer.Ordinal)];
        return ListCoreAsync(
            types.Count == 0 ? null : types,
            entityId,
            fromUtc,
            toUtc,
            page,
            pageSize,
            cancellationToken,
            action);
    }

    private async Task<IReadOnlyList<AuditLogEntry>> ListCoreAsync(
        IReadOnlyCollection<string>? entityTypes,
        string? entityId,
        DateTime? fromUtc,
        DateTime? toUtc,
        int page,
        int pageSize,
        CancellationToken cancellationToken,
        AuditAction? action = null)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        var query = context.AuditLog.AsNoTracking().AsQueryable();
        if (action.HasValue)
        {
            query = query.Where(e => e.Action == action.Value);
        }

        if (entityTypes is not null)
        {
            query = query.Where(e => entityTypes.Contains(e.EntityType));
        }

        if (!string.IsNullOrWhiteSpace(entityId))
        {
            query = query.Where(e => e.EntityId == entityId);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(e => e.UtcAt >= fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(e => e.UtcAt <= toUtc.Value);
        }

        return await query
            .OrderByDescending(e => e.UtcAt)
            .ThenByDescending(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> RestoreAsync(
        string entityType,
        string entityId,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Microsoft.EntityFrameworkCore.Metadata.IEntityType? modelType = context.Model.GetEntityTypes()
            .FirstOrDefault(t => (t.Name == entityType || t.ClrType.Name == entityType
                    || t.ClrType.FullName == entityType)
                && typeof(ISoftDeletable).IsAssignableFrom(t.ClrType));
        if (modelType == null)
        {
            return false;
        }

        Microsoft.EntityFrameworkCore.Metadata.IKey? primaryKey = modelType.FindPrimaryKey();
        if (primaryKey is null || primaryKey.Properties.Count != 1)
        {
            return false;
        }

        Microsoft.EntityFrameworkCore.Metadata.IProperty pkProperty = primaryKey.Properties[0];
        Type keyType = pkProperty.ClrType;
        string keyName = pkProperty.Name;

        object? key;
        try
        {
            if (keyType == typeof(string))
            {
                key = entityId;
            }
            else
            {
                if (!long.TryParse(entityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
                {
                    return false;
                }

                key = Convert.ChangeType(id, keyType, CultureInfo.InvariantCulture);
            }
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            return false;
        }

        object? entity = await FindIgnoringFiltersAsync(
            context, modelType.ClrType, keyType, keyName, key!, cancellationToken).ConfigureAwait(false);
        if (entity is not ISoftDeletable softDeletable || softDeletable.DeletedAt == null)
        {
            return false;
        }

        using (AuditSaveChangesInterceptor.WithReason(reason))
        {
            softDeletable.DeletedAt = null;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private static Task<object?> FindIgnoringFiltersAsync(
        Pencil2DbContext context, Type entityType, Type keyType, string keyName, object key, CancellationToken ct)
    {
        MethodInfo method = typeof(AuditReader)
            .GetMethod(nameof(FindIgnoringFiltersCore), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(entityType, keyType);
        return (Task<object?>)method.Invoke(null, [context, keyName, key, ct])!;
    }

    private static async Task<object?> FindIgnoringFiltersCore<TEntity, TKey>(
        Pencil2DbContext context, string keyName, object key, CancellationToken ct)
        where TEntity : class
    {
        ParameterExpression parameter = Expression.Parameter(typeof(TEntity), "e");
        MethodCallExpression property = Expression.Call(
            typeof(EF), nameof(EF.Property), [typeof(TKey)], parameter,
            Expression.Constant(keyName, typeof(string)));
        Expression<Func<TEntity, bool>> predicate = Expression.Lambda<Func<TEntity, bool>>(
            Expression.Equal(property, Expression.Constant(key, typeof(TKey))), parameter);
        return await context.Set<TEntity>()
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(predicate, ct).ConfigureAwait(false);
    }
}
