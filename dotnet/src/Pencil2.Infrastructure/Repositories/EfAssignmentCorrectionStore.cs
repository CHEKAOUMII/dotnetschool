using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfAssignmentCorrectionStore : IAssignmentCorrectionStore
{
    private readonly AmbientDbScope _ambientScope;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IActorProvider _actorProvider;
    private readonly TimeProvider _clock;

    public EfAssignmentCorrectionStore(
        AmbientDbScope ambientScope,
        IUnitOfWork unitOfWork,
        IActorProvider actorProvider,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(ambientScope);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(actorProvider);
        _ambientScope = ambientScope;
        _unitOfWork = unitOfWork;
        _actorProvider = actorProvider;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<AssignmentCorrectionSnapshot?> ReadSnapshotAsync(
        int assignmentId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        TeacherTeachingAssignment? row = await context.Set<TeacherTeachingAssignment>().AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == assignmentId, ct)
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        Teacher? teacher = await context.Teachers.AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == row.TeacherId && t.SchoolYear == row.SchoolYear, ct)
            .ConfigureAwait(false);

        string teacherName = teacher?.FullName ?? string.Empty;
        string stateHash = AssignmentCorrection.Fingerprint(row);

        return new AssignmentCorrectionSnapshot(row, teacherName, stateHash);
    }

    public Task CorrectAsync(AssignmentCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AssignmentCorrection.Validate(request);

        return _unitOfWork.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _ambientScope.Lease();
            await RuleRevisionPublisher.InTransactionAsync(
                lease.Context, async () =>
                {
                    await ApplyAsync(lease.Context, _actorProvider, _clock, request, token).ConfigureAwait(false);
                    return true;
                }, token).ConfigureAwait(false);
        }, ct);
    }

    private static async Task ApplyAsync(
        Pencil2DbContext context,
        IActorProvider actorProvider,
        TimeProvider clock,
        AssignmentCorrectionRequest request,
        CancellationToken ct)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Assignment correction requires a confirmed operation.");
        confirmation.RequireValid();

        ActorContext actor = actorProvider.Current;
        if (!AssignmentReviewService.IsManager(actor))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "لا تملك صلاحية مراجعة تعيينات الأساتذة");
        }

        // Revalidate known, active and supported destination cycles in real catalog
        bool sourceSupported = await context.Cycles.AsNoTracking()
            .AnyAsync(c => c.Code == request.SourceCycleCode && c.IsActive && c.DeletedAt == null, ct)
            .ConfigureAwait(false);
        if (!sourceSupported)
        {
            throw new BusinessRuleException(
                "السلك المصدر للتعيين غير مدعوم في المؤسسة",
                AffiliationErrors.UnknownCycle);
        }

        bool targetSupported = await context.Cycles.AsNoTracking()
            .AnyAsync(c => c.Code == request.TargetCycleCode && c.IsActive && c.DeletedAt == null, ct)
            .ConfigureAwait(false);
        if (!targetSupported)
        {
            throw new BusinessRuleException(
                "السلك المستهدف للتعيين غير مدعوم في المؤسسة",
                AffiliationErrors.UnknownCycle);
        }

        TeacherTeachingAssignment? existing = await context.Set<TeacherTeachingAssignment>()
            .SingleOrDefaultAsync(a => a.Id == request.AssignmentId && a.SchoolYear == request.SchoolYear, ct)
            .ConfigureAwait(false);

        if (existing is null)
        {
            throw Conflict();
        }

        CycleAccess.RequireActorCycle(actor, existing.CycleCode);
        CycleAccess.RequireActorCycle(actor, request.TargetCycleCode);

        Teacher? teacher = await context.Teachers
            .SingleOrDefaultAsync(t => t.Id == existing.TeacherId && t.SchoolYear == request.SchoolYear, ct)
            .ConfigureAwait(false);

        if (teacher is null || teacher.DeletedAt is not null)
        {
            throw Conflict();
        }

        var persisted = await context.Entry(existing).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (persisted?.ToObject() is not TeacherTeachingAssignment original
            || original.Id != existing.Id
            || original.SchoolYear != request.SchoolYear
            || original.CycleCode != request.SourceCycleCode
            || AssignmentCorrection.Fingerprint(original) != request.ExpectedStateHash)
        {
            throw Conflict();
        }

        if (string.Equals(original.Confidence, request.Confidence, StringComparison.Ordinal)
            && string.Equals(original.CycleCode, request.TargetCycleCode, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("لا توجد تغييرات لتصحيحها.", "NO_CHANGES");
        }

        // Both former decision roles are the Directeur now; earlier admin_decision
        // rows stay as they were written.
        string decisionSource = AssignmentDecisionSource.PrincipalDecision;
        int? decidedBy = actor.UserId is > 0 and <= int.MaxValue
            ? (int)actor.UserId
            : null;
        string decidedAt = clock.GetUtcNow().UtcDateTime
            .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        bool isActive = !string.Equals(request.Confidence, AssignmentConfidence.Rejected, StringComparison.Ordinal);

        using (AssignmentCorrectionPlan plan = await AssignmentCorrectionPlan.EnterAsync(
            context, existing, persisted, request, confirmation, decisionSource, decidedBy, decidedAt, ct).ConfigureAwait(false))
        {
            plan.Activate();
            existing.CycleCode = request.TargetCycleCode;
            existing.Confidence = request.Confidence;
            existing.DecisionSource = decisionSource;
            existing.DecidedByUserId = decidedBy;
            existing.DecidedAt = decidedAt;
            existing.IsActive = isActive;

            plan.RegisterModified(existing);
            context.AuditLog.Add(plan.Audit);
            plan.RegisterAudit();

            plan.RequirePendingEffectsUnchanged();

            try
            {
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                throw new BusinessRuleException("تم تعديل هذا التعيين في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
            }
            catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
            {
                throw new BusinessRuleException("تم تعديل هذا التعيين في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
            }

            await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
        }
    }

    private static BusinessRuleException Conflict() =>
        new("تم تعديل هذا التعيين في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
}
