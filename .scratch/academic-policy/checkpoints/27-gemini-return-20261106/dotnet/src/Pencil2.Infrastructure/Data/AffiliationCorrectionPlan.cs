using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal enum AffiliationCorrectionAction
{
    Created,
    Modified,
    Deleted
}

internal sealed class AffiliationCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<AffiliationCorrectionPlan?> Ambient = new();
    private readonly Pencil2DbContext context;
    private readonly TeacherCycleAffiliation affiliation;
    private readonly PropertyValues? beforeValues;
    private readonly AffiliationCorrectionAction action;
    private readonly AffiliationCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly DateTime writeTime;
    private readonly string? beforeNoteHash;
    private readonly string? afterNoteHash;
    private readonly string? postStateHash;
    private bool rowValidated;
    private bool auditValidated;
    private bool auditRegistered;
    private bool completed;
    private SavedRowState? savedRow;
    private SavedAuditState? savedAudit;

    private AffiliationCorrectionPlan(
        Pencil2DbContext context,
        TeacherCycleAffiliation affiliation,
        PropertyValues? persisted,
        AffiliationCorrectionRequest request,
        ConfirmedCorrection confirmation,
        AffiliationCorrectionAction action)
    {
        this.context = context;
        this.affiliation = affiliation;
        this.beforeValues = persisted?.Clone();
        this.request = request;
        this.confirmation = confirmation;
        this.action = action;
        writeTime = context.UtcNow;

        if (action != AffiliationCorrectionAction.Created && persisted is not null)
        {
            string? oldNote = (string?)persisted[nameof(TeacherCycleAffiliation.Note)];
            beforeNoteHash = oldNote is null
                ? null
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(oldNote)));
        }

        if (action != AffiliationCorrectionAction.Deleted)
        {
            afterNoteHash = request.Note is null
                ? null
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Note)));

            var postEntity = new TeacherCycleAffiliation
            {
                Id = affiliation.Id,
                TeacherId = request.TeacherId,
                SchoolYear = request.SchoolYear,
                CycleCode = request.CycleCode,
                Source = AffiliationSource.Manual,
                IsActive = request.IsActive,
                Reason = action == AffiliationCorrectionAction.Created
                    ? null
                    : (string?)beforeValues![nameof(TeacherCycleAffiliation.Reason)],
                Note = request.Note,
            };
            postStateHash = AffiliationCorrection.Fingerprint(postEntity);
        }

        AuditAction auditAction = action switch
        {
            AffiliationCorrectionAction.Created => AuditAction.Created,
            AffiliationCorrectionAction.Modified => AuditAction.Updated,
            AffiliationCorrectionAction.Deleted => AuditAction.Deleted,
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };

        Audit = new AuditLogEntry
        {
            UtcAt = writeTime,
            ActorUserId = confirmation.ActorId,
            Action = auditAction,
            EntityType = "TeacherCycleAffiliation",
            EntityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}",
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = action == AffiliationCorrectionAction.Created
                ? null
                : AuditJson(
                    (bool)beforeValues![nameof(TeacherCycleAffiliation.IsActive)]!,
                    beforeNoteHash,
                    request.ExpectedStateHash),
            AfterJson = action == AffiliationCorrectionAction.Deleted
                ? null
                : AuditJson(
                    request.IsActive,
                    afterNoteHash,
                    postStateHash!),
        };
    }

    internal AuditLogEntry Audit { get; }
    internal DateTime WriteTime => writeTime;

    internal static AffiliationCorrectionPlan Enter(
        Pencil2DbContext context,
        TeacherCycleAffiliation affiliation,
        PropertyValues? persisted,
        AffiliationCorrectionRequest request,
        ConfirmedCorrection confirmation,
        AffiliationCorrectionAction action)
    {
        if (Ambient.Value is not null
            || !confirmation.Matches(AffiliationCorrection.For(request, confirmation.Operation.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The affiliation correction does not match its confirmation.");
        }

        var plan = new AffiliationCorrectionPlan(context, affiliation, persisted, request, confirmation, action);
        Ambient.Value = plan;
        context.AffiliationCorrectionPlans.Add(plan);
        return plan;
    }

    public static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        AffiliationCorrectionPlan? plan = Ambient.Value;
        return plan is not null
            && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && correction.Matches(AffiliationCorrection.For(plan.request, correction.Operation.CycleCode))
            && plan.Allows(entry);
    }

    internal void RegisterAdded(TeacherCycleAffiliation row)
    {
        if (!ReferenceEquals(row, affiliation) || action != AffiliationCorrectionAction.Created)
        {
            throw new InvalidOperationException("Unexpected row added to affiliation correction plan.");
        }
    }

    internal void RegisterModified(TeacherCycleAffiliation row)
    {
        if (!ReferenceEquals(row, affiliation) || action != AffiliationCorrectionAction.Modified)
        {
            throw new InvalidOperationException("Unexpected row modified in affiliation correction plan.");
        }
    }

    internal void RegisterDeleted(TeacherCycleAffiliation row)
    {
        if (!ReferenceEquals(row, affiliation) || action != AffiliationCorrectionAction.Deleted)
        {
            throw new InvalidOperationException("Unexpected row deleted in affiliation correction plan.");
        }
    }

    internal void RegisterAudit()
    {
        auditRegistered = true;
    }

    internal bool Allows(EntityEntry entry)
    {
        if (ReferenceEquals(entry.Entity, affiliation))
        {
            if (action == AffiliationCorrectionAction.Created)
            {
                if (entry.State != EntityState.Added)
                {
                    return false;
                }
                if (affiliation.TeacherId != request.TeacherId
                    || affiliation.SchoolYear != request.SchoolYear
                    || affiliation.CycleCode != request.CycleCode
                    || affiliation.Source != AffiliationSource.Manual
                    || affiliation.IsActive != request.IsActive
                    || affiliation.Note != request.Note
                    || affiliation.Reason is not null)
                {
                    return false;
                }
                rowValidated = true;
                return true;
            }

            if (action == AffiliationCorrectionAction.Modified)
            {
                if (entry.State != EntityState.Modified || beforeValues is null)
                {
                    return false;
                }

                foreach (var property in beforeValues.Properties)
                {
                    string name = property.Name;
                    if (name is nameof(TeacherCycleAffiliation.Note)
                        or nameof(TeacherCycleAffiliation.IsActive))
                    {
                        continue;
                    }

                    if (!Equals(entry.OriginalValues[name], beforeValues[name])
                        || !Equals(entry.CurrentValues[name], beforeValues[name]))
                    {
                        return false;
                    }
                }

                if (!Equals(entry.CurrentValues[nameof(TeacherCycleAffiliation.Note)], request.Note)
                    || !Equals(entry.CurrentValues[nameof(TeacherCycleAffiliation.IsActive)], request.IsActive)
                    || affiliation.Source != AffiliationSource.Manual)
                {
                    return false;
                }

                rowValidated = true;
                return true;
            }

            if (action == AffiliationCorrectionAction.Deleted)
            {
                if (entry.State != EntityState.Deleted || beforeValues is null)
                {
                    return false;
                }

                if (affiliation.Source != AffiliationSource.Manual)
                {
                    return false;
                }

                rowValidated = true;
                return true;
            }

            return false;
        }

        if (ReferenceEquals(entry.Entity, Audit))
        {
            if (entry.State == EntityState.Added
                && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
                && Audit.Id == 0
                && MatchesAudit(Audit))
            {
                auditValidated = true;
                return true;
            }
            return false;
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
            throw new InvalidOperationException("The affiliation correction did not prepare every planned effect.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();
        if (!rowValidated || !auditValidated || !auditRegistered)
        {
            throw new InvalidOperationException("The affiliation correction requires exactly one affiliation and audit effect.");
        }

        string entityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}";
        List<AuditLogEntry> persistedAudits = await context.AuditLog
            .AsNoTracking()
            .Where(a => a.EntityType == "TeacherCycleAffiliation"
                && a.EntityId == entityId
                && a.UtcAt >= writeTime)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (persistedAudits.Count != 1 || persistedAudits[0].Id != Audit.Id || !MatchesAudit(persistedAudits[0]))
        {
            throw new InvalidOperationException("The affiliation correction evidence was not persisted exactly.");
        }

        AuditLogEntry audit = persistedAudits[0];

        if (action == AffiliationCorrectionAction.Deleted)
        {
            PropertyValues? storedAffiliation = await context.Entry(affiliation).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
            if (storedAffiliation is not null)
            {
                throw new InvalidOperationException("The deleted affiliation was still persisted.");
            }
        }
        else
        {
            PropertyValues? storedAffiliation = await context.Entry(affiliation).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
            if (storedAffiliation is null)
            {
                throw new InvalidOperationException("The affiliation record was not found after saving.");
            }

            int storedId = (int)storedAffiliation[nameof(TeacherCycleAffiliation.Id)]!;
            int storedTeacherId = (int)storedAffiliation[nameof(TeacherCycleAffiliation.TeacherId)]!;
            string storedSchoolYear = (string)storedAffiliation[nameof(TeacherCycleAffiliation.SchoolYear)]!;
            string storedCycleCode = (string)storedAffiliation[nameof(TeacherCycleAffiliation.CycleCode)]!;
            AffiliationSource storedSource = (AffiliationSource)storedAffiliation[nameof(TeacherCycleAffiliation.Source)]!;
            bool storedIsActive = (bool)storedAffiliation[nameof(TeacherCycleAffiliation.IsActive)]!;
            string? storedReason = (string?)storedAffiliation[nameof(TeacherCycleAffiliation.Reason)];
            string? storedNote = (string?)storedAffiliation[nameof(TeacherCycleAffiliation.Note)];

            string? expectedReason = action == AffiliationCorrectionAction.Created
                ? null
                : (string?)beforeValues![nameof(TeacherCycleAffiliation.Reason)];

            if (storedTeacherId != request.TeacherId
                || storedSchoolYear != request.SchoolYear
                || storedCycleCode != request.CycleCode
                || storedSource != AffiliationSource.Manual
                || storedIsActive != request.IsActive
                || !string.Equals(storedReason, expectedReason, StringComparison.Ordinal)
                || !string.Equals(storedNote, request.Note, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The persisted affiliation differs from the confirmed correction.");
            }

            if (action == AffiliationCorrectionAction.Modified && beforeValues is not null)
            {
                foreach (var property in beforeValues.Properties)
                {
                    string name = property.Name;
                    if (name is nameof(TeacherCycleAffiliation.Note)
                        or nameof(TeacherCycleAffiliation.IsActive))
                    {
                        continue;
                    }

                    if (!Equals(storedAffiliation[name], beforeValues[name]))
                    {
                        throw new InvalidOperationException("An unpermitted affiliation property was modified.");
                    }
                }
            }

            savedRow = new SavedRowState(
                storedId,
                request.TeacherId,
                request.SchoolYear,
                request.CycleCode,
                AffiliationSource.Manual,
                request.IsActive,
                expectedReason,
                request.Note);
        }

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The affiliation correction left unsaved changes.");
        }

        savedAudit = new SavedAuditState(
            audit.Id,
            audit.UtcAt,
            audit.ActorUserId,
            audit.Action,
            audit.EntityType,
            audit.EntityId,
            audit.CycleCode,
            audit.Reason,
            audit.BeforeJson,
            audit.AfterJson);

        completed = true;
        confirmation.RequireValid();
    }

    internal void RequireFinalCommit()
    {
        confirmation.RequireValid();
        if (!completed || savedAudit is null || (action != AffiliationCorrectionAction.Deleted && savedRow is null))
        {
            throw new InvalidOperationException("The affiliation correction was not complete at final commit.");
        }

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Unsaved changes present at final commit.");
        }

        if (action == AffiliationCorrectionAction.Deleted)
        {
            TeacherCycleAffiliation? actualRow = context.TeacherCycleAffiliations
                .AsNoTracking()
                .SingleOrDefault(r => r.TeacherId == request.TeacherId && r.SchoolYear == request.SchoolYear && r.CycleCode == request.CycleCode);
            if (actualRow is not null)
            {
                throw new InvalidOperationException("The deleted affiliation reappeared before final commit.");
            }
        }
        else
        {
            TeacherCycleAffiliation? actualRow = context.TeacherCycleAffiliations
                .AsNoTracking()
                .SingleOrDefault(r => r.Id == savedRow!.Id);
            if (actualRow is null || !MatchesSavedRow(actualRow, savedRow!))
            {
                throw new InvalidOperationException("The persisted affiliation changed before final commit.");
            }
        }

        string entityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}";
        List<AuditLogEntry> actualAudits = context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "TeacherCycleAffiliation"
                && a.EntityId == entityId
                && a.UtcAt >= writeTime)
            .ToList();

        if (actualAudits.Count != 1 || actualAudits[0].Id != savedAudit.Id || !MatchesSavedAudit(actualAudits[0], savedAudit))
        {
            throw new InvalidOperationException("The persisted affiliation audit changed before final commit.");
        }

        confirmation.RequireValid();
    }

    private static bool MatchesSavedRow(TeacherCycleAffiliation actual, SavedRowState saved) =>
        actual.Id == saved.Id
        && actual.TeacherId == saved.TeacherId
        && actual.SchoolYear == saved.SchoolYear
        && actual.CycleCode == saved.CycleCode
        && actual.Source == saved.Source
        && actual.IsActive == saved.IsActive
        && string.Equals(actual.Reason, saved.Reason, StringComparison.Ordinal)
        && string.Equals(actual.Note, saved.Note, StringComparison.Ordinal);

    private static bool MatchesSavedAudit(AuditLogEntry actual, SavedAuditState saved) =>
        actual.Id == saved.Id
        && actual.UtcAt == saved.UtcAt
        && actual.ActorUserId == saved.ActorUserId
        && actual.Action == saved.Action
        && actual.EntityType == saved.EntityType
        && actual.EntityId == saved.EntityId
        && actual.CycleCode == saved.CycleCode
        && actual.Reason == saved.Reason
        && actual.BeforeJson == saved.BeforeJson
        && actual.AfterJson == saved.AfterJson;

    private bool MatchesAudit(AuditLogEntry audit) =>
        audit.UtcAt == writeTime
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == (action switch
        {
            AffiliationCorrectionAction.Created => AuditAction.Created,
            AffiliationCorrectionAction.Modified => AuditAction.Updated,
            AffiliationCorrectionAction.Deleted => AuditAction.Deleted,
            _ => throw new InvalidOperationException(),
        })
        && audit.EntityType == "TeacherCycleAffiliation"
        && audit.EntityId == $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}"
        && audit.CycleCode == request.CycleCode
        && audit.Reason == confirmation.Reason
        && audit.BeforeJson == (action == AffiliationCorrectionAction.Created
            ? null
            : AuditJson((bool)beforeValues![nameof(TeacherCycleAffiliation.IsActive)]!, beforeNoteHash, request.ExpectedStateHash))
        && audit.AfterJson == (action == AffiliationCorrectionAction.Deleted
            ? null
            : AuditJson(request.IsActive, afterNoteHash, postStateHash!));

    private string AuditJson(bool isActive, string? noteHash, string stateHash) =>
        JsonSerializer.Serialize(new
        {
            operation = AffiliationCorrection.Operation,
            schoolYear = request.SchoolYear,
            teacherId = request.TeacherId,
            cycleCode = request.CycleCode,
            source = (int)AffiliationSource.Manual,
            isActive,
            noteHash,
            stateHash,
        });

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }
    }

    private sealed record SavedRowState(
        int Id,
        int TeacherId,
        string SchoolYear,
        string CycleCode,
        AffiliationSource Source,
        bool IsActive,
        string? Reason,
        string? Note);

    private sealed record SavedAuditState(
        int Id,
        DateTime UtcAt,
        long? ActorUserId,
        AuditAction Action,
        string EntityType,
        string EntityId,
        string? CycleCode,
        string? Reason,
        string? BeforeJson,
        string? AfterJson);
}
