// F15: writes audit_log rows inside the same transaction + enforces soft delete.
// - EntityState.Deleted on ISoftDeletable is converted to a DeletedAt update (never a SQL DELETE).
// - IAudited entities and selected confirmed-correction effects get audit rows.
// - Optional per-operation reason via WithReason (AsyncLocal, e.g. restore/import flows).
// - Task 6: the interceptor owns the write transaction and saves twice. The first
//   save inserts/updates entities; audit rows are built afterwards so a Created
//   row receives the real generated key instead of EF's temporary value. A
//   failure in the second save rolls the first one back.

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Audit;

public sealed class AuditSaveChangesInterceptor : SaveChangesInterceptor
{
    /// <summary>Guard for the two nested SaveChanges calls made by this interceptor.</summary>
    private static readonly AsyncLocal<bool> SavingWithAudit = new();

    private static readonly AsyncLocal<string?> AmbientReason = new();
    private static readonly AsyncLocal<string?> AmbientCycle = new();
    private static readonly AsyncLocal<PassOneAuditScope?> ActivePassOneAudit = new();
    private static readonly AsyncLocal<PassTwoAuditScope?> ActivePassTwoAudit = new();

    private readonly TimeProvider _clock;
    private readonly Func<ICurrentUser> _currentUserAccessor;

    public AuditSaveChangesInterceptor(TimeProvider clock, ICurrentUser currentUser)
        : this(clock, WrapCurrentUser(currentUser))
    {
    }

