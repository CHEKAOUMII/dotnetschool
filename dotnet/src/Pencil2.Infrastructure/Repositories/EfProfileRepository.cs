using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfProfileRepository : IProfileRepository
{
    private readonly AmbientDbScope _db;

    public EfProfileRepository(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.StudentProfileData.AsNoTracking()
            .Where(x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.CycleCode == cycleCode)
            .Select(x => new ProfileTabRow(x.TabKey, x.DataJson, x.UpdatedBy, x.UpdatedAt))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<SaveTabOutcome> SaveTabAsync(
        string studentCode, string schoolYear, string cycleCode, string tabKey,
        string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        int? studentId = await db.Students.AsNoTracking()
            .Where(x => x.Code == studentCode && x.SchoolYear == schoolYear && x.CycleCode == cycleCode)
            .Select(x => (int?)x.Id)
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (studentId is null)
        {
            bool existsInOtherCycle = await db.Students.AnyAsync(
                x => x.Code == studentCode && x.SchoolYear == schoolYear, ct).ConfigureAwait(false);
            return new SaveTabOutcome(
                existsInOtherCycle ? SaveTabStatus.ForeignCycle : SaveTabStatus.UnknownStudent,
                null);
        }
        bool belongsToAnotherCycle = await db.StudentProfileData.AnyAsync(
            x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.TabKey == tabKey
                && x.CycleCode != cycleCode, ct).ConfigureAwait(false);
        if (belongsToAnotherCycle)
        {
            return new SaveTabOutcome(SaveTabStatus.ForeignCycle, null);
        }
        var row = await db.StudentProfileData.SingleOrDefaultAsync(
            x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.TabKey == tabKey
                && x.CycleCode == cycleCode, ct).ConfigureAwait(false);

        if ((row is null) != (expectedUpdatedAt is null))
        {
            return new SaveTabOutcome(SaveTabStatus.Conflict, null);
        }

        if (row is not null && expectedUpdatedAt is not null)
        {
            db.Entry(row).Property(r => r.UpdatedAt).OriginalValue = expectedUpdatedAt.Value;
        }
        else
        {
            row = new StudentProfileData
            {
                StudentId = studentId.Value,
                StudentCode = studentCode,
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                TabKey = tabKey,
            };
            db.StudentProfileData.Add(row);
        }

        row.DataJson = sanitizedDataJson;
        row.UpdatedBy = updatedBy;

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new SaveTabOutcome(SaveTabStatus.Saved, row.UpdatedAt);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.Entry(row).State = EntityState.Detached;
            return new SaveTabOutcome(SaveTabStatus.Conflict, null);
        }
        catch (DbUpdateException ex) when (DbFailureClassifier.ClassifyChain(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
        {
            db.Entry(row).State = EntityState.Detached;
            return new SaveTabOutcome(SaveTabStatus.Conflict, null);
        }
    }

    public async Task SaveRiskSnapshotAsync(string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel, string? updatedBy, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        int? studentId = await db.Students.AsNoTracking()
            .Where(x => x.Code == studentCode && x.SchoolYear == schoolYear && x.CycleCode == cycleCode)
            .Select(x => (int?)x.Id)
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (studentId is null)
        {
            throw new InvalidOperationException("Student enrollment is unavailable in the selected cycle.");
        }
        bool belongsToAnotherStudent = await db.StudentRiskSnapshots.AnyAsync(
            x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.StudentId != studentId.Value, ct)
            .ConfigureAwait(false);
        if (belongsToAnotherStudent)
        {
            throw new InvalidOperationException("Snapshot belongs to another enrollment.");
        }
        var row = await db.StudentRiskSnapshots.SingleOrDefaultAsync(
            x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.StudentId == studentId.Value, ct)
            .ConfigureAwait(false);
        if (row is null)
        {
            row = new StudentRiskSnapshot { StudentId = studentId.Value, StudentCode = studentCode, SchoolYear = schoolYear };
            db.StudentRiskSnapshots.Add(row);
        }
        row.RiskScore = riskScore;
        row.RiskLevel = riskLevel;
        row.UpdatedBy = updatedBy;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
