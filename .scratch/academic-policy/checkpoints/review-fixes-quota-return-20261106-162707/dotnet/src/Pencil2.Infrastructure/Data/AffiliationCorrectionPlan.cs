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

internal enum AffiliationCorrectionPhase
{
    SingleSave,
    InsertingRow,
    InsertingAudit,
}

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
    private string? postStateHash;
    private readonly int initialAffiliationsCount;
    private readonly IReadOnlyList<SavedAffiliationState> otherCyclesBaseline;
    private readonly HashSet<int> priorAuditIds;
    private readonly IReadOnlyList<SavedAuditState> priorAuditsBaseline;
    private readonly SavedTeacherState? teacherBaseline;

    private AffiliationCorrectionPhase phase;
    private AuditLogEntry? _audit;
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
        AffiliationCorrectionAction action,
        int initialAffiliationsCount,
        IReadOnlyList<SavedAffiliationState> otherCyclesBaseline,
        HashSet<int> priorAuditIds,
        IReadOnlyList<SavedAuditState> priorAuditsBaseline,
        SavedTeacherState? teacherBaseline)
    {
        this.context = context;
        this.affiliation = affiliation;
        this.beforeValues = persisted?.Clone();
        this.request = request;
        this.confirmation = confirmation;
        this.action = action;
        this.initialAffiliationsCount = initialAffiliationsCount;
        this.otherCyclesBaseline = otherCyclesBaseline;
        this.priorAuditIds = priorAuditIds;
        this.priorAuditsBaseline = priorAuditsBaseline;
        this.teacherBaseline = teacherBaseline;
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
        }

        if (action == AffiliationCorrectionAction.Created)
        {
            phase = AffiliationCorrectionPhase.InsertingRow;
        }
        else
        {
            phase = AffiliationCorrectionPhase.SingleSave;
            if (action == AffiliationCorrectionAction.Modified)
            {
                var postEntity = new TeacherCycleAffiliation
                {
                    Id = (int)beforeValues![nameof(TeacherCycleAffiliation.Id)]!,
                    TeacherId = request.TeacherId,
                    SchoolYear = request.SchoolYear,
                    CycleCode = request.CycleCode,
                    Source = AffiliationSource.Manual,
                    IsActive = request.IsActive,
                    Reason = (string?)beforeValues[nameof(TeacherCycleAffiliation.Reason)],
                    Note = request.Note,
                };
                postStateHash = AffiliationCorrection.Fingerprint(postEntity);
            }

            AuditAction auditAction = action switch
            {
                AffiliationCorrectionAction.Modified => AuditAction.Updated,
                AffiliationCorrectionAction.Deleted => AuditAction.Deleted,
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            };

            _audit = new AuditLogEntry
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
    }

    internal AuditLogEntry Audit => _audit ?? throw new InvalidOperationException("Audit entry has not been initialized.");
    internal DateTime WriteTime => writeTime;

    internal static async Task<AffiliationCorrectionPlan> EnterAsync(
        Pencil2DbContext context,
        TeacherCycleAffiliation affiliation,
        PropertyValues? persisted,
        AffiliationCorrectionRequest request,
        ConfirmedCorrection confirmation,
        AffiliationCorrectionAction action,
        CancellationToken ct = default)
    {
        if (Ambient.Value is not null
            || !confirmation.Matches(AffiliationCorrection.For(request, confirmation.Operation.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The affiliation correction does not match its confirmation.");
        }

        string targetEntityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}";

        // Freeze prior audits baseline
        List<AuditLogEntry> priorAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "TeacherCycleAffiliation" && a.EntityId == targetEntityId)
            .ToListAsync(ct).ConfigureAwait(false);
        var priorAuditIds = priorAudits.Select(a => a.Id).ToHashSet();
        var priorAuditsBaseline = priorAudits.Select(a => new SavedAuditState(
            a.Id, a.UtcAt, a.ActorUserId, a.Action, a.EntityType, a.EntityId, a.CycleCode, a.Reason, a.BeforeJson, a.AfterJson)).ToList();

        // Freeze other cycles baseline
        List<TeacherCycleAffiliation> currentAffiliations = await context.TeacherCycleAffiliations.AsNoTracking()
            .Where(a => a.TeacherId == request.TeacherId && a.SchoolYear == request.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);
        var otherCycles = currentAffiliations
            .Where(a => a.CycleCode != request.CycleCode)
            .Select(a => new SavedAffiliationState(a.Id, a.TeacherId, a.SchoolYear, a.CycleCode, a.Source, a.IsActive, a.Reason, a.Note))
            .ToList();

        // Freeze teacher baseline with full mapped state using IgnoreQueryFilters
        Teacher? teacher = await context.Teachers.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == request.TeacherId && t.SchoolYear == request.SchoolYear, ct).ConfigureAwait(false);
        var teacherBaseline = teacher is null ? null : FromTeacher(teacher);

        var plan = new AffiliationCorrectionPlan(
            context, affiliation, persisted, request, confirmation, action,
            currentAffiliations.Count, otherCycles, priorAuditIds, priorAuditsBaseline, teacherBaseline);
        context.AffiliationCorrectionPlans.Add(plan);
        return plan;
    }

    internal void Activate()
    {
        if (Ambient.Value is not null || !ReferenceEquals(ConfirmedCorrection.Current, confirmation))
        {
            throw new InvalidOperationException("The correction scope cannot be activated.");
        }

        confirmation.RequireValid();
        Ambient.Value = this;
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

    internal void SetPhase(AffiliationCorrectionPhase nextPhase) => phase = nextPhase;

    internal void InitializeNewRowAudit(int generatedId)
    {
        if (action != AffiliationCorrectionAction.Created || phase != AffiliationCorrectionPhase.InsertingAudit)
        {
            throw new InvalidOperationException("Cannot initialize new row audit in current phase.");
        }

        if (generatedId <= 0)
        {
            throw new InvalidOperationException("Generated identity must be positive.");
        }

        var postEntity = new TeacherCycleAffiliation
        {
            Id = generatedId,
            TeacherId = request.TeacherId,
            SchoolYear = request.SchoolYear,
            CycleCode = request.CycleCode,
            Source = AffiliationSource.Manual,
            IsActive = request.IsActive,
            Reason = null,
            Note = request.Note,
        };
        postStateHash = AffiliationCorrection.Fingerprint(postEntity);

        _audit = new AuditLogEntry
        {
            UtcAt = writeTime,
            ActorUserId = confirmation.ActorId,
            Action = AuditAction.Created,
            EntityType = "TeacherCycleAffiliation",
            EntityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}",
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = null,
            AfterJson = AuditJson(request.IsActive, afterNoteHash, postStateHash),
        };
        auditRegistered = true;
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
        if (phase == AffiliationCorrectionPhase.InsertingRow)
        {
            if (ReferenceEquals(entry.Entity, affiliation))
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
            return false;
        }

        if (phase == AffiliationCorrectionPhase.InsertingAudit)
        {
            if (_audit is not null && ReferenceEquals(entry.Entity, _audit))
            {
                if (entry.State == EntityState.Added
                    && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
                    && _audit.Id == 0
                    && MatchesAudit(_audit))
                {
                    auditValidated = true;
                    return true;
                }
            }
            return false;
        }

        if (phase == AffiliationCorrectionPhase.SingleSave)
        {
            if (ReferenceEquals(entry.Entity, affiliation))
            {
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

            if (_audit is not null && ReferenceEquals(entry.Entity, _audit))
            {
                if (entry.State == EntityState.Added
                    && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
                    && _audit.Id == 0
                    && MatchesAudit(_audit))
                {
                    auditValidated = true;
                    return true;
                }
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
        int expectedCount = phase == AffiliationCorrectionPhase.SingleSave ? 2 : 1;
        if (pending.Count != expectedCount || pending.Any(entry => !Allows(entry)))
        {
            throw new InvalidOperationException("The affiliation correction did not prepare every planned effect.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();
        if (!rowValidated || !auditValidated || !auditRegistered || _audit is null)
        {
            throw new InvalidOperationException("The affiliation correction requires exactly one affiliation and audit effect.");
        }

        string entityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}";

        // 1. Audit log verification against baseline
        List<AuditLogEntry> currentAudits = await context.AuditLog
            .AsNoTracking()
            .Where(a => a.EntityType == "TeacherCycleAffiliation" && a.EntityId == entityId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (SavedAuditState baseline in priorAuditsBaseline)
        {
            AuditLogEntry? existing = currentAudits.SingleOrDefault(a => a.Id == baseline.Id);
            if (existing is null || !MatchesSavedAudit(existing, baseline))
            {
                throw new InvalidOperationException("Prior affiliation audit evidence was altered or removed.");
            }
        }

        List<AuditLogEntry> newAudits = currentAudits.Where(a => !priorAuditIds.Contains(a.Id)).ToList();
        if (newAudits.Count != 1 || newAudits[0].Id != Audit.Id || !MatchesAudit(newAudits[0]))
        {
            throw new InvalidOperationException("The affiliation correction evidence was not persisted exactly.");
        }

        if (currentAudits.Count != priorAuditIds.Count + 1)
        {
            throw new InvalidOperationException("Unpermitted extra audit log entries detected.");
        }

        AuditLogEntry audit = newAudits[0];

        // 2. Target row verification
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

            int expectedId = action == AffiliationCorrectionAction.Created ? storedId : (int)beforeValues![nameof(TeacherCycleAffiliation.Id)]!;
            string? expectedReason = action == AffiliationCorrectionAction.Created ? null : (string?)beforeValues![nameof(TeacherCycleAffiliation.Reason)];

            if (storedId <= 0
                || storedId != expectedId
                || storedTeacherId != request.TeacherId
                || storedSchoolYear != request.SchoolYear
                || storedCycleCode != request.CycleCode
                || storedSource != AffiliationSource.Manual
                || storedIsActive != request.IsActive
                || !string.Equals(storedReason, expectedReason, StringComparison.Ordinal)
                || !string.Equals(storedNote, request.Note, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The persisted affiliation differs from the confirmed correction.");
            }

            savedRow = new SavedRowState(
                storedId,
                storedTeacherId,
                storedSchoolYear,
                storedCycleCode,
                storedSource,
                storedIsActive,
                storedReason,
                storedNote);
        }

        // 3. Verify scoped rows (other cycles + teacher)
        await VerifyScopeAsync(ct).ConfigureAwait(false);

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

    private async Task VerifyScopeAsync(CancellationToken ct)
    {
        List<TeacherCycleAffiliation> currentAffiliations = await context.TeacherCycleAffiliations
            .AsNoTracking()
            .Where(a => a.TeacherId == request.TeacherId && a.SchoolYear == request.SchoolYear)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        int expectedCount = action switch
        {
            AffiliationCorrectionAction.Created => initialAffiliationsCount + 1,
            AffiliationCorrectionAction.Deleted => initialAffiliationsCount - 1,
            AffiliationCorrectionAction.Modified => initialAffiliationsCount,
            _ => initialAffiliationsCount,
        };

        if (currentAffiliations.Count != expectedCount)
        {
            throw new InvalidOperationException("The number of affiliations for this teacher changed unexpectedly.");
        }

        foreach (SavedAffiliationState baseline in otherCyclesBaseline)
        {
            TeacherCycleAffiliation? current = currentAffiliations.SingleOrDefault(a => a.CycleCode == baseline.CycleCode);
            if (current is null
                || current.Id != baseline.Id
                || current.TeacherId != baseline.TeacherId
                || current.SchoolYear != baseline.SchoolYear
                || current.Source != baseline.Source
                || current.IsActive != baseline.IsActive
                || !string.Equals(current.Reason, baseline.Reason, StringComparison.Ordinal)
                || !string.Equals(current.Note, baseline.Note, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("An unpermitted other cycle affiliation was modified.");
            }
        }

        if (teacherBaseline is not null)
        {
            Teacher? teacher = await context.Teachers.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(t => t.Id == request.TeacherId && t.SchoolYear == request.SchoolYear, ct).ConfigureAwait(false);
            if (teacher is null || !MatchesSavedTeacher(teacher, teacherBaseline))
            {
                throw new InvalidOperationException("The teacher entity was unexpectedly modified.");
            }
        }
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

        string entityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}";

        if (action == AffiliationCorrectionAction.Deleted)
        {
            TeacherCycleAffiliation? actualRow = context.TeacherCycleAffiliations
                .AsNoTracking()
                .SingleOrDefault(a => a.TeacherId == request.TeacherId
                    && a.SchoolYear == request.SchoolYear
                    && a.CycleCode == request.CycleCode);
            if (actualRow is not null)
            {
                throw new InvalidOperationException("The deleted affiliation was present at final commit.");
            }
        }
        else
        {
            TeacherCycleAffiliation? actualRow = context.TeacherCycleAffiliations
                .AsNoTracking()
                .SingleOrDefault(a => a.Id == savedRow!.Id);
            if (actualRow is null || !MatchesSavedRow(actualRow, savedRow!))
            {
                throw new InvalidOperationException("The persisted affiliation changed before final commit.");
            }
        }

        List<AuditLogEntry> actualAudits = context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "TeacherCycleAffiliation" && a.EntityId == entityId)
            .ToList();

        foreach (SavedAuditState baseline in priorAuditsBaseline)
        {
            AuditLogEntry? existing = actualAudits.SingleOrDefault(a => a.Id == baseline.Id);
            if (existing is null || !MatchesSavedAudit(existing, baseline))
            {
                throw new InvalidOperationException("Prior affiliation audit evidence changed before final commit.");
            }
        }

        List<AuditLogEntry> newAudits = actualAudits.Where(a => !priorAuditIds.Contains(a.Id)).ToList();
        if (newAudits.Count != 1 || newAudits[0].Id != savedAudit.Id || !MatchesSavedAudit(newAudits[0], savedAudit))
        {
            throw new InvalidOperationException("The persisted affiliation audit changed before final commit.");
        }

        if (actualAudits.Count != priorAuditIds.Count + 1)
        {
            throw new InvalidOperationException("Unpermitted extra audit log entries detected before final commit.");
        }

        List<TeacherCycleAffiliation> finalAffiliations = context.TeacherCycleAffiliations
            .AsNoTracking()
            .Where(a => a.TeacherId == request.TeacherId && a.SchoolYear == request.SchoolYear)
            .ToList();

        int expectedCount = action switch
        {
            AffiliationCorrectionAction.Created => initialAffiliationsCount + 1,
            AffiliationCorrectionAction.Deleted => initialAffiliationsCount - 1,
            AffiliationCorrectionAction.Modified => initialAffiliationsCount,
            _ => initialAffiliationsCount,
        };

        if (finalAffiliations.Count != expectedCount)
        {
            throw new InvalidOperationException("Affiliation count changed before final commit.");
        }

        foreach (SavedAffiliationState baseline in otherCyclesBaseline)
        {
            TeacherCycleAffiliation? current = finalAffiliations.SingleOrDefault(a => a.CycleCode == baseline.CycleCode);
            if (current is null
                || current.Id != baseline.Id
                || current.TeacherId != baseline.TeacherId
                || current.SchoolYear != baseline.SchoolYear
                || current.Source != baseline.Source
                || current.IsActive != baseline.IsActive
                || !string.Equals(current.Reason, baseline.Reason, StringComparison.Ordinal)
                || !string.Equals(current.Note, baseline.Note, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("An unpermitted other cycle affiliation changed before final commit.");
            }
        }

        if (teacherBaseline is not null)
        {
            Teacher? finalTeacher = context.Teachers.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefault(t => t.Id == request.TeacherId && t.SchoolYear == request.SchoolYear);
            if (finalTeacher is null || !MatchesSavedTeacher(finalTeacher, teacherBaseline))
            {
                throw new InvalidOperationException("The teacher entity changed before final commit.");
            }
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

    private static SavedTeacherState FromTeacher(Teacher t) =>
        new(
            t.Id,
            t.SchoolYear,
            t.FullName,
            t.Ppr,
            t.Subject,
            t.FunctionCode,
            t.Phone,
            t.Email,
            t.FullNameFr,
            t.Cin,
            t.Gender,
            t.Cadre,
            t.Grade,
            t.Echelon,
            t.FunctionTitle,
            t.SpecialtySubject,
            t.BirthDate,
            t.BirthPlace,
            t.HireDate,
            t.MaritalStatus,
            t.Address,
            t.Source,
            t.IsSurplus,
            t.Position,
            t.Statut,
            t.ScopeType,
            t.IsAssigned,
            t.Active,
            t.CreatedAt,
            t.UpdatedAt,
            t.DeletedAt);

    private static bool MatchesSavedTeacher(Teacher actual, SavedTeacherState saved) =>
        actual.Id == saved.Id
        && string.Equals(actual.SchoolYear, saved.SchoolYear, StringComparison.Ordinal)
        && string.Equals(actual.FullName, saved.FullName, StringComparison.Ordinal)
        && string.Equals(actual.Ppr, saved.Ppr, StringComparison.Ordinal)
        && string.Equals(actual.Subject, saved.Subject, StringComparison.Ordinal)
        && string.Equals(actual.FunctionCode, saved.FunctionCode, StringComparison.Ordinal)
        && string.Equals(actual.Phone, saved.Phone, StringComparison.Ordinal)
        && string.Equals(actual.Email, saved.Email, StringComparison.Ordinal)
        && string.Equals(actual.FullNameFr, saved.FullNameFr, StringComparison.Ordinal)
        && string.Equals(actual.Cin, saved.Cin, StringComparison.Ordinal)
        && string.Equals(actual.Gender, saved.Gender, StringComparison.Ordinal)
        && string.Equals(actual.Cadre, saved.Cadre, StringComparison.Ordinal)
        && string.Equals(actual.Grade, saved.Grade, StringComparison.Ordinal)
        && actual.Echelon == saved.Echelon
        && string.Equals(actual.FunctionTitle, saved.FunctionTitle, StringComparison.Ordinal)
        && string.Equals(actual.SpecialtySubject, saved.SpecialtySubject, StringComparison.Ordinal)
        && string.Equals(actual.BirthDate, saved.BirthDate, StringComparison.Ordinal)
        && string.Equals(actual.BirthPlace, saved.BirthPlace, StringComparison.Ordinal)
        && string.Equals(actual.HireDate, saved.HireDate, StringComparison.Ordinal)
        && string.Equals(actual.MaritalStatus, saved.MaritalStatus, StringComparison.Ordinal)
        && string.Equals(actual.Address, saved.Address, StringComparison.Ordinal)
        && string.Equals(actual.Source, saved.Source, StringComparison.Ordinal)
        && actual.IsSurplus == saved.IsSurplus
        && string.Equals(actual.Position, saved.Position, StringComparison.Ordinal)
        && string.Equals(actual.Statut, saved.Statut, StringComparison.Ordinal)
        && string.Equals(actual.ScopeType, saved.ScopeType, StringComparison.Ordinal)
        && actual.IsAssigned == saved.IsAssigned
        && actual.Active == saved.Active
        && actual.CreatedAt == saved.CreatedAt
        && actual.UpdatedAt == saved.UpdatedAt
        && actual.DeletedAt == saved.DeletedAt;

    private bool MatchesAudit(AuditLogEntry audit) =>
        audit.UtcAt == writeTime
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == (action == AffiliationCorrectionAction.Created
            ? AuditAction.Created
            : action == AffiliationCorrectionAction.Modified
                ? AuditAction.Updated
                : AuditAction.Deleted)
        && audit.EntityType == "TeacherCycleAffiliation"
        && audit.EntityId == $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}"
        && audit.CycleCode == request.CycleCode
        && audit.Reason == confirmation.Reason
        && audit.BeforeJson == (action == AffiliationCorrectionAction.Created
            ? null
            : AuditJson(
                (bool)beforeValues![nameof(TeacherCycleAffiliation.IsActive)]!,
                beforeNoteHash,
                request.ExpectedStateHash))
        && audit.AfterJson == (action == AffiliationCorrectionAction.Deleted
            ? null
            : AuditJson(
                request.IsActive,
                afterNoteHash,
                postStateHash!));

    private string AuditJson(bool isActive, string? noteHash, string stateHash)
    {
        return JsonSerializer.Serialize(new
        {
            operation = AffiliationCorrection.Operation,
            schoolYear = request.SchoolYear,
            teacherId = request.TeacherId,
            cycleCode = request.CycleCode,
            source = AffiliationSource.Manual.ToString(),
            isActive,
            noteHash,
            stateHash,
        });
    }

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }

        if (!completed)
        {
            context.AffiliationCorrectionPlans.Remove(this);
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

    private sealed record SavedAffiliationState(
        int Id,
        int TeacherId,
        string SchoolYear,
        string CycleCode,
        AffiliationSource Source,
        bool IsActive,
        string? Reason,
        string? Note);

    private sealed record SavedTeacherState(
        int Id,
        string SchoolYear,
        string FullName,
        string? Ppr,
        string? Subject,
        string? FunctionCode,
        string? Phone,
        string? Email,
        string? FullNameFr,
        string? Cin,
        string? Gender,
        string? Cadre,
        string? Grade,
        int? Echelon,
        string? FunctionTitle,
        string? SpecialtySubject,
        string? BirthDate,
        string? BirthPlace,
        string? HireDate,
        string? MaritalStatus,
        string? Address,
        string? Source,
        bool IsSurplus,
        string? Position,
        string? Statut,
        string? ScopeType,
        bool IsAssigned,
        bool Active,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);
}
