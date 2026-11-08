using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class GradeTeacherCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<GradeTeacherCorrectionPlan?> Ambient = new();

    private readonly Pencil2DbContext context;
    private readonly GradeRecord grade;
    private readonly PropertyValues before;
    private readonly GradeTeacherCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly Teacher targetTeacher;
    private readonly TeacherCycleAffiliation affiliation;
    private readonly DateTime writeTime;
    private readonly DateTime startUtc;
    private readonly int initialGradeCount;
    private readonly int initialAuditCount;
    private readonly IReadOnlyList<SavedAuditState> priorAudits;
    private readonly SavedTeacherState savedTargetTeacher;
    private readonly SavedAffiliationState savedAffiliation;

    private bool gradeValidated;
    private bool auditValidated;
    private bool completed;
    private SavedAuditState? savedAudit;

    internal sealed record SavedAuditState(
        long Id,
        DateTime UtcAt,
        long? ActorUserId,
        AuditAction Action,
        string EntityType,
        string EntityId,
        string? CycleCode,
        string? Reason,
        string? BeforeJson,
        string? AfterJson);

    private sealed record SavedTeacherState(int Id, string FullName, string SchoolYear, bool Active);
    private sealed record SavedAffiliationState(int Id, int TeacherId, string SchoolYear, string CycleCode, bool IsActive);

    private GradeTeacherCorrectionPlan(
        Pencil2DbContext context,
        GradeRecord grade,
        PropertyValues before,
        GradeTeacherCorrectionRequest request,
        ConfirmedCorrection confirmation,
        Teacher targetTeacher,
        TeacherCycleAffiliation affiliation,
        int initialGradeCount,
        int initialAuditCount,
        IReadOnlyList<SavedAuditState> priorAudits,
        SavedTeacherState savedTargetTeacher,
        SavedAffiliationState savedAffiliation)
    {
        this.context = context;
        this.grade = grade;
        this.before = before.Clone();
        this.request = request;
        this.confirmation = confirmation;
        this.targetTeacher = targetTeacher;
        this.affiliation = affiliation;
        this.initialGradeCount = initialGradeCount;
        this.initialAuditCount = initialAuditCount;
        this.priorAudits = priorAudits;
        this.savedTargetTeacher = savedTargetTeacher;
        this.savedAffiliation = savedAffiliation;

        startUtc = context.UtcNow;
        writeTime = startUtc;

        Audit = new AuditLogEntry
        {
            UtcAt = writeTime,
            ActorUserId = confirmation.ActorId,
            Action = AuditAction.Updated,
            EntityType = nameof(GradeRecord),
            EntityId = grade.Id.ToString(CultureInfo.InvariantCulture),
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = GradeTeacherCorrection.TeacherAuditJson(
                grade.Id,
                request.SchoolYear,
                request.CycleCode,
                request.ExpectedTeacherId,
                request.ExpectedTeacherName,
                request.ExpectedTeacherResolution),
            AfterJson = GradeTeacherCorrection.TeacherAuditJson(
                grade.Id,
                request.SchoolYear,
                request.CycleCode,
                request.ProposedTeacherId,
                request.ProposedTeacherName,
                GradeTeacherCorrection.ResolvedResolution),
        };
    }

    internal AuditLogEntry Audit { get; }
    internal DateTime WriteTime => writeTime;
    public static GradeTeacherCorrectionPlan? Current => Ambient.Value;

    internal static async Task<GradeTeacherCorrectionPlan> EnterAsync(
        Pencil2DbContext context,
        GradeRecord grade,
        PropertyValues persisted,
        GradeTeacherCorrectionRequest request,
        ConfirmedCorrection confirmation,
        Teacher targetTeacher,
        TeacherCycleAffiliation affiliation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(grade);
        ArgumentNullException.ThrowIfNull(persisted);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(confirmation);
        ArgumentNullException.ThrowIfNull(targetTeacher);
        ArgumentNullException.ThrowIfNull(affiliation);

        if (Ambient.Value is not null)
        {
            throw new InvalidOperationException("Another grade teacher correction plan is already active.");
        }

        confirmation.RequireValid();

        if (!confirmation.Matches(GradeTeacherCorrection.For(request, request.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The grade teacher correction does not match its confirmation.");
        }

        string gradeIdStr = grade.Id.ToString(CultureInfo.InvariantCulture);
        var priorAuditEntities = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(GradeRecord) && a.EntityId == gradeIdStr)
            .ToListAsync(ct).ConfigureAwait(false);

        var priorAuditsList = priorAuditEntities
            .Select(a => new SavedAuditState(
                a.Id, a.UtcAt, a.ActorUserId, a.Action, a.EntityType, a.EntityId,
                a.CycleCode, a.Reason, a.BeforeJson, a.AfterJson))
            .ToList();

        int initialGradeCount = await context.Grades.CountAsync(ct).ConfigureAwait(false);
        int initialAuditCount = await context.AuditLog.CountAsync(ct).ConfigureAwait(false);

        var savedTeacher = new SavedTeacherState(
            targetTeacher.Id, targetTeacher.FullName, targetTeacher.SchoolYear, targetTeacher.Active);
        var savedAffiliation = new SavedAffiliationState(
            affiliation.Id, affiliation.TeacherId, affiliation.SchoolYear, affiliation.CycleCode, affiliation.IsActive);

        var plan = new GradeTeacherCorrectionPlan(
            context,
            grade,
            persisted,
            request,
            confirmation,
            targetTeacher,
            affiliation,
            initialGradeCount,
            initialAuditCount,
            priorAuditsList,
            savedTeacher,
            savedAffiliation);

        Ambient.Value = plan;

        PropertyInfo? plansProp = context.GetType().GetProperty(
            "GradeTeacherCorrectionPlans", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (plansProp?.GetValue(context) is System.Collections.IList list)
        {
            list.Add(plan);
        }

        return plan;
    }

    public static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        GradeTeacherCorrectionPlan? plan = Ambient.Value;
        return plan is not null
            && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && correction.Matches(GradeTeacherCorrection.For(plan.request, plan.request.CycleCode))
            && plan.Allows(entry);
    }

    internal static bool IsManagedCorrectionEffect(DbContext db, EntityEntry entry, ConfirmedCorrection correction) =>
        IsConfirmed(db, entry, correction);

    private bool Allows(EntityEntry entry)
    {
        if (ReferenceEquals(entry.Entity, grade) && entry.State == EntityState.Modified)
        {
            foreach (var property in before.Properties)
            {
                if (!Equals(entry.OriginalValues[property.Name], before[property.Name]))
                {
                    return false;
                }

                object? expected = Expected(property.Name, entry.CurrentValues[property.Name]);
                if (!Equals(entry.CurrentValues[property.Name], expected))
                {
                    return false;
                }
            }

            gradeValidated = true;
            return true;
        }

        if (ReferenceEquals(entry.Entity, Audit) && entry.State == EntityState.Added
            && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary && Audit.Id == 0
            && MatchesAudit(Audit))
        {
            auditValidated = true;
            return true;
        }

        return false;
    }

    internal void RequirePendingEffectsUnchanged()
    {
        List<EntityEntry> pending = context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        if (pending.Count != 2 || pending.Any(entry => !Allows(entry)))
        {
            throw new InvalidOperationException("The grade teacher correction has pending unrelated effects.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();
        if (!gradeValidated || !auditValidated)
        {
            throw new InvalidOperationException("The grade teacher correction requires exactly one grade and audit effect.");
        }

        PropertyValues? storedGrade = await context.Entry(grade).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        PropertyValues? storedAudit = await context.Entry(Audit).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (storedGrade is null || storedAudit?.ToObject() is not AuditLogEntry audit
            || audit.Id <= 0 || audit.Id != Audit.Id || !MatchesAudit(audit))
        {
            throw new InvalidOperationException("The grade teacher correction evidence was not persisted exactly.");
        }

        DateTime stamped = (DateTime)storedGrade[nameof(GradeRecord.UpdatedAt)]!;
        if (stamped < startUtc || stamped > context.UtcNow)
        {
            throw new InvalidOperationException("The grade correction timestamp is invalid.");
        }

        if (audit.UtcAt < startUtc || audit.UtcAt > context.UtcNow)
        {
            throw new InvalidOperationException("The audit timestamp is invalid.");
        }

        foreach (var property in before.Properties)
        {
            if (!Equals(storedGrade[property.Name], Expected(property.Name, stamped)))
            {
                throw new InvalidOperationException("The persisted grade exceeds the confirmed correction.");
            }
        }

        // Verify audit log invariants: exactly 1 new audit, prior audits preserved, no extra/replaced/backdated
        string gradeIdStr = grade.Id.ToString(CultureInfo.InvariantCulture);
        var currentAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(GradeRecord) && a.EntityId == gradeIdStr)
            .ToListAsync(ct).ConfigureAwait(false);

        if (currentAudits.Count != priorAudits.Count + 1)
        {
            throw new InvalidOperationException("Extraneous or missing audit rows detected.");
        }

        foreach (SavedAuditState prior in priorAudits)
        {
            AuditLogEntry? current = currentAudits.FirstOrDefault(a => a.Id == prior.Id);
            if (current is null
                || current.UtcAt != prior.UtcAt
                || current.ActorUserId != prior.ActorUserId
                || current.Action != prior.Action
                || current.Reason != prior.Reason
                || current.BeforeJson != prior.BeforeJson
                || current.AfterJson != prior.AfterJson)
            {
                throw new InvalidOperationException("A prior audit record was modified or replaced.");
            }
        }

        // Verify total grades count unchanged
        int currentGradeCount = await context.Grades.CountAsync(ct).ConfigureAwait(false);
        if (currentGradeCount != initialGradeCount)
        {
            throw new InvalidOperationException("Grade count drifted during correction.");
        }

        // Verify target teacher and affiliation in database remain unchanged
        Teacher? currentTeacher = await context.Teachers.AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == targetTeacher.Id, ct).ConfigureAwait(false);
        if (currentTeacher is null
            || currentTeacher.FullName != savedTargetTeacher.FullName
            || currentTeacher.SchoolYear != savedTargetTeacher.SchoolYear
            || currentTeacher.Active != savedTargetTeacher.Active)
        {
            throw new InvalidOperationException("Target teacher state drifted during correction.");
        }

        TeacherCycleAffiliation? currentAffiliation = await context.TeacherCycleAffiliations.AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == affiliation.Id, ct).ConfigureAwait(false);
        if (currentAffiliation is null
            || currentAffiliation.TeacherId != savedAffiliation.TeacherId
            || currentAffiliation.SchoolYear != savedAffiliation.SchoolYear
            || currentAffiliation.CycleCode != savedAffiliation.CycleCode
            || currentAffiliation.IsActive != savedAffiliation.IsActive)
        {
            throw new InvalidOperationException("Target teacher affiliation drifted during correction.");
        }

        savedAudit = new SavedAuditState(
            audit.Id, audit.UtcAt, audit.ActorUserId, audit.Action, audit.EntityType,
            audit.EntityId, audit.CycleCode, audit.Reason, audit.BeforeJson, audit.AfterJson);
        completed = true;
        confirmation.RequireValid();
    }

    internal void RequireFinalCommit()
    {
        confirmation.RequireValid();
        if (!completed || savedAudit is null)
        {
            throw new InvalidOperationException("The grade teacher correction was not completed before commit.");
        }

        // Verify persisted state against expectations
        GradeRecord? storedGrade = context.Grades.AsNoTracking()
            .SingleOrDefault(g => g.Id == grade.Id);
        if (storedGrade is null
            || storedGrade.TeacherId != request.ProposedTeacherId
            || storedGrade.TeacherName != request.ProposedTeacherName
            || storedGrade.TeacherResolution != GradeTeacherCorrection.ResolvedResolution)
        {
            throw new InvalidOperationException("The committed grade teacher identity does not match expectations.");
        }

        AuditLogEntry? storedAudit = context.AuditLog.AsNoTracking()
            .SingleOrDefault(a => a.Id == savedAudit.Id);
        if (storedAudit is null || !MatchesAudit(storedAudit))
        {
            throw new InvalidOperationException("The committed audit log entry does not match expectations.");
        }

        Teacher? currentTeacher = context.Teachers.AsNoTracking()
            .SingleOrDefault(t => t.Id == targetTeacher.Id);
        if (currentTeacher is null
            || currentTeacher.FullName != savedTargetTeacher.FullName
            || !currentTeacher.Active)
        {
            throw new InvalidOperationException("Target teacher state drifted at final commit.");
        }

        TeacherCycleAffiliation? currentAffiliation = context.TeacherCycleAffiliations.AsNoTracking()
            .SingleOrDefault(a => a.Id == affiliation.Id);
        if (currentAffiliation is null || !currentAffiliation.IsActive)
        {
            throw new InvalidOperationException("Target affiliation drifted at final commit.");
        }

        confirmation.RequireValid();
    }

    private object? Expected(string property, object? currentValue) => property switch
    {
        nameof(GradeRecord.TeacherId) => request.ProposedTeacherId,
        nameof(GradeRecord.TeacherName) => request.ProposedTeacherName,
        nameof(GradeRecord.TeacherResolution) => GradeTeacherCorrection.ResolvedResolution,
        nameof(GradeRecord.UpdatedAt) => currentValue,
        _ => before[property],
    };

    private bool MatchesAudit(AuditLogEntry audit) =>
        audit.ActorUserId == confirmation.ActorId
        && audit.Action == AuditAction.Updated
        && audit.EntityType == nameof(GradeRecord)
        && audit.EntityId == request.GradeId.ToString(CultureInfo.InvariantCulture)
        && audit.CycleCode == request.CycleCode
        && audit.Reason == confirmation.Reason
        && audit.BeforeJson == GradeTeacherCorrection.TeacherAuditJson(
            grade.Id,
            request.SchoolYear,
            request.CycleCode,
            request.ExpectedTeacherId,
            request.ExpectedTeacherName,
            request.ExpectedTeacherResolution)
        && audit.AfterJson == GradeTeacherCorrection.TeacherAuditJson(
            grade.Id,
            request.SchoolYear,
            request.CycleCode,
            request.ProposedTeacherId,
            request.ProposedTeacherName,
            GradeTeacherCorrection.ResolvedResolution);

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }
    }
}
