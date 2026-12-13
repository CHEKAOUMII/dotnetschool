using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;

namespace Pencil2.Application.ImportCenter.Absences;

/// <summary>
/// Commits validated absence rows through <see cref="AbsenceService"/>.
/// The service resolves the education cycle from the session actor internally,
/// so this committer explicitly verifies that the staged destination
/// (<see cref="ImportContext.CycleCode"/> / actor) still matches the current
/// actor before writing — a preview staged for another cycle must never be
/// silently redirected into the actor's cycle (audit F05). Entry parsing is
/// shared with the validator via <see cref="AbsenceRowParser"/> (F08): blank
/// cells stay blank, explicit zeros clear, and invalid/out-of-range cells are
/// skipped from the fresh parse rather than trusted from preview data. The
/// ordered (student, data school year, month) locks shared with daily saves are
/// taken before stored totals are read for blank-cell resolution, inside the
/// same transaction that validates and persists the writes (finding 1).
/// </summary>
public sealed class AbsencesCommitter : IKindImportCommitter, IImportCommitLock
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private readonly AbsenceService _absences;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IActorProvider? _actor;

    public AbsencesCommitter(
        AbsenceService absences,
        IUnitOfWork unitOfWork,
        IActorProvider? actor = null)
    {
        ArgumentNullException.ThrowIfNull(absences);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _absences = absences;
        _unitOfWork = unitOfWork;
        _actor = actor;
    }

    public ImportKind Kind => ImportKind.Absences;

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default)
    {
        if (_actor is not null)
        {
            AccessPolicy.Require(_actor.Current, Capability.AbsencesWrite);
        }

        RequireActorDestination(context);
        return CommitAsync(validRows, review, context, EmptyMetadata, sourceSha256: null, ct);
    }

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        string? sourceSha256,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(validRows);
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(context);
        metadata ??= EmptyMetadata;

        RequireActorDestination(context);
        return _unitOfWork.ExecuteAsync(
            token => CommitCoreAsync(validRows, review, context, metadata, sourceSha256, token),
            ct);
    }

    /// <summary>
    /// Fails closed when the staged destination does not match the current
    /// actor. A null actor is the legacy direct-construction seam used by unit
    /// tests; production DI always supplies the session actor, and
    /// <see cref="AbsenceService"/> still enforces its own actor on that seam.
    /// </summary>
    private void RequireActorDestination(ImportContext context)
    {
        if (_actor is null)
        {
            return;
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.AbsencesWrite);
        string actorCycle = AccessPolicy.RequireCycle(actor);
        if (string.IsNullOrWhiteSpace(context.CycleCode)
            || !string.Equals(context.CycleCode.Trim(), actorCycle, StringComparison.OrdinalIgnoreCase)
            || (context.ActorUserId != 0 && context.ActorUserId != actor.UserId))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }
    }

    Task IImportCommitLock.AcquireAsync(
        IReadOnlyList<ImportRow> rows, ImportContext context,
        IReadOnlyDictionary<string, string?> metadata, CancellationToken ct)
    {
        RequireActorDestination(context);
        string? defaultMonth = Value(metadata, "absence.month") ?? Value(metadata, "month");
        var keys = from row in rows
                   let code = ImportNormalizer.NormalizeStudentCode(Value(row.Values, "code"))
                   let month = Value(row.Values, "month") ?? defaultMonth
                   where code.Length > 0 && !string.IsNullOrWhiteSpace(month) && AbsenceMonth.IsValid(month)
                   where AbsenceRowParser.ExtractEntries(row.Values).Any(entry => !entry.IsBlank && entry.IsUsable)
                   select (code, context.SchoolYear, AbsenceMonth.Canonicalize(month));
        return _absences.AcquireMonthLocksAsync(keys, ct);
    }

    private async Task<ImportCommitResult> CommitCoreAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        string? sourceSha256,
        CancellationToken ct)
    {
        // Re-verify at write time (inside the unit): the session actor must still
        // own the destination this preview was staged for.
        RequireActorDestination(context);

        if (validRows.Count == 0)
        {
            return new ImportCommitResult(
                Kind,
                review.FileName,
                0,
                0,
                review.Rejects,
                ImportSaveState.NoneSaved);
        }

        string defaultMonth = Value(metadata, "absence.month")
            ?? Value(metadata, "month")
            ?? string.Empty;

        // A fresh review's cell-scope rejects name the exact (row, month) cell to
        // skip; sibling months/types in the same file still persist. Entries the
        // fresh parse below finds invalid are likewise skipped per entry, never
        // trusted from a possibly stale preview.
        var rejectedMonthByRow = review.Rejects
            .Where(r => r.RowNumber > 0 && !string.IsNullOrWhiteSpace(r.Field))
            .Select(r => (r.RowNumber, AbsenceMonth.Canonicalize(r.Field!)))
            .ToHashSet();

        // Stage usable entries first so the affected (student, data school year,
        // canonical month) lock keys are known before any stored total is read.
        // Blank cells stay unresolved at this point: they must resolve from rows
        // read under the locks below, never from an unlocked snapshot that a
        // concurrent daily save or monthly import could overwrite (finding 1).
        var staged = new List<(string Code, string Month, AbsenceEntryParsed Entry)>();
        foreach (ImportRow row in validRows)
        {
            string code = ImportNormalizer.NormalizeStudentCode(Value(row.Values, "code"));
            if (string.IsNullOrWhiteSpace(code))
            {
                continue;
            }

            string rawMonth = Value(row.Values, "month") ?? defaultMonth;
            if (string.IsNullOrWhiteSpace(rawMonth) || !AbsenceMonth.IsValid(rawMonth))
            {
                continue;
            }

            string month = AbsenceMonth.Canonicalize(rawMonth);

            // Bad month cell was rejected with Field=month; committer skips that cell
            if (rejectedMonthByRow.Contains((row.RowNumber, month)))
            {
                continue;
            }

            foreach (AbsenceEntryParsed entry in AbsenceRowParser.ExtractEntries(row.Values))
            {
                if (entry.IsBlank)
                {
                    continue;
                }

                // Fresh shared parse: invalid numbers (including non-0.5 day steps)
                // and out-of-range values never reach the absence service.
                if (!entry.IsValidNumber || entry.IsOutOfRange)
                {
                    continue;
                }

                staged.Add((code, month, entry));
            }
        }

        var writes = new List<MonthlyAbsenceWrite>();
        if (staged.Count > 0)
        {
            // Same ordered transaction locks as daily saves, acquired before reading
            // totals for blank-cell resolution. The repository sorts keys
            // deterministically, so overlapping batches in any input order serialize
            // on the same first key instead of deadlocking. Preview reads stay
            // independent: only this commit-time read is locked.
            var lockKeys = staged
                .Select(s => (StudentCode: s.Code, SchoolYear: context.SchoolYear, Month: s.Month))
                .Distinct()
                .OrderBy(k => k.StudentCode, StringComparer.Ordinal)
                .ThenBy(k => k.SchoolYear, StringComparer.Ordinal)
                .ThenBy(k => k.Month, StringComparer.Ordinal)
                .ToList();
            await _absences.AcquireMonthLocksAsync(lockKeys, ct).ConfigureAwait(false);

            IReadOnlyList<AbsenceDto> storedAbsences = await _absences
                .ListByYearAsync(context.SchoolYear, ct)
                .ConfigureAwait(false);

            var storedByKey = new Dictionary<string, AbsenceDto>(StringComparer.OrdinalIgnoreCase);
            foreach (AbsenceDto stored in storedAbsences)
            {
                string m = AbsenceMonth.Canonicalize(stored.Month);
                string key = AbsenceRowParser.StoredKey(stored.StudentCode, m, stored.AbsenceType);
                storedByKey[key] = stored;
            }

            foreach ((string code, string month, AbsenceEntryParsed entry) in staged)
            {
                storedByKey.TryGetValue(
                    AbsenceRowParser.StoredKey(code, month, entry.Type),
                    out AbsenceDto? stored);
                double days = entry.ResolveDays(stored);
                double hours = entry.ResolveHours(stored);
                bool isCleared = days == 0 && hours == 0;
                writes.Add(new MonthlyAbsenceWrite(code, month, entry.Type, days, hours, isCleared));
            }
        }

        MonthlyAbsenceImportResult writeResult = await _absences
            .ImportMonthlyAsync(context.SchoolYear, writes, ct)
            .ConfigureAwait(false);

        int committed = writeResult.Applied + writeResult.Cleared;
        int skipped = writeResult.Skipped;
        ImportSaveState saveState = committed > 0
            ? (review.Rejects.Count > 0 ? ImportSaveState.PartiallySaved : ImportSaveState.FullySaved)
            : ImportSaveState.NoneSaved;

        var summary = new AbsenceImportSummary(
            Applied: writeResult.Applied,
            Cleared: writeResult.Cleared,
            Skipped: writeResult.Skipped,
            Months: writes.Select(w => w.Month).Distinct(StringComparer.Ordinal).ToList(),
            Section: Value(metadata, "section") ?? Value(metadata, "absence.classGuid"),
            Layout: Value(metadata, "absence.layout"));

        return new ImportCommitResult(
            Kind,
            review.FileName,
            committed,
            skipped,
            review.Rejects,
            saveState)
        {
            AbsenceSummary = summary,
        };
    }

    private static string? Value(IReadOnlyDictionary<string, string?> values, string key) =>
        AbsenceRowParser.Value(values, key);
}
