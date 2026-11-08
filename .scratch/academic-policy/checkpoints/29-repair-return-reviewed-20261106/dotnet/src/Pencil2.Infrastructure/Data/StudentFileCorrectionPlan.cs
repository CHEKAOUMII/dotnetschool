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
    private readonly int initialAllFilesCount;
    private readonly IReadOnlyList<FileRowBaseline> otherFilesBaseline;
    private readonly IReadOnlyList<PriorAuditBaseline> priorAudits;
    private readonly StudentBaseline studentBaseline;

    private DateTime? _auditStamp;
    private AuditLogEntry? _audit;
    private PropertyValues? _auditValues;
    private string? _expectedBeforeJson;
    private string? _expectedAfterJson;
    private bool rowValidated;
    private bool auditValidated;
    private bool completed;
    private SavedFileState? savedRow;
    private SavedAuditState? savedAudit;

    private sealed record FileRowBaseline(
        int Id,
        int StudentId,
        string DocKey,
        bool IsPresent,
        string SchoolYear,
        string CycleCode,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);

    private sealed record StudentBaseline(
        int Id,
        string Code,
        string FullName,
        string? FamilyName,
        string? NormalizedFullName,
        int? NormalizerVersion,
        DateOnly? BirthDate,
        string BirthPlace,
        string? Gender,
        string? Section,
        string Level,
        string SchoolName,
        string SchoolYear,
        StudentStatus Status,
        string RegistrationType,
        string CycleCode,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);

    private sealed record PriorAuditBaseline(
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

    private sealed record SavedFileState(
        int Id,
        int StudentId,
        string DocKey,
        bool IsPresent,
        string SchoolYear,
        string CycleCode,
        DateTime CreatedAt,
        DateTime UpdatedAt);

    private sealed record SavedAuditState(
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

    private StudentFileCorrectionPlan(
        Pencil2DbContext context,
        StudentFile file,
        PropertyValues? beforeValues,
        StudentFileCorrectionRequest request,
        ConfirmedCorrection confirmation,
        bool isNew,
        int initialAllFilesCount,
        IReadOnlyList<FileRowBaseline> otherFilesBaseline,
        IReadOnlyList<PriorAuditBaseline> priorAudits,
        StudentBaseline studentBaseline)
    {
        this.context = context;
        this.file = file;
        this.beforeValues = beforeValues?.Clone();
        this.request = request;
        this.confirmation = confirmation;
        this.isNew = isNew;
        this.initialAllFilesCount = initialAllFilesCount;
        this.otherFilesBaseline = otherFilesBaseline;
        this.priorAudits = priorAudits;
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

        Student? student = await context.Students.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == request.StudentId && s.Code == request.StudentCode
                && s.SchoolYear == request.SchoolYear && s.CycleCode == request.CycleCode, ct)
            .ConfigureAwait(false);

        if (student is null || student.DeletedAt is not null)
        {
            throw new InvalidOperationException("The student record does not match the correction scope.");
        }

        StudentBaseline studentBaseline = new(
            student.Id,
            student.Code,
            student.FullName,
            student.FamilyName,
            student.NormalizedFullName,
            student.NormalizerVersion,
            student.BirthDate,
            student.BirthPlace,
            student.Gender,
            student.Section,
            student.Level,
            student.SchoolName,
            student.SchoolYear,
            student.Status,
            student.RegistrationType,
            student.CycleCode,
            student.CreatedAt,
            student.UpdatedAt,
            student.DeletedAt);

        List<StudentFile> allExistingFiles = await context.StudentFiles.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.StudentId == request.StudentId && f.SchoolYear == request.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);

        var otherFiles = allExistingFiles
            .Where(f => f.DocKey != request.DocKey || f.DeletedAt is not null)
            .Select(f => new FileRowBaseline(
                f.Id,
                f.StudentId,
                f.DocKey,
                f.IsPresent,
                f.SchoolYear,
                f.CycleCode,
                f.CreatedAt,
                f.UpdatedAt,
                f.DeletedAt))
            .ToList();

        var priorAuditList = new List<PriorAuditBaseline>();
        if (!isNew && persisted is not null)
        {
            int existingId = (int)persisted[nameof(StudentFile.Id)]!;
            string existingEntityId = existingId.ToString(CultureInfo.InvariantCulture);
            List<AuditLogEntry> loadedAudits = await context.AuditLog.AsNoTracking()
                .Where(a => a.EntityType == "StudentFile" && a.EntityId == existingEntityId)
                .OrderBy(a => a.Id)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            priorAuditList.AddRange(loadedAudits.Select(a => new PriorAuditBaseline(
                a.Id,
                a.UtcAt,
                a.ActorUserId,
                a.Action,
                a.EntityType,
                a.EntityId,
                a.CycleCode,
                a.Reason,
                a.BeforeJson,
                a.AfterJson)));
        }

        var plan = new StudentFileCorrectionPlan(
            context,
            file,
            persisted,
            request,
            confirmation,
            isNew,
            allExistingFiles.Count,
            otherFiles,
            priorAuditList,
            studentBaseline);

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
            if (string.IsNullOrWhiteSpace(audit.EntityId)
                || !int.TryParse(audit.EntityId, NumberStyles.None, CultureInfo.InvariantCulture, out int genId)
                || genId <= 0
                || (file.Id > 0 && genId != file.Id))
            {
                throw new InvalidOperationException("The audit entity ID must be a positive generated row ID.");
            }
        }

        // Independently derive expected BeforeJson and AfterJson
        string? expectedBefore;
        string expectedAfter;

        if (isNew)
        {
            expectedBefore = null;
            var afterValues = new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["CreatedAt"] = file.CreatedAt,
                ["CycleCode"] = request.CycleCode,
                ["DeletedAt"] = (DateTime?)null,
                ["DocKey"] = request.DocKey,
                ["Id"] = file.Id,
                ["IsPresent"] = request.ProposedIsPresent,
                ["SchoolYear"] = request.SchoolYear,
                ["StudentId"] = request.StudentId,
                ["UpdatedAt"] = file.UpdatedAt,
            };
            expectedAfter = JsonSerializer.Serialize(afterValues);
        }
        else
        {
            int targetId = (int)beforeValues![nameof(StudentFile.Id)]!;
            bool beforePresent = (bool)beforeValues[nameof(StudentFile.IsPresent)]!;
            DateTime beforeUpdated = (DateTime)beforeValues[nameof(StudentFile.UpdatedAt)]!;

            var beforeDict = new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Id"] = targetId,
                ["IsPresent"] = beforePresent,
                ["UpdatedAt"] = beforeUpdated,
            };
            expectedBefore = JsonSerializer.Serialize(beforeDict);

            var afterDict = new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Id"] = targetId,
                ["IsPresent"] = request.ProposedIsPresent,
                ["UpdatedAt"] = file.UpdatedAt,
            };
            expectedAfter = JsonSerializer.Serialize(afterDict);
        }

        if (audit.BeforeJson != expectedBefore || audit.AfterJson != expectedAfter)
        {
            throw new InvalidOperationException("The audit payload does not match expected automatic snapshot.");
        }

        _expectedBeforeJson = expectedBefore;
        _expectedAfterJson = expectedAfter;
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
                && _audit.Id == 0
                && _audit.EntityType == "StudentFile"
                && _audit.Action == (isNew ? AuditAction.Created : AuditAction.Updated)
                && _audit.ActorUserId == confirmation.ActorId
                && _audit.CycleCode == request.CycleCode
                && _audit.UtcAt == _auditStamp
                && _audit.Reason == $"تصحيح تاريخي {confirmation.Operation.SchoolYear} ({confirmation.Operation.Name}): {confirmation.Reason}"
                && _audit.BeforeJson == _expectedBeforeJson
                && _audit.AfterJson == _expectedAfterJson
                && string.Equals((string?)entry.CurrentValues[nameof(AuditLogEntry.BeforeJson)], _expectedBeforeJson, StringComparison.Ordinal)
                && string.Equals((string?)entry.CurrentValues[nameof(AuditLogEntry.AfterJson)], _expectedAfterJson, StringComparison.Ordinal))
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

        if (storedId <= 0
            || storedId != expectedId
            || storedStudentId != request.StudentId
            || storedDocKey != request.DocKey
            || storedIsPresent != request.ProposedIsPresent
            || storedSchoolYear != request.SchoolYear
            || storedCycleCode != request.CycleCode
            || storedDeletedAt is not null
            || storedCreatedAt == default
            || storedUpdatedAt == default)
        {
            throw new InvalidOperationException("The persisted student file differs from the confirmed correction.");
        }

        if (!isNew && beforeValues is not null)
        {
            DateTime expectedCreatedAt = (DateTime)beforeValues[nameof(StudentFile.CreatedAt)]!;
            if (storedCreatedAt != expectedCreatedAt)
            {
                throw new InvalidOperationException("The student file creation timestamp was modified.");
            }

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
        else
        {
            if (storedCreatedAt > storedUpdatedAt)
            {
                throw new InvalidOperationException("Invalid created and updated timestamp ordering.");
            }
        }

        if (_audit is null || _auditStamp is not { } expectedAuditStamp)
        {
            throw new InvalidOperationException("Audit has not been bound.");
        }

        AuditLogEntry audit = (AuditLogEntry)storedAudit.ToObject();
        if (audit.Id != _audit.Id
            || audit.EntityType != "StudentFile"
            || audit.EntityId != storedId.ToString(CultureInfo.InvariantCulture)
            || audit.Action != (isNew ? AuditAction.Created : AuditAction.Updated)
            || audit.ActorUserId != confirmation.ActorId
            || audit.CycleCode != request.CycleCode
            || audit.UtcAt != expectedAuditStamp
            || audit.Reason != $"تصحيح تاريخي {confirmation.Operation.SchoolYear} ({confirmation.Operation.Name}): {confirmation.Reason}"
            || audit.BeforeJson != _expectedBeforeJson
            || audit.AfterJson != _expectedAfterJson)
        {
            throw new InvalidOperationException("The persisted audit log entry differs from expectations.");
        }

        await VerifyFullScopeAsync(storedId, ct).ConfigureAwait(false);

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

    private async Task VerifyFullScopeAsync(int targetRowId, CancellationToken ct)
    {
        // 1. Full student mapped scalars verification
        Student? currentStudent = await context.Students.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == studentBaseline.Id, ct).ConfigureAwait(false);

        if (currentStudent is null
            || currentStudent.Code != studentBaseline.Code
            || currentStudent.FullName != studentBaseline.FullName
            || currentStudent.FamilyName != studentBaseline.FamilyName
            || currentStudent.NormalizedFullName != studentBaseline.NormalizedFullName
            || currentStudent.NormalizerVersion != studentBaseline.NormalizerVersion
            || currentStudent.BirthDate != studentBaseline.BirthDate
            || currentStudent.BirthPlace != studentBaseline.BirthPlace
            || currentStudent.Gender != studentBaseline.Gender
            || currentStudent.Section != studentBaseline.Section
            || currentStudent.Level != studentBaseline.Level
            || currentStudent.SchoolName != studentBaseline.SchoolName
            || currentStudent.SchoolYear != studentBaseline.SchoolYear
            || currentStudent.Status != studentBaseline.Status
            || currentStudent.RegistrationType != studentBaseline.RegistrationType
            || currentStudent.CycleCode != studentBaseline.CycleCode
            || currentStudent.CreatedAt != studentBaseline.CreatedAt
            || currentStudent.UpdatedAt != studentBaseline.UpdatedAt
            || currentStudent.DeletedAt != studentBaseline.DeletedAt)
        {
            throw new InvalidOperationException("An unpermitted change to the student row occurred.");
        }

        // 2. All sibling student file rows including deleted verification
        List<StudentFile> currentFiles = await context.StudentFiles.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.StudentId == request.StudentId && f.SchoolYear == request.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);

        int expectedFilesCount = isNew ? initialAllFilesCount + 1 : initialAllFilesCount;
        if (currentFiles.Count != expectedFilesCount)
        {
            throw new InvalidOperationException("An unpermitted student file was added or deleted.");
        }

        StudentFile? targetRow = currentFiles.SingleOrDefault(f => f.Id == targetRowId);
        if (targetRow is null
            || targetRow.DocKey != request.DocKey
            || targetRow.IsPresent != request.ProposedIsPresent
            || targetRow.SchoolYear != request.SchoolYear
            || targetRow.CycleCode != request.CycleCode
            || targetRow.DeletedAt is not null)
        {
            throw new InvalidOperationException("The target student file differs from expectations.");
        }

        foreach (FileRowBaseline baseline in otherFilesBaseline)
        {
            StudentFile? current = currentFiles.SingleOrDefault(f => f.Id == baseline.Id);
            if (current is null
                || current.StudentId != baseline.StudentId
                || current.DocKey != baseline.DocKey
                || current.IsPresent != baseline.IsPresent
                || current.SchoolYear != baseline.SchoolYear
                || current.CycleCode != baseline.CycleCode
                || current.CreatedAt != baseline.CreatedAt
                || current.UpdatedAt != baseline.UpdatedAt
                || current.DeletedAt != baseline.DeletedAt)
            {
                throw new InvalidOperationException("An unpermitted other student file was modified.");
            }
        }

        // 3. Exact audit cardinality, prior identity, and content preservation
        List<AuditLogEntry> currentAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "StudentFile" && a.EntityId == targetRowId.ToString(CultureInfo.InvariantCulture))
            .OrderBy(a => a.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        int expectedAuditCount = isNew ? 1 : priorAudits.Count + 1;
        if (currentAudits.Count != expectedAuditCount)
        {
            throw new InvalidOperationException("Unpermitted extra or missing audit log entries detected.");
        }

        foreach (PriorAuditBaseline prior in priorAudits)
        {
            AuditLogEntry? existingAudit = currentAudits.SingleOrDefault(a => a.Id == prior.Id);
            if (existingAudit is null
                || existingAudit.UtcAt != prior.UtcAt
                || existingAudit.ActorUserId != prior.ActorUserId
                || existingAudit.Action != prior.Action
                || existingAudit.EntityType != prior.EntityType
                || existingAudit.EntityId != prior.EntityId
                || existingAudit.CycleCode != prior.CycleCode
                || existingAudit.Reason != prior.Reason
                || existingAudit.BeforeJson != prior.BeforeJson
                || existingAudit.AfterJson != prior.AfterJson)
            {
                throw new InvalidOperationException("A prior audit log entry was tampered with or replaced.");
            }
        }

        AuditLogEntry currentCorrectionAudit = isNew
            ? currentAudits.Single()
            : currentAudits.Single(a => !priorAudits.Any(p => p.Id == a.Id));

        if (_auditStamp is not { } expectedStamp
            || currentCorrectionAudit.Action != (isNew ? AuditAction.Created : AuditAction.Updated)
            || currentCorrectionAudit.ActorUserId != confirmation.ActorId
            || currentCorrectionAudit.CycleCode != request.CycleCode
            || currentCorrectionAudit.UtcAt != expectedStamp
            || currentCorrectionAudit.Reason != $"تصحيح تاريخي {confirmation.Operation.SchoolYear} ({confirmation.Operation.Name}): {confirmation.Reason}"
            || currentCorrectionAudit.BeforeJson != _expectedBeforeJson
            || currentCorrectionAudit.AfterJson != _expectedAfterJson)
        {
            throw new InvalidOperationException("The correction audit log entry in scope differs from expectations.");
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

        // Full scope verification at final commit
        VerifyFullScopeAsync(savedRow.Id, CancellationToken.None).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }

        if (!completed)
        {
            context.StudentFileCorrectionPlans.Remove(this);
        }
    }
}
