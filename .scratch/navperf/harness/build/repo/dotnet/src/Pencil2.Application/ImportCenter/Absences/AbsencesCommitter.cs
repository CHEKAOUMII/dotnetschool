using System.Globalization;
using Pencil2.Application.Absences;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;

namespace Pencil2.Application.ImportCenter.Absences;

public sealed class AbsencesCommitter : IKindImportCommitter
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private readonly AbsenceService _absences;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IImportAuditSink? _auditSink;

    public AbsencesCommitter(
        AbsenceService absences,
        IUnitOfWork unitOfWork,
        IImportAuditSink? auditSink = null)
    {
        ArgumentNullException.ThrowIfNull(absences);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _absences = absences;
        _unitOfWork = unitOfWork;
        _auditSink = auditSink;
    }

    public ImportKind Kind => ImportKind.Absences;

    public Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default) =>
        CommitAsync(validRows, review, context, EmptyMetadata, sourceSha256: null, ct);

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

        return _unitOfWork.ExecuteAsync(
            token => CommitCoreAsync(validRows, review, context, metadata, sourceSha256, token),
            ct);
    }

    private async Task<ImportCommitResult> CommitCoreAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        string? sourceSha256,
        CancellationToken ct)
    {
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

        var rejectedMonthByRow = review.Rejects
            .Where(r => r.RowNumber > 0 && !string.IsNullOrWhiteSpace(r.Field))
            .Select(r => (r.RowNumber, AbsenceMonth.Canonicalize(r.Field!)))
            .ToHashSet();

        IReadOnlyList<AbsenceDto> storedAbsences = await _absences
            .ListByYearAsync(context.SchoolYear, ct)
            .ConfigureAwait(false);

        var storedByKey = new Dictionary<string, AbsenceDto>(StringComparer.OrdinalIgnoreCase);
        foreach (AbsenceDto stored in storedAbsences)
        {
            string m = AbsenceMonth.Canonicalize(stored.Month);
            string key = StoredKey(stored.StudentCode, m, stored.AbsenceType);
            storedByKey[key] = stored;
        }

        var writes = new List<MonthlyAbsenceWrite>();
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

            // Item 10: bad month cell was rejected with Field=month; committer skips that cell
            if (rejectedMonthByRow.Contains((row.RowNumber, month)))
            {
                continue;
            }

            if (row.Values.TryGetValue("absence_type", out string? rawType) || row.Values.TryGetValue("type", out rawType))
            {
                AbsenceType type = ParseAbsenceType(rawType);
                storedByKey.TryGetValue(StoredKey(code, month, type), out AbsenceDto? stored);
                if (TryParseEntry(row.Values, "days", "hours", stored, out double days, out double hours, out bool isBlank) && !isBlank)
                {
                    bool isCleared = days == 0 && hours == 0;
                    writes.Add(new MonthlyAbsenceWrite(code, month, type, days, hours, isCleared));
                }
            }
            else
            {
                // Justified
                storedByKey.TryGetValue(StoredKey(code, month, AbsenceType.Justified), out AbsenceDto? jStored);
                if (TryParseEntry(row.Values, "justified_days", "justified_hours", jStored, out double jDays, out double jHours, out bool jBlank) && !jBlank)
                {
                    bool isCleared = jDays == 0 && jHours == 0;
                    writes.Add(new MonthlyAbsenceWrite(code, month, AbsenceType.Justified, jDays, jHours, isCleared));
                }

                // Unjustified
                storedByKey.TryGetValue(StoredKey(code, month, AbsenceType.Unjustified), out AbsenceDto? uStored);
                if (TryParseEntry(row.Values, "unjustified_days", "unjustified_hours", uStored, out double uDays, out double uHours, out bool uBlank) && !uBlank)
                {
                    bool isCleared = uDays == 0 && uHours == 0;
                    writes.Add(new MonthlyAbsenceWrite(code, month, AbsenceType.Unjustified, uDays, uHours, isCleared));
                }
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

        var result = new ImportCommitResult(
            Kind,
            review.FileName,
            committed,
            skipped,
            review.Rejects,
            saveState);

        if (_auditSink is not null && result.SaveState != ImportSaveState.NoneSaved)
        {
            var details = new Dictionary<string, object?>
            {
                ["kind"] = result.Kind.ToString(),
                ["fileName"] = result.FileName,
                ["saveState"] = result.SaveState.ToString(),
                ["rejectCount"] = result.Rejects.Count,
                ["layout"] = Value(metadata, "absence.layout"),
                ["section"] = Value(metadata, "section") ?? Value(metadata, "absence.classGuid"),
                ["months"] = writes.Select(w => w.Month).Distinct(StringComparer.Ordinal).ToList(),
                ["applied"] = writeResult.Applied,
                ["cleared"] = writeResult.Cleared,
                ["skipped"] = writeResult.Skipped,
                ["committedRows"] = result.CommittedRows,
                ["skippedRows"] = result.SkippedRows,
            };
            await _auditSink.RecordAbsenceImportedAsync(result, context, details, ct).ConfigureAwait(false);
        }

        return result;
    }

    private static bool TryParseEntry(
        IReadOnlyDictionary<string, string?> values,
        string daysKey,
        string hoursKey,
        AbsenceDto? stored,
        out double days,
        out double hours,
        out bool isBlank)
    {
        string? rawDays = Value(values, daysKey);
        string? rawHours = Value(values, hoursKey);

        bool daysBlank = string.IsNullOrWhiteSpace(rawDays);
        bool hoursBlank = string.IsNullOrWhiteSpace(rawHours);

        days = 0;
        hours = 0;
        isBlank = daysBlank && hoursBlank;
        if (isBlank)
        {
            return true;
        }

        if (daysBlank)
        {
            days = stored?.Days ?? 0;
        }
        else
        {
            string dText = ImportNormalizer.ToLatinDigits(rawDays).Replace(',', '.');
            if (!double.TryParse(dText, NumberStyles.Float, CultureInfo.InvariantCulture, out days)
                || !double.IsFinite(days)
                || days < 0)
            {
                return false;
            }
        }

        if (hoursBlank)
        {
            hours = stored?.Hours ?? 0;
        }
        else
        {
            string hText = ImportNormalizer.ToLatinDigits(rawHours).Replace(',', '.');
            if (!double.TryParse(hText, NumberStyles.Float, CultureInfo.InvariantCulture, out hours)
                || !double.IsFinite(hours)
                || hours < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static string StoredKey(string code, string month, AbsenceType type) =>
        $"{code.Trim().ToUpperInvariant()}|{month.Trim()}|{(int)type}";

    private static AbsenceType ParseAbsenceType(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return AbsenceType.Unjustified;
        }

        string normalized = text.Trim();
        if (normalized.Equals("justified", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("مبرر", StringComparison.OrdinalIgnoreCase)
            || normalized == "1")
        {
            return AbsenceType.Justified;
        }

        return AbsenceType.Unjustified;
    }

    private static string? Value(IReadOnlyDictionary<string, string?> values, string key) =>
        values.TryGetValue(key, out string? val) && !string.IsNullOrWhiteSpace(val) ? val.Trim() : null;
}