    public AuditSaveChangesInterceptor(TimeProvider clock, Func<ICurrentUser> currentUserAccessor)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(currentUserAccessor);
        _clock = clock;
        _currentUserAccessor = currentUserAccessor;
    }

    private static Func<ICurrentUser> WrapCurrentUser(ICurrentUser currentUser)
    {
        ArgumentNullException.ThrowIfNull(currentUser);
        return () => currentUser;
    }

    public static IDisposable WithReason(string? reason)
    {
        string? previous = AmbientReason.Value;
        AmbientReason.Value = reason;
        return new RestoreOnDispose(previous);
    }

    /// <summary>Stamps the archive (or other explicit) cycle onto audit rows written inside the scope.</summary>
    public static IDisposable WithCycle(string? cycleCode)
    {
        string? previous = AmbientCycle.Value;
        AmbientCycle.Value = cycleCode;
        return new RestoreCycle(previous);
    }

    private static string ConfirmedCorrectionReason(ConfirmedCorrection correction) =>
        $"تصحيح تاريخي {correction.Operation.SchoolYear} ({correction.Operation.Name}): {correction.Reason}";

    private static RestorePassOneScope EnterPassOneAuditScope(
        DbContext context,
        DateTime stampedAtUtc)
    {
        PassOneAuditScope? previous = ActivePassOneAudit.Value;
        ActivePassOneAudit.Value = new PassOneAuditScope(context, stampedAtUtc);
        return new RestorePassOneScope(previous);
    }

    internal static bool IsOwnedPassOneTimestamp(
        DbContext context,
        object? currentValue) =>
        ActivePassOneAudit.Value is { } scope
        && ReferenceEquals(scope.Context, context)
        && Equals(currentValue, scope.StampedAtUtc);

    private static RestorePassTwoScope EnterPassTwoAuditScope(
        DbContext context,
        ConfirmedCorrection? correction,
        List<AuditLogEntry> auditRows)
    {
        PassTwoAuditScope? previous = ActivePassTwoAudit.Value;
        var owned = new HashSet<AuditLogEntry>(auditRows, ReferenceEqualityComparer.Instance);
        ActivePassTwoAudit.Value = new PassTwoAuditScope(context, correction, owned);
        return new RestorePassTwoScope(previous);
    }

    internal static bool IsOwnedPassTwoAudit(
        DbContext context,
        EntityEntry entry,
        ConfirmedCorrection correction)
    {
        if (entry.Entity is not AuditLogEntry audit
            || entry.State != EntityState.Added
            || audit.Id != 0
            || !entry.Property(nameof(AuditLogEntry.Id)).IsTemporary)
        {
            return false;
        }

        PassTwoAuditScope? scope = ActivePassTwoAudit.Value;
        if (scope is null
            || !ReferenceEquals(scope.Context, context)
            || !ReferenceEquals(scope.Correction, correction)
            || !scope.OwnedAudits.Contains(audit))
        {
            return false;
        }

        return audit.ActorUserId == correction.ActorId
            && string.Equals(audit.CycleCode, correction.Operation.CycleCode, StringComparison.Ordinal)
            && string.Equals(audit.Reason, ConfirmedCorrectionReason(correction), StringComparison.Ordinal);
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        if (eventData.Context is null || SavingWithAudit.Value)
        {
            return base.SavingChanges(eventData, result);
        }

        (List<AuditPlan> plans, DateTime stampedAtUtc) = Capture(eventData.Context);
        if (plans.Count == 0)
        {
            return base.SavingChanges(eventData, result);
        }

        int written = SaveWithAudit(eventData.Context, plans, stampedAtUtc);
        return InterceptionResult<int>.SuppressWithResult(written);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is null || SavingWithAudit.Value)
        {
            return await base.SavingChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
        }

        (List<AuditPlan> plans, DateTime stampedAtUtc) = Capture(eventData.Context);
        if (plans.Count == 0)
        {
            return await base.SavingChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
        }

        int written = await SaveWithAuditAsync(eventData.Context, plans, stampedAtUtc, cancellationToken)
            .ConfigureAwait(false);
        return InterceptionResult<int>.SuppressWithResult(written);
    }

    private static int SaveWithAudit(DbContext context, List<AuditPlan> plans, DateTime stampedAtUtc)
    {
        SavingWithAudit.Value = true;
        try
        {
            IDbContextTransaction? owned = context.Database.CurrentTransaction is null
                ? context.Database.BeginTransaction()
                : null;
            try
            {
                int entityCount;
                using (EnterPassOneAuditScope(context, stampedAtUtc))
                {
                    entityCount = context.SaveChanges();
                }
                List<AuditLogEntry> auditRows = AddAuditRows(context, plans);
                int auditCount;
                using (EnterPassTwoAuditScope(context, ConfirmedCorrection.Current, auditRows))
                {
                    auditCount = context.SaveChanges();
                }
                ConfirmedCorrection.Current?.RequireValid();
                owned?.Commit();
                return entityCount + auditCount;
            }
            catch
            {
                Rollback(owned);
                throw;
            }
            finally
            {
                owned?.Dispose();
            }
        }
        finally
        {
            SavingWithAudit.Value = false;
        }
    }

    private static async Task<int> SaveWithAuditAsync(
        DbContext context,
        List<AuditPlan> plans,
        DateTime stampedAtUtc,
        CancellationToken cancellationToken)
    {
        SavingWithAudit.Value = true;
        try
        {
            IDbContextTransaction? owned = context.Database.CurrentTransaction is null
                ? await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
                : null;
            try
            {
                int entityCount;
                using (EnterPassOneAuditScope(context, stampedAtUtc))
                {
                    entityCount = await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                List<AuditLogEntry> auditRows = AddAuditRows(context, plans);
                int auditCount;
                using (EnterPassTwoAuditScope(context, ConfirmedCorrection.Current, auditRows))
                {
                    auditCount = await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                ConfirmedCorrection.Current?.RequireValid();
                if (owned is not null)
                {
                    await owned.CommitAsync(cancellationToken).ConfigureAwait(false);
                }

                return entityCount + auditCount;
            }
            catch
            {
                await RollbackAsync(owned).ConfigureAwait(false);
                throw;
            }
            finally
            {
                if (owned is not null)
                {
                    await owned.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            SavingWithAudit.Value = false;
        }
    }

    private static void Rollback(IDbContextTransaction? transaction)
    {
        if (transaction is null)
        {
            return;
        }

        try
        {
            transaction.Rollback();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException
            or ObjectDisposedException)
        {
            // Best effort: preserve the original write failure.
        }
    }

    private static async Task RollbackAsync(IDbContextTransaction? transaction)
    {
        if (transaction is null)
        {
            return;
        }

        try
        {
            await transaction.RollbackAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException
            or ObjectDisposedException)
        {
            // Best effort: preserve the original write failure.
        }
    }

    private (List<AuditPlan> Plans, DateTime StampedAtUtc) Capture(DbContext context)
    {
        var rawNow = _clock.GetUtcNow().UtcDateTime;
        var now = new DateTime(rawNow.Ticks - (rawNow.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
        ICurrentUser currentUser = _currentUserAccessor() ?? SystemCurrentUser.Instance;
        long? actor = currentUser.UserId;
        ConfirmedCorrection? correction = ConfirmedCorrection.Current;
        correction?.RequireValid();
        RuleCorrectionPlan.Current?.BindAuditStamp(context, now);
        StudentFileCorrectionPlan.Current?.BindAuditStamp(context, now);
        string? reason = correction is null
            ? AmbientReason.Value
            : ConfirmedCorrectionReason(correction);
        if (correction is not null && actor != correction.ActorId)
        {
            throw new InvalidOperationException("The audit actor does not match the confirmed correction.");
        }
        var plans = new List<AuditPlan>();

        foreach (var entry in context.ChangeTracker.Entries().ToList())
        {
            if (entry.Entity is AuditLogEntry)
            {
                continue;
            }

            // The bounded grade adapter supplies its exact compact audit in the same save.
            if (entry.Entity is Pencil2.Domain.Grading.GradeRecord
                && correction?.Operation.Name == Pencil2.Application.Grades.GradeCorrection.Operation)
            {
                continue;
            }

            if (entry.Entity is Pencil2.Domain.Grading.GradeRecord
                && correction?.Operation.Name == Pencil2.Application.Grades.GradeTeacherCorrection.Operation
                && Pencil2.Infrastructure.Data.GradeTeacherCorrectionPlan.IsManagedCorrectionEffect(context, entry, correction))
            {
                continue;
            }

            if (entry.Entity is Pencil2.Domain.Students.StudentMovement or Pencil2.Domain.Students.Student
                && correction?.Operation.Name == Pencil2.Application.Students.StudentMovementCorrection.Operation
                && StudentMovementCorrectionPlan.IsManagedCorrectionEffect(context, entry, correction))
            {
                continue;
            }

            if (entry.Entity is Pencil2.Domain.Absences.AbsenceDay or Pencil2.Domain.Absences.Absence
                && correction?.Operation.Name == Pencil2.Application.Absences.AbsenceCorrection.Operation
                && Pencil2.Infrastructure.Data.AbsenceCorrectionPlan.IsManagedCorrectionEffect(context, entry, correction))
            {
                continue;
            }

            // Hard DELETE on a soft-deletable entity becomes a DeletedAt update.
            // Convert first, then stamp: a Deleted entry is skipped by stamping,
            // which used to leave UpdatedAt at its pre-delete value.
            if (entry.State == EntityState.Deleted && entry.Entity is ISoftDeletable)
            {
                entry.State = EntityState.Modified;
                entry.Property(nameof(AuditableEntity.DeletedAt)).CurrentValue = now;
            }

            StampTimestamps(entry, now);

            bool correctionAudit = correction is not null
                && (entry.Entity is EducationLevel
                    || correction.Operation.Name == RuleCorrection.Operation && entry.Entity is RuleChangeLog);
            if (entry.Entity is not IAudited && !correctionAudit)
            {
                continue;
            }

            var action = Classify(entry);
            if (action == null)
            {
                continue;
            }

            plans.Add(new AuditPlan(
                entry,
                action.Value,
                entry.Entity.GetType().Name,
                EntityIdOf(entry),
                AmbientCycle.Value ?? correction?.Operation.CycleCode ?? (entry.Entity is SchoolFileLetter
                    ? DependentAcademicScope.LetterCycle(context, entry)
                    : entry.Entity is Student student ? student.CycleCode
                    : (entry.Entity as ICycleScoped)?.CycleCode),
                Snapshot(entry, original: true, action.Value),
                Snapshot(entry, original: false, action.Value),
                actor,
                reason,
                now));
        }

        return (plans, now);
    }

    private static List<AuditLogEntry> AddAuditRows(DbContext context, List<AuditPlan> plans)
    {
        if (plans.Count == 0)
        {
            return [];
        }

        var rows = new List<AuditLogEntry>(plans.Count);
        foreach (AuditPlan plan in plans)
        {
            // Added entities get their database key during the first save; read
            // the post-save value (and snapshot) instead of EF's temporary key.
            bool created = plan.Action == AuditAction.Created;
            string entityId = created ? EntityIdOf(plan.Entry) : plan.EntityId;
            string? afterJson = created
                ? Snapshot(plan.Entry, original: false, plan.Action)
                : plan.AfterJson;

            var audit = new AuditLogEntry
            {
                UtcAt = plan.UtcAt,
                ActorUserId = plan.ActorUserId,
                Action = plan.Action,
                EntityType = plan.EntityType,
                EntityId = entityId,
                CycleCode = plan.CycleCode,
                BeforeJson = plan.BeforeJson,
                AfterJson = afterJson,
                Reason = plan.Reason,
            };
            if (plan.Entry.Entity is RuleChangeLog log)
            {
                RuleCorrectionPlan.Current?.BindAuditRow(context, log, audit);
            }
            if (plan.Entry.Entity is StudentFile file)
            {
                StudentFileCorrectionPlan.Current?.BindAuditRow(context, file, audit);
            }
            rows.Add(audit);
        }

        context.AddRange(rows);
        return rows;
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
            SetIfPresent(entry, nameof(AuditableEntity.UpdatedAt), Pencil2DbContext.ResolveUpdateStamp(entry, now));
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
                if (entry.Metadata.FindProperty(nameof(Student.ArchivedAt)) is not null)
                {
                    PropertyEntry archived = entry.Property(nameof(Student.ArchivedAt));
                    if (archived.OriginalValue is null && archived.CurrentValue is DateTime)
                    {
                        return AuditAction.Archived;
                    }
                }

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
        // Task 7: composite keys (user_id|cycle_code, page_key|role) use every
        // key property in metadata order so audit rows stay addressable.
        var key = entry.Metadata.FindPrimaryKey();
        if (key is null)
        {
            return "?";
        }

        return string.Join(
            "|",
            key.Properties.Select(p => entry.Property(p.Name).CurrentValue?.ToString() ?? "?"));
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

        // Task 21 / D-RF9: Modified rows (including soft deletes and restores)
        // store only the changed columns plus every key column, so an edit does
        // not duplicate the whole entity into the audit log twice.
        if (entry.State == EntityState.Modified)
        {
            return DiffSnapshot(entry, original);
        }

        var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in entry.Properties)
        {
            values[prop.Metadata.Name] = prop.Metadata.IsAuditRedacted()
                ? AuditRedaction.Mask
                : original ? prop.OriginalValue : prop.CurrentValue;
        }

        return JsonSerializer.Serialize(values);
    }

    private static string DiffSnapshot(EntityEntry entry, bool original)
    {
        var primaryKey = entry.Metadata.FindPrimaryKey();
        var keyNames = primaryKey is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : primaryKey.Properties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in entry.Properties)
        {
            if (!keyNames.Contains(prop.Metadata.Name)
                && Equals(prop.OriginalValue, prop.CurrentValue))
            {
                continue;
            }

            values[prop.Metadata.Name] = prop.Metadata.IsAuditRedacted()
                ? AuditRedaction.Mask
                : original ? prop.OriginalValue : prop.CurrentValue;
        }

        return JsonSerializer.Serialize(values);
    }

    private sealed record AuditPlan(
        EntityEntry Entry,
        AuditAction Action,
        string EntityType,
        string EntityId,
        string? CycleCode,
        string? BeforeJson,
        string? AfterJson,
        long? ActorUserId,
        string? Reason,
        DateTime UtcAt);

    private sealed record PassOneAuditScope(
        DbContext Context,
        DateTime StampedAtUtc);

    private sealed class RestorePassOneScope(PassOneAuditScope? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                ActivePassOneAudit.Value = previous;
                _disposed = true;
            }
        }
    }

    private sealed record PassTwoAuditScope(
        DbContext Context,
        ConfirmedCorrection? Correction,
        HashSet<AuditLogEntry> OwnedAudits);

    private sealed class RestorePassTwoScope(PassTwoAuditScope? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                ActivePassTwoAudit.Value = previous;
                _disposed = true;
            }
        }
    }

    private sealed class RestoreCycle(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                AmbientCycle.Value = previous;
                _disposed = true;
            }
        }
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
