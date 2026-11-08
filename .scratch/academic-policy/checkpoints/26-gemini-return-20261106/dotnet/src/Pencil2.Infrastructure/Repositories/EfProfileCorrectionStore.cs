using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Profile;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfProfileCorrectionStore : IProfileCorrectionStore
{
    private readonly AmbientDbScope _ambientScope;
    private readonly IUnitOfWork _unitOfWork;

    public EfProfileCorrectionStore(AmbientDbScope ambientScope, IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(ambientScope);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _ambientScope = ambientScope;
        _unitOfWork = unitOfWork;
    }

    public async Task<ProfileCorrectionSnapshot?> ReadSnapshotAsync(
        string studentCode, string schoolYear, string cycleCode, string tabKey, CancellationToken ct = default)
    {
        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        Student? student = await context.Students.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Code == studentCode && s.SchoolYear == schoolYear && s.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);

        if (student is null)
        {
            return null;
        }

        StudentProfileData? row = await context.StudentProfileData.AsNoTracking()
            .SingleOrDefaultAsync(x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.CycleCode == cycleCode && x.TabKey == tabKey, ct)
            .ConfigureAwait(false);

        if (row is not null)
        {
            string stateHash = ProfileCorrection.Fingerprint(row);
            return new ProfileCorrectionSnapshot(
                student.Id,
                studentCode,
                student.FullName,
                schoolYear,
                cycleCode,
                tabKey,
                Exists: true,
                row.Id,
                row.DataJson,
                row.UpdatedBy,
                row.CreatedAt,
                row.UpdatedAt,
                stateHash);
        }

        string absentHash = ProfileCorrection.FingerprintAbsent(student.Id, studentCode, schoolYear, cycleCode, tabKey);
        return new ProfileCorrectionSnapshot(
            student.Id,
            studentCode,
            student.FullName,
            schoolYear,
            cycleCode,
            tabKey,
            Exists: false,
            null,
            null,
            null,
            null,
            null,
            absentHash);
    }

    public Task CorrectAsync(ProfileCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ProfileCorrection.Validate(request);

        return _unitOfWork.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _ambientScope.Lease();
            await Pencil2.Infrastructure.Data.StageRules.RuleRevisionPublisher.InTransactionAsync(
                lease.Context, async () =>
                {
                    await ApplyAsync(lease.Context, request, token).ConfigureAwait(false);
                    return true;
                }, token).ConfigureAwait(false);
        }, ct);
    }

    private static async Task ApplyAsync(Pencil2DbContext context, ProfileCorrectionRequest request, CancellationToken ct)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Profile correction requires a confirmed operation.");
        confirmation.RequireValid();

        Student? student = await context.Students
            .SingleOrDefaultAsync(s => s.Code == request.StudentCode
                && s.SchoolYear == request.SchoolYear
                && s.CycleCode == request.CycleCode, ct).ConfigureAwait(false);

        if (student is null || student.Id != request.StudentId)
        {
            throw Conflict();
        }

        bool belongsToAnotherCycle = await context.StudentProfileData.AnyAsync(
            x => x.StudentCode == request.StudentCode && x.SchoolYear == request.SchoolYear && x.TabKey == request.TabKey
                && x.CycleCode != request.CycleCode, ct).ConfigureAwait(false);
        if (belongsToAnotherCycle)
        {
            throw new BusinessRuleException("ملف التلميذ لا ينتمي إلى السلك التعليمي النشط", "FOREIGN_CYCLE");
        }

        StudentProfileData? profileData = await context.StudentProfileData
            .SingleOrDefaultAsync(x => x.StudentCode == request.StudentCode
                && x.SchoolYear == request.SchoolYear
                && x.CycleCode == request.CycleCode
                && x.TabKey == request.TabKey, ct).ConfigureAwait(false);

        if (profileData is null)
        {
            string expectedAbsentHash = ProfileCorrection.FingerprintAbsent(
                request.StudentId, request.StudentCode, request.SchoolYear, request.CycleCode, request.TabKey);

            if (request.ExpectedUpdatedAt is not null || request.ExpectedStateHash != expectedAbsentHash)
            {
                throw Conflict();
            }

            profileData = new StudentProfileData
            {
                StudentId = request.StudentId,
                StudentCode = request.StudentCode,
                SchoolYear = request.SchoolYear,
                CycleCode = request.CycleCode,
                TabKey = request.TabKey,
            };

            using ProfileCorrectionPlan plan = ProfileCorrectionPlan.Enter(
                context, profileData, null, request, confirmation, isNew: true);

            profileData.DataJson = request.ProposedDataJson;
            profileData.UpdatedBy = confirmation.ActorId.ToString(CultureInfo.InvariantCulture);
            profileData.CreatedAt = plan.WriteTime;
            profileData.UpdatedAt = plan.WriteTime;

            context.StudentProfileData.Add(profileData);
            plan.RegisterAdded(profileData);
            context.AuditLog.Add(plan.Audit);
            plan.RegisterAudit();

            plan.RequirePendingEffectsUnchanged();

            try
            {
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                throw new BusinessRuleException("تم تعديل هذا التبويب في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
            }
            catch (DbUpdateException ex) when (DbFailureClassifier.Classify(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
            {
                throw new BusinessRuleException("تم تعديل هذا التبويب في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
            }

            await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
            return;
        }

        var persisted = await context.Entry(profileData).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (persisted?.ToObject() is not StudentProfileData original || original.DeletedAt is not null
            || original.Id != profileData.Id
            || original.StudentId != request.StudentId
            || original.StudentCode != request.StudentCode
            || original.SchoolYear != request.SchoolYear
            || original.CycleCode != request.CycleCode
            || original.TabKey != request.TabKey
            || original.UpdatedAt != request.ExpectedUpdatedAt
            || ProfileCorrection.Fingerprint(original) != request.ExpectedStateHash)
        {
            throw Conflict();
        }

        ProfileTabSanitizer.Sanitize(request.TabKey, original.DataJson, out string sanitizedOld);
        if (string.Equals(sanitizedOld, request.ProposedDataJson, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("لا توجد تغييرات لتصحيحها.", "NO_CHANGES");
        }

        using (ProfileCorrectionPlan plan = ProfileCorrectionPlan.Enter(
            context, profileData, persisted, request, confirmation, isNew: false))
        {
            profileData.DataJson = request.ProposedDataJson;
            profileData.UpdatedBy = confirmation.ActorId.ToString(CultureInfo.InvariantCulture);
            profileData.UpdatedAt = plan.WriteTime;

            plan.RegisterModified(profileData);
            context.AuditLog.Add(plan.Audit);
            plan.RegisterAudit();

            plan.RequirePendingEffectsUnchanged();

            try
            {
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                throw new BusinessRuleException("تم تعديل هذا التبويب في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
            }
            catch (DbUpdateException ex) when (DbFailureClassifier.Classify(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
            {
                throw new BusinessRuleException("تم تعديل هذا التبويب في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE", ex);
            }

            await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
        }
    }

    private static BusinessRuleException Conflict() =>
        new("تم تعديل هذا التبويب في جلسة أخرى؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
}
