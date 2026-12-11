// Validator and Committer for Student Status import.
// Phase C.5: imports status changes using IStudentRepository.UpdateStatusBulkAsync.
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.Application.ImportCenter;

public static class StudentStatusMapping
{
    public static string? NormalizeStatus(string? value)
    {
        string key = ImportNormalizer.NormalizeKey(value);
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        if (key is "active" or "متمدرس" or "نشيط" or "مستمر" or "مسجل")
        {
            return StudentStatusCodes.Active;
        }
        if (key is "dropout" or "منقطع" or "انقطاع")
        {
            return StudentStatusCodes.Dropout;
        }
        if (key is "expelled" or "مفصول" or "فصل" or "مطرود" or "طرد")
        {
            return StudentStatusCodes.Expelled;
        }
        if (key is "notenrolled" or "غيرملتحق" or "عدمالتحاق" or "لميلتحق")
        {
            return StudentStatusCodes.NotEnrolled;
        }
        if (key is "transferredin" or "وافد" or "تحويل" or "انتقال")
        {
            return StudentStatusCodes.TransferredIn;
        }

        if (StudentStatusCodes.Valid.Contains(key))
        {
            return key;
        }

        return null;
    }
}

internal sealed record StudentStatusValidationPayload(
    IReadOnlyList<(long StudentId, string Status)> Changes,
    int MatchedStudents) : IImportValidationPayload;

public sealed class StudentStatusValidator : IImportValidator
{
    private readonly IStudentRepository _studentRepo;

    public StudentStatusValidator(IStudentRepository studentRepo)
    {
        _studentRepo = studentRepo;
    }

    public ImportKind Kind => ImportKind.StudentStatus;

    public async Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        CancellationToken ct = default)
    {
        var rejects = new List<RowReject>();
        var warnings = new List<RowReject>();
        var unmappable = new List<string>();
        var unmappableSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var existingStudents = await _studentRepo.ListCodeIndexAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);
        var studentLookup = new Dictionary<string, CodeIndexEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (CodeIndexEntry entry in existingStudents)
        {
            studentLookup.TryAdd(ImportNormalizer.NormalizeStudentCode(entry.Code), entry);
        }

        // Code -> owning cycle for the data school year, so a student enrolled
        // in another cycle is reported as FOREIGN_CYCLE instead of unknown.
        IReadOnlySet<string> matches =
            await _studentRepo.FindCodesInOtherCyclesAsync(
                context.SchoolYear,
                context.CycleCode,
                rows.Select(row => row.Values.GetValueOrDefault("code"))
                    .Where(code => !string.IsNullOrWhiteSpace(code))
                    .Select(code => ImportNormalizer.NormalizeStudentCode(code))
                    .Where(code => code.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                ct).ConfigureAwait(false);
        var foreignCodes = matches.Select(code => ImportNormalizer.NormalizeStudentCode(code))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Deterministic duplicate policy: the first row for a code wins.
        // A later row with the same normalized status is an equivalent
        // duplicate (warning, one change retained); a later row asking for a
        // different status rejects the review until the file is fixed.
        var firstStatusByCode = new Dictionary<string, (string Status, ImportRow Row)>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<(long StudentId, string Status)>();
        bool hasStoredStatuses = true;

        int validCount = 0;

        foreach (var row in rows)
        {
            int rowNum = row.RowNumber;
            row.Values.TryGetValue("code", out string? rawCode);
            string code = ImportNormalizer.NormalizeStudentCode(rawCode);

            if (string.IsNullOrWhiteSpace(code))
            {
                rejects.Add(new RowReject(rowNum, "STUDENT_CODE_MISSING", "رمز مسار مفقود."));
                continue;
            }

            if (!studentLookup.TryGetValue(code, out CodeIndexEntry? entry))
            {
                if (foreignCodes.Contains(code))
                {
                    rejects.Add(new RowReject(rowNum, ImportErrorCodes.ForeignCycle,
                        $"{MassarStudentRosterPolicy.RowLocation(row)}: التلميذ «{code}» مسجل في سلك تعليمي آخر لهذا الموسم."));
                }
                else
                {
                    rejects.Add(new RowReject(rowNum, ImportErrorCodes.UnknownStudentCodes, $"التلميذ «{code}» غير موجود في السلك النشط لهذا الموسم."));
                    if (unmappableSeen.Add(code))
                    {
                        unmappable.Add(code);
                    }
                }
                continue;
            }

            row.Values.TryGetValue("status", out string? rawStatus);
            string? normalizedStatus = StudentStatusMapping.NormalizeStatus(rawStatus);

            if (string.IsNullOrEmpty(normalizedStatus))
            {
                rejects.Add(new RowReject(rowNum, "INVALID_STATUS", $"وضعية التلميذ «{rawStatus}» غير صالحة."));
                continue;
            }

            if (firstStatusByCode.TryGetValue(code, out var first))
            {
                if (string.Equals(first.Status, normalizedStatus, StringComparison.Ordinal))
                {
                    warnings.Add(new RowReject(rowNum, "DUPLICATE_STUDENT_STATUS",
                        $"{MassarStudentRosterPolicy.RowLocation(row)}: وضعية مكررة مكافئة للتلميذ «{code}» (ستُعتمد مرة واحدة بدلالة {MassarStudentRosterPolicy.RowLocation(first.Row)})."));
                    validCount++;
                }
                else
                {
                    rejects.Add(new RowReject(rowNum, "CONFLICTING_STUDENT_STATUS",
                        $"{MassarStudentRosterPolicy.RowLocation(row)}: وضعية متعارضة للتلميذ «{code}» مع {MassarStudentRosterPolicy.RowLocation(first.Row)}."));
                }
                continue;
            }

            firstStatusByCode[code] = (normalizedStatus, row);
            if (entry.Status is not { } storedStatus)
            {
                hasStoredStatuses = false;
            }
            else if (!string.Equals(StudentStatusCodes.ToCode(storedStatus), normalizedStatus, StringComparison.Ordinal))
            {
                changes.Add((entry.Id, normalizedStatus));
            }

            validCount++;
        }

        return new ImportReviewReport(
            Kind: Kind,
            FileName: fileName,
            TotalRows: rows.Count,
            ValidRows: validCount,
            Rejects: rejects,
            UnmappableCodes: unmappable,
            CanCommit: validCount > 0 && rejects.Count == 0)
        {
            Warnings = warnings,
            ValidationPayload = hasStoredStatuses && rejects.Count == 0
                ? new StudentStatusValidationPayload(changes, firstStatusByCode.Count)
                : null,
        };
    }
}

