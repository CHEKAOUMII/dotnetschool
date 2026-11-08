using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Issuance;
using Pencil2.Domain.Issuance;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfCalculationIssuanceStore : ICalculationIssuanceStore
{
    private readonly AmbientDbScope _db;

    public EfCalculationIssuanceStore(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<CalculationIssuanceRecord> PrepareAsync(
        CalculationIssuanceRecord record,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.DocumentSchoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.StudentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.CycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.IssuanceKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.ActorUserId);

        if (!string.Equals(record.Status, CalculationIssuanceStatus.Prepared, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Initial issuance status must be '{CalculationIssuanceStatus.Prepared}', was '{record.Status}'.");
        }

        // Validate snapshot integrity and consistency with record headers
        if (!record.IsBlank)
        {
            if (string.IsNullOrWhiteSpace(record.GradingSnapshotJson))
            {
                throw new InvalidOperationException("Non-blank calculation issuance must contain a grading snapshot payload.");
            }

            if (string.IsNullOrWhiteSpace(record.GradingSnapshotHash))
            {
                throw new InvalidOperationException("Calculation issuance must contain a grading snapshot SHA-256 hash.");
            }

            byte[] computedHashBytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(record.GradingSnapshotJson));
            string computedHash = Convert.ToHexStringLower(computedHashBytes);
            if (!string.Equals(computedHash, record.GradingSnapshotHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Grading snapshot hash does not match grading snapshot JSON payload.");
            }

            AcademicGradingSnapshot? snapshot = AcademicGradingSnapshot.Deserialize(record.GradingSnapshotJson);
            if (snapshot is null)
            {
                throw new InvalidOperationException("Grading snapshot payload is not valid JSON or cannot be deserialized.");
            }

            // Verify header consistency
            if (!string.Equals(snapshot.DocumentSchoolYear, record.DocumentSchoolYear, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Snapshot DocumentSchoolYear '{snapshot.DocumentSchoolYear}' does not match record '{record.DocumentSchoolYear}'.");
            }
            if (!string.Equals(snapshot.DataSchoolYear, record.DataSchoolYear, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Snapshot DataSchoolYear '{snapshot.DataSchoolYear}' does not match record '{record.DataSchoolYear}'.");
            }
            if (!string.Equals(snapshot.CycleCode, record.CycleCode, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Snapshot CycleCode '{snapshot.CycleCode}' does not match record '{record.CycleCode}'.");
            }
            if (!string.Equals(snapshot.StudentCode, record.StudentCode, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Snapshot StudentCode '{snapshot.StudentCode}' does not match record '{record.StudentCode}'.");
            }
            if (snapshot.RuleSetId != record.RuleSetId)
            {
                throw new InvalidOperationException($"Snapshot RuleSetId '{snapshot.RuleSetId}' does not match record '{record.RuleSetId}'.");
            }
            if (snapshot.RuleRevision != record.RuleRevision)
            {
                throw new InvalidOperationException($"Snapshot RuleRevision '{snapshot.RuleRevision}' does not match record '{record.RuleRevision}'.");
            }
            if (!string.Equals(snapshot.Algorithm, record.Algorithm, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Snapshot Algorithm '{snapshot.Algorithm}' does not match record '{record.Algorithm}'.");
            }
            if (!string.Equals(snapshot.ReferenceDateSource, record.ReferenceDateSource, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Snapshot ReferenceDateSource '{snapshot.ReferenceDateSource}' does not match record '{record.ReferenceDateSource}'.");
            }
            if (!string.Equals(snapshot.ReferenceDateLabel, record.ReferenceDateLabel, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Snapshot ReferenceDateLabel '{snapshot.ReferenceDateLabel}' does not match record '{record.ReferenceDateLabel}'.");
            }
            if (snapshot.GeneralAverage != record.GeneralAverage)
            {
                throw new InvalidOperationException($"Snapshot GeneralAverage '{snapshot.GeneralAverage}' does not match record '{record.GeneralAverage}'.");
            }
            if (snapshot.Term1Average != record.Term1Average)
            {
                throw new InvalidOperationException($"Snapshot Term1Average '{snapshot.Term1Average}' does not match record '{record.Term1Average}'.");
            }
            if (snapshot.Term2Average != record.Term2Average)
            {
                throw new InvalidOperationException($"Snapshot Term2Average '{snapshot.Term2Average}' does not match record '{record.Term2Average}'.");
            }
            if (!string.Equals(snapshot.PassingText, record.PassingText, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Snapshot PassingText '{snapshot.PassingText}' does not match record '{record.PassingText}'.");
            }
            if (!string.Equals(snapshot.Mention, record.Mention, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Snapshot Mention '{snapshot.Mention}' does not match record '{record.Mention}'.");
            }
            if (snapshot.IsLegacy != record.IsLegacy)
            {
                throw new InvalidOperationException($"Snapshot IsLegacy '{snapshot.IsLegacy}' does not match record '{record.IsLegacy}'.");
            }
            if (snapshot.IsBlank != record.IsBlank)
            {
                throw new InvalidOperationException($"Snapshot IsBlank '{snapshot.IsBlank}' does not match record '{record.IsBlank}'.");
            }
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        if (record.PreparedAt == default)
        {
            record.PreparedAt = db.UtcNow;
        }

        db.CalculationIssuances.Add(record);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return record;
    }

    public async Task MarkSubmittedAsync(int id, string? destination, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        CalculationIssuanceRecord? record = await db.CalculationIssuances
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            .ConfigureAwait(false);

        if (record is null)
        {
            throw new KeyNotFoundException($"Calculation issuance record {id} not found.");
        }

        if (record.Status != CalculationIssuanceStatus.Prepared)
        {
            throw new InvalidOperationException($"Cannot submit issuance {id} in '{record.Status}' state.");
        }

        record.Status = CalculationIssuanceStatus.Submitted;
        record.SubmittedAt = db.UtcNow;
        record.Destination = destination;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException($"Issuance record {id} was modified concurrently and is no longer in prepared state.", ex);
        }
    }

    public async Task MarkCancelledAsync(int id, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        CalculationIssuanceRecord? record = await db.CalculationIssuances
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            .ConfigureAwait(false);

        if (record is null)
        {
            throw new KeyNotFoundException($"Calculation issuance record {id} not found.");
        }

        if (record.Status != CalculationIssuanceStatus.Prepared)
        {
            throw new InvalidOperationException($"Cannot cancel issuance {id} in '{record.Status}' state.");
        }

        record.Status = CalculationIssuanceStatus.Cancelled;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException($"Issuance record {id} was modified concurrently and is no longer in prepared state.", ex);
        }
    }

    public async Task MarkFailedAsync(int id, string failureReason, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        CalculationIssuanceRecord? record = await db.CalculationIssuances
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            .ConfigureAwait(false);

        if (record is null)
        {
            throw new KeyNotFoundException($"Calculation issuance record {id} not found.");
        }

        if (record.Status != CalculationIssuanceStatus.Prepared)
        {
            throw new InvalidOperationException($"Cannot mark issuance {id} failed from '{record.Status}' state.");
        }

        record.Status = CalculationIssuanceStatus.Failed;
        record.FailureReason = failureReason;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException($"Issuance record {id} was modified concurrently and is no longer in prepared state.", ex);
        }
    }

    public Task<CalculationIssuanceRecord?> GetByIdAsync(int id, CancellationToken ct = default) =>
        GetByIdAsync(id, cycleCode: null, ct);

    public async Task<CalculationIssuanceRecord?> GetByIdAsync(int id, string? cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        IQueryable<CalculationIssuanceRecord> query = db.CalculationIssuances
            .AsNoTracking()
            .Where(r => r.Id == id);

        if (!string.IsNullOrWhiteSpace(cycleCode))
        {
            string cycle = cycleCode.Trim();
            query = query.Where(r => r.CycleCode == cycle);
        }

        return await query.FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    public Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, CancellationToken ct = default) =>
        GetByKeyAsync(issuanceKey, cycleCode: null, ct);

    public async Task<CalculationIssuanceRecord?> GetByKeyAsync(string issuanceKey, string? cycleCode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(issuanceKey);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        IQueryable<CalculationIssuanceRecord> query = db.CalculationIssuances
            .AsNoTracking()
            .Where(r => r.IssuanceKey == issuanceKey);

        if (!string.IsNullOrWhiteSpace(cycleCode))
        {
            string cycle = cycleCode.Trim();
            query = query.Where(r => r.CycleCode == cycle);
        }

        return await query.FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(
        string studentCode,
        string? documentSchoolYear = null,
        CancellationToken ct = default) =>
        ListByStudentAsync(studentCode, cycleCode: null, documentSchoolYear, ct);

    public async Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(
        string studentCode,
        string? cycleCode,
        string? documentSchoolYear,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(studentCode))
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        IQueryable<CalculationIssuanceRecord> query = db.CalculationIssuances
            .AsNoTracking()
            .Where(r => r.StudentCode == studentCode);

        if (!string.IsNullOrWhiteSpace(cycleCode))
        {
            string cycle = cycleCode.Trim();
            query = query.Where(r => r.CycleCode == cycle);
        }

        if (!string.IsNullOrWhiteSpace(documentSchoolYear))
        {
            string year = documentSchoolYear.Trim();
            query = query.Where(r => r.DocumentSchoolYear == year);
        }

        return await query
            .OrderByDescending(r => r.PreparedAt)
            .ThenByDescending(r => r.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }
}
