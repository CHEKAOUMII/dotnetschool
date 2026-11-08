using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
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
    private readonly List<ExpectedEffect> effects = [];
    private readonly HashSet<object> validated = new(ReferenceEqualityComparer.Instance);

    private AbsenceCorrectionPlan(Pencil2DbContext context, ConfirmedCorrection confirmation,
        AbsenceCorrectionRequest request)
    {
        this.context = context;
        this.confirmation = confirmation;
        this.request = request;
        WriteTime = context.UtcNow;
        Audit = new AuditLogEntry
        {
            UtcAt = WriteTime,
            ActorUserId = confirmation.ActorId,
            Action = request.ExpectedDayId is null && request.ProposedDay is not null
                ? AuditAction.Created : request.ProposedDay is null ? AuditAction.Deleted : AuditAction.Updated,
            EntityType = nameof(AbsenceDay),
            EntityId = request.StudentId.ToString(CultureInfo.InvariantCulture),
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = AuditSummary(old: true),
            AfterJson = AuditSummary(old: false),
        };
    }

    internal AuditLogEntry Audit { get; }
    internal DateTime WriteTime { get; }

    internal static AbsenceCorrectionPlan Enter(Pencil2DbContext context,
        AbsenceCorrectionRequest request, ConfirmedCorrection confirmation)
    {
        if (Ambient.Value is not null || !confirmation.Matches(AbsenceCorrection.For(request))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The absence correction does not match its confirmation.");
        }
        AbsenceCorrectionPlan plan = new(context, confirmation, request);
        Ambient.Value = plan;
        return plan;
    }

    internal void Register(EntityEntry entry)
    {
        if (effects.Any(effect => ReferenceEquals(effect.Entry.Entity, entry.Entity)))
        {
            throw new InvalidOperationException("An absence correction effect was registered twice.");
        }
        PropertyValues? before = entry.State == EntityState.Added ? null : entry.OriginalValues.Clone();
        effects.Add(new ExpectedEffect(entry, entry.State, before, entry.CurrentValues.Clone()));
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

    private bool Allows(EntityEntry entry)
    {
        ExpectedEffect? expected = effects.FirstOrDefault(effect => ReferenceEquals(effect.Entry.Entity, entry.Entity));
        if (expected is null || expected.State != entry.State)
        {
            return false;
        }
        if (expected.Before is not null && !Matches(entry.OriginalValues, expected.Before))
        {
            return false;
        }
        if (!Matches(entry.CurrentValues, expected.After))
        {
            return false;
        }
        validated.Add(entry.Entity);
        return true;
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
            PropertyValues? persisted = await effect.Entry.GetDatabaseValuesAsync(ct).ConfigureAwait(false);
            if (persisted is null || !Matches(persisted, effect.Entry.CurrentValues))
            {
                throw new InvalidOperationException("A persisted absence correction effect differs from its plan.");
            }
        }
        PropertyValues? auditValues = await context.Entry(Audit).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (auditValues?.ToObject() is not AuditLogEntry storedAudit || !MatchesAudit(storedAudit))
        {
            throw new InvalidOperationException("The compact absence correction audit was not persisted exactly.");
        }
        confirmation.RequireValid();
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
            day = old ? (request.ExpectedDayId is null ? "absent" : "present")
                : (request.ProposedDay is null ? "absent" : "present"),
            monthly = request.ExpectedImpact.Select(impact => new
            {
                impact.Type,
                Hours = old ? impact.OldHours : impact.NewHours,
                Days = old ? impact.OldDays : impact.NewDays,
            }),
        });
    }

    private bool MatchesAudit(AuditLogEntry audit) => audit.UtcAt == WriteTime
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == (request.ExpectedDayId is null && request.ProposedDay is not null
            ? AuditAction.Created : request.ProposedDay is null ? AuditAction.Deleted : AuditAction.Updated)
        && audit.EntityType == nameof(AbsenceDay)
        && audit.EntityId == confirmation.Operation.Target.EntityId
        && audit.CycleCode == request.CycleCode && audit.Reason == confirmation.Reason
        && audit.BeforeJson == AuditSummary(old: true) && audit.AfterJson == AuditSummary(old: false);

    private static bool Matches(PropertyValues actual, PropertyValues expected) =>
        actual.Properties.All(property => Equals(actual[property.Name], expected[property.Name]));

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }
    }

    private sealed record ExpectedEffect(
        EntityEntry Entry, EntityState State, PropertyValues? Before, PropertyValues After);
}
