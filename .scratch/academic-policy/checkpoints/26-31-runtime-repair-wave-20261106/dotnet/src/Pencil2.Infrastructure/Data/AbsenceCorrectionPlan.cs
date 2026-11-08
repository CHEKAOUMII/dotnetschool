using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class AbsenceCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<AbsenceCorrectionPlan?> Ambient = new();
    private readonly Pencil2DbContext context;
    private readonly ConfirmedCorrection confirmation;
    private readonly AbsenceCorrectionRequest request;
    private readonly AbsenceDayCorrectionState? beforeDay;
    private readonly List<ExpectedEffect> effects = [];
    private readonly HashSet<object> validated = new(ReferenceEqualityComparer.Instance);

    private AbsenceCorrectionPlan(Pencil2DbContext context, ConfirmedCorrection confirmation,
        AbsenceCorrectionRequest request, AbsenceDayCorrectionState? beforeDay)
    {
        this.context = context;
        this.confirmation = confirmation;
        this.request = request;
        this.beforeDay = beforeDay;
        WriteTime = context.UtcNow;
        Audit = new AuditLogEntry
        {
            UtcAt = WriteTime,
            ActorUserId = confirmation.ActorId,
            Action = request.ExpectedDayId is null && request.ProposedDay is not null
                ? AuditAction.Created : request.ProposedDay is null ? AuditAction.Deleted : AuditAction.Updated,
            EntityType = nameof(AbsenceDay),
            EntityId = confirmation.Operation.Target.EntityId,
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = AuditSummary(old: true),
            AfterJson = AuditSummary(old: false),
        };
    }

    internal AuditLogEntry Audit { get; }
    internal DateTime WriteTime { get; }

    internal static AbsenceCorrectionPlan Enter(Pencil2DbContext context,
        AbsenceCorrectionRequest request, ConfirmedCorrection confirmation,
        AbsenceDayCorrectionState? beforeDay)
    {
        if (Ambient.Value is not null || !confirmation.Matches(AbsenceCorrection.For(request))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The absence correction does not match its confirmation.");
        }
        AbsenceCorrectionPlan plan = new(context, confirmation, request, beforeDay);
        Ambient.Value = plan;
        return plan;
    }

    internal void Register(EntityEntry entry)
    {
        // Setting a CLR property on a snapshot-tracked row does not update its state.
        // Detect an unchanged row before copying before/after so a normal update is
        // Modified; Added and already-Modified rows keep their explicit state.
        if (entry.State == EntityState.Unchanged)
        {
            entry.DetectChanges();
        }
        if (entry.State is not (EntityState.Added or EntityState.Modified))
        {
            throw new InvalidOperationException("An absence correction effect must be added or modified.");
        }
        if (effects.Any(effect => ReferenceEquals(effect.Entry.Entity, entry.Entity)))
        {
            throw new InvalidOperationException("An absence correction effect was registered twice.");
        }
        PropertyValues? before = entry.State == EntityState.Added ? null : entry.OriginalValues.Clone();
        effects.Add(new ExpectedEffect(
            entry, entry.State, before, entry.CurrentValues.Clone(), entry.State == EntityState.Added));
    }

    internal void RegisterAudit()
    {
        context.AuditLog.Add(Audit);
        Register(context.Entry(Audit));
    }

    internal static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        AbsenceCorrectionPlan? plan = Ambient.Value;
        return plan is not null && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && correction.Matches(AbsenceCorrection.For(plan.request))
            && plan.Allows(entry);
    }

    internal static bool IsManagedCorrectionEffect(DbContext db, EntityEntry entry, ConfirmedCorrection correction) =>
        IsConfirmed(db, entry, correction);

    internal bool Allows(EntityEntry entry)
    {
        ExpectedEffect? expected = effects.FirstOrDefault(effect => ReferenceEquals(effect.Entry.Entity, entry.Entity));
        if (expected is null || expected.State != entry.State)
        {
            return false;
        }
        if (expected.Before is not null
            && !Matches(entry.OriginalValues, expected.Before, entry, ignoreGeneratedKey: false))
        {
            return false;
        }
        if (!Matches(entry.CurrentValues, expected.After, entry, expected.Added))
        {
            return false;
        }
        validated.Add(entry.Entity);
        return true;
    }

    /// <summary>
    /// Pre-save gate: only the registered effects may be pending. Extra caller work is
    /// refused before the save rather than detached or silently persisted.
    /// </summary>
    internal void RequirePendingEffectsUnchanged()
    {
        List<EntityEntry> pending = context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        if (pending.Count != effects.Count || pending.Any(entry => !Allows(entry)))
        {
            throw new InvalidOperationException("The absence correction did not prepare every planned effect.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();
        if (effects.Count < 2 || effects.Count != validated.Count)
        {
            throw new InvalidOperationException("The absence correction did not persist every planned effect.");
        }
        foreach (ExpectedEffect effect in effects)
        {
            // A soft-deleted row is hidden by the global query filter. Read it explicitly
            // instead of relying on how GetDatabaseValues treats filters.
            bool hiddenBySoftDelete = effect.Entry.Entity is AbsenceDay { DeletedAt: not null }
                || effect.Entry.Entity is Absence { DeletedAt: not null };
            PropertyValues? persisted = hiddenBySoftDelete
                ? null
                : await effect.Entry.GetDatabaseValuesAsync(ct).ConfigureAwait(false);
            if (persisted is not null)
            {
                if (!Matches(persisted, effect.After, effect.Entry, effect.Added))
                {
                    throw new InvalidOperationException("A persisted absence correction effect differs from its plan.");
                }
                if (effect.Added && !HasPersistedIdentity(effect, persisted))
                {
                    throw new InvalidOperationException("An added absence correction effect has no persisted identity.");
                }
                continue;
            }

            object? stored = await ReadPersistedEntityAsync(effect, ct).ConfigureAwait(false);
            if (stored is null || !MatchesStored(stored, effect)
                || (effect.Added && !HasStoredIdentity(effect, stored)))
            {
                throw new InvalidOperationException("A persisted absence correction effect differs from its plan.");
            }
        }
        PropertyValues? auditValues = await context.Entry(Audit).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (auditValues?.ToObject() is not AuditLogEntry storedAudit || !MatchesAudit(storedAudit))
        {
            throw new InvalidOperationException("The compact absence correction audit was not persisted exactly.");
        }
        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The absence correction left unsaved changes.");
        }
        await RequireExactPersistedScopeAsync(ct).ConfigureAwait(false);
        confirmation.RequireValid();
    }

    /// <summary>
    /// Reloads a planned entity whose active row may be hidden by the global soft-delete
    /// filter. The row is read as a separate no-tracking instance so the tracker keeps
    /// exactly the planned entries.
    /// </summary>
    private async Task<object?> ReadPersistedEntityAsync(ExpectedEffect effect, CancellationToken ct)
    {
        if (effect.Entry.Entity is AbsenceDay day)
        {
            return await context.AbsenceDays.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(row => row.Id == day.Id, ct).ConfigureAwait(false);
        }
        if (effect.Entry.Entity is Absence month)
        {
            return await context.Absences.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(row => row.Id == month.Id, ct).ConfigureAwait(false);
        }
        return null;
    }

    private static bool MatchesStored(object stored, ExpectedEffect effect)
    {
        foreach (IProperty property in effect.After.Properties)
        {
            if (effect.Added && IsGeneratedKey(effect.Entry, property.Name))
            {
                continue;
            }
            object? value = property.PropertyInfo?.GetValue(stored);
            if (!Equals(value, effect.After[property.Name]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasStoredIdentity(ExpectedEffect effect, object stored)
    {
        IProperty? key = effect.Entry.Metadata.FindPrimaryKey()?.Properties.SingleOrDefault();
        object? current = key is null ? null : effect.Entry.Property(key.Name).CurrentValue;
        object? persisted = key?.PropertyInfo?.GetValue(stored);
        if (current is null || persisted is null)
        {
            return false;
        }

        long currentId = Convert.ToInt64(current, CultureInfo.InvariantCulture);
        long storedId = Convert.ToInt64(persisted, CultureInfo.InvariantCulture);
        return currentId > 0 && currentId == storedId;
    }

    private static bool HasPersistedIdentity(ExpectedEffect effect, PropertyValues persisted)
    {
        object? current = effect.Entry.Property("Id").CurrentValue;
        object? stored = persisted["Id"];
        if (current is null || stored is null)
        {
            return false;
        }

        long currentId = Convert.ToInt64(current, CultureInfo.InvariantCulture);
        long storedId = Convert.ToInt64(stored, CultureInfo.InvariantCulture);
        return currentId > 0 && currentId == storedId;
    }

    private async Task RequireExactPersistedScopeAsync(CancellationToken ct)
    {
        List<AbsenceDay> activeDays = await context.AbsenceDays.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.StudentCode == request.StudentCode
                && row.AbsenceDate == request.AbsenceDate
                && row.SchoolYear == request.SchoolYear
                && row.DeletedAt == null)
            .ToListAsync(ct).ConfigureAwait(false);
        if (request.ProposedDay is null)
        {
            if (activeDays.Count != 0)
            {
                throw new InvalidOperationException("The cleared absence day still has an active row.");
            }
        }
        else
        {
            if (activeDays.Count != 1)
            {
                throw new InvalidOperationException("The corrected absence day does not have exactly one active row.");
            }
            AbsenceDay day = activeDays[0];
            AbsenceDayCorrectionProposal proposed = request.ProposedDay;
            if ((day.StudentId is not null && day.StudentId != request.StudentId)
                || day.StudentCode != request.StudentCode
                || day.AbsenceDate != request.AbsenceDate
                || day.SchoolYear != request.SchoolYear
                || day.CycleCode != request.CycleCode
                || day.IsFullDay != proposed.IsFullDay
                || day.Slots != proposed.Slots
                || day.Hours != proposed.Hours
                || day.AbsenceType != proposed.AbsenceType
                || day.Reason != proposed.Reason)
            {
                throw new InvalidOperationException("The persisted absence day exceeds the confirmed correction.");
            }
        }

        List<Absence> monthRows = await context.Absences.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.StudentCode == request.StudentCode && row.SchoolYear == request.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);
        string month = request.AbsenceDate.Month.ToString(CultureInfo.InvariantCulture);
        List<Absence> activeMonthRows = monthRows
            .Where(row => row.DeletedAt is null && row.CycleCode == request.CycleCode
                && AbsenceMonth.Canonicalize(row.Month) == month)
            .ToList();
        foreach (AbsenceMonthlyImpact impact in request.ExpectedImpact)
        {
            List<Absence> rows = activeMonthRows.Where(row => row.AbsenceType == impact.Type).ToList();
            if (impact.NewHours <= 0 && impact.NewDays <= 0)
            {
                if (rows.Count != 0)
                {
                    throw new InvalidOperationException("A cleared monthly absence aggregate remains active.");
                }
                continue;
            }
            if (rows.Count != 1
                || (rows[0].StudentId is not null && rows[0].StudentId != request.StudentId)
                || Math.Abs(rows[0].Hours - impact.NewHours) > 1e-9
                || Math.Abs(rows[0].Days - impact.NewDays) > 1e-9)
            {
                throw new InvalidOperationException("A persisted monthly absence aggregate differs from its plan.");
            }
        }

        // Primary-key lookup proves this exact planned audit exists. A target/time count
        // would collide with a second correction made under a fixed test clock.
        int auditRows = await context.AuditLog.AsNoTracking()
            .CountAsync(row => row.Id == Audit.Id, ct).ConfigureAwait(false);
        if (auditRows != 1)
        {
            throw new InvalidOperationException("The absence correction did not persist exactly one compact audit.");
        }
    }

    private string AuditSummary(bool old)
    {
        return JsonSerializer.Serialize(new
        {
            operation = AbsenceCorrection.Operation,
            request.SchoolYear,
            request.CycleCode,
            request.AbsenceDate,
            request.StudentId,
            reasonChanged = !old && ReasonChanged(),
            day = old ? DaySummary(beforeDay) : DaySummary(request.ProposedDay),
            monthly = request.ExpectedImpact.Select(impact => new
            {
                impact.Type,
                Hours = old ? impact.OldHours : impact.NewHours,
                Days = old ? impact.OldDays : impact.NewDays,
            }),
        });
    }

    private bool ReasonChanged() =>
        !string.Equals(beforeDay?.Reason, request.ProposedDay?.Reason, StringComparison.Ordinal);

    private static object? DaySummary(AbsenceDayCorrectionState? day) => day is null ? null : new
    {
        day.IsFullDay,
        day.Slots,
        day.Hours,
        Type = day.AbsenceType,
    };

    private static object? DaySummary(AbsenceDayCorrectionProposal? day) => day is null ? null : new
    {
        day.IsFullDay,
        day.Slots,
        day.Hours,
        Type = day.AbsenceType,
    };

    private bool MatchesAudit(AuditLogEntry audit) => audit.Id == Audit.Id && Audit.Id != 0
        && audit.UtcAt == WriteTime
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == (request.ExpectedDayId is null && request.ProposedDay is not null
            ? AuditAction.Created : request.ProposedDay is null ? AuditAction.Deleted : AuditAction.Updated)
        && audit.EntityType == nameof(AbsenceDay)
        && audit.EntityId == confirmation.Operation.Target.EntityId
        && audit.CycleCode == request.CycleCode && audit.Reason == confirmation.Reason
        && audit.BeforeJson == AuditSummary(old: true) && audit.AfterJson == AuditSummary(old: false);

    private static bool Matches(PropertyValues actual, PropertyValues expected,
        EntityEntry entry, bool ignoreGeneratedKey)
    {
        foreach (IProperty property in expected.Properties)
        {
            if (ignoreGeneratedKey && IsGeneratedKey(entry, property.Name))
            {
                continue;
            }
            if (!Equals(actual[property.Name], expected[property.Name]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsGeneratedKey(EntityEntry entry, string name) =>
        entry.Metadata.FindPrimaryKey()?.Properties.Any(property =>
            property.Name == name && property.ValueGenerated == ValueGenerated.OnAdd) == true;

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }
    }

    private sealed record ExpectedEffect(
        EntityEntry Entry, EntityState State, PropertyValues? Before, PropertyValues After, bool Added);
}
