using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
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

    public Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(
        CalculationIssuanceRecord record,
        ActorContext? actor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        IssuanceEntitlement.RequireWrite(actor, record.CycleCode);
        record.ActorUserId = actor!.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        record.ActorName = actor.Username;
        return PrepareAsync(record, ct);
    }

    public async Task AuthorizedMarkSubmittedAsync(
        int id,
        string? destination,
        ActorContext? actor,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        CalculationIssuanceRecord? probe = await db.CalculationIssuances
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            .ConfigureAwait(false);

        if (probe is null)
        {
            throw new KeyNotFoundException($"Calculation issuance record {id} not found.");
        }

        IssuanceEntitlement.RequireWrite(actor, probe.CycleCode);
        await MarkSubmittedAsync(id, destination, ct).ConfigureAwait(false);
    }

    public async Task AuthorizedMarkCancelledAsync(
        int id,
        ActorContext? actor,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        CalculationIssuanceRecord? probe = await db.CalculationIssuances
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            .ConfigureAwait(false);

        if (probe is null)
        {
            throw new KeyNotFoundException($"Calculation issuance record {id} not found.");
        }

        IssuanceEntitlement.RequireWrite(actor, probe.CycleCode);
        await MarkCancelledAsync(id, ct).ConfigureAwait(false);
    }

    public async Task AuthorizedMarkFailedAsync(
        int id,
        string failureReason,
        ActorContext? actor,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        CalculationIssuanceRecord? probe = await db.CalculationIssuances
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            .ConfigureAwait(false);

        if (probe is null)
        {
            throw new KeyNotFoundException($"Calculation issuance record {id} not found.");
        }

        IssuanceEntitlement.RequireWrite(actor, probe.CycleCode);
        await MarkFailedAsync(id, failureReason, ct).ConfigureAwait(false);
    }

    public async Task<CalculationIssuanceRecord?> AuthorizedGetByIdAsync(
        int id,
        ActorContext? actor,
        string? expectedCycleCode = null,
        CancellationToken ct = default)
    {
        if (actor is null)
        {
            return null;
        }

        try
        {
            IssuanceEntitlement.RequireRead(actor, expectedCycleCode);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        CalculationIssuanceRecord? record = await GetByIdAsync(id, expectedCycleCode, ct).ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        return string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal) ? record : null;
    }

    public async Task<CalculationIssuanceRecord?> AuthorizedGetByKeyAsync(
        string issuanceKey,
        ActorContext? actor,
        string? expectedCycleCode = null,
        CancellationToken ct = default)
    {
        if (actor is null || string.IsNullOrWhiteSpace(issuanceKey))
        {
            return null;
        }

        try
        {
            IssuanceEntitlement.RequireRead(actor, expectedCycleCode);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        CalculationIssuanceRecord? record = await GetByKeyAsync(issuanceKey, expectedCycleCode, ct).ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        return string.Equals(record.CycleCode, actor.CycleCode, StringComparison.Ordinal) ? record : null;
    }

    public async Task<IReadOnlyList<CalculationIssuanceRecord>> AuthorizedListByStudentAsync(
        string studentCode,
        ActorContext? actor,
        string? documentSchoolYear = null,
        CancellationToken ct = default)
    {
        if (actor is null || string.IsNullOrWhiteSpace(studentCode))
        {
            return [];
        }

        try
        {
            IssuanceEntitlement.RequireRead(actor);
        }
        catch (InvalidOperationException)
        {
            return [];
        }

        return await ListByStudentAsync(studentCode, actor.CycleCode, documentSchoolYear, ct).ConfigureAwait(false);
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

            // Verify header consistency (all frozen headers, including student identity)
            string? mismatch = snapshot.ValidateHeaderConsistency(
                record.DocumentSchoolYear,
                record.DataSchoolYear,
                record.CycleCode,
                record.StudentCode,
                record.StudentName,
                record.StudentId,
                record.RuleSetId,
                record.RuleRevision,
                record.Algorithm,
                record.ReferenceDate,
                record.ReferenceDateSource,
                record.ReferenceDateLabel,
                record.GeneralAverage,
                record.Term1Average,
                record.Term2Average,
                record.PassingText,
                record.Mention,
                record.IsLegacy,
                record.IsBlank,
                record.IsProvisional);
            if (mismatch is not null)
            {
                throw new InvalidOperationException(mismatch);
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
