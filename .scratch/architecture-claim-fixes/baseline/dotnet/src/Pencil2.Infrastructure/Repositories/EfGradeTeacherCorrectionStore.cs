using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfGradeTeacherCorrectionStore : IGradeTeacherCorrectionStore
{
    private readonly AmbientDbScope _ambientScope;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IActorProvider _actor;
    private readonly TimeProvider _clock;

    public EfGradeTeacherCorrectionStore(
        AmbientDbScope ambientScope,
        IUnitOfWork unitOfWork,
        IActorProvider actor,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(ambientScope);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(actor);
        _ambientScope = ambientScope;
        _unitOfWork = unitOfWork;
        _actor = actor;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<GradeTeacherCorrectionSnapshot?> ReadSnapshotAsync(int gradeId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        GradeRecord? record = await context.Grades.AsNoTracking()
            .SingleOrDefaultAsync(g => g.Id == gradeId, ct).ConfigureAwait(false);

        if (record is null)
        {
            return null;
        }

        string studentName = string.Empty;
        if (!string.IsNullOrWhiteSpace(record.StudentCode))
        {
            studentName = await context.Students.AsNoTracking()
                .Where(s => s.Code == record.StudentCode && s.SchoolYear == record.SchoolYear && s.CycleCode == record.CycleCode)
                .Select(s => s.FullName)
                .FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? string.Empty;
        }

        return new GradeTeacherCorrectionSnapshot(
            record.Id,
            record.SchoolYear,
            record.CycleCode ?? string.Empty,
            record.StudentCode,
            studentName,
            record.Subject,
            record.SubjectCode,
            record.Assessment,
            record.Semester,
            record.Section,
            record.Grade,
            record.Absence,
            record.TeacherId,
            record.TeacherName,
            record.TeacherResolution,
            record.UpdatedAt,
            GradeTeacherCorrection.Fingerprint(record));
    }

    public async Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        var affiliations = await context.TeacherCycleAffiliations.AsNoTracking()
            .Where(a => a.SchoolYear == schoolYear && a.CycleCode == cycleCode && a.IsActive)
            .ToListAsync(ct).ConfigureAwait(false);

        var affiliatedTeacherIds = affiliations
            .Select(a => a.TeacherId)
            .Distinct()
            .ToHashSet();

        var teachers = await context.Teachers.AsNoTracking()
            .Where(t => t.SchoolYear == schoolYear && t.Active && affiliatedTeacherIds.Contains(t.Id))
            .OrderBy(t => t.FullName)
            .ToListAsync(ct).ConfigureAwait(false);

        var affiliationMap = affiliations
            .GroupBy(a => a.TeacherId)
            .ToDictionary(g => g.Key, g => g.First().Id);

        return teachers.Select(t => new EligibleTeacherOption(
            t.Id,
            t.FullName,
            t.SpecialtySubject ?? t.Subject,
            schoolYear,
            cycleCode,
            affiliationMap.TryGetValue(t.Id, out int affId) ? affId : 0)).ToList();
    }

    public Task CorrectAsync(GradeTeacherCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        GradeTeacherCorrection.Validate(request);

        // Direct store boundary: independently enforce the genuine historical
        // year from this store's injected clock (GradeService also checks).
        string year = SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        if (string.CompareOrdinal(year, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        return _unitOfWork.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _ambientScope.Lease();
            await Pencil2.Infrastructure.Data.StageRules.RuleRevisionPublisher.InTransactionAsync(
                lease.Context, async () =>
                {
                    await ApplyAsync(lease.Context, request, _actor, _clock, token).ConfigureAwait(false);
                    return true;
                }, token).ConfigureAwait(false);
        }, ct);
    }

    private static async Task ApplyAsync(
        Pencil2DbContext context,
        GradeTeacherCorrectionRequest request,
        IActorProvider actorProvider,
        TimeProvider clock,
        CancellationToken ct)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Grade teacher correction requires a confirmed operation.");
        confirmation.RequireValid();

        ActorContext actor = actorProvider.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, Capability.GradesWrite);
        AccessPolicy.Require(actor, Capability.TeachersWrite);
        if (!AssignmentReviewService.IsManager(actor))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "التصحيح مخصص للمديرين فقط.");
        }

        string cycle = AccessPolicy.RequireCycle(actor);
        if (!string.Equals(cycle, request.CycleCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultCycleRequiredReason,
                AuthorizationErrorCodes.CycleRequired);
        }

        if (actor.UserId != confirmation.ActorId)
        {
            throw new InvalidOperationException("The correction actor does not match the confirmed operation.");
        }

        GradeRecord? grade = await context.Grades.SingleOrDefaultAsync(g => g.Id == request.GradeId, ct).ConfigureAwait(false);
        if (grade is null)
        {
            throw Conflict();
        }

        var persisted = await context.Entry(grade).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (persisted?.ToObject() is not GradeRecord original || original.DeletedAt is not null
            || GradeTeacherCorrection.Fingerprint(original) != request.ExpectedStateHash
            || original.SchoolYear != request.SchoolYear
            || original.CycleCode != request.CycleCode
            || original.StudentCode != request.StudentCode
            || original.Subject != request.Subject
            || original.SubjectCode != request.SubjectCode
            || original.Assessment != request.Assessment
            || original.Semester != request.Semester
            || original.Section != request.Section
            || original.TeacherId != request.ExpectedTeacherId
            || original.TeacherName != request.ExpectedTeacherName
            || original.TeacherResolution != request.ExpectedTeacherResolution
            || original.UpdatedAt != request.ExpectedUpdatedAt)
        {
            throw Conflict();
        }

        if (original.TeacherId == request.ProposedTeacherId
            && string.Equals(original.TeacherName, request.ProposedTeacherName, StringComparison.Ordinal)
            && string.Equals(original.TeacherResolution, GradeTeacherCorrection.ResolvedResolution, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("لا توجد تغييرات لتصحيحها.", "NO_CHANGES");
        }

        // Fresh database verification of target teacher and affiliation
        Teacher? targetTeacher = await context.Teachers.AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == request.ProposedTeacherId && t.SchoolYear == request.SchoolYear && t.Active, ct)
            .ConfigureAwait(false);

        if (targetTeacher is null || !string.Equals(targetTeacher.FullName, request.ProposedTeacherName, StringComparison.Ordinal))
        {
            throw Conflict("المدرس المستهدف غير متاح أو بياناته غير متطابقة.");
        }

        TeacherCycleAffiliation? affiliation = await context.TeacherCycleAffiliations.AsNoTracking()
            .SingleOrDefaultAsync(a => a.TeacherId == targetTeacher.Id && a.SchoolYear == request.SchoolYear && a.CycleCode == request.CycleCode && a.IsActive, ct)
            .ConfigureAwait(false);

        if (affiliation is null)
        {
            throw Conflict("المدرس المستهدف غير منتسب لهذا السلك في هذه السنة.");
        }

        if (targetTeacher.Id != request.ReviewedTarget.TeacherId
            || targetTeacher.FullName != request.ReviewedTarget.TeacherName
            || targetTeacher.SchoolYear != request.ReviewedTarget.SchoolYear
            || targetTeacher.Active != request.ReviewedTarget.Active
            || affiliation.Id != request.ReviewedTarget.AffiliationId
            || affiliation.CycleCode != request.ReviewedTarget.AffiliationCycleCode
            || affiliation.IsActive != request.ReviewedTarget.AffiliationActive)
        {
            throw Conflict("تغيرت بيانات اعتماد الأستاذ المستهدف؛ يرجى إعادة المحاولة.");
        }

        // Change tracker integrity: forged originals AND dirty current values are
        // refused before any overwrite, so caller work is preserved instead of
        // being silently discarded. Unrelated pending work is likewise refused.
        foreach (var prop in persisted.Properties)
        {
            if (!Equals(context.Entry(grade).OriginalValues[prop.Name], persisted[prop.Name])
                || !Equals(context.Entry(grade).CurrentValues[prop.Name], persisted[prop.Name]))
            {
                throw Conflict("تم العبث بالحالة الأصلية أو تعديل الهدف قبل التصحيح.");
            }
        }

        if (context.ChangeTracker.Entries().Any(e => !ReferenceEquals(e.Entity, grade)
            && e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Pending unrelated work in change tracker.");
        }

        using GradeTeacherCorrectionPlan plan = await GradeTeacherCorrectionPlan.EnterAsync(
            context, grade, persisted, request, confirmation, actorProvider, clock, targetTeacher, affiliation, ct).ConfigureAwait(false);
        plan.Activate();

        grade.TeacherId = targetTeacher.Id;
        grade.TeacherName = targetTeacher.FullName;
        grade.TeacherResolution = GradeTeacherCorrection.ResolvedResolution;
        grade.UpdatedAt = plan.WriteTime;

        context.AuditLog.Add(plan.Audit);
        plan.RequirePendingEffectsUnchanged();

        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new BusinessRuleException("تم تعديل النقطة في جلسة أخرى.", "CONCURRENT_CHANGE", ex);
        }

        await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
    }

    private static BusinessRuleException Conflict(string? detail = null) =>
        new(detail ?? "تم تعديل النقطة أو بياناتها المرجعية؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
}