public sealed class StudentStatusCommitter : IImportCommitter
{
    private readonly IStudentRepository _studentRepo;

    public StudentStatusCommitter(IStudentRepository studentRepo)
    {
        _studentRepo = studentRepo;
    }

    public ImportKind Kind => ImportKind.StudentStatus;

    public async Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default)
    {
        StudentStatusValidationPayload plan = review.ValidationPayload is StudentStatusValidationPayload validated
            && validRows.Count == review.ValidRows
                ? validated
                : await ResolveChangesAsync(validRows, context, ct).ConfigureAwait(false);
        int updated = plan.Changes.Count == 0
            ? 0
            : await _studentRepo.UpdateStatusBulkAsync(plan.Changes, context.CycleCode, ct).ConfigureAwait(false);

        return new ImportCommitResult(
            Kind: Kind,
            FileName: review.FileName,
            CommittedRows: updated,
            SkippedRows: plan.Changes.Count - updated,
            Rejects: review.Rejects,
            SaveState: updated > 0 ? ImportSaveState.FullySaved : ImportSaveState.NoneSaved)
        {
            IsNoOp = plan.MatchedStudents > 0 && plan.Changes.Count == 0 && review.Rejects.Count == 0,
        };
    }

    private async Task<StudentStatusValidationPayload> ResolveChangesAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportContext context,
        CancellationToken ct)
    {
        // One load carries identity and current status, so unchanged rows are
        // proven against stored state instead of being rewritten and counted
        // as committed work.
        IReadOnlyList<Student> existingStudents =
            await _studentRepo.ListByYearAsync(context.SchoolYear, context.CycleCode, ct)
                .ConfigureAwait(false);
        var studentLookup = new Dictionary<string, Student>(StringComparer.OrdinalIgnoreCase);
        foreach (Student student in existingStudents)
        {
            studentLookup.TryAdd(ImportNormalizer.NormalizeStudentCode(student.Code), student);
        }

        var items = new List<(long StudentId, string Status)>();
        var seenIds = new HashSet<long>();
        foreach (var row in validRows)
        {
            row.Values.TryGetValue("code", out string? rawCode);
            string code = ImportNormalizer.NormalizeStudentCode(rawCode);

            row.Values.TryGetValue("status", out string? rawStatus);
            string? normalizedStatus = StudentStatusMapping.NormalizeStatus(rawStatus);

            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(normalizedStatus)
                || !studentLookup.TryGetValue(code, out Student? student))
            {
                continue;
            }

            // First row per student wins (mirrors the validator's duplicate
            // policy), so equivalent duplicates apply exactly once.
            if (!seenIds.Add(student.Id))
            {
                continue;
            }

            if (string.Equals(StudentStatusCodes.ToCode(student.Status), normalizedStatus, StringComparison.Ordinal))
            {
                continue;
            }

            items.Add((student.Id, normalizedStatus));
        }

        return new StudentStatusValidationPayload(items, seenIds.Count);
    }
}
