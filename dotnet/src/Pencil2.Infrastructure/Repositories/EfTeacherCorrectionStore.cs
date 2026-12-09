using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfTeacherCorrectionStore(AmbientDbScope scope) : ITeacherCorrectionStore
{
    public async Task<TeacherCorrectionSnapshot?> ReadAsync(int teacherId, CancellationToken ct = default)
    {
        await using DbContextLease lease = scope.Lease();
        Teacher? teacher = await lease.Context.Teachers.AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == teacherId, ct).ConfigureAwait(false);
        return teacher is null ? null : new TeacherCorrectionSnapshot(teacher.Id, teacher.SchoolYear,
            teacher.UpdatedAt, TeacherCorrectionEffects.Cycles(lease.Context, teacher.Id, teacher.SchoolYear))
        {
            FunctionCode = teacher.FunctionCode
        };
    }

    public async Task UpdateAsync(TeacherCorrectionRequest request, CancellationToken ct = default)
    {
        await using DbContextLease lease = scope.Lease();
        Teacher? teacher = await lease.Context.Teachers.SingleOrDefaultAsync(
            row => row.Id == request.TeacherId && row.SchoolYear == request.Fields.SchoolYear, ct).ConfigureAwait(false);
        if (teacher is null || teacher.UpdatedAt != request.ExpectedUpdatedAt)
        {
            throw TeacherPprConstraint.CreateConcurrentChange();
        }

        teacher.FullName = request.Fields.FullName;
        teacher.Ppr = request.Fields.Ppr;
        teacher.Subject = request.Fields.Subject;
        teacher.FunctionCode = request.Fields.FunctionCode;
        if (request.FunctionMetadata is { } function)
        {
            teacher.FunctionTitle = function.FunctionTitle;
            teacher.ScopeType = function.ScopeType;
        }
        teacher.Phone = request.Fields.Phone;
        teacher.Email = request.Fields.Email;
        if (!lease.Context.ChangeTracker.HasChanges())
        {
            throw new BusinessRuleException("لا توجد تغييرات لتصحيحها.", "NO_CHANGES");
        }

        await TeacherPprConstraint.SaveChangesAsync(lease.Context, ct).ConfigureAwait(false);
    }
}
