using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal sealed class EfSchoolFileLetterStore(AmbientDbScope db) : ISchoolFileLetterStore
{
    public async Task<IReadOnlyList<SchoolFileLetter>> ListAsync(SchoolFileLetterScope scope, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        return await Scoped(lease.Context, scope).AsNoTracking()
            .OrderByDescending(letter => letter.LetterDate).ThenByDescending(letter => letter.Id)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task InsertAsync(SchoolFileLetterScope scope, IReadOnlyList<SchoolFileLetter> letters, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        var context = lease.Context;
        int[] transferIds = letters.Select(letter => letter.TransferId).Distinct().ToArray();
        int found = await Transfers(context, scope).CountAsync(transfer => transferIds.Contains(transfer.Id), ct).ConfigureAwait(false);
        if (found != transferIds.Length)
        {
            throw new StudentValidationException("تعذر العثور على بعض التحويلات في السنة والسلك المحددين.");
        }
        context.SchoolFileLetters.AddRange(letters);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RetireAuthoritativeAsync(
        SchoolFileLetterScope scope, IReadOnlyList<int> letterIds, CancellationToken ct)
    {
        if (letterIds.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = db.Lease();
        Pencil2DbContext context = lease.Context;
        List<SchoolFileLetter> letters = await Scoped(context, scope)
            .Where(letter => letterIds.Contains(letter.Id))
            .ToListAsync(ct).ConfigureAwait(false);
        if (letters.Count != letterIds.Distinct().Count())
        {
            throw new StudentValidationException("تعذر العثور على بعض المراسلات في السنة والسلك المحددين.");
        }

        foreach (SchoolFileLetter letter in letters)
        {
            if (!letter.IsAuthoritative)
            {
                throw new StudentValidationException("هذه النسخة حلّت أخرى محلها.");
            }

            letter.IsAuthoritative = false;
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<SchoolFileCorrectionResult> CommitCorrectionAsync(
        SchoolFileLetterScope scope, int letterId, DateTime expectedUpdatedAt, SchoolFileLetter successor, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        Pencil2DbContext context = lease.Context;
        SchoolFileLetter? letter = await Scoped(context, scope)
            .SingleOrDefaultAsync(row => row.Id == letterId, ct).ConfigureAwait(false);
        if (letter is null)
        {
            return new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.NotFound, null, null, null);
        }

        int authoritative = await Scoped(context, scope)
            .CountAsync(row => row.TransferId == letter.TransferId && row.IsAuthoritative, ct).ConfigureAwait(false);
        if (authoritative == 0)
        {
            return new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.Unresolved, letter.Id, null, null);
        }
        if (!letter.IsAuthoritative || authoritative != 1 || letter.UpdatedAt != expectedUpdatedAt)
        {
            return new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.Conflict, letter.Id, null, null);
        }

        letter.IsAuthoritative = false;
        context.Entry(letter).Property(row => row.UpdatedAt).OriginalValue = expectedUpdatedAt;
        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.Conflict, letter.Id, null, null);
        }

        successor.TransferId = letter.TransferId;
        successor.SupersedesLetterId = letter.Id;
        successor.IssuanceKind = SchoolFileLetterIssuanceKind.Correction;
        successor.IsAuthoritative = true;
        successor.DispatchedOn = null;
        successor.DispatchReference = null;
        successor.ReceivedOn = null;
        successor.ReceiptReference = null;
        context.SchoolFileLetters.Add(successor);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return new SchoolFileCorrectionResult(
            SchoolFileCorrectionStatus.Saved, successor.Id, successor.BatchId, letter.Id);
    }

    public async Task<bool> AdoptUnresolvedAsync(SchoolFileLetterScope scope, int letterId, DateTime expectedUpdatedAt, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        var scoped = Scoped(lease.Context, scope);
        SchoolFileLetter? selected = await scoped.SingleOrDefaultAsync(letter => letter.Id == letterId, ct).ConfigureAwait(false);
        if (selected is null || selected.UpdatedAt != expectedUpdatedAt ||
            await scoped.AnyAsync(letter => letter.TransferId == selected.TransferId && letter.IsAuthoritative, ct).ConfigureAwait(false))
        {
            return false;
        }
        selected.IsAuthoritative = true;
        await lease.Context.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task RecordDispatchAsync(SchoolFileLetterScope scope, Guid batchId, string reference, DateOnly dispatchDate, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        var context = lease.Context;
        var letters = await Scoped(context, scope).Where(letter => letter.BatchId == batchId).ToListAsync(ct).ConfigureAwait(false);
        foreach (SchoolFileLetter letter in letters)
        {
            letter.DispatchReference = reference;
            letter.DispatchedOn = dispatchDate;
        }
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RecordReceiptAsync(SchoolFileLetterScope scope, int letterId, string? reference, DateOnly receiptDate, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        var context = lease.Context;
        SchoolFileLetter letter = await Scoped(context, scope).SingleAsync(row => row.Id == letterId, ct).ConfigureAwait(false);
        letter.ReceiptReference = reference;
        letter.ReceivedOn = receiptDate;
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static IQueryable<StudentTransfer> Transfers(Pencil2DbContext context, SchoolFileLetterScope scope) =>
        context.StudentTransfers.Where(transfer => transfer.SchoolYear == scope.SchoolYear
            && transfer.CycleCode == scope.CycleCode && transfer.Direction == scope.Direction);

    private static IQueryable<SchoolFileLetter> Scoped(Pencil2DbContext context, SchoolFileLetterScope scope)
    {
        IQueryable<StudentTransfer> transfers = Transfers(context, scope);
        return context.SchoolFileLetters.Where(letter => transfers.Any(transfer => transfer.Id == letter.TransferId));
    }
}
