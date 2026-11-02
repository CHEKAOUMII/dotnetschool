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
        using DbContextLease lease = _db.Lease();
        return await lease.Context.StudentProfileData.AsNoTracking()
            .Where(x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.CycleCode == cycleCode)
            .Select(x => new ProfileTabRow(x.TabKey, x.DataJson, x.UpdatedBy))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> SaveTabAsync(string studentCode, string schoolYear, string cycleCode, string tabKey, string sanitizedDataJson, string? updatedBy, CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        var student = await db.Students.SingleOrDefaultAsync(x => x.Code == studentCode && x.SchoolYear == schoolYear && x.CycleCode == cycleCode, ct).ConfigureAwait(false);
        if (student is null)
        {
            return false;
        }
        bool belongsToAnotherCycle = await db.StudentProfileData.AnyAsync(
            x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.TabKey == tabKey
                && x.CycleCode != cycleCode, ct).ConfigureAwait(false);
        if (belongsToAnotherCycle)
        {
            return false;
        }
        var row = await db.StudentProfileData.SingleOrDefaultAsync(
            x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.TabKey == tabKey
                && x.CycleCode == cycleCode, ct).ConfigureAwait(false);
        if (row is null)
        {
            row = new StudentProfileData { StudentId = student.Id, StudentCode = studentCode, SchoolYear = schoolYear, CycleCode = cycleCode, TabKey = tabKey };
            db.StudentProfileData.Add(row);
        }
        row.DataJson = sanitizedDataJson;
        row.UpdatedBy = updatedBy;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task SaveRiskSnapshotAsync(string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel, string? updatedBy, CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        var student = await db.Students.SingleOrDefaultAsync(x => x.Code == studentCode && x.SchoolYear == schoolYear && x.CycleCode == cycleCode, ct).ConfigureAwait(false);
        if (student is null)
        {
            throw new InvalidOperationException("Student enrollment is unavailable in the selected cycle.");
        }
        bool belongsToAnotherStudent = await db.StudentRiskSnapshots.AnyAsync(
            x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.StudentId != student.Id, ct)
            .ConfigureAwait(false);
        if (belongsToAnotherStudent)
        {
            throw new InvalidOperationException("Snapshot belongs to another enrollment.");
        }
        var row = await db.StudentRiskSnapshots.SingleOrDefaultAsync(
            x => x.StudentCode == studentCode && x.SchoolYear == schoolYear && x.StudentId == student.Id, ct)
            .ConfigureAwait(false);
        if (row is null)
        {
            row = new StudentRiskSnapshot { StudentId = student.Id, StudentCode = studentCode, SchoolYear = schoolYear };
            db.StudentRiskSnapshots.Add(row);
        }
        row.RiskScore = riskScore;
        row.RiskLevel = riskLevel;
        row.UpdatedBy = updatedBy;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
