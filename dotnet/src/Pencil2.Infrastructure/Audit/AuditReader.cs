// F15: admin audit viewer queries + generic restore-deleted (works for any soft-deletable
// entity type by resolving it from the EF model; the restore itself is audited as Restored).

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
        CancellationToken cancellationToken = default);

    /// <summary>Clears DeletedAt on a soft-deleted row. Returns false when not found or not deleted.</summary>
    Task<bool> RestoreAsync(string entityType, string entityId, string? reason, CancellationToken cancellationToken = default);
}

public sealed class AuditReader : IAuditReader
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public AuditReader(IDbContextFactory<Pencil2DbContext> factory)
    {
        _factory = factory;
    }

    public async Task<AuditLogEntry?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        using var context = _factory.CreateDbContext();
        return await context.AuditLog
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AuditLogEntry>> ListAsync(
        string? entityType = null,
        string? entityId = null,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);

        using var context = _factory.CreateDbContext();
        var query = context.AuditLog.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(entityType))
        {
            query = query.Where(e => e.EntityType == entityType);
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

        if (!int.TryParse(entityId, out int id))
        {
            return false;
        }

        using var context = _factory.CreateDbContext();
        var clrType = context.Model.GetEntityTypes()
            .Select(t => t.ClrType)
            .FirstOrDefault(t => t.Name == entityType && typeof(ISoftDeletable).IsAssignableFrom(t));
        if (clrType == null)
        {
            return false;
        }

        System.Linq.IQueryable<object> set = (System.Linq.IQueryable<object>)typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!
            .MakeGenericMethod(clrType).Invoke(context, null)!;
        object? entity = await set
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(e => EF.Property<int>(e, nameof(AuditableEntity.Id)) == id, cancellationToken)
            .ConfigureAwait(false);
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
}
