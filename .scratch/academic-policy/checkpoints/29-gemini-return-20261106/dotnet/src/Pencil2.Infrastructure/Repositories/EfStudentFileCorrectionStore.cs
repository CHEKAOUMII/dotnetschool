using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfStudentFileCorrectionStore : IStudentFileCorrectionStore
{
    private readonly AmbientDbScope _ambientScope;
    private readonly IUnitOfWork _unitOfWork;

    public EfStudentFileCorrectionStore(AmbientDbScope ambientScope, IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(ambientScope);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _ambientScope = ambientScope;
        _unitOfWork = unitOfWork;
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

        Student? student = await context.Students.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Code == studentCode && s.SchoolYear == schoolYear && s.CycleCode == cycleCode, ct)
            .ConfigureAwait(false);

        if (student is null)
        {
            return null;
        }

        StudentFile? row = await context.StudentFiles.AsNoTracking()
            .SingleOrDefaultAsync(f => f.StudentId == student.Id && f.DocKey == trimmedKey && f.SchoolYear == schoolYear && f.CycleCode == cycleCode, ct)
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

        return await context.StudentFiles.AsNoTracking()
            .Where(f => f.SchoolYear == schoolYear && f.CycleCode == cycleCode)
            .Select(f => f.DocKey)
            .Distinct()
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public Task CorrectAsync(StudentFileCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StudentFileCorrection.Validate(request);
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new ArgumentException("Reason is required.", nameof(request));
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

        Student? student = await context.Students
            .SingleOrDefaultAsync(s => s.Code == request.StudentCode
                && s.SchoolYear == request.SchoolYear
                && s.CycleCode == request.CycleCode, ct).ConfigureAwait(false);

        if (student is null || student.Id != request.StudentId)
        {
            throw new InvalidOperationException("The student record does not match the correction scope.");
        }

        bool belongsToAnotherCycle = await context.Students.AnyAsync(
            s => s.Code == request.StudentCode && s.SchoolYear == request.SchoolYear && s.CycleCode != request.CycleCode, ct)
            .ConfigureAwait(false);

        if (belongsToAnotherCycle)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        StudentFile? existingRow = await context.StudentFiles
            .SingleOrDefaultAsync(f => f.StudentId == student.Id
                && f.DocKey == request.DocKey
                && f.SchoolYear == request.SchoolYear
                && f.CycleCode == request.CycleCode, ct).ConfigureAwait(false);

        if (existingRow is not null)
        {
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
                throw new InvalidOperationException("The proposed status is identical to current status.");
            }

            PropertyValues beforeValues = context.Entry(existingRow).OriginalValues.Clone();
            existingRow.IsPresent = request.ProposedIsPresent;

            using StudentFileCorrectionPlan plan = await StudentFileCorrectionPlan.EnterAsync(
                context, existingRow, beforeValues, request, confirmation, isNew: false, ct).ConfigureAwait(false);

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
}
