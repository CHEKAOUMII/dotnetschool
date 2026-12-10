// Validator for student imports.
// Checks required fields, code formats, duplicates, and cross-cycle isolation.
using Pencil2.Application.Students;

namespace Pencil2.Application.ImportCenter;

public sealed class StudentsValidator : IImportValidator
{
    private readonly IStudentRepository _studentRepo;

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
        var seenCodes = new Dictionary<string, ImportRow>(StringComparer.OrdinalIgnoreCase);
        var coveredSections = new HashSet<string>(StringComparer.Ordinal);
        MassarStudentRosterAnalysis roster =
            MassarStudentRosterPolicy.Analyze(rows, context.CycleCode);

        // Check only codes present in the import. Repository failures propagate so
        // the pipeline cannot accept rows without verifying their enrollment.
        IReadOnlySet<string> foreignCodes =
            await _studentRepo.FindCodesInOtherCyclesAsync(
                context.SchoolYear,
                context.CycleCode,
                roster.Rows
                    .Select(decision => decision.NormalizedCode)
                    .Where(code => !string.IsNullOrWhiteSpace(code))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray(),
                ct)
            .ConfigureAwait(false);

        int validCount = 0;

        foreach (MassarStudentRosterRowDecision decision in roster.Rows)
        {
            ImportRow row = decision.Row;
            int rowNum = row.RowNumber;
            string code = decision.NormalizedCode;

            if (decision.IsForeignCycle)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(code))
            {
                rejects.Add(new RowReject(rowNum, "STUDENT_CODE_MISSING", "رمز مسار مفقود في هذا الصف."));
                continue;
            }

            if (!MassarStudentRosterPolicy.IsValidStudentCode(code))
            {
                rejects.Add(new RowReject(rowNum, "INVALID_STUDENT_CODE", $"رمز مسار غير صالح: «{code}»."));
                continue;
            }

            if (decision.IsConflicting)
            {
                string detail = decision.SourceCycleConflicts.Count > 0
                    ? $"رمز مسار «{code}» أُسند إلى أكثر من سلك في الملف ({string.Join("، ", decision.SourceCycleConflicts)})."
                    : $"تعذر حسم سلك التلميذ «{code}» لأن أدلة القسم والمستوى متعارضة.";
                rejects.Add(new RowReject(
                    rowNum,
                    ImportErrorCodes.CycleMismatch,
                    $"{MassarStudentRosterPolicy.RowLocation(row)}: {detail}"));
                continue;
            }

            if (!decision.IsDestinationCycle)
            {
                rejects.Add(new RowReject(
                    rowNum,
                    ImportErrorCodes.CycleMismatch,
                    $"{MassarStudentRosterPolicy.RowLocation(row)}: تعذر تحديد السلك التعليمي لهذا الصف."));
                continue;
            }

            if (seenCodes.TryGetValue(code, out ImportRow? firstRow))
            {
                rejects.Add(new RowReject(
                    rowNum,
                    "DUPLICATE_STUDENT_CODE",
                    $"{MassarStudentRosterPolicy.RowLocation(row)}: رمز مسار مكرر «{code}» (سبق ظهوره في {MassarStudentRosterPolicy.RowLocation(firstRow)})."));
                continue;
            }
            seenCodes[code] = row;

            // Cross-cycle identity remains authoritative even when the row's
            // source evidence otherwise matches the destination.
            if (foreignCodes.Contains(code))
            {
                rejects.Add(new RowReject(
                    rowNum,
                    ImportErrorCodes.CycleMismatch,
                    $"{MassarStudentRosterPolicy.RowLocation(row)}: التلميذ «{code}» مسجل بالفعل في سلك تعليمي آخر لهذا الموسم."));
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
            string? rawLevel = MassarStudentRosterPolicy.PlacementValue(row, "level");
            string section = MassarStudentRosterPolicy.RealSection(row);
            if (string.IsNullOrWhiteSpace(rawLevel) && section.Length == 0)
            {
                rejects.Add(new RowReject(rowNum, "LEVEL_UNRESOLVED", "المستوى الدراسي غير محدد للتلميذ."));
                continue;
            }

            validCount++;
            if (section.Length > 0)
            {
                coveredSections.Add(section);
            }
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
            StudentCoverage = new StudentRosterCoverage(roster.FileCodes, coveredSections.Order(StringComparer.Ordinal).ToArray()),
            StudentRosterScope = roster.Scope,
            ValidationPayload = MassarStudentRosterPolicy.ToValidationPayload(roster),
        };
    }
}
