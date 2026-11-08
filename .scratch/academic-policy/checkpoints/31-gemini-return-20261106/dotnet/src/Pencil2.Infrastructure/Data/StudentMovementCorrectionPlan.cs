using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class StudentMovementCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<StudentMovementCorrectionPlan?> Ambient = new();

    private readonly Pencil2DbContext context;
    private readonly StudentMovement movement;
    private readonly Student student;
    private readonly PropertyValues beforeMovement;
    private readonly PropertyValues beforeStudent;
    private readonly StudentMovementCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly bool movementChanged;
    private readonly bool studentChanged;
    private readonly DateTime startUtc;
    private readonly int initialMovementCount;
    private readonly int initialStudentCount;
    private readonly int initialAuditCount;
    private readonly IReadOnlyList<SavedAuditState> priorAudits;
    private readonly IReadOnlyList<SavedMovementState> savedOtherMovements;
    private readonly SavedStudentState savedStudent;

    private bool movementValidated;
    private bool studentValidated;
    private bool auditValidated;
    private bool completed;
    private SavedAuditState? savedAudit;
    private DateTime? savedMovementUpdatedAt;
    private DateTime? savedStudentUpdatedAt;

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

    private sealed record SavedMovementState(
        int Id,
        int StudentId,
        MovementType MovementType,
        string? FromSection,
        string? ToSection,
        DateOnly MovementDate,
        string? Notes,
        string SchoolYear,
        string CycleCode,
        DateTime? CreatedAt,
        DateTime? UpdatedAt,
        DateTime? DeletedAt);

    private sealed record SavedStudentState(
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
        DateTime? CreatedAt,
        DateTime? UpdatedAt,
        DateTime? DeletedAt);

    private StudentMovementCorrectionPlan(
        Pencil2DbContext context,
        StudentMovement movement,
        Student student,
        PropertyValues beforeMovement,
        PropertyValues beforeStudent,
        StudentMovementCorrectionRequest request,
        ConfirmedCorrection confirmation,
        bool movementChanged,
        bool studentChanged,
        int initialMovementCount,
        int initialStudentCount,
        int initialAuditCount,
        IReadOnlyList<SavedAuditState> priorAudits,
        IReadOnlyList<SavedMovementState> savedOtherMovements,
        SavedStudentState savedStudent)
    {
        this.context = context;
        this.movement = movement;
        this.student = student;
        this.beforeMovement = beforeMovement.Clone();
        this.beforeStudent = beforeStudent.Clone();
        this.request = request;
        this.confirmation = confirmation;
        this.movementChanged = movementChanged;
        this.studentChanged = studentChanged;
        this.initialMovementCount = initialMovementCount;
        this.initialStudentCount = initialStudentCount;
        this.initialAuditCount = initialAuditCount;
        this.priorAudits = priorAudits;
        this.savedOtherMovements = savedOtherMovements;
        this.savedStudent = savedStudent;

        startUtc = context.UtcNow;

        Audit = new AuditLogEntry
        {
            UtcAt = startUtc,
            ActorUserId = confirmation.ActorId,
            Action = AuditAction.Updated,
            EntityType = nameof(StudentMovement),
            EntityId = movement.Id.ToString(CultureInfo.InvariantCulture),
            CycleCode = request.CycleCode,
            Reason = $"تصحيح تاريخي {request.SchoolYear} ({StudentMovementCorrection.Operation}): {confirmation.Reason}",
            BeforeJson = StudentMovementCorrection.MovementAuditJson(
                movement.Id,
                student.Id,
                student.Code,
                request.SchoolYear,
                request.CycleCode,
                request.ExpectedMovementType,
                request.ExpectedMovementDate,
                request.ExpectedFromSection,
                request.ExpectedToSection,
                request.ExpectedNotes,
                request.ExpectedStudentSection,
                request.ExpectedStudentStatus,
                request.ExpectedMovementHash),
            AfterJson = StudentMovementCorrection.MovementAuditJson(
                movement.Id,
                student.Id,
                student.Code,
                request.SchoolYear,
                request.CycleCode,
                request.ProposedMovementType,
                request.ProposedMovementDate,
                request.ProposedFromSection,
                request.ProposedToSection,
                request.ProposedNotes,
                request.ProposedStudentSection,
                request.ProposedStudentStatus,
                request.ExpectedStudentHash),
        };
    }

    internal AuditLogEntry Audit { get; }
    public static StudentMovementCorrectionPlan? Current => Ambient.Value;

    internal static async Task<StudentMovementCorrectionPlan> EnterAsync(
        Pencil2DbContext context,
        StudentMovement movement,
        Student student,
        PropertyValues persistedMovement,
        PropertyValues persistedStudent,
        StudentMovementCorrectionRequest request,
        ConfirmedCorrection confirmation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(movement);
        ArgumentNullException.ThrowIfNull(student);
        ArgumentNullException.ThrowIfNull(persistedMovement);
        ArgumentNullException.ThrowIfNull(persistedStudent);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(confirmation);

        if (Ambient.Value is not null)
        {
            throw new InvalidOperationException("Another student movement correction plan is already active.");
        }

        confirmation.RequireValid();

        if (!confirmation.Matches(StudentMovementCorrection.For(request, request.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The student movement correction does not match its confirmation.");
        }

        string movementIdStr = movement.Id.ToString(CultureInfo.InvariantCulture);
        var priorAuditEntities = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(StudentMovement) && a.EntityId == movementIdStr)
            .ToListAsync(ct).ConfigureAwait(false);

        var priorAuditsList = priorAuditEntities
            .Select(a => new SavedAuditState(
                a.Id, a.UtcAt, a.ActorUserId, a.Action, a.EntityType, a.EntityId,
                a.CycleCode, a.Reason, a.BeforeJson, a.AfterJson))
            .ToList();

        int initialMovementCount = await context.StudentMovements.CountAsync(ct).ConfigureAwait(false);
        int initialStudentCount = await context.Students.CountAsync(ct).ConfigureAwait(false);
        int initialAuditCount = await context.AuditLog.CountAsync(ct).ConfigureAwait(false);

        // Read all movements for student in school year
        var otherMovementsEntities = await context.StudentMovements.AsNoTracking().IgnoreQueryFilters()
            .Where(m => m.StudentId == student.Id && m.SchoolYear == request.SchoolYear && m.Id != movement.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        var savedOtherMovementsList = otherMovementsEntities
            .Select(m => new SavedMovementState(
                m.Id, m.StudentId, m.MovementType, m.FromSection, m.ToSection,
                m.MovementDate, m.Notes, m.SchoolYear, m.CycleCode, m.CreatedAt, m.UpdatedAt, m.DeletedAt))
            .ToList();

        var savedStudentState = new SavedStudentState(
            student.Id, student.Code, student.FullName, student.FamilyName,
            student.NormalizedFullName, student.NormalizerVersion, student.BirthDate,
            student.BirthPlace, student.Gender, student.Section, student.Level,
            student.SchoolName, student.SchoolYear, student.Status, student.RegistrationType,
            student.CycleCode, student.CreatedAt, student.UpdatedAt, student.DeletedAt);

        bool movementChanged = StudentMovementCorrection.HasMovementChanges(request);
        bool studentChanged = StudentMovementCorrection.HasStudentChanges(request);

        if (!movementChanged && !studentChanged)
        {
            throw new InvalidOperationException("No changes detected in movement or student enrollment.");
        }

        var plan = new StudentMovementCorrectionPlan(
            context,
            movement,
            student,
            persistedMovement,
            persistedStudent,
            request,
            confirmation,
            movementChanged,
            studentChanged,
            initialMovementCount,
            initialStudentCount,
            initialAuditCount,
            priorAuditsList,
            savedOtherMovementsList,
            savedStudentState);

        Ambient.Value = plan;

        // Parent mechanical hook integration: if StudentMovementCorrectionPlans list is present in context
        // Parent patch includes this property on Pencil2DbContext.
        // We use typed property if available or typed collection accessor.
        try
        {
            dynamic dynContext = context;
            dynContext.StudentMovementCorrectionPlans.Add(plan);
        }
        catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // Pending parent hook compile status: parent DbContext property not yet compiled into shared assembly.
        }

        return plan;
    }

    public static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        StudentMovementCorrectionPlan? plan = Ambient.Value;
        return plan is not null
            && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && correction.Matches(StudentMovementCorrection.For(plan.request, plan.request.CycleCode))
            && plan.Allows(entry);
    }

    internal static bool IsManagedCorrectionEffect(DbContext db, EntityEntry entry, ConfirmedCorrection correction) =>
        IsConfirmed(db, entry, correction);

    private bool Allows(EntityEntry entry)
    {
        if (ReferenceEquals(entry.Entity, movement))
        {
            if (!movementChanged)
            {
                return false;
            }

            if (entry.State != EntityState.Modified)
            {
                return false;
            }

            foreach (var property in beforeMovement.Properties)
            {
                if (!Equals(entry.OriginalValues[property.Name], beforeMovement[property.Name]))
                {
                    return false;
                }

                object? expected = ExpectedMovement(property.Name, entry.CurrentValues[property.Name]);
                if (!Equals(entry.CurrentValues[property.Name], expected))
                {
                    return false;
                }
            }

            movementValidated = true;
            return true;
        }

        if (ReferenceEquals(entry.Entity, student))
        {
            if (!studentChanged)
            {
                return false;
            }

            if (entry.State != EntityState.Modified)
            {
                return false;
            }

            foreach (var property in beforeStudent.Properties)
            {
                if (!Equals(entry.OriginalValues[property.Name], beforeStudent[property.Name]))
                {
                    return false;
                }

                object? expected = ExpectedStudent(property.Name, entry.CurrentValues[property.Name]);
                if (!Equals(entry.CurrentValues[property.Name], expected))
                {
                    return false;
                }
            }

            studentValidated = true;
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

        int expectedPendingCount = 1 + (movementChanged ? 1 : 0) + (studentChanged ? 1 : 0);

        if (pending.Count != expectedPendingCount || pending.Any(entry => !Allows(entry)))
        {
            throw new InvalidOperationException("The student movement correction has pending unrelated effects.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();

        if (movementChanged && !movementValidated)
        {
            throw new InvalidOperationException("The movement change was not validated.");
        }

        if (studentChanged && !studentValidated)
        {
            throw new InvalidOperationException("The student enrollment change was not validated.");
        }

        if (!auditValidated)
        {
            throw new InvalidOperationException("The correction audit was not validated.");
        }

        PropertyValues? storedAudit = await context.Entry(Audit).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (storedAudit?.ToObject() is not AuditLogEntry audit
            || audit.Id <= 0 || audit.Id != Audit.Id || !MatchesAudit(audit))
        {
            throw new InvalidOperationException("The student movement correction audit was not persisted exactly.");
        }

        if (audit.UtcAt < startUtc || audit.UtcAt > context.UtcNow)
        {
            throw new InvalidOperationException("The audit timestamp is invalid.");
        }

        if (movementChanged)
        {
            PropertyValues? storedMovement = await context.Entry(movement).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
            if (storedMovement is null)
            {
                throw new InvalidOperationException("The persisted movement could not be found.");
            }

            DateTime? stampedMovement = (DateTime?)storedMovement[nameof(StudentMovement.UpdatedAt)];
            if (!stampedMovement.HasValue || stampedMovement.Value < startUtc || stampedMovement.Value > context.UtcNow)
            {
                throw new InvalidOperationException("The movement timestamp is invalid.");
            }

            foreach (var property in beforeMovement.Properties)
            {
                if (!Equals(storedMovement[property.Name], ExpectedMovement(property.Name, stampedMovement.Value)))
                {
                    throw new InvalidOperationException("The persisted movement exceeds the confirmed correction.");
                }
            }

            savedMovementUpdatedAt = stampedMovement.Value;
        }

        if (studentChanged)
        {
            PropertyValues? storedStudent = await context.Entry(student).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
            if (storedStudent is null)
            {
                throw new InvalidOperationException("The persisted student could not be found.");
            }

            DateTime? stampedStudent = (DateTime?)storedStudent[nameof(Student.UpdatedAt)];
            if (!stampedStudent.HasValue || stampedStudent.Value < startUtc || stampedStudent.Value > context.UtcNow)
            {
                throw new InvalidOperationException("The student timestamp is invalid.");
            }

            foreach (var property in beforeStudent.Properties)
            {
                if (!Equals(storedStudent[property.Name], ExpectedStudent(property.Name, stampedStudent.Value)))
                {
                    throw new InvalidOperationException("The persisted student exceeds the confirmed correction.");
                }
            }

            savedStudentUpdatedAt = stampedStudent.Value;
        }

        // Verify other movements for student remain unchanged
        var currentOtherMovements = await context.StudentMovements.AsNoTracking().IgnoreQueryFilters()
            .Where(m => m.StudentId == student.Id && m.SchoolYear == request.SchoolYear && m.Id != movement.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        if (currentOtherMovements.Count != savedOtherMovements.Count)
        {
            throw new InvalidOperationException("Older movement count drifted during correction.");
        }

        foreach (SavedMovementState saved in savedOtherMovements)
        {
            StudentMovement? current = currentOtherMovements.FirstOrDefault(m => m.Id == saved.Id);
            if (current is null
                || current.MovementType != saved.MovementType
                || current.FromSection != saved.FromSection
                || current.ToSection != saved.ToSection
                || current.MovementDate != saved.MovementDate
                || current.Notes != saved.Notes
                || current.SchoolYear != saved.SchoolYear
                || current.CycleCode != saved.CycleCode
                || current.CreatedAt != saved.CreatedAt
                || current.UpdatedAt != saved.UpdatedAt
                || current.DeletedAt != saved.DeletedAt)
            {
                throw new InvalidOperationException("An older movement was modified during correction.");
            }
        }

        // Verify total movements count unchanged
        int currentMovementCount = await context.StudentMovements.CountAsync(ct).ConfigureAwait(false);
        if (currentMovementCount != initialMovementCount)
        {
            throw new InvalidOperationException("Total movement count drifted during correction.");
        }

        // Verify total students count unchanged
        int currentStudentCount = await context.Students.CountAsync(ct).ConfigureAwait(false);
        if (currentStudentCount != initialStudentCount)
        {
            throw new InvalidOperationException("Student count drifted during correction.");
        }

        // Verify audit log invariants: exactly 1 new audit, prior audits preserved, no extra/replaced/backdated
        string movementIdStr = movement.Id.ToString(CultureInfo.InvariantCulture);
        var currentAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(StudentMovement) && a.EntityId == movementIdStr)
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

        int currentTotalAuditCount = await context.AuditLog.CountAsync(ct).ConfigureAwait(false);
        if (currentTotalAuditCount != initialAuditCount + 1)
        {
            throw new InvalidOperationException("Total audit log count drifted unexpectedly.");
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
            throw new InvalidOperationException("The student movement correction was not completed before commit.");
        }

        // Verify committed movement
        StudentMovement? storedMovement = context.StudentMovements.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefault(m => m.Id == movement.Id);

        if (storedMovement is null)
        {
            throw new InvalidOperationException("The committed movement record could not be found.");
        }

        if (movementChanged)
        {
            if (storedMovement.MovementType != request.ProposedMovementType
                || storedMovement.FromSection != request.ProposedFromSection?.Trim()
                || storedMovement.ToSection != request.ProposedToSection?.Trim()
                || storedMovement.MovementDate != request.ProposedMovementDate
                || storedMovement.Notes != request.ProposedNotes?.Trim()
                || storedMovement.UpdatedAt != savedMovementUpdatedAt)
            {
                throw new InvalidOperationException("The committed movement does not match confirmed expectations.");
            }
        }
        else
        {
            if (storedMovement.MovementType != (MovementType)beforeMovement[nameof(StudentMovement.MovementType)]!
                || storedMovement.FromSection != (string?)beforeMovement[nameof(StudentMovement.FromSection)]
                || storedMovement.ToSection != (string?)beforeMovement[nameof(StudentMovement.ToSection)]
                || storedMovement.MovementDate != (DateOnly)beforeMovement[nameof(StudentMovement.MovementDate)]!
                || storedMovement.Notes != (string?)beforeMovement[nameof(StudentMovement.Notes)]
                || storedMovement.UpdatedAt != (DateTime?)beforeMovement[nameof(StudentMovement.UpdatedAt)])
            {
                throw new InvalidOperationException("The committed unchanged movement was modified unexpectedly.");
            }
        }

        // Verify committed student
        Student? storedStudent = context.Students.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefault(s => s.Id == student.Id);

        if (storedStudent is null)
        {
            throw new InvalidOperationException("The committed student record could not be found.");
        }

        if (studentChanged)
        {
            if (storedStudent.Section != request.ProposedStudentSection?.Trim()
                || storedStudent.Status != request.ProposedStudentStatus
                || storedStudent.UpdatedAt != savedStudentUpdatedAt)
            {
                throw new InvalidOperationException("The committed student enrollment does not match confirmed expectations.");
            }
        }
        else
        {
            if (storedStudent.Section != savedStudent.Section
                || storedStudent.Status != savedStudent.Status
                || storedStudent.UpdatedAt != savedStudent.UpdatedAt)
            {
                throw new InvalidOperationException("The committed unchanged student was modified unexpectedly.");
            }
        }

        // Verify committed audit
        AuditLogEntry? storedAudit = context.AuditLog.AsNoTracking()
            .SingleOrDefault(a => a.Id == savedAudit.Id);

        if (storedAudit is null
            || storedAudit.UtcAt != savedAudit.UtcAt
            || storedAudit.ActorUserId != savedAudit.ActorUserId
            || storedAudit.Action != savedAudit.Action
            || storedAudit.Reason != savedAudit.Reason
            || storedAudit.BeforeJson != savedAudit.BeforeJson
            || storedAudit.AfterJson != savedAudit.AfterJson)
        {
            throw new InvalidOperationException("The committed audit log entry does not match confirmed expectations.");
        }

        // Verify prior audits preserved
        string movementIdStr = movement.Id.ToString(CultureInfo.InvariantCulture);
        var committedAudits = context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(StudentMovement) && a.EntityId == movementIdStr)
            .ToList();

        if (committedAudits.Count != priorAudits.Count + 1)
        {
            throw new InvalidOperationException("Committed audits count drifted.");
        }

        foreach (SavedAuditState prior in priorAudits)
        {
            AuditLogEntry? comm = committedAudits.FirstOrDefault(a => a.Id == prior.Id);
            if (comm is null
                || comm.UtcAt != prior.UtcAt
                || comm.ActorUserId != prior.ActorUserId
                || comm.Action != prior.Action
                || comm.Reason != prior.Reason
                || comm.BeforeJson != prior.BeforeJson
                || comm.AfterJson != prior.AfterJson)
            {
                throw new InvalidOperationException("A prior audit record was modified or replaced at commit.");
            }
        }

        // Verify change tracker has no pending entries
        if (context.ChangeTracker.Entries().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Pending tracker entries exist at final commit.");
        }

        confirmation.RequireValid();
    }

    private object? ExpectedMovement(string property, object? currentValue) => property switch
    {
        nameof(StudentMovement.MovementType) => request.ProposedMovementType,
        nameof(StudentMovement.FromSection) => request.ProposedFromSection?.Trim(),
        nameof(StudentMovement.ToSection) => request.ProposedToSection?.Trim(),
        nameof(StudentMovement.MovementDate) => request.ProposedMovementDate,
        nameof(StudentMovement.Notes) => request.ProposedNotes?.Trim(),
        nameof(StudentMovement.UpdatedAt) => currentValue,
        _ => beforeMovement[property],
    };

    private object? ExpectedStudent(string property, object? currentValue) => property switch
    {
        nameof(Student.Section) => request.ProposedStudentSection?.Trim(),
        nameof(Student.Status) => request.ProposedStudentStatus,
        nameof(Student.UpdatedAt) => currentValue,
        _ => beforeStudent[property],
    };

    private bool MatchesAudit(AuditLogEntry audit) =>
        audit.ActorUserId == confirmation.ActorId
        && audit.Action == AuditAction.Updated
        && audit.EntityType == nameof(StudentMovement)
        && audit.EntityId == request.MovementId.ToString(CultureInfo.InvariantCulture)
        && audit.CycleCode == request.CycleCode
        && audit.Reason == $"تصحيح تاريخي {request.SchoolYear} ({StudentMovementCorrection.Operation}): {confirmation.Reason}"
        && audit.BeforeJson == StudentMovementCorrection.MovementAuditJson(
            movement.Id,
            student.Id,
            student.Code,
            request.SchoolYear,
            request.CycleCode,
            request.ExpectedMovementType,
            request.ExpectedMovementDate,
            request.ExpectedFromSection,
            request.ExpectedToSection,
            request.ExpectedNotes,
            request.ExpectedStudentSection,
            request.ExpectedStudentStatus,
            request.ExpectedMovementHash)
        && audit.AfterJson == StudentMovementCorrection.MovementAuditJson(
            movement.Id,
            student.Id,
            student.Code,
            request.SchoolYear,
            request.CycleCode,
            request.ProposedMovementType,
            request.ProposedMovementDate,
            request.ProposedFromSection,
            request.ProposedToSection,
            request.ProposedNotes,
            request.ProposedStudentSection,
            request.ProposedStudentStatus,
            request.ExpectedStudentHash);

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }

        try
        {
            dynamic dynContext = context;
            dynContext.StudentMovementCorrectionPlans.Remove(this);
        }
        catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // Pending parent hook compile status
        }
    }
}
