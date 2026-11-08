using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfAffiliationCorrectionStore : IAffiliationCorrectionStore
{
    private readonly AmbientDbScope _ambientScope;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAffiliationRepository _repo;

    public EfAffiliationCorrectionStore(
        AmbientDbScope ambientScope,
        IUnitOfWork unitOfWork,
        IAffiliationRepository repo)
    {
        ArgumentNullException.ThrowIfNull(ambientScope);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(repo);
        _ambientScope = ambientScope;
        _unitOfWork = unitOfWork;
        _repo = repo;
    }

    public async Task<AffiliationCorrectionSnapshot?> ReadSnapshotAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        Teacher? teacher = await context.Teachers.AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == teacherId && t.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);

        if (teacher is null || teacher.DeletedAt is not null)
        {
            return null;
        }

        TeacherCycleAffiliation? row = await context.TeacherCycleAffiliations.AsNoTracking()
            .SingleOrDefaultAsync(a => a.TeacherId == teacherId && a.SchoolYear == schoolYear && a.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);

        if (row is not null)
        {
            string stateHash = AffiliationCorrection.Fingerprint(row);
            return new AffiliationCorrectionSnapshot(
                teacherId,
                teacher.FullName,
                schoolYear,
                cycleCode,
                Exists: true,
                row.Id,
                row.Source,
                row.IsActive,
                row.Reason,
                row.Note,
                stateHash);
        }

        string absentHash = AffiliationCorrection.FingerprintAbsent(teacherId, schoolYear, cycleCode);
        return new AffiliationCorrectionSnapshot(
            teacherId,
            teacher.FullName,
            schoolYear,
            cycleCode,
            Exists: false,
            null,
            null,
            true,
            null,
            null,
            absentHash);
    }

    public Task CorrectAsync(AffiliationCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AffiliationCorrection.Validate(request);

        return _unitOfWork.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _ambientScope.Lease();
            await RuleRevisionPublisher.InTransactionAsync(
                lease.Context, async () =>
                {
                    await ApplyAsync(lease.Context, _repo, request, token).ConfigureAwait(false);
                    return true;
                }, token).ConfigureAwait(false);
        }, ct);
    }

    private static async Task ApplyAsync(
        Pencil2DbContext context,
        IAffiliationRepository repo,
        AffiliationCorrectionRequest request,
        CancellationToken ct)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Affiliation correction requires a confirmed operation.");
        confirmation.RequireValid();

        Teacher? teacher = await context.Teachers
            .SingleOrDefaultAsync(t => t.Id == request.TeacherId && t.SchoolYear == request.SchoolYear, ct)
            .ConfigureAwait(false);

        if (teacher is null || teacher.DeletedAt is not null)
        {
            throw Conflict();
        }

        if (!await repo.IsKnownCycleAsync(request.CycleCode, ct).ConfigureAwait(false))
        {
            throw new BusinessRuleException("السلك التعليمي غير معروف", AffiliationErrors.UnknownCycle);
        }

        if (!await repo.IsInstitutionCycleAsync(request.CycleCode, ct).ConfigureAwait(false))
        {
            throw new BusinessRuleException("السلك غير مضاف إلى المؤسسة", AffiliationErrors.CycleNotInInstitution);
        }

        TeacherCycleAffiliation? existing = await context.TeacherCycleAffiliations
            .SingleOrDefaultAsync(a => a.TeacherId == request.TeacherId
                && a.SchoolYear == request.SchoolYear
                && a.CycleCode == request.CycleCode, ct).ConfigureAwait(false);

        if (request.ShouldExist)
        {
            if (existing is null)
            {
                string expectedAbsentHash = AffiliationCorrection.FingerprintAbsent(
                    request.TeacherId, request.SchoolYear, request.CycleCode);

                if (request.ExpectedStateHash != expectedAbsentHash)
                {
                    throw Conflict();
                }

                var newAffiliation = new TeacherCycleAffiliation
                {
                    TeacherId = request.TeacherId,
                    SchoolYear = request.SchoolYear,
                    CycleCode = request.CycleCode,
                    Source = AffiliationSource.Manual,
                    IsActive = request.IsActive,
                    Reason = null,
                    Note = request.Note,
                };

                using AffiliationCorrectionPlan plan = AffiliationCorrectionPlan.Enter(
                    context, newAffiliation, null, request, confirmation, AffiliationCorrectionAction.Created);

                context.TeacherCycleAffiliations.Add(newAffiliation);
                plan.RegisterAdded(newAffiliation);
                context.AuditLog.Add(plan.Audit);
                plan.RegisterAudit();

                plan.RequirePendingEffectsUnchanged();

                try
                {
                    await context.SaveChangesAsync(ct).ConfigureAwait(false);
                }
                catch (DbUpdateConcurrencyException ex)
                {
                    throw new BusinessRuleException("تم تعديل هذا الانتماء في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
                }
                catch (DbUpdateException ex) when (DbFailureClassifier.Classify(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
                {
                    throw new BusinessRuleException("تم تعديل هذا الانتماء في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
                }

                await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
                return;
            }

            if (existing.Source != AffiliationSource.Manual)
            {
                throw new BusinessRuleException("لا يمكن تعديل أو حذف انتماء وزاري", AffiliationErrors.AffiliationNotManual);
            }

            var persisted = await context.Entry(existing).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
            if (persisted?.ToObject() is not TeacherCycleAffiliation original
                || original.Id != existing.Id
                || original.TeacherId != request.TeacherId
                || original.SchoolYear != request.SchoolYear
                || original.CycleCode != request.CycleCode
                || original.Source != AffiliationSource.Manual
                || AffiliationCorrection.Fingerprint(original) != request.ExpectedStateHash)
            {
                throw Conflict();
            }

            if (original.IsActive == request.IsActive
                && string.Equals(original.Note, request.Note, StringComparison.Ordinal))
            {
                throw new BusinessRuleException("لا توجد تغييرات لتصحيحها.", "NO_CHANGES");
            }

            using (AffiliationCorrectionPlan plan = AffiliationCorrectionPlan.Enter(
                context, existing, persisted, request, confirmation, AffiliationCorrectionAction.Modified))
            {
                existing.IsActive = request.IsActive;
                existing.Note = request.Note;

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
                    throw new BusinessRuleException("تم تعديل هذا الانتماء في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
                }
                catch (DbUpdateException ex) when (DbFailureClassifier.Classify(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
                {
                    throw new BusinessRuleException("تم تعديل هذا الانتماء في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
                }

                await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
                return;
            }
        }

        // Removal (ShouldExist == false)
        if (existing is null)
        {
            throw Conflict();
        }

        if (existing.Source != AffiliationSource.Manual)
        {
            throw new BusinessRuleException("لا يمكن تعديل أو حذف انتماء وزاري", AffiliationErrors.AffiliationNotManual);
        }

        var persistedDelete = await context.Entry(existing).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (persistedDelete?.ToObject() is not TeacherCycleAffiliation originalDelete
            || originalDelete.Id != existing.Id
            || originalDelete.TeacherId != request.TeacherId
            || originalDelete.SchoolYear != request.SchoolYear
            || originalDelete.CycleCode != request.CycleCode
            || originalDelete.Source != AffiliationSource.Manual
            || AffiliationCorrection.Fingerprint(originalDelete) != request.ExpectedStateHash)
        {
            throw Conflict();
        }

        using (AffiliationCorrectionPlan plan = AffiliationCorrectionPlan.Enter(
            context, existing, persistedDelete, request, confirmation, AffiliationCorrectionAction.Deleted))
        {
            context.TeacherCycleAffiliations.Remove(existing);
            plan.RegisterDeleted(existing);
            context.AuditLog.Add(plan.Audit);
            plan.RegisterAudit();

            plan.RequirePendingEffectsUnchanged();

            try
            {
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                throw new BusinessRuleException("تم تعديل هذا الانتماء في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
            }
            catch (DbUpdateException ex) when (DbFailureClassifier.Classify(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
            {
                throw new BusinessRuleException("تم تعديل هذا الانتماء في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
            }

            await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
        }
    }

    private static BusinessRuleException Conflict() =>
        new("تم تعديل هذا الانتماء في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
}
