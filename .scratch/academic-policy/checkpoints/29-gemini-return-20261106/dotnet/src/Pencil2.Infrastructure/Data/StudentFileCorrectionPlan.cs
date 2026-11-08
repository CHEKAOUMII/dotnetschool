using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class StudentFileCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<StudentFileCorrectionPlan?> Ambient = new();

    private readonly Pencil2DbContext context;
    private readonly StudentFile file;
    private readonly PropertyValues? beforeValues;
    private readonly bool isNew;
    private readonly StudentFileCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly int initialFilesCount;
    private readonly IReadOnlyList<OtherFileState> otherFilesBaseline;
    private readonly int initialAuditCount;
    private readonly StudentBaseline studentBaseline;

    private DateTime? _auditStamp;
    private AuditLogEntry? _audit;
    private PropertyValues? _auditValues;
    private bool rowValidated;
    private bool auditValidated;
    private bool completed;
    private SavedFileState? savedRow;
    private SavedAuditState? savedAudit;

    private sealed record OtherFileState(int Id, string DocKey, bool IsPresent, DateTime CreatedAt, DateTime UpdatedAt);
    private sealed record StudentBaseline(int Id, string Code, string FullName, string SchoolYear, string CycleCode);
    private sealed record SavedFileState(
        int Id, int StudentId, string DocKey, bool IsPresent, string SchoolYear, string CycleCode,
        DateTime CreatedAt, DateTime UpdatedAt);
    private sealed record SavedAuditState(
        long Id, DateTime UtcAt, long? ActorUserId, AuditAction Action, string EntityType, string EntityId,
        string? CycleCode, string? Reason, string? BeforeJson, string? AfterJson);

    private StudentFileCorrectionPlan(
        Pencil2DbContext context,
        StudentFile file,
        PropertyValues? beforeValues,
        StudentFileCorrectionRequest request,
        ConfirmedCorrection confirmation,
        bool isNew,
        int initialFilesCount,
        IReadOnlyList<OtherFileState> otherFilesBaseline,
        int initialAuditCount,
        StudentBaseline studentBaseline)
    {
        this.context = context;
        this.file = file;
        this.beforeValues = beforeValues?.Clone();
        this.request = request;
        this.confirmation = confirmation;
        this.isNew = isNew;
        this.initialFilesCount = initialFilesCount;
        this.otherFilesBaseline = otherFilesBaseline;
        this.initialAuditCount = initialAuditCount;
        this.studentBaseline = studentBaseline;
    }

    public static StudentFileCorrectionPlan? Current => Ambient.Value;
    internal ConfirmedCorrection Confirmation => confirmation;
    internal StudentFile File => file;

    internal static async Task<StudentFileCorrectionPlan> EnterAsync(
        Pencil2DbContext context,
        StudentFile file,
        PropertyValues? persisted,
        StudentFileCorrectionRequest request,
        ConfirmedCorrection confirmation,
        bool isNew,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(confirmation);

        if (Ambient.Value is not null)
        {
            throw new InvalidOperationException("Another student file correction plan is already active.");
        }

        confirmation.RequireValid();

        if (!confirmation.Matches(StudentFileCorrection.For(request, request.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The student file correction does not match its confirmation.");
        }

        Student? student = await context.Students.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == request.StudentId && s.Code == request.StudentCode
                && s.SchoolYear == request.SchoolYear && s.CycleCode == request.CycleCode, ct)
            .ConfigureAwait(false);

        if (student is null)
        {
            throw new InvalidOperationException("The student record does not match the correction scope.");
        }

        StudentBaseline studentBaseline = new(student.Id, student.Code, student.FullName, student.SchoolYear, student.CycleCode);

        List<StudentFile> existingFiles = await context.StudentFiles.AsNoTracking()
            .Where(f => f.StudentId == request.StudentId && f.SchoolYear == request.SchoolYear && f.CycleCode == request.CycleCode)
            .ToListAsync(ct).ConfigureAwait(false);

        var otherFiles = existingFiles
            .Where(f => f.DocKey != request.DocKey)
            .Select(f => new OtherFileState(f.Id, f.DocKey, f.IsPresent, f.CreatedAt, f.UpdatedAt))
            .ToList();

        int initialAuditCount = 0;
        if (!isNew && persisted is not null)
        {
            int existingId = (int)persisted[nameof(StudentFile.Id)]!;
            initialAuditCount = await context.AuditLog.AsNoTracking()
                .CountAsync(a => a.EntityType == "StudentFile" && a.EntityId == existingId.ToString(CultureInfo.InvariantCulture), ct)
                .ConfigureAwait(false);
        }

        var plan = new StudentFileCorrectionPlan(
            context, file, persisted, request, confirmation, isNew,
            existingFiles.Count, otherFiles, initialAuditCount, studentBaseline);

        Ambient.Value = plan;
        context.StudentFileCorrectionPlans.Add(plan);
        return plan;
    }

    internal void BindAuditStamp(DbContext db, DateTime timestamp)
    {
        if (!ReferenceEquals(db, context))
        {
            throw new InvalidOperationException("The audit context does not match the student file correction.");
        }
        _auditStamp = timestamp;
    }

    internal void BindAuditRow(DbContext db, StudentFile studentFile, AuditLogEntry audit)
    {
        if (!ReferenceEquals(db, context) || !ReferenceEquals(studentFile, file) || _audit is not null)
        {
            throw new InvalidOperationException("The audit does not match the confirmed student file change.");
        }

        confirmation.RequireValid();

        if (audit.EntityType != "StudentFile"
            || audit.ActorUserId != confirmation.ActorId
            || audit.Action != (isNew ? AuditAction.Created : AuditAction.Updated)
            || audit.CycleCode != request.CycleCode
            || audit.UtcAt != _auditStamp
            || audit.Reason != $"تصحيح تاريخي {confirmation.Operation.SchoolYear} ({confirmation.Operation.Name}): {confirmation.Reason}")
        {
            throw new InvalidOperationException("The audit metadata does not match expectations.");
        }

        if (!isNew && beforeValues is not null)
        {
            int expectedId = (int)beforeValues[nameof(StudentFile.Id)]!;
            if (audit.EntityId != expectedId.ToString(CultureInfo.InvariantCulture))
            {
                throw new InvalidOperationException("The audit entity ID does not match the target row ID.");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(audit.EntityId) || !int.TryParse(audit.EntityId, NumberStyles.None, CultureInfo.InvariantCulture, out int genId) || genId <= 0)
            {
                throw new InvalidOperationException("The audit entity ID must be a positive generated row ID.");
            }
        }

        _audit = audit;
        _auditValues = context.Entry(audit).CurrentValues.Clone();
    }

    public static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        StudentFileCorrectionPlan? plan = Ambient.Value;
        return plan is not null
            && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && correction.Matches(StudentFileCorrection.For(plan.request, plan.request.CycleCode))
            && plan.Allows(entry);
    }

    internal bool Allows(EntityEntry entry)
    {
        if (ReferenceEquals(entry.Entity, file))
        {
            if (isNew)
            {
                if (entry.State != EntityState.Added)
                {
                    return false;
                }
                if (file.StudentId != request.StudentId
                    || file.DocKey != request.DocKey
                    || file.IsPresent != request.ProposedIsPresent
                    || file.SchoolYear != request.SchoolYear
                    || file.CycleCode != request.CycleCode
                    || file.DeletedAt is not null)
                {
                    return false;
                }
                rowValidated = true;
                return true;
            }
            else
            {
                if (entry.State != EntityState.Modified || beforeValues is null)
                {
                    return false;
                }

                foreach (var property in beforeValues.Properties)
                {
                    string name = property.Name;
                    if (name is nameof(StudentFile.IsPresent) or nameof(StudentFile.UpdatedAt))
                    {
                        continue;
                    }

                    if (!Equals(entry.OriginalValues[name], beforeValues[name])
                        || !Equals(entry.CurrentValues[name], beforeValues[name]))
                    {
                        return false;
                    }
                }

                if (!Equals(entry.CurrentValues[nameof(StudentFile.IsPresent)], request.ProposedIsPresent)
                    || file.DeletedAt is not null)
                {
                    return false;
                }

                rowValidated = true;
                return true;
            }
        }

        if (_audit is not null && ReferenceEquals(entry.Entity, _audit))
        {
            if (entry.State == EntityState.Added
                && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
                && _audit.Id == 0)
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

        if (pending.Count != 1 || !Allows(pending[0]))
        {
            throw new InvalidOperationException("The student file correction did not prepare every planned effect.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();

        if (!rowValidated || !auditValidated || _audit is null || _auditStamp is null)
        {
            throw new InvalidOperationException("The student file correction requires exactly one file and audit effect.");
        }

        PropertyValues? storedFile = await context.Entry(file).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        PropertyValues? storedAudit = await context.Entry(_audit).GetDatabaseValuesAsync(ct).ConfigureAwait(false);

        if (storedFile is null || storedAudit is null)
        {
            throw new InvalidOperationException("The student file correction evidence was not persisted.");
        }

        int storedId = (int)storedFile[nameof(StudentFile.Id)]!;
        int storedStudentId = (int)storedFile[nameof(StudentFile.StudentId)]!;
        string storedDocKey = (string)storedFile[nameof(StudentFile.DocKey)]!;
        bool storedIsPresent = (bool)storedFile[nameof(StudentFile.IsPresent)]!;
        string storedSchoolYear = (string)storedFile[nameof(StudentFile.SchoolYear)]!;
        string storedCycleCode = (string)storedFile[nameof(StudentFile.CycleCode)]!;
        DateTime storedCreatedAt = (DateTime)storedFile[nameof(StudentFile.CreatedAt)]!;
        DateTime storedUpdatedAt = (DateTime)storedFile[nameof(StudentFile.UpdatedAt)]!;
        DateTime? storedDeletedAt = (DateTime?)storedFile[nameof(StudentFile.DeletedAt)];

        int expectedId = isNew ? storedId : (int)beforeValues![nameof(StudentFile.Id)]!;
        DateTime expectedCreatedAt = isNew ? _auditStamp.Value : (DateTime)beforeValues![nameof(StudentFile.CreatedAt)]!;

        if (storedId <= 0
            || storedId != expectedId
            || storedStudentId != request.StudentId
            || storedDocKey != request.DocKey
            || storedIsPresent != request.ProposedIsPresent
            || storedSchoolYear != request.SchoolYear
            || storedCycleCode != request.CycleCode
            || storedDeletedAt is not null
            || storedCreatedAt != expectedCreatedAt
            || storedUpdatedAt != _auditStamp.Value)
        {
            throw new InvalidOperationException("The persisted student file differs from the confirmed correction.");
        }

        if (!isNew && beforeValues is not null)
        {
            foreach (var property in beforeValues.Properties)
            {
                string name = property.Name;
                if (name is nameof(StudentFile.IsPresent) or nameof(StudentFile.UpdatedAt))
                {
                    continue;
                }

                if (!Equals(storedFile[name], beforeValues[name]))
                {
                    throw new InvalidOperationException("An unpermitted student file property was modified.");
                }
            }
        }

        AuditLogEntry audit = (AuditLogEntry)storedAudit.ToObject();
        if (audit.Id != _audit.Id
            || audit.EntityType != "StudentFile"
            || audit.EntityId != storedId.ToString(CultureInfo.InvariantCulture)
            || audit.Action != (isNew ? AuditAction.Created : AuditAction.Updated)
            || audit.ActorUserId != confirmation.ActorId
            || audit.CycleCode != request.CycleCode
            || audit.UtcAt != _auditStamp.Value
            || audit.Reason != $"تصحيح تاريخي {confirmation.Operation.SchoolYear} ({confirmation.Operation.Name}): {confirmation.Reason}")
        {
            throw new InvalidOperationException("The persisted audit log entry differs from expectations.");
        }

        await VerifyScopeAsync(storedId, ct).ConfigureAwait(false);

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The student file correction left unsaved changes.");
        }

        savedRow = new SavedFileState(
            storedId, storedStudentId, storedDocKey, storedIsPresent, storedSchoolYear, storedCycleCode,
            storedCreatedAt, storedUpdatedAt);

        savedAudit = new SavedAuditState(
            audit.Id, audit.UtcAt, audit.ActorUserId, audit.Action, audit.EntityType, audit.EntityId,
            audit.CycleCode, audit.Reason, audit.BeforeJson, audit.AfterJson);

        completed = true;
        confirmation.RequireValid();
    }

    private async Task VerifyScopeAsync(int targetRowId, CancellationToken ct)
    {
        List<StudentFile> currentFiles = await context.StudentFiles.AsNoTracking()
            .Where(f => f.StudentId == request.StudentId && f.SchoolYear == request.SchoolYear && f.CycleCode == request.CycleCode)
            .ToListAsync(ct).ConfigureAwait(false);

        int expectedCount = isNew ? initialFilesCount + 1 : initialFilesCount;
        if (currentFiles.Count != expectedCount)
        {
            throw new InvalidOperationException("An unpermitted student file was added or deleted.");
        }

        foreach (OtherFileState baseline in otherFilesBaseline)
        {
            StudentFile? current = currentFiles.SingleOrDefault(f => f.Id == baseline.Id);
            if (current is null
                || current.DocKey != baseline.DocKey
                || current.IsPresent != baseline.IsPresent
                || current.CreatedAt != baseline.CreatedAt
                || current.UpdatedAt != baseline.UpdatedAt)
            {
                throw new InvalidOperationException("An unpermitted other student file was modified.");
            }
        }

        int auditCount = await context.AuditLog.AsNoTracking()
            .CountAsync(a => a.EntityType == "StudentFile" && a.EntityId == targetRowId.ToString(CultureInfo.InvariantCulture), ct)
            .ConfigureAwait(false);

        int expectedAuditCount = isNew ? 1 : initialAuditCount + 1;
        if (auditCount != expectedAuditCount)
        {
            throw new InvalidOperationException("Unpermitted extra audit log entries detected.");
        }

        Student? currentStudent = await context.Students.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == studentBaseline.Id, ct).ConfigureAwait(false);

        if (currentStudent is null
            || currentStudent.Code != studentBaseline.Code
            || currentStudent.FullName != studentBaseline.FullName
            || currentStudent.SchoolYear != studentBaseline.SchoolYear
            || currentStudent.CycleCode != studentBaseline.CycleCode)
        {
            throw new InvalidOperationException("An unpermitted change to the student row occurred.");
        }
    }

    internal void RequireFinalCommit()
    {
        confirmation.RequireValid();

        if (!completed || savedRow is null || savedAudit is null)
        {
            throw new InvalidOperationException("The student file correction was not complete at final commit.");
        }

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Unsaved changes present at final commit.");
        }

        StudentFile? actualRow = context.StudentFiles.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefault(r => r.Id == savedRow.Id);

        if (actualRow is null
            || actualRow.Id != savedRow.Id
            || actualRow.StudentId != savedRow.StudentId
            || actualRow.DocKey != savedRow.DocKey
            || actualRow.IsPresent != savedRow.IsPresent
            || actualRow.SchoolYear != savedRow.SchoolYear
            || actualRow.CycleCode != savedRow.CycleCode
            || actualRow.CreatedAt != savedRow.CreatedAt
            || actualRow.UpdatedAt != savedRow.UpdatedAt
            || actualRow.DeletedAt is not null)
        {
            throw new InvalidOperationException("The persisted student file changed before final commit.");
        }

        AuditLogEntry? actualAudit = context.AuditLog.AsNoTracking()
            .SingleOrDefault(a => a.Id == savedAudit.Id);

        if (actualAudit is null
            || actualAudit.Id != savedAudit.Id
            || actualAudit.EntityType != savedAudit.EntityType
            || actualAudit.EntityId != savedAudit.EntityId
            || actualAudit.Action != savedAudit.Action
            || actualAudit.ActorUserId != savedAudit.ActorUserId
            || actualAudit.CycleCode != savedAudit.CycleCode
            || actualAudit.UtcAt != savedAudit.UtcAt
            || actualAudit.Reason != savedAudit.Reason
            || actualAudit.BeforeJson != savedAudit.BeforeJson
            || actualAudit.AfterJson != savedAudit.AfterJson)
        {
            throw new InvalidOperationException("The persisted audit entry changed before final commit.");
        }

        List<StudentFile> currentFiles = context.StudentFiles.AsNoTracking()
            .Where(f => f.StudentId == request.StudentId && f.SchoolYear == request.SchoolYear && f.CycleCode == request.CycleCode)
            .ToList();

        foreach (OtherFileState baseline in otherFilesBaseline)
        {
            StudentFile? current = currentFiles.SingleOrDefault(f => f.Id == baseline.Id);
            if (current is null
                || current.DocKey != baseline.DocKey
                || current.IsPresent != baseline.IsPresent
                || current.CreatedAt != baseline.CreatedAt
                || current.UpdatedAt != baseline.UpdatedAt)
            {
                throw new InvalidOperationException("Other student files changed before final commit.");
            }
        }
    }

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }
    }
}
