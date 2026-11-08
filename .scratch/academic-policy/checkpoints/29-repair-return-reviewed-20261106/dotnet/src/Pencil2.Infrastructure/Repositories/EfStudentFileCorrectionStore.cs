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

public sealed class EfStudentFileCorrectionStore : IStudentFileCorrectionStore
{
    private readonly AmbientDbScope _ambientScope;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;

    public EfStudentFileCorrectionStore(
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

    public async Task<StudentFileCorrectionSnapshot?> ReadSnapshotAsync(
        string studentCode, string schoolYear, string cycleCode, string docKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(docKey);

        string trimmedKey = docKey.Trim();

        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        Student? student = await context.Students.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.Code == studentCode && s.SchoolYear == schoolYear && s.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);

        if (student is null || student.DeletedAt is not null)
        {
            return null;
        }

        StudentFile? row = await context.StudentFiles.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(f => f.StudentId == student.Id && f.DocKey == trimmedKey && f.SchoolYear == schoolYear && f.CycleCode == cycleCode && f.DeletedAt == null, ct)
            .ConfigureAwait(false);

        if (row is not null)
        {
            string stateHash = StudentFileCorrection.Fingerprint(row);
            return new StudentFileCorrectionSnapshot(
                student.Id,
                studentCode,
                student.FullName,
                schoolYear,
                cycleCode,
                trimmedKey,
                Exists: true,
                row.Id,
                row.IsPresent,
                row.CreatedAt,
                row.UpdatedAt,
                stateHash);
        }

        string absentHash = StudentFileCorrection.FingerprintAbsent(student.Id, schoolYear, cycleCode, trimmedKey);
        return new StudentFileCorrectionSnapshot(
            student.Id,
            studentCode,
            student.FullName,
            schoolYear,
            cycleCode,
            trimmedKey,
            Exists: false,
            null,
            null,
            null,
            null,
            absentHash);
    }

    public async Task<IReadOnlyList<string>> ListPersistedDocKeysAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        await using DbContextLease lease = _ambientScope.Lease();
        Pencil2DbContext context = lease.Context;

