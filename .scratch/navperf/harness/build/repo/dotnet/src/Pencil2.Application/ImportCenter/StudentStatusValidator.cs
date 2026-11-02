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
        var unmappable = new List<string>();

        var existingStudents = await _studentRepo.ListCodeIndexAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);
        var studentLookup = existingStudents.ToDictionary(s => s.Code, s => s.Id, StringComparer.OrdinalIgnoreCase);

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

            if (!studentLookup.ContainsKey(code))
            {
                rejects.Add(new RowReject(rowNum, ImportErrorCodes.UnknownStudentCodes, $"التلميذ «{code}» غير موجود في السلك النشط لهذا الموسم."));
                unmappable.Add(code);
                continue;
            }

            row.Values.TryGetValue("status", out string? rawStatus);
            string? normalizedStatus = StudentStatusMapping.NormalizeStatus(rawStatus);

            if (string.IsNullOrEmpty(normalizedStatus))
            {
                rejects.Add(new RowReject(rowNum, "INVALID_STATUS", $"وضعية التلميذ «{rawStatus}» غير صالحة."));
                continue;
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
            CanCommit: validCount > 0 && rejects.Count == 0);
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
        var existingStudents = await _studentRepo.ListCodeIndexAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);
        var studentLookup = existingStudents.ToDictionary(s => s.Code, s => s.Id, StringComparer.OrdinalIgnoreCase);

        var items = new List<(long StudentId, string Status)>();
        foreach (var row in validRows)
        {
            row.Values.TryGetValue("code", out string? rawCode);
            string code = ImportNormalizer.NormalizeStudentCode(rawCode);

            row.Values.TryGetValue("status", out string? rawStatus);
            string? normalizedStatus = StudentStatusMapping.NormalizeStatus(rawStatus);

            if (!string.IsNullOrEmpty(code) &&
                studentLookup.TryGetValue(code, out long studentId) &&
                !string.IsNullOrEmpty(normalizedStatus))
            {
                items.Add((studentId, normalizedStatus));
            }
        }

        int updated = await _studentRepo.UpdateStatusBulkAsync(items, context.CycleCode, ct).ConfigureAwait(false);

        return new ImportCommitResult(
            Kind: Kind,
            FileName: review.FileName,
            CommittedRows: updated,
            SkippedRows: items.Count - updated,
            Rejects: review.Rejects,
            SaveState: updated > 0 ? ImportSaveState.FullySaved : ImportSaveState.NoneSaved);
    }
}
