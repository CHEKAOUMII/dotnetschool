using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal enum StudentMovementCorrectionPhase
{
    UpdatingEntities,
    InsertingAudit,
    Completed,
}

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
    private readonly SavedMovementState savedTargetMovement;
    private readonly SavedStudentState savedStudent;
    private readonly string beforeMovementHash;
    private readonly string beforeStudentHash;
    private readonly string beforePairedEvidenceHash;

    private StudentMovementCorrectionPhase phase = StudentMovementCorrectionPhase.UpdatingEntities;
    private AuditLogEntry? _audit;
    private bool movementValidated;
    private bool studentValidated;
    private bool auditValidated;
    private bool completed;
    private SavedAuditState? savedAudit;
    private DateTime? savedMovementUpdatedAt;
    private DateTime? savedStudentUpdatedAt;
    private DateTime? frozenAuditUtcAt;
    private string? expectedAuditBeforeJson;
    private string? expectedAuditAfterJson;
    private string? expectedAuditReason;
    private string? expectedAuditEntityId;

    internal sealed record SavedAuditState(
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
        DateTime CreatedAt,
        DateTime UpdatedAt,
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
        DateTime CreatedAt,
        DateTime UpdatedAt,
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
        SavedMovementState savedTargetMovement,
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
        this.savedTargetMovement = savedTargetMovement;
        this.savedStudent = savedStudent;

        startUtc = context.UtcNow;

        beforeMovementHash = StudentMovementCorrection.ComputeMovementStateHash(new StudentMovement
        {
            Id = savedTargetMovement.Id,
            StudentId = savedTargetMovement.StudentId,
            MovementType = savedTargetMovement.MovementType,
            FromSection = savedTargetMovement.FromSection,
            ToSection = savedTargetMovement.ToSection,
            MovementDate = savedTargetMovement.MovementDate,
            Notes = savedTargetMovement.Notes,
            SchoolYear = savedTargetMovement.SchoolYear,
            CycleCode = savedTargetMovement.CycleCode,
            CreatedAt = savedTargetMovement.CreatedAt,
            UpdatedAt = savedTargetMovement.UpdatedAt,
            DeletedAt = savedTargetMovement.DeletedAt,
        });

        beforeStudentHash = StudentMovementCorrection.ComputeStudentStateHash(new Student
        {
            Id = savedStudent.Id,
            Code = savedStudent.Code,
            FullName = savedStudent.FullName,
            FamilyName = savedStudent.FamilyName,
            NormalizedFullName = savedStudent.NormalizedFullName,
            NormalizerVersion = savedStudent.NormalizerVersion,
            BirthDate = savedStudent.BirthDate,
            BirthPlace = savedStudent.BirthPlace,
            Gender = savedStudent.Gender,
            Section = savedStudent.Section,
            Level = savedStudent.Level,
            SchoolName = savedStudent.SchoolName,
            SchoolYear = savedStudent.SchoolYear,
            Status = savedStudent.Status,
            RegistrationType = savedStudent.RegistrationType,
            CycleCode = savedStudent.CycleCode,
            CreatedAt = savedStudent.CreatedAt,
            UpdatedAt = savedStudent.UpdatedAt,
            DeletedAt = savedStudent.DeletedAt,
        });

        beforePairedEvidenceHash = StudentMovementCorrection.ComputePairedEvidenceHash(beforeMovementHash, beforeStudentHash);
    }

    internal AuditLogEntry Audit => _audit ?? throw new InvalidOperationException("Audit entry has not been initialized.");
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
            .OrderBy(a => a.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        var priorAuditsList = priorAuditEntities
            .Select(a => new SavedAuditState(
                a.Id, a.UtcAt, a.ActorUserId, a.Action, a.EntityType, a.EntityId,
                a.CycleCode, a.Reason, a.BeforeJson, a.AfterJson))
            .ToList();

        int initialMovementCount = await context.StudentMovements.IgnoreQueryFilters().CountAsync(ct).ConfigureAwait(false);
        int initialStudentCount = await context.Students.IgnoreQueryFilters().CountAsync(ct).ConfigureAwait(false);
        int initialAuditCount = await context.AuditLog.CountAsync(ct).ConfigureAwait(false);

        // Read all movements for student in school year (including soft-deleted)
        var otherMovementsEntities = await context.StudentMovements.AsNoTracking().IgnoreQueryFilters()
            .Where(m => m.StudentId == student.Id && m.SchoolYear == request.SchoolYear && m.Id != movement.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        var savedOtherMovementsList = otherMovementsEntities
            .Select(m => new SavedMovementState(
                m.Id, m.StudentId, m.MovementType, m.FromSection, m.ToSection,
                m.MovementDate, m.Notes, m.SchoolYear, m.CycleCode, m.CreatedAt, m.UpdatedAt, m.DeletedAt))
            .ToList();

        var savedTargetMovementState = new SavedMovementState(
            movement.Id, movement.StudentId, movement.MovementType, movement.FromSection, movement.ToSection,
            movement.MovementDate, movement.Notes, movement.SchoolYear, movement.CycleCode,
            movement.CreatedAt, movement.UpdatedAt, movement.DeletedAt);

        var savedStudentState = new SavedStudentState(
            student.Id, student.Code, student.FullName, student.FamilyName,
            student.NormalizedFullName, student.NormalizerVersion, student.BirthDate,
            student.BirthPlace, student.Gender, student.Section, student.Level,
            student.SchoolName, student.SchoolYear, student.Status, student.RegistrationType,
            student.CycleCode, student.CreatedAt, student.UpdatedAt, student.DeletedAt);

        // Bind Expected descriptors to the saved trusted baseline before any
        // plan state is frozen, and derive change flags from that baseline.
        // Request-relative Has*Changes would let forged Expected values
        // decide which effects are allowed.
        if (request.ExpectedMovementType != savedTargetMovementState.MovementType
            || !string.Equals(request.ExpectedFromSection, savedTargetMovementState.FromSection, StringComparison.Ordinal)
            || !string.Equals(request.ExpectedToSection, savedTargetMovementState.ToSection, StringComparison.Ordinal)
            || request.ExpectedMovementDate != savedTargetMovementState.MovementDate
            || !string.Equals(request.ExpectedNotes, savedTargetMovementState.Notes, StringComparison.Ordinal)
            || !string.Equals(request.ExpectedStudentSection, savedStudentState.Section, StringComparison.Ordinal)
            || request.ExpectedStudentStatus != savedStudentState.Status)
        {
            throw new InvalidOperationException("The expected movement or enrollment state does not match trusted database state.");
        }

        bool movementChanged = savedTargetMovementState.MovementType != request.ProposedMovementType
            || !string.Equals(savedTargetMovementState.FromSection, request.ProposedFromSection, StringComparison.Ordinal)
            || !string.Equals(savedTargetMovementState.ToSection, request.ProposedToSection, StringComparison.Ordinal)
            || savedTargetMovementState.MovementDate != request.ProposedMovementDate
            || !string.Equals(savedTargetMovementState.Notes, request.ProposedNotes, StringComparison.Ordinal);
        bool studentChanged = !string.Equals(savedStudentState.Section, request.ProposedStudentSection, StringComparison.Ordinal)
            || savedStudentState.Status != request.ProposedStudentStatus;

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
            savedTargetMovementState,
            savedStudentState);

        context.StudentMovementCorrectionPlans.Add(plan);
        return plan;
    }

    internal void Activate()
    {
        if (Ambient.Value is not null || !ReferenceEquals(ConfirmedCorrection.Current, confirmation))
        {
            throw new InvalidOperationException("The student movement correction scope cannot be activated.");
        }

        confirmation.RequireValid();
        Ambient.Value = this;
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

    internal void SetPhase(StudentMovementCorrectionPhase nextPhase)
    {
        phase = nextPhase;
    }

    internal void InitializeAudit(DateTime auditTimestamp, DateTime? stampedMovementUpdatedAt, DateTime? stampedStudentUpdatedAt)
    {
        if (phase != StudentMovementCorrectionPhase.InsertingAudit)
        {
            throw new InvalidOperationException("Cannot initialize audit outside inserting audit phase.");
        }

        if (auditTimestamp.Kind != DateTimeKind.Utc
            || auditTimestamp.Ticks % TimeSpan.TicksPerMillisecond != 0
            || auditTimestamp < startUtc
            || auditTimestamp > context.UtcNow)
        {
            throw new InvalidOperationException("The audit timestamp violates UTC-ms constraints.");
        }

        if (movementChanged)
        {
            if (!stampedMovementUpdatedAt.HasValue
                || stampedMovementUpdatedAt.Value.Kind != DateTimeKind.Utc
                || stampedMovementUpdatedAt.Value.Ticks % TimeSpan.TicksPerMillisecond != 0
                || stampedMovementUpdatedAt.Value < startUtc
                || stampedMovementUpdatedAt.Value > context.UtcNow)
            {
                throw new InvalidOperationException("The movement timestamp violates UTC-ms constraints.");
            }
            savedMovementUpdatedAt = stampedMovementUpdatedAt.Value;
        }

        if (studentChanged)
        {
            if (!stampedStudentUpdatedAt.HasValue
                || stampedStudentUpdatedAt.Value.Kind != DateTimeKind.Utc
                || stampedStudentUpdatedAt.Value.Ticks % TimeSpan.TicksPerMillisecond != 0
                || stampedStudentUpdatedAt.Value < startUtc
                || stampedStudentUpdatedAt.Value > context.UtcNow)
            {
                throw new InvalidOperationException("The student timestamp violates UTC-ms constraints.");
            }
            savedStudentUpdatedAt = stampedStudentUpdatedAt.Value;
        }

        frozenAuditUtcAt = auditTimestamp;
        expectedAuditEntityId = movement.Id.ToString(CultureInfo.InvariantCulture);
        expectedAuditReason = $"تصحيح تاريخي {request.SchoolYear} ({StudentMovementCorrection.Operation}): {confirmation.Reason}";

        // Immutable expected before JSON independently derived from baseline trusted state
        expectedAuditBeforeJson = StudentMovementCorrection.MovementAuditJson(
            movement.Id,
            student.Id,
            savedStudent.Code,
            request.SchoolYear,
            request.CycleCode,
            savedTargetMovement.MovementType,
            savedTargetMovement.MovementDate,
            savedTargetMovement.FromSection,
            savedTargetMovement.ToSection,
            savedTargetMovement.Notes,
            savedStudent.Section,
            savedStudent.Status,
            beforePairedEvidenceHash);

        // Deterministic post movement snapshot
        var postMovement = new StudentMovement
        {
            Id = movement.Id,
            StudentId = movement.StudentId,
            MovementType = movementChanged ? request.ProposedMovementType : savedTargetMovement.MovementType,
            FromSection = movementChanged ? request.ProposedFromSection : savedTargetMovement.FromSection,
            ToSection = movementChanged ? request.ProposedToSection : savedTargetMovement.ToSection,
            MovementDate = movementChanged ? request.ProposedMovementDate : savedTargetMovement.MovementDate,
            Notes = movementChanged ? request.ProposedNotes : savedTargetMovement.Notes,
            SchoolYear = savedTargetMovement.SchoolYear,
            CycleCode = savedTargetMovement.CycleCode,
            CreatedAt = savedTargetMovement.CreatedAt,
            UpdatedAt = movementChanged ? savedMovementUpdatedAt!.Value : savedTargetMovement.UpdatedAt,
            DeletedAt = savedTargetMovement.DeletedAt,
        };

        // Deterministic post student snapshot
        var postStudent = new Student
        {
            Id = student.Id,
            Code = savedStudent.Code,
            FullName = savedStudent.FullName,
            FamilyName = savedStudent.FamilyName,
            NormalizedFullName = savedStudent.NormalizedFullName,
            NormalizerVersion = savedStudent.NormalizerVersion,
            BirthDate = savedStudent.BirthDate,
            BirthPlace = savedStudent.BirthPlace,
            Gender = savedStudent.Gender,
            Section = studentChanged ? request.ProposedStudentSection : savedStudent.Section,
            Level = savedStudent.Level,
            SchoolName = savedStudent.SchoolName,
            SchoolYear = savedStudent.SchoolYear,
            Status = studentChanged ? request.ProposedStudentStatus : savedStudent.Status,
            RegistrationType = savedStudent.RegistrationType,
            CycleCode = savedStudent.CycleCode,
            CreatedAt = savedStudent.CreatedAt,
            UpdatedAt = studentChanged ? savedStudentUpdatedAt!.Value : savedStudent.UpdatedAt,
            DeletedAt = savedStudent.DeletedAt,
        };

        string postMovementHash = StudentMovementCorrection.ComputeMovementStateHash(postMovement);
        string postStudentHash = StudentMovementCorrection.ComputeStudentStateHash(postStudent);
        string afterPairedEvidenceHash = StudentMovementCorrection.ComputePairedEvidenceHash(postMovementHash, postStudentHash);

        expectedAuditAfterJson = StudentMovementCorrection.MovementAuditJson(
            movement.Id,
            student.Id,
            savedStudent.Code,
            request.SchoolYear,
            request.CycleCode,
            postMovement.MovementType,
            postMovement.MovementDate,
            postMovement.FromSection,
            postMovement.ToSection,
            postMovement.Notes,
            postStudent.Section,
            postStudent.Status,
            afterPairedEvidenceHash);

        _audit = new AuditLogEntry
        {
            UtcAt = frozenAuditUtcAt.Value,
            ActorUserId = confirmation.ActorId,
            Action = AuditAction.Updated,
            EntityType = nameof(StudentMovement),
            EntityId = expectedAuditEntityId,
            CycleCode = request.CycleCode,
            Reason = expectedAuditReason,
            BeforeJson = expectedAuditBeforeJson,
            AfterJson = expectedAuditAfterJson,
        };
    }

    internal bool Allows(EntityEntry entry)
    {
        if (phase == StudentMovementCorrectionPhase.UpdatingEntities)
        {
            if (ReferenceEquals(entry.Entity, movement))
            {
                if (!movementChanged || entry.State != EntityState.Modified)
                {
                    return false;
                }

                foreach (var property in beforeMovement.Properties)
                {
                    if (!Equals(entry.OriginalValues[property.Name], beforeMovement[property.Name]))
                    {
                        return false;
                    }

                    if (property.Name is nameof(StudentMovement.UpdatedAt))
                    {
                        continue;
                    }

                    object? expected = ExpectedMovementProperty(property.Name);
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
                if (!studentChanged || entry.State != EntityState.Modified)
                {
                    return false;
                }

                foreach (var property in beforeStudent.Properties)
                {
                    if (!Equals(entry.OriginalValues[property.Name], beforeStudent[property.Name]))
                    {
                        return false;
                    }

                    if (property.Name is nameof(Student.UpdatedAt))
                    {
                        continue;
                    }

                    object? expected = ExpectedStudentProperty(property.Name);
                    if (!Equals(entry.CurrentValues[property.Name], expected))
                    {
                        return false;
                    }
                }

                studentValidated = true;
                return true;
            }

            return false;
        }

        if (phase == StudentMovementCorrectionPhase.InsertingAudit)
        {
            if (_audit is not null && ReferenceEquals(entry.Entity, _audit))
            {
                if (entry.State == EntityState.Added
                    && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
                    && _audit.Id == 0
                    && MatchesExpectedAudit(_audit))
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

        int expectedPendingCount = phase switch
        {
            StudentMovementCorrectionPhase.UpdatingEntities => (movementChanged ? 1 : 0) + (studentChanged ? 1 : 0),
            StudentMovementCorrectionPhase.InsertingAudit => 1,
            _ => 0,
        };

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

        if (!auditValidated || _audit is null)
        {
            throw new InvalidOperationException("The correction audit was not validated.");
        }

        PropertyValues? storedAuditValues = await context.Entry(_audit).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (storedAuditValues?.ToObject() is not AuditLogEntry audit
            || audit.Id <= 0 || audit.Id != _audit.Id || !MatchesExpectedAudit(audit))
        {
            throw new InvalidOperationException("The student movement correction audit was not persisted exactly.");
        }

        if (audit.UtcAt < startUtc || audit.UtcAt > context.UtcNow)
        {
            throw new InvalidOperationException("The audit timestamp is invalid.");
        }

        await VerifyFullScopeAsync(ct).ConfigureAwait(false);

        if (context.ChangeTracker.Entries().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Unsaved pending tracker entries exist after completion.");
        }

        savedAudit = new SavedAuditState(
            audit.Id, audit.UtcAt, audit.ActorUserId, audit.Action, audit.EntityType,
            audit.EntityId, audit.CycleCode, audit.Reason, audit.BeforeJson, audit.AfterJson);

        completed = true;
        phase = StudentMovementCorrectionPhase.Completed;
        confirmation.RequireValid();
    }

    private async Task VerifyFullScopeAsync(CancellationToken ct)
    {
        // 1. Target movement full mapped scalar validation
        StudentMovement? storedMovement = await context.StudentMovements.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(m => m.Id == movement.Id, ct).ConfigureAwait(false);

        if (storedMovement is null)
        {
            throw new InvalidOperationException("The target movement record could not be found.");
        }

        if (movementChanged)
        {
            if (storedMovement.Id != savedTargetMovement.Id
                || storedMovement.StudentId != savedTargetMovement.StudentId
                || storedMovement.MovementType != request.ProposedMovementType
                || storedMovement.FromSection != request.ProposedFromSection
                || storedMovement.ToSection != request.ProposedToSection
                || storedMovement.MovementDate != request.ProposedMovementDate
                || storedMovement.Notes != request.ProposedNotes
                || storedMovement.SchoolYear != savedTargetMovement.SchoolYear
                || storedMovement.CycleCode != savedTargetMovement.CycleCode
                || storedMovement.CreatedAt != savedTargetMovement.CreatedAt
                || storedMovement.UpdatedAt != savedMovementUpdatedAt
                || storedMovement.DeletedAt is not null)
            {
                throw new InvalidOperationException("The persisted modified movement differs from confirmed expectations.");
            }
        }
        else
        {
            // Fully validate UNCHANGED movement row - value stable across ALL mapped scalars
            if (storedMovement.Id != savedTargetMovement.Id
                || storedMovement.StudentId != savedTargetMovement.StudentId
                || storedMovement.MovementType != savedTargetMovement.MovementType
                || storedMovement.FromSection != savedTargetMovement.FromSection
                || storedMovement.ToSection != savedTargetMovement.ToSection
                || storedMovement.MovementDate != savedTargetMovement.MovementDate
                || storedMovement.Notes != savedTargetMovement.Notes
                || storedMovement.SchoolYear != savedTargetMovement.SchoolYear
                || storedMovement.CycleCode != savedTargetMovement.CycleCode
                || storedMovement.CreatedAt != savedTargetMovement.CreatedAt
                || storedMovement.UpdatedAt != savedTargetMovement.UpdatedAt
                || storedMovement.DeletedAt != savedTargetMovement.DeletedAt)
            {
                throw new InvalidOperationException("The persisted unchanged movement was modified unexpectedly.");
            }
        }

        // 2. Student full mapped scalar validation
        Student? storedStudent = await context.Students.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.Id == student.Id, ct).ConfigureAwait(false);

        if (storedStudent is null)
        {
            throw new InvalidOperationException("The target student record could not be found.");
        }

        if (studentChanged)
        {
            if (storedStudent.Id != savedStudent.Id
                || storedStudent.Code != savedStudent.Code
                || storedStudent.FullName != savedStudent.FullName
                || storedStudent.FamilyName != savedStudent.FamilyName
                || storedStudent.NormalizedFullName != savedStudent.NormalizedFullName
                || storedStudent.NormalizerVersion != savedStudent.NormalizerVersion
                || storedStudent.BirthDate != savedStudent.BirthDate
                || storedStudent.BirthPlace != savedStudent.BirthPlace
                || storedStudent.Gender != savedStudent.Gender
                || storedStudent.Section != request.ProposedStudentSection
                || storedStudent.Level != savedStudent.Level
                || storedStudent.SchoolName != savedStudent.SchoolName
                || storedStudent.SchoolYear != savedStudent.SchoolYear
                || storedStudent.Status != request.ProposedStudentStatus
                || storedStudent.RegistrationType != savedStudent.RegistrationType
                || storedStudent.CycleCode != savedStudent.CycleCode
                || storedStudent.CreatedAt != savedStudent.CreatedAt
                || storedStudent.UpdatedAt != savedStudentUpdatedAt
                || storedStudent.DeletedAt is not null)
            {
                throw new InvalidOperationException("The persisted modified student differs from confirmed expectations.");
            }
        }
        else
        {
            // Fully validate UNCHANGED student row - value stable across ALL mapped scalars
            if (storedStudent.Id != savedStudent.Id
                || storedStudent.Code != savedStudent.Code
                || storedStudent.FullName != savedStudent.FullName
                || storedStudent.FamilyName != savedStudent.FamilyName
                || storedStudent.NormalizedFullName != savedStudent.NormalizedFullName
                || storedStudent.NormalizerVersion != savedStudent.NormalizerVersion
                || storedStudent.BirthDate != savedStudent.BirthDate
                || storedStudent.BirthPlace != savedStudent.BirthPlace
                || storedStudent.Gender != savedStudent.Gender
                || storedStudent.Section != savedStudent.Section
                || storedStudent.Level != savedStudent.Level
                || storedStudent.SchoolName != savedStudent.SchoolName
                || storedStudent.SchoolYear != savedStudent.SchoolYear
                || storedStudent.Status != savedStudent.Status
                || storedStudent.RegistrationType != savedStudent.RegistrationType
                || storedStudent.CycleCode != savedStudent.CycleCode
                || storedStudent.CreatedAt != savedStudent.CreatedAt
                || storedStudent.UpdatedAt != savedStudent.UpdatedAt
                || storedStudent.DeletedAt != savedStudent.DeletedAt)
            {
                throw new InvalidOperationException("The persisted unchanged student was modified unexpectedly.");
            }
        }

        // 3. Sibling movements validation (including soft deleted)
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
                || current.Id != saved.Id
                || current.StudentId != saved.StudentId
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

        // 4. Verify latest live movement definition remains target movement
        var allCurrentMovements = new List<StudentMovement>(currentOtherMovements) { storedMovement };
        var liveMovements = allCurrentMovements
            .Where(m => m.DeletedAt is null)
            .OrderByDescending(m => m.MovementDate)
            .ThenByDescending(m => m.Id)
            .ToList();

        if (liveMovements.Count == 0 || liveMovements[0].Id != movement.Id)
        {
            throw new InvalidOperationException("The target movement is no longer the latest live movement.");
        }

        // 5. Global counts
        int currentMovementCount = await context.StudentMovements.IgnoreQueryFilters().CountAsync(ct).ConfigureAwait(false);
        if (currentMovementCount != initialMovementCount)
        {
            throw new InvalidOperationException("Total movement count drifted during correction.");
        }

        int currentStudentCount = await context.Students.IgnoreQueryFilters().CountAsync(ct).ConfigureAwait(false);
        if (currentStudentCount != initialStudentCount)
        {
            throw new InvalidOperationException("Student count drifted during correction.");
        }

        // 6. Audit log validation
        string movementIdStr = movement.Id.ToString(CultureInfo.InvariantCulture);
        var currentAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(StudentMovement) && a.EntityId == movementIdStr)
            .OrderBy(a => a.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        if (currentAudits.Count != priorAudits.Count + 1)
        {
            throw new InvalidOperationException("Extraneous or missing audit rows detected.");
        }

        foreach (SavedAuditState prior in priorAudits)
        {
            AuditLogEntry? current = currentAudits.FirstOrDefault(a => a.Id == prior.Id);
            if (current is null
                || current.Id != prior.Id
                || current.UtcAt != prior.UtcAt
                || current.ActorUserId != prior.ActorUserId
                || current.Action != prior.Action
                || current.EntityType != prior.EntityType
                || current.EntityId != prior.EntityId
                || current.CycleCode != prior.CycleCode
                || current.Reason != prior.Reason
                || current.BeforeJson != prior.BeforeJson
                || current.AfterJson != prior.AfterJson)
            {
                throw new InvalidOperationException("A prior audit record was modified or replaced.");
            }
        }

        AuditLogEntry currentCorrectionAudit = currentAudits.Single(a => priorAudits.All(p => p.Id != a.Id));
        if (savedAudit is not null && !MatchesSavedAudit(currentCorrectionAudit, savedAudit))
        {
            throw new InvalidOperationException("The correction audit log entry differs from saved audit state.");
        }

        if (!MatchesExpectedAudit(currentCorrectionAudit))
        {
            throw new InvalidOperationException("The correction audit log entry differs from expectations.");
        }

        int currentTotalAuditCount = await context.AuditLog.CountAsync(ct).ConfigureAwait(false);
        if (currentTotalAuditCount != initialAuditCount + 1)
        {
            throw new InvalidOperationException("Total audit log count drifted unexpectedly.");
        }
    }

    internal void RequireFinalCommit()
    {
        confirmation.RequireValid();

        if (!completed || savedAudit is null)
        {
            throw new InvalidOperationException("The student movement correction was not completed before commit.");
        }

        // Verify change tracker has no pending entries
        if (context.ChangeTracker.Entries().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Pending tracker entries exist at final commit.");
        }

        AuditLogEntry? storedAudit = context.AuditLog.AsNoTracking()
            .SingleOrDefault(a => a.Id == savedAudit.Id);
        if (storedAudit is null
            || !MatchesSavedAudit(storedAudit, savedAudit)
            || !MatchesExpectedAudit(storedAudit))
        {
            throw new InvalidOperationException("The committed audit log entry differs from expectations.");
        }

        // Re-read and verify full scope at final commit
        VerifyFullScopeAsync(CancellationToken.None).GetAwaiter().GetResult();

        confirmation.RequireValid();
    }

    private object? ExpectedMovementProperty(string property) => property switch
    {
        nameof(StudentMovement.MovementType) => request.ProposedMovementType,
        nameof(StudentMovement.FromSection) => request.ProposedFromSection,
        nameof(StudentMovement.ToSection) => request.ProposedToSection,
        nameof(StudentMovement.MovementDate) => request.ProposedMovementDate,
        nameof(StudentMovement.Notes) => request.ProposedNotes,
        _ => beforeMovement[property],
    };

    private object? ExpectedStudentProperty(string property) => property switch
    {
        nameof(Student.Section) => request.ProposedStudentSection,
        nameof(Student.Status) => request.ProposedStudentStatus,
        _ => beforeStudent[property],
    };

    private bool MatchesExpectedAudit(AuditLogEntry audit) =>
        frozenAuditUtcAt.HasValue
        && audit.UtcAt == frozenAuditUtcAt.Value
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == AuditAction.Updated
        && audit.EntityType == nameof(StudentMovement)
        && audit.EntityId == expectedAuditEntityId
        && audit.CycleCode == request.CycleCode
        && audit.Reason == expectedAuditReason
        && audit.BeforeJson == expectedAuditBeforeJson
        && audit.AfterJson == expectedAuditAfterJson;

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

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }

        if (!completed)
        {
            context.StudentMovementCorrectionPlans.Remove(this);
        }
    }
}
