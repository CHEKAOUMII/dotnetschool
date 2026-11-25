// Validator for student imports.
// Checks required fields, code formats, duplicates, and cross-cycle isolation.
using System.Text.RegularExpressions;
using Pencil2.Application.Students;

namespace Pencil2.Application.ImportCenter;

public sealed class StudentsValidator : IImportValidator
{
    private readonly IStudentRepository _studentRepo;
    private static readonly Regex CodeFormatRegex = new(@"^[A-Za-z0-9\-_]{5,20}$", RegexOptions.Compiled);

    public StudentsValidator(IStudentRepository studentRepo)
    {
        _studentRepo = studentRepo;
    }

    public ImportKind Kind => ImportKind.MassarStudents;

    public async Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        CancellationToken ct = default)
    {
        var rejects = new List<RowReject>();
        var unmappable = new List<string>();
        var seenCodes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Fetch live code → cycle pairs to report students already present in another
        // cycle for this school year. Repository failures propagate: the pipeline fails
        // closed (STUDENTS_UNAVAILABLE) instead of silently skipping the check.
        IReadOnlyDictionary<string, string> cyclesByCode =
            await _studentRepo.ListCodeCyclesAsync(context.SchoolYear, ct).ConfigureAwait(false);

        int validCount = 0;

        foreach (var row in rows)
        {
            int rowNum = row.RowNumber;
            row.Values.TryGetValue("code", out string? rawCode);
            string code = ImportNormalizer.NormalizeStudentCode(rawCode);

            if (string.IsNullOrWhiteSpace(code))
            {
                rejects.Add(new RowReject(rowNum, "STUDENT_CODE_MISSING", "رمز مسار مفقود في هذا الصف."));
                continue;
            }

            if (!CodeFormatRegex.IsMatch(code))
            {
                rejects.Add(new RowReject(rowNum, "INVALID_STUDENT_CODE", $"رمز مسار غير صالح: «{code}»."));
                continue;
            }

            if (seenCodes.TryGetValue(code, out int firstRow))
            {
                rejects.Add(new RowReject(rowNum, "DUPLICATE_STUDENT_CODE", $"رمز مسار مكرر «{code}» (سبق ظهوره في الصف {firstRow})."));
                continue;
            }
            seenCodes[code] = rowNum;

            // Cross cycle check: reject only when the live row belongs elsewhere.
            if (cyclesByCode.TryGetValue(code, out string? owningCycle)
                && !string.Equals(owningCycle, context.CycleCode, StringComparison.OrdinalIgnoreCase))
            {
                rejects.Add(new RowReject(rowNum, "CYCLE_MISMATCH", $"التلميذ «{code}» مسجل بالفعل في سلك تعليمي آخر لهذا الموسم."));
                continue;
            }

            // Name check
            row.Values.TryGetValue("full_name", out string? fullName);
            row.Values.TryGetValue("first_name", out string? firstName);
            row.Values.TryGetValue("family_name", out string? familyName);
            string resolvedName = ImportNormalizer.Text(fullName);
            if (string.IsNullOrEmpty(resolvedName))
            {
                resolvedName = $"{ImportNormalizer.Text(firstName)} {ImportNormalizer.Text(familyName)}".Trim();
            }

            if (string.IsNullOrEmpty(resolvedName))
            {
                rejects.Add(new RowReject(rowNum, "STUDENT_NAME_MISSING", "اسم التلميذ غير متوفر في هذا الصف."));
                continue;
            }

            if (resolvedName.Contains('\uFFFD')
                || (fullName is not null && fullName.Contains('\uFFFD'))
                || (firstName is not null && firstName.Contains('\uFFFD'))
                || (familyName is not null && familyName.Contains('\uFFFD')))
            {
                rejects.Add(new RowReject(rowNum, "INVALID_STUDENT_NAME", "اسم التلميذ يحتوي على أحرف تالفة أو غير صالحة."));
                continue;
            }

            // Level check
            row.Values.TryGetValue("level", out string? rawLevel);
            if (string.IsNullOrWhiteSpace(rawLevel))
            {
                rejects.Add(new RowReject(rowNum, "LEVEL_UNRESOLVED", "المستوى الدراسي غير محدد للتلميذ."));
                continue;
            }

            validCount++;
        }

        bool canCommit = validCount > 0;

        return new ImportReviewReport(
            Kind: Kind,
            FileName: fileName,
            TotalRows: rows.Count,
            ValidRows: validCount,
            Rejects: rejects,
            UnmappableCodes: unmappable,
            CanCommit: canCommit)
        {
            StudentCoverage = DepartedStudentsDetector.ExtractCoverage(rows),
        };
    }
}
