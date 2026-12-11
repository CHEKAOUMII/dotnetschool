using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Levels;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Students;

namespace Pencil2.Application.ImportCenter;

public sealed class StudentTransferImport(
    ImportKind kind, IStudentTransferStore store, IStudentRepository studentRepo, IAcademicWriteGuard guard)
    : IImportValidator, IImportCommitter
{
    public const string WorkbookCycleMetadataKey = "transfer.workbookCycle";

    public ImportKind Kind => kind;

    public async Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows, string fileName, ImportContext context, CancellationToken ct = default)
    {
        // The guard's session cycle is the destination: the pipeline binds the
        // context to it, and direct callers get the same destination for the
        // entity, the store scope and every cycle comparison below.
        string destinationCycle = guard.Require(
            AcademicWriteIntent.ForYear(Capability.StudentsWrite, context.SchoolYear));
        bool arrival = kind == ImportKind.StudentArrivals;

        HashSet<string> foreignCodes = await LoadForeignCodesAsync(rows, context.SchoolYear, destinationCycle, ct)
            .ConfigureAwait(false);
        HashSet<string> destinationCodes = await LoadDestinationCodesAsync(
                context.SchoolYear, destinationCycle, ct)
            .ConfigureAwait(false);

        var rejects = new List<RowReject>();
        var warnings = new List<RowReject>();
        var seen = new HashSet<(string Code, DateOnly Date)>();
        foreach (ImportRow row in rows)
        {
            ct.ThrowIfCancellationRequested();
            StudentTransfer transfer;
            try
            {
                transfer = Map(row, context.SchoolYear, destinationCycle);
            }
            catch (StudentValidationException error)
            {
                rejects.Add(new RowReject(row.RowNumber, "TRANSFER_ROW_INVALID", error.Message));
                continue;
            }

            string location = MassarStudentRosterPolicy.RowLocation(row);
            if (!seen.Add((transfer.StudentCode, transfer.TransferDate)))
            {
                rejects.Add(new RowReject(row.RowNumber, "TRANSFER_DUPLICATE",
                    $"{location}: تحويل مكرر في الملف."));
                continue;
            }

            EducationCycleEvidence level = MassarStudentCycleClassifier.ClassifyEvidence(null, transfer.Level);
            if (level.IsConflict
                || (level.IsKnown
                    && !EducationCycles.CyclesMatch(level.CycleCode, destinationCycle)))
            {
                rejects.Add(new RowReject(row.RowNumber, ImportErrorCodes.CycleMismatch,
                    level.IsConflict
                        ? $"{location}: تعارض أدلة السلك التعليمي لمستوى التحويل «{transfer.Level}»."
                        : $"{location}: مستوى التحويل «{transfer.Level}» ينتمي إلى سلك مختلف عن السلك النشط."));
                continue;
            }

            // Positively known other-cycle enrollment (same data school year):
            // a departure from this cycle is impossible, while an arrival is
            // valid evidence whose roster link stays deferred until a record
            // exists in the destination cycle. A code known in no cycle is
            // likewise deferred, never rejected here.
            if (!destinationCodes.Contains(transfer.StudentCode)
                && foreignCodes.Contains(transfer.StudentCode))
            {
                var reject = new RowReject(row.RowNumber, ImportErrorCodes.ForeignCycle,
                    arrival
                        ? $"{location}: التلميذ «{transfer.StudentCode}» مسجل حاليا في سلك آخر؛ سيُحفظ التحويل ويرتبط عند توفر سجله في السلك النشط."
                        : $"{location}: التلميذ «{transfer.StudentCode}» مسجل في سلك آخر لهذا الموسم؛ لا يمكن تسجيل مغادرة من السلك النشط.");
                if (arrival)
                {
                    warnings.Add(reject);
                }
                else
                {
                    rejects.Add(reject);
                    continue;
                }
            }
        }

        int valid = rows.Count - rejects.Count;
        return new ImportReviewReport(kind, fileName, rows.Count, valid, rejects, [], valid > 0)
        {
            Warnings = warnings,
        };
    }

    public async Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context, CancellationToken ct = default)
    {
        string cycle = guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, context.SchoolYear));
        StudentTransfer[] transfers = validRows.Select(row => Map(row, context.SchoolYear, cycle)).ToArray();
        int changed = await store.SaveAsync(transfers, context.SchoolYear, cycle, ct).ConfigureAwait(false);
        // NoOp only with proof: rows were mapped, the store confirmed nothing
        // changed, and the review carried no rejects.
        bool unchanged = changed == 0 && transfers.Length > 0 && review.Rejects.Count == 0;
        return new ImportCommitResult(kind, review.FileName, changed, review.Rejects.Count, review.Rejects,
            changed == 0 ? ImportSaveState.NoneSaved
                : review.Rejects.Count > 0 ? ImportSaveState.PartiallySaved : ImportSaveState.FullySaved)
        {
            IsNoOp = unchanged,
        };
    }

    private async Task<HashSet<string>> LoadForeignCodesAsync(
        IReadOnlyList<ImportRow> rows, string schoolYear, string cycleCode, CancellationToken ct)
    {
        IReadOnlySet<string> matches =
            await studentRepo.FindCodesInOtherCyclesAsync(
                schoolYear,
                cycleCode,
                rows.Select(row => row.Values.GetValueOrDefault("code"))
                    .Where(code => !string.IsNullOrWhiteSpace(code))
                    .Select(code => ImportNormalizer.NormalizeStudentCode(code))
                    .Where(code => code.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                ct).ConfigureAwait(false);
        return matches.Select(code => ImportNormalizer.NormalizeStudentCode(code))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task<HashSet<string>> LoadDestinationCodesAsync(
        string schoolYear, string cycle, CancellationToken ct)
    {
        IReadOnlyList<CodeIndexEntry> entries =
            await studentRepo.ListCodeIndexAsync(schoolYear, cycle, ct).ConfigureAwait(false);
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CodeIndexEntry entry in entries)
        {
            codes.Add(ImportNormalizer.NormalizeStudentCode(entry.Code));
        }

        return codes;
    }

    private StudentTransfer Map(ImportRow row, string schoolYear, string cycleCode)
    {
        string Value(string key) => row.Values.GetValueOrDefault(key)?.Trim() ?? "";
        string code = ImportNormalizer.NormalizeStudentCode(Value("code"));
        string family = Value("family");
        string given = Value("given");
        string origin = Value("origin");
        string receiving = Value("receiving");
        string transferType = Value("type");
        if (!IsSupportedTransferCode(code)
            || family.Length == 0 || given.Length == 0 || origin.Length == 0 || receiving.Length == 0 || transferType.Length == 0)
        {
            throw new StudentValidationException("تحقق من رمز مسار والاسم والمؤسستين ونوع التحويل.");
        }
        DateOnly date = StudentValidation.RequireDate("movement_date", ImportNormalizer.ToLatinDigits(Value("date")));
        if (!string.Equals(SchoolYearCalendar.FromDate(date), schoolYear, StringComparison.Ordinal))
        {
            throw new StudentValidationException("تاريخ التحويل خارج سنة البيانات المحددة.");
        }

        return new StudentTransfer
        {
            StudentCode = code, FamilyName = family, GivenName = given,
            OriginSchool = origin, ReceivingSchool = receiving, TransferType = transferType,
            TransferDate = date, Direction = StudentTransferImportKinds.Direction(kind),
            OtherDirectorate = Value("directorate"), OtherAcademy = Value("academy"), Level = Value("level"),
            SchoolYear = schoolYear, CycleCode = cycleCode,
        };
    }

    // Canonicalization is ImportNormalizer.NormalizeStudentCode (leading
    // apostrophes, whitespace and a trailing ".0" removed, Latin digits,
    // upper case), so a differently formatted spelling of a persisted code
    // updates that transfer instead of duplicating it. Acceptance keeps the
    // previously supported 3..32 alphanumeric codes and additionally allows
    // the roster separators '-'/'_' instead of narrowing to the roster's
    // 5..20 range.
    private static bool IsSupportedTransferCode(string code) =>
        code.Length is >= 3 and <= 32
        && code.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
