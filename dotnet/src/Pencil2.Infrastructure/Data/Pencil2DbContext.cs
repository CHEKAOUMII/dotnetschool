// F7: application DbContext (partial — each module package adds its DbSets +
// entity configurations in its own partial file and extends ConfigureModuleEntities).
// - All DateTime mapped to ISO-8601 UTC TEXT via ConfigureConventions.
// - Global soft-delete filters via ModelBuilderExtensions.
// - CreatedAt/UpdatedAt stamped here via TimeProvider; audit rows via AuditSaveChangesInterceptor.
// - Connection pragmas (WAL, FK, busy_timeout) applied by SqlitePragmaInterceptor on every open.

using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

public partial class Pencil2DbContext : DbContext
{
    private readonly TimeProvider _clock;

    public Pencil2DbContext(
        DbContextOptions<Pencil2DbContext> options,
        TimeProvider? clock = null,
        ICurrentUser? currentUser = null)
        : base(options)
    {
        _clock = clock ?? TimeProvider.System;
        CurrentUser = currentUser ?? SystemCurrentUser.Instance;
    }

    public ICurrentUser CurrentUser { get; }

    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcTextValueConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcTextValueConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfiguration(new AuditEntityConfiguration());
        ConfigureModuleEntities(modelBuilder);
        modelBuilder.ApplySoftDeleteFilters();
        modelBuilder.ApplyRestrictDeleteBehavior();
    }

    /// <summary>Module packages implement this in their own partial to register entities.</summary>
    partial void ConfigureModuleEntities(ModelBuilder modelBuilder);

    public override int SaveChanges()
    {
        StampTimestamps();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        StampTimestamps();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void StampTimestamps()
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var entry in ChangeTracker.Entries<AuditableEntity>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.UpdatedAt = now;
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAt = now;
                    break;
                case EntityState.Unchanged:
                case EntityState.Detached:
                case EntityState.Deleted:
                default:
                    break;
            }
        }
    }
}
