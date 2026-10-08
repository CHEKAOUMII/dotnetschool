// F15: writes audit_log rows inside the same transaction + enforces soft delete.
// - EntityState.Deleted on ISoftDeletable is converted to a DeletedAt update (never a SQL DELETE).
// - Only IAudited entities (core tables) get audit rows; AuditLogEntry itself is skipped.
// - Optional per-operation reason via WithReason (AsyncLocal, e.g. restore/import flows).

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Domain.Common;

namespace Pencil2.Infrastructure.Audit;

public sealed class AuditSaveChangesInterceptor : SaveChangesInterceptor
{
    private static readonly AsyncLocal<string?> AmbientReason = new();

    private readonly TimeProvider _clock;
    private readonly ICurrentUser _currentUser;

    public AuditSaveChangesInterceptor(TimeProvider clock, ICurrentUser currentUser)
    {
        _clock = clock;
        _currentUser = currentUser;
    }

    public static IDisposable WithReason(string? reason)
    {
        string? previous = AmbientReason.Value;
        AmbientReason.Value = reason;
        return new RestoreOnDispose(previous);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Capture(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Capture(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Capture(DbContext? context)
    {
        if (context == null)
        {
            return;
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        int? actor = _currentUser.UserId;
        string? reason = AmbientReason.Value;

        foreach (var entry in context.ChangeTracker.Entries().ToList())
        {
            if (entry.Entity is AuditLogEntry)
            {
                continue;
            }

            StampTimestamps(entry, now);

            // Hard DELETE on a soft-deletable entity becomes a DeletedAt update.
            if (entry.State == EntityState.Deleted && entry.Entity is ISoftDeletable)
            {
                entry.State = EntityState.Modified;
                entry.Property(nameof(AuditableEntity.DeletedAt)).CurrentValue = now;
            }

            if (entry.Entity is not IAudited)
            {
                continue;
            }

            var action = Classify(entry);
            if (action == null)
            {
                continue;
            }

            context.Add(new AuditLogEntry
            {
                UtcAt = now,
                ActorUserId = actor,
                Action = action.Value,
                EntityType = entry.Entity.GetType().Name,
                EntityId = EntityIdOf(entry),
                CycleCode = (entry.Entity as ICycleScoped)?.CycleCode,
                BeforeJson = Snapshot(entry, original: true, action.Value),
                AfterJson = Snapshot(entry, original: false, action.Value),
                Reason = reason,
            });
        }
    }

    private static void StampTimestamps(EntityEntry entry, DateTime now)
    {
        if (entry.State == EntityState.Added)
        {
            SetIfDefault(entry, nameof(AuditableEntity.CreatedAt), now);
            SetIfDefault(entry, nameof(AuditableEntity.UpdatedAt), now);
        }
        else if (entry.State == EntityState.Modified)
        {
            SetIfPresent(entry, nameof(AuditableEntity.UpdatedAt), now);
        }
    }

    private static void SetIfDefault(EntityEntry entry, string name, DateTime now)
    {
        if (entry.Metadata.FindProperty(name)?.ClrType == typeof(DateTime)
            && entry.Property(name).CurrentValue is DateTime current
            && current == default)
        {
            entry.Property(name).CurrentValue = now;
        }
    }

    private static void SetIfPresent(EntityEntry entry, string name, DateTime now)
    {
        if (entry.Metadata.FindProperty(name)?.ClrType == typeof(DateTime))
        {
            entry.Property(name).CurrentValue = now;
        }
    }

    private static AuditAction? Classify(EntityEntry entry)
    {
        switch (entry.State)
        {
            case EntityState.Added:
                return AuditAction.Created;
            case EntityState.Deleted:
                return AuditAction.Deleted; // transient (non-soft-deletable) audited entity
            case EntityState.Modified:
                if (entry.Entity is ISoftDeletable)
                {
                    var prop = entry.Property(nameof(AuditableEntity.DeletedAt));
                    var before = (DateTime?)prop.OriginalValue;
                    var after = (DateTime?)prop.CurrentValue;
                    if (before == null && after != null)
                    {
                        return AuditAction.Deleted;
                    }

                    if (before != null && after == null)
                    {
                        return AuditAction.Restored;
                    }
                }

                return AuditAction.Updated;
            case EntityState.Unchanged:
            case EntityState.Detached:
            default:
                return null;
        }
    }

    private static string EntityIdOf(EntityEntry entry)
    {
        var key = entry.Properties.FirstOrDefault(p => p.Metadata.IsPrimaryKey());
        return key?.CurrentValue?.ToString() ?? "?";
    }

    private static string? Snapshot(EntityEntry entry, bool original, AuditAction action)
    {
        if (original && action == AuditAction.Created)
        {
            return null;
        }

        if (!original && action == AuditAction.Deleted)
        {
            return null;
        }

        var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in entry.Properties)
        {
            values[prop.Metadata.Name] = original ? prop.OriginalValue : prop.CurrentValue;
        }

        return JsonSerializer.Serialize(values);
    }

    private sealed class RestoreOnDispose(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                AmbientReason.Value = previous;
                _disposed = true;
            }
        }
    }
}
