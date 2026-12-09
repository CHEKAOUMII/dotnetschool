using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfWorkCertificateRepository(AmbientDbScope scope)
    : IWorkCertificateRepository
{
    public async Task<IReadOnlyList<WorkCertificate>> ListAsync(string schoolYear, CancellationToken ct)
    {
        await using DbContextLease lease = scope.Lease();
        Pencil2DbContext db = lease.Context;
        return await db.WorkCertificates.AsNoTracking().Where(row => row.SchoolYear == schoolYear)
            .OrderByDescending(row => row.Number).ThenBy(row => row.Language)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> NextNumberAsync(string schoolYear, CancellationToken ct)
    {
        await using DbContextLease lease = scope.Lease();
        Pencil2DbContext db = lease.Context;
        int? last = await db.WorkCertificates.IgnoreQueryFilters().Where(row => row.SchoolYear == schoolYear)
            .MaxAsync(row => (int?)row.Number, ct).ConfigureAwait(false);
        return (last ?? 0) >= WorkCertificate.MaxNumber ? WorkCertificate.MaxNumber : (last ?? 0) + 1;
    }

    public async Task<WorkCertificate> IssueAsync(WorkCertificate certificate, CancellationToken ct)
    {
        await using DbContextLease lease = scope.Lease();
        Pencil2DbContext db = lease.Context;
        // The application unit serializes this read and insert with other issuances.
        // Both language variants must refer to the same employee and issue date.
        if (!scope.HasActiveUnit)
        {
            throw new InvalidOperationException("Issuing a work certificate requires a transaction.");
        }
        List<WorkCertificate> existing = await db.WorkCertificates.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.SchoolYear == certificate.SchoolYear && row.Number == certificate.Number)
            .ToListAsync(ct).ConfigureAwait(false);

        if (existing.Any(row => row.TeacherId != certificate.TeacherId || row.IssueDate != certificate.IssueDate))
        {
            throw new BusinessRuleException("رقم الشهادة مستخدم لموظف أو تاريخ آخر. اختر رقمًا جديدًا.");
        }

        if (existing.SingleOrDefault(row => row.Language == certificate.Language) is { } issued)
        {
            if (issued.DeletedAt.HasValue)
            {
                throw new BusinessRuleException("حُذفت شهادة بهذا الرقم واللغة. اختر رقمًا جديدًا.");
            }

            throw new BusinessRuleException("توجد شهادة مسجلة بهذا الرقم واللغة. يمكنك معاينتها من السجل أو إصدار شهادة برقم جديد.");
        }

        db.WorkCertificates.Add(certificate);
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) == DbFailure.Duplicate)
        {
            throw new BusinessRuleException("رقم الشهادة مستخدم مسبقًا. اختر رقمًا جديدًا.", innerException: ex);
        }
        return certificate;
    }

    public async Task RemoveAsync(string schoolYear, IReadOnlyList<int> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = scope.Lease();
        Pencil2DbContext db = lease.Context;
        List<WorkCertificate> rows = await db.WorkCertificates
            .Where(row => row.SchoolYear == schoolYear && ids.Contains(row.Id))
            .ToListAsync(ct).ConfigureAwait(false);
        db.WorkCertificates.RemoveRange(rows);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
