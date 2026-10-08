// F7: model-wide conventions — UTC-text columns + soft-delete global filters.
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Common;

namespace Pencil2.Infrastructure.Data;

public static class ModelBuilderExtensions
{
    /// <summary>
    /// Adds a global filter (DeletedAt == null) to every ISoftDeletable entity.
    /// Use IgnoreQueryFilters() for admin/restore queries.
    /// </summary>
    public static void ApplySoftDeleteFilters(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(ISoftDeletable).IsAssignableFrom(entityType.ClrType))
            {
                continue;
            }

            typeof(ModelBuilderExtensions)
                .GetMethod(nameof(SetSoftDeleteFilter), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(entityType.ClrType)
                .Invoke(null, [modelBuilder]);
        }
    }

    private static void SetSoftDeleteFilter<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ISoftDeletable =>
        modelBuilder.Entity<TEntity>().HasQueryFilter(e => e.DeletedAt == null);

    /// <summary>
    /// Downgrades all cascading deletes to Restrict: with soft delete, a SQL DELETE must
    /// never implicitly wipe child rows. Module configs may opt back into Cascade for
    /// owned/transient children that are always deleted with their parent.
    /// </summary>
    public static void ApplyRestrictDeleteBehavior(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        foreach (var relationship in modelBuilder.Model.GetEntityTypes()
                     .SelectMany(e => e.GetForeignKeys())
                     .Where(fk => !fk.IsOwnership && fk.DeleteBehavior == DeleteBehavior.Cascade))
        {
            relationship.DeleteBehavior = DeleteBehavior.Restrict;
        }
    }
}
