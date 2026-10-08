// F7: model-wide conventions — UTC-text columns + soft-delete global filters.
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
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
    /// Forces DeleteBehavior.Restrict on every non-ownership relationship: with soft
    /// delete, a SQL DELETE must never implicitly wipe, null out, or detach child
    /// rows. Owned entity types keep their cascade so owned rows die with their owner.
    /// </summary>
    public static void ApplyRestrictDeleteBehavior(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        foreach (IMutableForeignKey relationship in modelBuilder.Model.GetEntityTypes()
                     .SelectMany(e => e.GetForeignKeys())
                     .Where(fk => !fk.IsOwnership && fk.DeleteBehavior != DeleteBehavior.Restrict))
        {
            relationship.DeleteBehavior = DeleteBehavior.Restrict;
        }
    }

    /// <summary>
    /// Stores every DateTime/DateTime? as canonical UTC ISO-8601 TEXT
    /// (yyyy-MM-ddTHH:mm:ss.fffZ) instead of the EF default format.
    /// </summary>
    public static void ApplyUtcTextConventions(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                if (property.ClrType == typeof(DateTime))
                {
                    property.SetValueConverter(new UtcTextValueConverter());
                }
                else if (property.ClrType == typeof(DateTime?))
                {
                    property.SetValueConverter(new NullableUtcTextValueConverter());
                }
            }
        }
    }
}