        List<string> keys = await context.StudentFiles.AsNoTracking()
            .Where(f => f.SchoolYear == schoolYear && f.CycleCode == cycleCode && f.DeletedAt == null)
            .Select(f => f.DocKey)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        return keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
    }

    public Task CorrectAsync(StudentFileCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StudentFileCorrection.Validate(request);
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new ArgumentException("Reason is required.", nameof(request));
        }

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
            await RuleRevisionPublisher.InTransactionAsync(
                lease.Context, async () =>
                {
                    await ApplyAsync(lease.Context, request, token).ConfigureAwait(false);
                    return true;
                }, token).ConfigureAwait(false);
        }, ct);
    }

    private static async Task ApplyAsync(Pencil2DbContext context, StudentFileCorrectionRequest request, CancellationToken ct)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Student file correction requires a confirmed operation.");
        confirmation.RequireValid();

        RequireNoPendingChanges(context);

        // Fresh full mapped DB target re-read INSIDE transaction
        Student? student = await context.Students.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.Code == request.StudentCode && s.SchoolYear == request.SchoolYear, ct)
            .ConfigureAwait(false);

        if (student is null || student.Id != request.StudentId || student.CycleCode != request.CycleCode || student.DeletedAt is not null)
        {
            throw new InvalidOperationException("The student record does not match the correction scope.");
        }

        List<StudentFile> candidates = await context.StudentFiles.AsNoTracking().IgnoreQueryFilters()
            .Where(f => f.StudentId == student.Id && f.DocKey == request.DocKey && f.SchoolYear == request.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);

        StudentFile? existingRow = candidates.SingleOrDefault(f => f.DeletedAt is null);

        RequireTrackedStateMatchesTrusted(context, student, existingRow, request);

        if (existingRow is not null)
        {
            if (existingRow.CycleCode != request.CycleCode)
            {
                throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
            }

            string actualHash = StudentFileCorrection.Fingerprint(existingRow);
            if (!string.Equals(actualHash, request.ExpectedStateHash, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The student file was modified concurrently.");
            }

            if (request.ExpectedUpdatedAt.HasValue && existingRow.UpdatedAt != request.ExpectedUpdatedAt.Value)
            {
                throw new InvalidOperationException("The student file timestamp does not match expectations.");
            }

            if (existingRow.IsPresent == request.ProposedIsPresent)
            {
                throw new BusinessRuleException("لا توجد تغييرات لتصحيحها.", "NO_CHANGES");
            }

            StudentFile targetRow = await context.StudentFiles
                .SingleAsync(f => f.Id == existingRow.Id, ct).ConfigureAwait(false);

            PropertyValues beforeValues = context.Entry(targetRow).OriginalValues.Clone();
            targetRow.IsPresent = request.ProposedIsPresent;

            using StudentFileCorrectionPlan plan = await StudentFileCorrectionPlan.EnterAsync(
                context, targetRow, beforeValues, request, confirmation, isNew: false, ct).ConfigureAwait(false);

            plan.RequirePendingEffectsUnchanged();
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
        }
        else
        {
            string expectedAbsentHash = StudentFileCorrection.FingerprintAbsent(
                request.StudentId, request.SchoolYear, request.CycleCode, request.DocKey);
            if (!string.Equals(expectedAbsentHash, request.ExpectedStateHash, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The absent student file hash does not match expectations.");
            }

            if (request.ExpectedUpdatedAt.HasValue)
            {
                throw new InvalidOperationException("Absent student file cannot carry expected update timestamp.");
            }

            var newRow = new StudentFile
            {
                StudentId = student.Id,
                DocKey = request.DocKey,
                IsPresent = request.ProposedIsPresent,
                SchoolYear = request.SchoolYear,
                CycleCode = request.CycleCode,
            };

            context.StudentFiles.Add(newRow);

            using StudentFileCorrectionPlan plan = await StudentFileCorrectionPlan.EnterAsync(
                context, newRow, persisted: null, request, confirmation, isNew: true, ct).ConfigureAwait(false);

            plan.RequirePendingEffectsUnchanged();
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            await plan.RequireCompletedAsync(ct).ConfigureAwait(false);
        }
    }

    private static void RequireNoPendingChanges(Pencil2DbContext context)
    {
        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException(
                "The student file correction cannot run with pending changes in the same unit of work.");
        }
    }

    private static void RequireTrackedStateMatchesTrusted(
        Pencil2DbContext context,
        Student trustedStudent,
        StudentFile? trustedLiveRow,
        StudentFileCorrectionRequest request)
    {
        foreach (EntityEntry<Student> entry in context.ChangeTracker.Entries<Student>())
        {
            if (entry.State != EntityState.Unchanged)
            {
                throw new InvalidOperationException("Tracked student has pending changes.");
            }

            Student s = entry.Entity;
            if (s.Id == trustedStudent.Id)
            {
                if (s.Code != trustedStudent.Code
                    || s.SchoolYear != trustedStudent.SchoolYear
                    || s.CycleCode != trustedStudent.CycleCode
                    || s.FullName != trustedStudent.FullName
                    || s.Section != trustedStudent.Section
                    || s.Status != trustedStudent.Status
                    || s.DeletedAt != trustedStudent.DeletedAt)
                {
                    throw new InvalidOperationException("Tracked student does not match database state.");
                }
            }
            else if (s.Code == request.StudentCode && s.SchoolYear == request.SchoolYear)
            {
                throw new InvalidOperationException("Tracked student conflict detected.");
            }
        }

        foreach (EntityEntry<StudentFile> entry in context.ChangeTracker.Entries<StudentFile>())
        {
            if (entry.State != EntityState.Unchanged)
            {
                throw new InvalidOperationException("Tracked student file has pending changes.");
            }

            StudentFile f = entry.Entity;
            if (trustedLiveRow is not null && f.Id == trustedLiveRow.Id)
            {
                if (f.StudentId != trustedLiveRow.StudentId
                    || f.DocKey != trustedLiveRow.DocKey
                    || f.IsPresent != trustedLiveRow.IsPresent
                    || f.SchoolYear != trustedLiveRow.SchoolYear
                    || f.CycleCode != trustedLiveRow.CycleCode
                    || f.CreatedAt != trustedLiveRow.CreatedAt
                    || f.UpdatedAt != trustedLiveRow.UpdatedAt
                    || f.DeletedAt != trustedLiveRow.DeletedAt
                    || !Equals(entry.OriginalValues[nameof(StudentFile.IsPresent)], trustedLiveRow.IsPresent)
                    || !Equals(entry.OriginalValues[nameof(StudentFile.UpdatedAt)], trustedLiveRow.UpdatedAt))
                {
                    throw new InvalidOperationException("Tracked student file contains forged or stale values.");
                }
            }
            else if (f.StudentId == request.StudentId && f.DocKey == request.DocKey && f.SchoolYear == request.SchoolYear && f.DeletedAt is null)
            {
                throw new InvalidOperationException("Unexpected tracked live student file detected.");
            }
        }
    }
}
