using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal sealed class EfStudentTransferStore(AmbientDbScope db, IUnitOfWork unit) : IStudentTransferStore
{
    public async Task<IReadOnlyList<StudentTransferRow>> ListAsync(
        string year, string cycle, MovementType direction, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        var context = lease.Context;
        var values = await Scoped(context, year, cycle, direction).AsNoTracking()
            .OrderByDescending(t => t.TransferDate).ThenBy(t => t.StudentCode).ToListAsync(ct).ConfigureAwait(false);
        var students = await FindStudentsAsync(context, year, cycle, values, ct).ConfigureAwait(false);
        return values.Select(t =>
        {
            students.TryGetValue(ImportNormalizer.NormalizeStudentCode(t.StudentCode), out Student? student);
            return new StudentTransferRow(t, student?.Section ?? "", student?.Gender ?? "");
        }).ToArray();
    }

    public Task<int> SaveAsync(IReadOnlyList<StudentTransfer> transfers, string year, string cycle, CancellationToken ct) =>
        unit.ExecuteAsync(async token =>
        {
            if (transfers.Count == 0)
            {
                return 0;
            }
            await using DbContextLease lease = db.Lease();
            var context = lease.Context;
            var direction = transfers[0].Direction;
            // Match on the canonical code so a differently formatted spelling
            // of a persisted transfer updates it instead of duplicating it
            // (the unique index keys on the raw stored code).
            var storedRows = await Scoped(context, year, cycle, direction)
                .ToListAsync(token).ConfigureAwait(false);
            var stored = new Dictionary<(string Code, DateOnly Date), StudentTransfer>();
            var ambiguousTransfers = new HashSet<(string Code, DateOnly Date)>();
            foreach (StudentTransfer row in storedRows)
            {
                var key = (ImportNormalizer.NormalizeStudentCode(row.StudentCode), row.TransferDate);
                if (!stored.TryAdd(key, row))
                {
                    ambiguousTransfers.Add(key);
                }
            }
            var saved = new List<StudentTransfer>();
            var changed = new HashSet<StudentTransfer>();
            var incomingKeys = new HashSet<(string Code, DateOnly Date)>();
            foreach (StudentTransfer incoming in transfers)
            {
                string incomingCode = ImportNormalizer.NormalizeStudentCode(incoming.StudentCode);
                var key = (incomingCode, incoming.TransferDate);
                if (!incomingKeys.Add(key) || ambiguousTransfers.Contains(key))
                {
                    throw new ImportCommitException(ImportErrorCodes.TransferIdentityConflict);
                }

                if (stored.TryGetValue(key, out StudentTransfer? current))
                {
                    current.StudentCode = incomingCode;
                    CopyDetails(current, incoming);
                    if (context.Entry(current).State == EntityState.Modified)
                    {
                        changed.Add(current);
                    }
                    saved.Add(current);
                }
                else
                {
                    incoming.StudentCode = incomingCode;
                    incoming.SchoolYear = year;
                    incoming.CycleCode = cycle;
                    context.StudentTransfers.Add(incoming);
                    saved.Add(incoming);
                    changed.Add(incoming);
                }
            }
            changed.UnionWith(await LinkAsync(context, year, cycle, saved, token).ConfigureAwait(false));
            await context.SaveChangesAsync(token).ConfigureAwait(false);
            return changed.Count;
        }, ct);

    public async Task<bool> SaveDocumentsAsync(
        int id, string year, string cycle, StudentTransferDocuments documents, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        var context = lease.Context;
        var transfer = await context.StudentTransfers.SingleOrDefaultAsync(
            t => t.Id == id && t.SchoolYear == year && t.CycleCode == cycle, ct).ConfigureAwait(false);
        if (transfer is null)
        {
            return false;
        }
        transfer.CertificateNumber = string.IsNullOrWhiteSpace(documents.CertificateNumber) ? null : documents.CertificateNumber.Trim();
        transfer.CertificateDate = documents.CertificateDate;
        if (transfer.Direction == MovementType.Departure)
        {
            transfer.RequestNumber = string.IsNullOrWhiteSpace(documents.RequestNumber) ? null : documents.RequestNumber.Trim();
            transfer.RequestDate = documents.RequestDate;
        }
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public Task<int> LinkPendingAsync(string year, string cycle, MovementType direction, CancellationToken ct) =>
        unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = db.Lease();
            var context = lease.Context;
            var pending = await Scoped(context, year, cycle, direction)
                .Where(t => t.MovementId == null).ToListAsync(token).ConfigureAwait(false);
            var linked = await LinkAsync(context, year, cycle, pending, token).ConfigureAwait(false);
            await context.SaveChangesAsync(token).ConfigureAwait(false);
            return linked.Count;
        }, ct);

    private static async Task<List<StudentTransfer>> LinkAsync(
        Pencil2DbContext context, string year, string cycle, List<StudentTransfer> transfers, CancellationToken ct)
    {
        var pending = transfers.Where(t => t.MovementId == null)
            .GroupBy(t => (ImportNormalizer.NormalizeStudentCode(t.StudentCode), t.Direction, t.TransferDate))
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .ToArray();
        var students = await FindStudentsAsync(context, year, cycle, pending, ct, track: true).ConfigureAwait(false);
        if (students.Count == 0)
        {
            return [];
        }

        int[] ids = students.Values.Select(s => s.Id).ToArray();
        var movements = await context.StudentMovements.Where(
            m => m.SchoolYear == year && m.CycleCode == cycle && ids.Contains(m.StudentId))
            .OrderBy(m => m.MovementDate).ThenBy(m => m.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var linkedMovementIds = await context.StudentTransfers
            .Where(t => t.SchoolYear == year && t.CycleCode == cycle && t.MovementId.HasValue)
            .Select(t => t.MovementId!.Value)
            .ToHashSetAsync(ct).ConfigureAwait(false);
        var createdMovements = new HashSet<StudentMovement>(ReferenceEqualityComparer.Instance);
        var links = new List<(StudentTransfer Transfer, StudentMovement Movement)>();
        foreach (StudentTransfer transfer in pending.OrderBy(t => t.TransferDate))
        {
            if (!students.TryGetValue(ImportNormalizer.NormalizeStudentCode(transfer.StudentCode), out Student? student))
            {
                continue;
            }

            var matching = movements.Where(m => m.StudentId == student.Id
                && m.MovementType == transfer.Direction && m.MovementDate == transfer.TransferDate)
                .ToList();
            StudentMovement? movement = matching.FirstOrDefault(m => !linkedMovementIds.Contains(m.Id));
            if (movement is null && matching.Count > 0)
            {
                // Every matching movement is already linked to another transfer.
                continue;
            }

            if (movement is null)
            {
                movement = new StudentMovement
                {
                    StudentId = student.Id, SchoolYear = year, CycleCode = cycle,
                    MovementType = transfer.Direction, MovementDate = transfer.TransferDate,
                    FromSection = transfer.Direction == MovementType.Departure ? student.Section : null,
                    ToSection = transfer.Direction == MovementType.Arrival ? student.Section : null,
                };
                context.StudentMovements.Add(movement);
                movements.Add(movement);
                createdMovements.Add(movement);
            }
            else
            {
                linkedMovementIds.Add(movement.Id);
            }
            links.Add((transfer, movement));
        }
        if (links.Count > 0)
        {
            // Assigns Ids to the created movements so the shared (date, Id) chronology
            // can decide the roster effect below; the caller saves the student change
            // in the same outer transaction.
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            foreach (var (transfer, movement) in links)
            {
                transfer.MovementId = movement.Id;
            }
        }

        // Only newly inserted movements can change status. A later internal
        // section change has no bearing on an arrival or departure.
        var timelines = movements.ToLookup(m => m.StudentId);
        foreach (Student student in students.Values)
        {
            StudentMovement? latest = StudentMovementChronology.LatestStatusMovement(timelines[student.Id]);
            if (latest is not null && createdMovements.Contains(latest)
                && MovementTypeCodes.ResultingStatus(latest.MovementType) is StudentStatus status)
            {
                student.Status = status;
            }
        }

        return links.Select(pair => pair.Transfer).ToList();
    }

    private static IQueryable<StudentTransfer> Scoped(Pencil2DbContext context, string year, string cycle, MovementType direction) =>
        context.StudentTransfers.Where(t => t.SchoolYear == year && t.CycleCode == cycle && t.Direction == direction);

    private static async Task<Dictionary<string, Student>> FindStudentsAsync(
        Pencil2DbContext context, string year, string cycle, IReadOnlyList<StudentTransfer> transfers, CancellationToken ct, bool track = false)
    {
        var codes = transfers.Select(t => ImportNormalizer.NormalizeStudentCode(t.StudentCode))
            .ToHashSet(StringComparer.Ordinal);
        if (codes.Count == 0)
        {
            return [];
        }

        var roster = context.Students.Where(s => s.SchoolYear == year && s.CycleCode == cycle && s.ArchivedAt == null);
        var rosterCodes = await roster.AsNoTracking().Select(s => new { s.Id, s.Code })
            .ToListAsync(ct).ConfigureAwait(false);
        int[] uniqueMatches = rosterCodes
            .GroupBy(s => ImportNormalizer.NormalizeStudentCode(s.Code), StringComparer.Ordinal)
            .Where(group => codes.Contains(group.Key) && group.Count() == 1)
            .Select(group => group.Single().Id)
            .ToArray();
        if (uniqueMatches.Length == 0)
        {
            return [];
        }
        // Lock in a stable order before materializing tracked records. The
        // second query reads all current roster values in one round trip.
        if (track)
        {
            foreach (int studentId in uniqueMatches.Order())
            {
                await PostgresAdvisoryLocks.AcquireStudentRecordLockAsync(
                    context, studentId, year, cycle, ct).ConfigureAwait(false);
            }
        }

        var matches = roster.Where(s => uniqueMatches.Contains(s.Id));
        var current = await (track ? matches : matches.AsNoTracking()).ToListAsync(ct).ConfigureAwait(false);
        return current.GroupBy(s => ImportNormalizer.NormalizeStudentCode(s.Code), StringComparer.Ordinal)
            .Where(group => codes.Contains(group.Key) && group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
    }

    private static void CopyDetails(StudentTransfer current, StudentTransfer incoming)
    {
        current.FamilyName = incoming.FamilyName;
        current.GivenName = incoming.GivenName;
        current.OriginSchool = incoming.OriginSchool;
        current.ReceivingSchool = incoming.ReceivingSchool;
        current.OtherDirectorate = incoming.OtherDirectorate;
        current.OtherAcademy = incoming.OtherAcademy;
        current.Level = incoming.Level;
        current.TransferType = incoming.TransferType;
    }
}
