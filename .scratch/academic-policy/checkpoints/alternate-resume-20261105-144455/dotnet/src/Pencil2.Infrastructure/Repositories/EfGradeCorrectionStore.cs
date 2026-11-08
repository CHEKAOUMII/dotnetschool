using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfGradeCorrectionStore : IGradeCorrectionStore
{
    private readonly AmbientDbScope _ambientScope;

    public EfGradeCorrectionStore(AmbientDbScope ambientScope)
    {
        ArgumentNullException.ThrowIfNull(ambientScope);
        _ambientScope = ambientScope;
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
            record.UpdatedAt);
    }

    public async Task CorrectAsync(GradeCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        GradeRecord? record = await context.Grades
            .SingleOrDefaultAsync(g => g.Id == request.GradeId, ct).ConfigureAwait(false);

        if (record is null)
        {
            throw new BusinessRuleException(
                "لم يعد سجل النقطة موجوداً في قاعدة البيانات.",
                "CONCURRENT_CHANGE");
        }

        if (record.SchoolYear != request.SchoolYear
            || record.CycleCode != request.CycleCode
            || record.StudentCode != request.StudentCode
            || record.Subject != request.Subject
            || record.SubjectCode != request.SubjectCode
            || record.Assessment != request.Assessment
            || record.Semester != request.Semester
            || record.Section != request.Section
            || !Equals(record.Grade, request.ExpectedGrade)
            || !Equals(record.Absence, request.ExpectedAbsence)
            || record.UpdatedAt != request.ExpectedUpdatedAt
            || record.DeletedAt != null)
        {
            throw new BusinessRuleException(
                "تم تعديل النقطة في جلسة أخرى.",
                "CONCURRENT_CHANGE");
        }

        if (Equals(record.Grade, request.ProposedGrade) && Equals(record.Absence, request.ProposedAbsence))
        {
            throw new BusinessRuleException("لا توجد تغييرات لتصحيحها.", "NO_CHANGES");
        }

        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Grade correction requires a confirmed operation.");
        correction.RequireValid();

        using GradeCorrectionPlan plan = GradeCorrectionPlan.Enter(context, request, correction);

        record.Grade = request.ProposedGrade;
        record.Absence = request.ProposedAbsence;
        record.UpdatedAt = context.UtcNow;

        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new BusinessRuleException("تم تعديل النقطة في جلسة أخرى.", "CONCURRENT_CHANGE", ex);
        }

        plan.RequireCompleted();
    }
}
