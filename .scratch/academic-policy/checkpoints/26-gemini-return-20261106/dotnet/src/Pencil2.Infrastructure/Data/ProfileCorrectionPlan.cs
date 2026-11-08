using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Profile;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class ProfileCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<ProfileCorrectionPlan?> Ambient = new();
    private readonly Pencil2DbContext context;
    private readonly StudentProfileData profileData;
    private readonly PropertyValues? beforeValues;
    private readonly bool isNew;
    private readonly ProfileCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly DateTime writeTime;
    private readonly string? oldSanitizedJsonHash;
    private readonly string proposedSanitizedJsonHash;
    private readonly string postStateHash;
    private bool rowValidated;
    private bool auditValidated;
    private bool completed;
    private SavedRowState? savedRow;
    private SavedAuditState? savedAudit;

    private ProfileCorrectionPlan(
        Pencil2DbContext context,
        StudentProfileData profileData,
        PropertyValues? persisted,
        ProfileCorrectionRequest request,
        ConfirmedCorrection confirmation,
        bool isNew)
    {
        this.context = context;
        this.profileData = profileData;
        this.beforeValues = persisted?.Clone();
        this.isNew = isNew;
        this.request = request;
        this.confirmation = confirmation;
        writeTime = context.UtcNow;

        DateTime? beforeUpdatedAt = null;
        if (!isNew && persisted is not null)
        {
            beforeUpdatedAt = (DateTime?)persisted[nameof(StudentProfileData.UpdatedAt)];
            string oldJson = (string)persisted[nameof(StudentProfileData.DataJson)]!;
            ProfileTabSanitizer.Sanitize(request.TabKey, oldJson, out string sanitizedOld);
            oldSanitizedJsonHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sanitizedOld)));
        }

        proposedSanitizedJsonHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(request.ProposedDataJson)));

        // Precompute expected post-state fingerprint with proposed content and writeTime
        var postEntity = new StudentProfileData
        {
            Id = profileData.Id,
            StudentId = request.StudentId,
            StudentCode = request.StudentCode,
            SchoolYear = request.SchoolYear,
            CycleCode = request.CycleCode,
            TabKey = request.TabKey,
            DataJson = request.ProposedDataJson,
            UpdatedBy = confirmation.ActorId.ToString(CultureInfo.InvariantCulture),
            CreatedAt = isNew ? writeTime : (DateTime)beforeValues![nameof(StudentProfileData.CreatedAt)]!,
            UpdatedAt = writeTime,
            DeletedAt = null,
        };
        postStateHash = ProfileCorrection.Fingerprint(postEntity);

        Audit = new AuditLogEntry
        {
            UtcAt = writeTime,
            ActorUserId = confirmation.ActorId,
            Action = isNew ? AuditAction.Created : AuditAction.Updated,
            EntityType = "StudentProfileData",
            EntityId = $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}",
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = AuditJson(isNew ? null : beforeUpdatedAt, request.ExpectedStateHash, isNew ? null : oldSanitizedJsonHash),
            AfterJson = AuditJson(writeTime, postStateHash, proposedSanitizedJsonHash),
        };
    }

    internal AuditLogEntry Audit { get; }
    internal DateTime WriteTime => writeTime;

    internal static ProfileCorrectionPlan Enter(
        Pencil2DbContext context,
        StudentProfileData profileData,
        PropertyValues? persisted,
        ProfileCorrectionRequest request,
        ConfirmedCorrection confirmation,
        bool isNew)
    {
        if (Ambient.Value is not null
            || !confirmation.Matches(ProfileCorrection.For(request, request.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The profile correction does not match its confirmation.");
        }

        var plan = new ProfileCorrectionPlan(context, profileData, persisted, request, confirmation, isNew);
        Ambient.Value = plan;
        context.ProfileCorrectionPlans.Add(plan);
        return plan;
    }

    public static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        ProfileCorrectionPlan? plan = Ambient.Value;
        return plan is not null
            && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && correction.Matches(ProfileCorrection.For(plan.request, plan.request.CycleCode))
            && plan.Allows(entry);
    }

    internal void RegisterAdded(StudentProfileData row)
    {
        if (!ReferenceEquals(row, profileData) || !isNew)
        {
            throw new InvalidOperationException("Unexpected row added to profile correction plan.");
        }
    }

    internal void RegisterModified(StudentProfileData row)
    {
        if (!ReferenceEquals(row, profileData) || isNew)
        {
            throw new InvalidOperationException("Unexpected row modified in profile correction plan.");
        }
    }

    internal void RegisterAudit()
    {
    }

    internal bool Allows(EntityEntry entry)
    {
        if (ReferenceEquals(entry.Entity, profileData))
        {
            if (isNew)
            {
                if (entry.State != EntityState.Added)
                {
                    return false;
                }
                if (profileData.StudentId != request.StudentId
                    || profileData.StudentCode != request.StudentCode
                    || profileData.SchoolYear != request.SchoolYear
                    || profileData.CycleCode != request.CycleCode
                    || profileData.TabKey != request.TabKey
                    || profileData.DataJson != request.ProposedDataJson
                    || profileData.DeletedAt is not null)
                {
                    return false;
                }
                rowValidated = true;
                return true;
            }

            if (entry.State != EntityState.Modified || beforeValues is null)
            {
                return false;
            }

            foreach (var property in beforeValues.Properties)
            {
                string name = property.Name;
                if (name is nameof(StudentProfileData.DataJson)
                    or nameof(StudentProfileData.UpdatedBy)
                    or nameof(StudentProfileData.UpdatedAt))
                {
                    continue;
                }

                if (!Equals(entry.OriginalValues[name], beforeValues[name])
                    || !Equals(entry.CurrentValues[name], beforeValues[name]))
                {
                    return false;
                }
            }

            if (!Equals(entry.CurrentValues[nameof(StudentProfileData.DataJson)], request.ProposedDataJson))
            {
                return false;
            }

            if (profileData.DeletedAt is not null)
            {
                return false;
            }

            rowValidated = true;
            return true;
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
            throw new InvalidOperationException("The profile correction did not prepare every planned effect.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();
        if (!rowValidated || !auditValidated)
        {
            throw new InvalidOperationException("The profile correction requires exactly one profile tab and audit effect.");
        }

        PropertyValues? storedProfile = await context.Entry(profileData).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        PropertyValues? storedAudit = await context.Entry(Audit).GetDatabaseValuesAsync(ct).ConfigureAwait(false);

        if (storedProfile is null || storedAudit?.ToObject() is not AuditLogEntry audit
            || audit.Id != Audit.Id || !MatchesAudit(audit))
        {
            throw new InvalidOperationException("The profile correction evidence was not persisted exactly.");
        }

        int storedId = (int)storedProfile[nameof(StudentProfileData.Id)]!;
        int storedStudentId = (int)storedProfile[nameof(StudentProfileData.StudentId)]!;
        string storedStudentCode = (string)storedProfile[nameof(StudentProfileData.StudentCode)]!;
        string storedSchoolYear = (string)storedProfile[nameof(StudentProfileData.SchoolYear)]!;
        string storedCycleCode = (string)storedProfile[nameof(StudentProfileData.CycleCode)]!;
        string storedTabKey = (string)storedProfile[nameof(StudentProfileData.TabKey)]!;
        string storedDataJson = (string)storedProfile[nameof(StudentProfileData.DataJson)]!;
        string? storedUpdatedBy = (string?)storedProfile[nameof(StudentProfileData.UpdatedBy)];
        DateTime storedCreatedAt = (DateTime)storedProfile[nameof(StudentProfileData.CreatedAt)]!;
        DateTime storedUpdatedAt = (DateTime)storedProfile[nameof(StudentProfileData.UpdatedAt)]!;
        DateTime? storedDeletedAt = (DateTime?)storedProfile[nameof(StudentProfileData.DeletedAt)];

        if (storedStudentId != request.StudentId
            || storedStudentCode != request.StudentCode
            || storedSchoolYear != request.SchoolYear
            || storedCycleCode != request.CycleCode
            || storedTabKey != request.TabKey
            || storedDataJson != request.ProposedDataJson
            || storedDeletedAt is not null
            || storedUpdatedAt < writeTime
            || storedUpdatedAt > context.UtcNow)
        {
            throw new InvalidOperationException("The persisted profile tab differs from the confirmed correction.");
        }

        if (!isNew && beforeValues is not null)
        {
            foreach (var property in beforeValues.Properties)
            {
                string name = property.Name;
                if (name is nameof(StudentProfileData.DataJson)
                    or nameof(StudentProfileData.UpdatedBy)
                    or nameof(StudentProfileData.UpdatedAt))
                {
                    continue;
                }

                if (!Equals(storedProfile[name], beforeValues[name]))
                {
                    throw new InvalidOperationException("An unpermitted profile property was modified.");
                }
            }
        }

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The profile correction left unsaved changes.");
        }

        savedRow = new SavedRowState(
            storedId,
            storedStudentId,
            storedStudentCode,
            storedSchoolYear,
            storedCycleCode,
            storedTabKey,
            storedDataJson,
            storedUpdatedBy,
            storedCreatedAt,
            storedUpdatedAt,
            storedDeletedAt);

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
        if (!completed || savedRow is null || savedAudit is null)
        {
            throw new InvalidOperationException("The profile correction was not complete at final commit.");
        }

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Unsaved changes present at final commit.");
        }

        StudentProfileData? actualRow = context.StudentProfileData.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefault(r => r.Id == savedRow.Id);
        if (actualRow is null || !MatchesSavedRow(actualRow, savedRow))
        {
            throw new InvalidOperationException("The persisted profile tab changed before final commit.");
        }

        AuditLogEntry? actualAudit = context.AuditLog.AsNoTracking()
            .SingleOrDefault(a => a.Id == savedAudit.Id);
        if (actualAudit is null || !MatchesSavedAudit(actualAudit, savedAudit))
        {
            throw new InvalidOperationException("The persisted profile audit changed before final commit.");
        }

        confirmation.RequireValid();
    }

    private static bool MatchesSavedRow(StudentProfileData actual, SavedRowState saved) =>
        actual.Id == saved.Id
        && actual.StudentId == saved.StudentId
        && actual.StudentCode == saved.StudentCode
        && actual.SchoolYear == saved.SchoolYear
        && actual.CycleCode == saved.CycleCode
        && actual.TabKey == saved.TabKey
        && actual.DataJson == saved.DataJson
        && actual.UpdatedBy == saved.UpdatedBy
        && actual.CreatedAt == saved.CreatedAt
        && actual.UpdatedAt == saved.UpdatedAt
        && actual.DeletedAt == saved.DeletedAt;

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
        && audit.Action == (isNew ? AuditAction.Created : AuditAction.Updated)
        && audit.EntityType == "StudentProfileData"
        && audit.EntityId == $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}"
        && audit.CycleCode == request.CycleCode
        && audit.Reason == confirmation.Reason
        && audit.BeforeJson == AuditJson(isNew ? null : (DateTime?)beforeValues?[nameof(StudentProfileData.UpdatedAt)], request.ExpectedStateHash, isNew ? null : oldSanitizedJsonHash)
        && audit.AfterJson == AuditJson(writeTime, postStateHash, proposedSanitizedJsonHash);

    private string AuditJson(DateTime? updatedAt, string stateHash, string? sanitizedJsonHash) =>
        JsonSerializer.Serialize(new
        {
            operation = ProfileCorrection.Operation,
            schoolYear = request.SchoolYear,
            cycleCode = request.CycleCode,
            studentCode = request.StudentCode,
            tabKey = request.TabKey,
            updatedAt,
            stateHash,
            sanitizedJsonHash,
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
        int StudentId,
        string StudentCode,
        string SchoolYear,
        string CycleCode,
        string TabKey,
        string DataJson,
        string? UpdatedBy,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);

    private sealed record SavedAuditState(
        int Id,
        DateTime UtcAt,
        long ActorUserId,
        AuditAction Action,
        string EntityType,
        string EntityId,
        string? CycleCode,
        string? Reason,
        string? BeforeJson,
        string? AfterJson);
}
