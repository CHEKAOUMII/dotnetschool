using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfGradeCorrectionStore : IGradeCorrectionStore
{
    private readonly AmbientDbScope _ambientScope;
    private readonly IUnitOfWork _unitOfWork;

    public EfGradeCorrectionStore(AmbientDbScope ambientScope, IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(ambientScope);
        _ambientScope = ambientScope;
        _unitOfWork = unitOfWork;
    }

    public async Task<GradeCorrectionSnapshot?> ReadSnapshotAsync(int gradeId, CancellationToken ct = default)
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

        return new GradeCorrectionSnapshot(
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
            record.UpdatedAt,
            GradeCorrection.Fingerprint(record));
    }

    public Task CorrectAsync(GradeCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        GradeCorrection.Validate(request);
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

    private static async Task ApplyAsync(Pencil2DbContext context,
        GradeCorrectionRequest request, CancellationToken ct)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Grade correction requires a confirmed operation.");
        confirmation.RequireValid();
        GradeRecord? grade = await context.Grades.SingleOrDefaultAsync(g => g.Id == request.GradeId, ct);
        if (grade is null)
        {
            throw Conflict();
        }
        var persisted = await context.Entry(grade).GetDatabaseValuesAsync(ct);
        if (persisted?.ToObject() is not GradeRecord original || original.DeletedAt is not null
            || GradeCorrection.Fingerprint(original) != request.ExpectedStateHash
            || original.SchoolYear != request.SchoolYear || original.CycleCode != request.CycleCode
            || original.StudentCode != request.StudentCode || original.Subject != request.Subject
            || original.SubjectCode != request.SubjectCode || original.Assessment != request.Assessment
            || original.Semester != request.Semester || original.Section != request.Section
            || original.Grade != request.ExpectedGrade || original.Absence != request.ExpectedAbsence
            || original.UpdatedAt != request.ExpectedUpdatedAt)
        {
            throw Conflict();
        }
        if (original.Grade == request.ProposedGrade && original.Absence == request.ProposedAbsence)
        {
            throw new BusinessRuleException("لا توجد تغييرات لتصحيحها.", "NO_CHANGES");
        }

        var archivedStudent = await context.Students.AsNoTracking()
            .Where(student => student.Code == request.StudentCode && student.SchoolYear == request.SchoolYear
                && student.CycleCode == request.CycleCode && student.ArchivedAt != null)
            .Select(student => new { student.Id, student.ArchivedAt })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (archivedStudent?.ArchivedAt is DateTime archived)
        {
            throw RosterArchiveException.ForStudent(archivedStudent.Id, request.StudentCode, archived);
        }

        using GradeCorrectionPlan plan = GradeCorrectionPlan.Enter(context, grade, persisted, request, confirmation);
        grade.Grade = request.ProposedGrade;
        grade.Absence = request.ProposedAbsence;
        grade.UpdatedAt = plan.WriteTime;
        context.AuditLog.Add(plan.Audit);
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

    private static BusinessRuleException Conflict() =>
        new("تم تعديل النقطة أو بياناتها المرجعية؛ يرجى إعادة التحميل.", "CONCURRENT_CHANGE");
}
