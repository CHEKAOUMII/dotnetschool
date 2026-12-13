using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfStudentMovementCorrectionStore : IStudentMovementCorrectionStore
{
    private readonly AmbientDbScope _ambientScope;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;

    public EfStudentMovementCorrectionStore(
        AmbientDbScope ambientScope,
        IUnitOfWork unitOfWork,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(ambientScope);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _ambientScope = ambientScope;
        _unitOfWork = unitOfWork;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<StudentMovementCorrectionSnapshot?> ReadSnapshotAsync(
        int movementId, CancellationToken ct = default)
    {
        if (movementId <= 0)
        {
            return null;
        }

        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        StudentMovement? movement = await context.StudentMovements.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(m => m.Id == movementId, ct)
            .ConfigureAwait(false);

        if (movement is null || movement.DeletedAt is not null)
        {
            return null;
        }

        Student? student = await context.Students.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.Id == movement.StudentId && s.SchoolYear == movement.SchoolYear, ct)
            .ConfigureAwait(false);

        if (student is null || student.DeletedAt is not null || student.CycleCode != movement.CycleCode)
        {
            return null;
        }

        List<StudentMovement> allMovements = await context.StudentMovements.AsNoTracking().IgnoreQueryFilters()
            .Where(m => m.StudentId == student.Id && m.SchoolYear == movement.SchoolYear)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        StudentMovement? latestMovement = StudentMovementChronology.LatestMovement(allMovements);
        bool isLatest = latestMovement is not null && latestMovement.Id == movement.Id;

        string timelineHash = StudentMovementCorrection.ComputeTimelineHash(allMovements);
        string movementStateHash = StudentMovementCorrection.ComputeMovementStateHash(movement);
        string studentStateHash = StudentMovementCorrection.ComputeStudentStateHash(student);

        return new StudentMovementCorrectionSnapshot(
            movement.Id,
            student.Id,
            student.Code,
            student.FullName,
            movement.SchoolYear,
            movement.CycleCode,
            movement.MovementType,
            movement.FromSection,
            movement.ToSection,
            movement.MovementDate,
            movement.Notes,
            movement.UpdatedAt,
            student.Section,
            student.Status,
            student.UpdatedAt,
            isLatest,
            timelineHash,
            movementStateHash,
            studentStateHash);
    }

    public async Task<IReadOnlyList<string>> ListCanonicalSectionsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        List<string> sectionNames = await context.Sections.AsNoTracking().IgnoreQueryFilters()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.DeletedAt == null)
            .Select(s => s.SectionCode)
            .Distinct()
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return sectionNames.OrderBy(s => s, StringComparer.Ordinal).ToList();
    }

    public Task CorrectAsync(StudentMovementCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StudentMovementCorrection.Validate(request);

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new ArgumentException("Reason is required.", nameof(request));
        }

        string year = SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        if (string.CompareOrdinal(year, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "تصحيح حركة التلميذ مخصص للسنوات الدراسية السابقة فقط.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        return _unitOfWork.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _ambientScope.Lease();
            // Serialize against competing movement writes for this student record
            // (manual entry and transfer linking take the same lock) before the
            // trusted reads in ApplyAsync, and outside the nested savepoint below so
            // a savepoint rollback does not release it. The existing state/timeline
            // hashes remain the optimistic check once the lock is held.
            await PostgresAdvisoryLocks.AcquireStudentRecordLockAsync(
                lease.Context, request.StudentId, year, request.CycleCode, token).ConfigureAwait(false);
            await RuleRevisionPublisher.InTransactionAsync(
                lease.Context, async () =>
                {
                    await ApplyAsync(lease.Context, request, token).ConfigureAwait(false);
                    return true;
                }, token).ConfigureAwait(false);
        }, ct);
    }

    private static async Task ApplyAsync(Pencil2DbContext context, StudentMovementCorrectionRequest request, CancellationToken ct)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Student movement correction requires a confirmed operation.");
        confirmation.RequireValid();

        RequireNoPendingChanges(context);

        // Fresh trusted reads inside transaction
        Student? student = await context.Students.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.Id == request.StudentId && s.SchoolYear == request.SchoolYear, ct)
            .ConfigureAwait(false);

        if (student is null || student.DeletedAt is not null || student.Code != request.StudentCode)
        {
            throw new BusinessRuleException("تم تعديل سجل التلميذ أو حذفه؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
        }

        if (student.CycleCode != request.CycleCode)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        string actualStudentHash = StudentMovementCorrection.ComputeStudentStateHash(student);
        if (!string.Equals(actualStudentHash, request.ExpectedStudentHash, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("تم تعديل سجل التلميذ في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
        }

        if (request.ExpectedStudentUpdatedAt.HasValue && student.UpdatedAt != request.ExpectedStudentUpdatedAt.Value)
        {
            throw new BusinessRuleException("تم تعديل سجل التلميذ في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
        }

        List<StudentMovement> allMovements = await context.StudentMovements.AsNoTracking().IgnoreQueryFilters()
            .Where(m => m.StudentId == student.Id && m.SchoolYear == request.SchoolYear)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        StudentMovement? targetMovement = allMovements.SingleOrDefault(m => m.Id == request.MovementId);
        if (targetMovement is null || targetMovement.DeletedAt is not null)
        {
            throw new BusinessRuleException("حركة التلميذ المحددة لم تعد موجودة أو تم حذفها؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
        }

        if (targetMovement.CycleCode != request.CycleCode)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        string actualMovementHash = StudentMovementCorrection.ComputeMovementStateHash(targetMovement);
        if (!string.Equals(actualMovementHash, request.ExpectedMovementHash, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("تم تعديل حركة التلميذ في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
        }

        if (request.ExpectedMovementUpdatedAt.HasValue && targetMovement.UpdatedAt != request.ExpectedMovementUpdatedAt.Value)
        {
            throw new BusinessRuleException("تم تعديل حركة التلميذ في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
        }

        // Bind every caller-supplied expected descriptor to trusted persisted rows.
        // HasMovementChanges/HasStudentChanges compare Proposed against Expected
        // from the request, so forged Expected values would otherwise decide
        // which rows are written. Refuse a contradictory baseline before any
        // plan is activated or any effect is written.
        if (request.ExpectedMovementType != targetMovement.MovementType
            || !string.Equals(request.ExpectedFromSection, targetMovement.FromSection, StringComparison.Ordinal)
            || !string.Equals(request.ExpectedToSection, targetMovement.ToSection, StringComparison.Ordinal)
            || request.ExpectedMovementDate != targetMovement.MovementDate
            || !string.Equals(request.ExpectedNotes, targetMovement.Notes, StringComparison.Ordinal)
            || !string.Equals(request.ExpectedStudentSection, student.Section, StringComparison.Ordinal)
            || request.ExpectedStudentStatus != student.Status)
        {
            throw new BusinessRuleException("الحالة المتوقعة للحركة أو التمدرس لم تعد تطابق البيانات المحفوظة؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
        }

        string actualTimelineHash = StudentMovementCorrection.ComputeTimelineHash(allMovements);
        if (!string.Equals(actualTimelineHash, request.ExpectedTimelineHash, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("تم تعديل سجل حركات التلميذ في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
        }

        List<StudentMovement> liveMovements = allMovements
            .Where(m => m.DeletedAt is null)
            .OrderByDescending(m => m.MovementDate)
            .ThenByDescending(m => m.Id)
            .ToList();

        StudentMovement? latestMovement = StudentMovementChronology.LatestMovement(liveMovements);
        if (latestMovement is null || latestMovement.Id != targetMovement.Id)
        {
            throw new BusinessRuleException("الحركة المحددة لم تعد أحدث حركة نشطة لهذا التلميذ؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
        }

        // Validate proposed date retains latest ordering relative to other live movements
        foreach (StudentMovement other in liveMovements.Where(m => m.Id != targetMovement.Id))
        {
            if (other.MovementDate > request.ProposedMovementDate
                || (other.MovementDate == request.ProposedMovementDate && other.Id > targetMovement.Id))
            {
                throw new StudentValidationException(
                    "تاريخ الحركة المقترح يغير ترتيب الحركات ويجعلها غير أحدث حركة.");
            }
        }

        // Section handling: distinguish retained original from deliberate canonical change
        bool sectionChanged = !string.Equals(request.ProposedStudentSection, student.Section, StringComparison.Ordinal);
        bool statusChanged = request.ProposedStudentStatus != student.Status;

        if (sectionChanged)
        {
            if (string.IsNullOrWhiteSpace(request.ProposedStudentSection))
            {
                throw new StudentValidationException("قسم التلميذ مطلوب عند تعديله.");
            }

            bool sectionExists = await context.Sections.AsNoTracking().IgnoreQueryFilters()
                .AnyAsync(s => s.SectionCode == request.ProposedStudentSection && s.SchoolYear == request.SchoolYear && s.CycleCode == request.CycleCode && s.DeletedAt == null, ct)
                .ConfigureAwait(false);

            if (!sectionExists)
            {
                throw new StudentValidationException(
                    $"القسم المعتمد '{request.ProposedStudentSection}' غير موجود في الأقسام الرسمية لهذه السنة الدراسية والسلك.");
            }
        }

        if (request.ProposedMovementType == MovementType.Internal && !string.IsNullOrWhiteSpace(request.ProposedToSection))
        {
            bool toSectionExists = await context.Sections.AsNoTracking().IgnoreQueryFilters()
                .AnyAsync(s => s.SectionCode == request.ProposedToSection && s.SchoolYear == request.SchoolYear && s.CycleCode == request.CycleCode && s.DeletedAt == null, ct)
                .ConfigureAwait(false);

            if (!toSectionExists)
            {
                throw new StudentValidationException(
                    $"القسم الهدف '{request.ProposedToSection}' غير موجود في الأقسام الرسمية لهذه السنة الدراسية والسلك.");
            }
        }

        RequireTrackedStateMatchesTrusted(context, student, targetMovement, request);

        // Load tracked entities
        StudentMovement trackedMovement = await context.StudentMovements
            .SingleAsync(m => m.Id == targetMovement.Id, ct)
            .ConfigureAwait(false);

        Student trackedStudent = await context.Students
            .SingleAsync(s => s.Id == student.Id, ct)
            .ConfigureAwait(false);

        PropertyValues beforeMovement = context.Entry(trackedMovement).CurrentValues.Clone();
        PropertyValues beforeStudent = context.Entry(trackedStudent).CurrentValues.Clone();

        using StudentMovementCorrectionPlan plan = await StudentMovementCorrectionPlan.EnterAsync(
            context, trackedMovement, trackedStudent, beforeMovement, beforeStudent, request, confirmation, ct)
            .ConfigureAwait(false);
        plan.Activate();

        // Derive write decisions from trusted persisted state, not from the
        // request's Expected versus Proposed pair. Expected descriptors were
        // validated equal to trusted rows above, so for genuine callers these
        // agree with HasMovementChanges/HasStudentChanges; forged baselines
        // cannot suppress or fabricate writes.
        bool movementChanged = request.ProposedMovementType != targetMovement.MovementType
            || !string.Equals(request.ProposedFromSection, targetMovement.FromSection, StringComparison.Ordinal)
            || !string.Equals(request.ProposedToSection, targetMovement.ToSection, StringComparison.Ordinal)
            || request.ProposedMovementDate != targetMovement.MovementDate
            || !string.Equals(request.ProposedNotes, targetMovement.Notes, StringComparison.Ordinal);
        bool studentChanged = sectionChanged || statusChanged;

        if (movementChanged)
        {
            trackedMovement.MovementType = request.ProposedMovementType;
            trackedMovement.FromSection = request.ProposedFromSection;
            trackedMovement.ToSection = request.ProposedToSection;
            trackedMovement.MovementDate = request.ProposedMovementDate;
            trackedMovement.Notes = request.ProposedNotes;
        }

        if (studentChanged)
        {
            if (sectionChanged)
            {
                trackedStudent.Section = request.ProposedStudentSection;
            }
            if (statusChanged)
            {
                trackedStudent.Status = request.ProposedStudentStatus;
            }
        }

        // Phase 1 save: update entity rows
        plan.RequirePendingEffectsUnchanged();
        await context.SaveChangesAsync(ct).ConfigureAwait(false);

        // Phase 2: insert single compact audit entry with legitimate timestamps and truthful paired evidence
        DateTime? movementUpdatedAt = movementChanged ? trackedMovement.UpdatedAt : null;
        DateTime? studentUpdatedAt = studentChanged ? trackedStudent.UpdatedAt : null;
        DateTime auditTime = movementChanged
            ? movementUpdatedAt!.Value
            : (studentChanged ? studentUpdatedAt!.Value : context.UtcNow);

        plan.SetPhase(StudentMovementCorrectionPhase.InsertingAudit);
        plan.InitializeAudit(auditTime, movementUpdatedAt, studentUpdatedAt);
        context.AuditLog.Add(plan.Audit);

        plan.RequirePendingEffectsUnchanged();
        await context.SaveChangesAsync(ct).ConfigureAwait(false);

        // Full completion check
        await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
    }

    private static void RequireNoPendingChanges(Pencil2DbContext context)
    {
        if (context.ChangeTracker.Entries().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The database context contains unrelated pending changes.");
        }
    }

    private static void RequireTrackedStateMatchesTrusted(
        Pencil2DbContext context, Student trustedStudent, StudentMovement trustedMovement, StudentMovementCorrectionRequest request)
    {
        EntityEntry<Student>? studentEntry = context.ChangeTracker.Entries<Student>()
            .FirstOrDefault(e => e.Entity.Id == trustedStudent.Id);

        if (studentEntry is not null)
        {
            if (studentEntry.State != EntityState.Unchanged)
            {
                throw new InvalidOperationException("The student entity is already modified in the change tracker.");
            }

            foreach (var prop in studentEntry.OriginalValues.Properties)
            {
                object? trustedValue = context.Entry(trustedStudent).Property(prop.Name).CurrentValue;
                if (!Equals(studentEntry.OriginalValues[prop.Name], trustedValue))
                {
                    throw new InvalidOperationException("Tracked student original values do not match trusted state.");
                }
                if (!Equals(studentEntry.CurrentValues[prop.Name], trustedValue))
                {
                    throw new InvalidOperationException("Tracked student current values do not match trusted state.");
                }
            }
        }

        EntityEntry<StudentMovement>? movementEntry = context.ChangeTracker.Entries<StudentMovement>()
            .FirstOrDefault(e => e.Entity.Id == trustedMovement.Id);

        if (movementEntry is not null)
        {
            if (movementEntry.State != EntityState.Unchanged)
            {
                throw new InvalidOperationException("The movement entity is already modified in the change tracker.");
            }

            foreach (var prop in movementEntry.OriginalValues.Properties)
            {
                object? trustedValue = context.Entry(trustedMovement).Property(prop.Name).CurrentValue;
                if (!Equals(movementEntry.OriginalValues[prop.Name], trustedValue))
                {
                    throw new InvalidOperationException("Tracked movement original values do not match trusted state.");
                }
                if (!Equals(movementEntry.CurrentValues[prop.Name], trustedValue))
                {
                    throw new InvalidOperationException("Tracked movement current values do not match trusted state.");
                }
            }
        }
    }
}
