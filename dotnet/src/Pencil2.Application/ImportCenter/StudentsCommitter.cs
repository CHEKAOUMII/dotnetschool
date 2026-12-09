// Committer for student imports.
// Maps rows to Student entities and performs bulk upsert with cycle isolation.
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.Application.ImportCenter;

public sealed class StudentsCommitter : IImportCommitter
{
    private readonly IStudentRepository _studentRepo;

    public StudentsCommitter(IStudentRepository studentRepo)
    {
        _studentRepo = studentRepo;
    }

    public ImportKind Kind => ImportKind.MassarStudents;

    public async Task<ImportCommitResult> CommitAsync(
        IReadOnlyList<ImportRow> validRows,
        ImportReviewReport review,
        ImportContext context,
        CancellationToken ct = default)
    {
        // Fresh validation inside the commit transaction carries the typed
        // destination-cycle scope; reuse it instead of re-analyzing. Direct
        // calls without a payload (no fresh validator) fall back to a local
        // analysis of the rows they were handed, so eligibility is still
        // re-checked rather than trusted.
        IReadOnlyList<ImportRow> eligibleRows = review.ValidationPayload is MassarStudentValidationPayload payload
            ? validRows.Where(r => payload.InScopeRowNumbers.Contains(r.RowNumber)).ToList()
            : MassarStudentRosterPolicy.SelectEligibleRows(validRows, context.CycleCode);
        if (eligibleRows.Count == 0)
        {
            return new ImportCommitResult(
                Kind: Kind,
                FileName: review.FileName,
                CommittedRows: 0,
                SkippedRows: 0,
                Rejects: review.Rejects,
                SaveState: ImportSaveState.NoneSaved)
            {
                StudentCoverage = review.StudentCoverage,
                StudentRosterScope = review.StudentRosterScope,
            };
        }

        var students = new List<StudentBulkUpsert>(eligibleRows.Count);
        var rejects = new List<RowReject>(review.Rejects);

        foreach (var row in eligibleRows)
        {
            row.Values.TryGetValue("code", out string? rawCode);
            string code = ImportNormalizer.NormalizeStudentCode(rawCode);
            if (string.IsNullOrWhiteSpace(code))
            {
                // Task 6: never drop an unkeyed row silently; report it at its real row number.
                rejects.Add(new RowReject(row.RowNumber, "CODE_REQUIRED", null));
                continue;
            }

            row.Values.TryGetValue("first_name", out string? firstName);
            row.Values.TryGetValue("family_name", out string? familyName);
            row.Values.TryGetValue("full_name", out string? fullName);

            string resolvedFullName = ImportNormalizer.Text(fullName);
            if (string.IsNullOrEmpty(resolvedFullName))
            {
                resolvedFullName = $"{ImportNormalizer.Text(firstName)} {ImportNormalizer.Text(familyName)}".Trim();
            }
            if (string.IsNullOrEmpty(resolvedFullName))
            {
                resolvedFullName = code;
            }

            row.Values.TryGetValue("birth_date", out string? rawBirthDate);
            DateOnly? birthDate = ImportNormalizer.ParseDateOnly(rawBirthDate);

            row.Values.TryGetValue("birth_place", out string? birthPlace);
            row.Values.TryGetValue("gender", out string? gender);
            string? section = MassarStudentRosterPolicy.PlacementValue(row, "section");
            string? rawLevel = MassarStudentRosterPolicy.PlacementValue(row, "level");
            string level = MassarTemplateMatcher.NormalizeLevel(string.IsNullOrWhiteSpace(rawLevel) ? section : rawLevel);

            row.Values.TryGetValue("school_name", out string? schoolName);
            if (string.IsNullOrWhiteSpace(schoolName))
            {
                // M5: never stamp the institution *code* into the school-name
                // field; use the configured name when there is one.
                schoolName = context.InstitutionName;
            }

            students.Add(new StudentBulkUpsert(new Student
            {
                Code = code,
                FullName = resolvedFullName,
                FamilyName = string.IsNullOrWhiteSpace(familyName) ? null : ImportNormalizer.Text(familyName),
                BirthDate = birthDate,
                BirthPlace = ImportNormalizer.Text(birthPlace),
                Gender = string.IsNullOrWhiteSpace(gender) ? null : ImportNormalizer.Text(gender),
                Section = string.IsNullOrWhiteSpace(section) ? null : ImportNormalizer.Text(section),
                Level = level,
                SchoolName = ImportNormalizer.Text(schoolName),
                SchoolYear = context.SchoolYear,
                CycleCode = context.CycleCode,
                Status = StudentStatus.Active,
                RegistrationType = string.Empty
            }, Status: null, RowNumber: row.RowNumber));
        }

        BulkUpsertResult result = await _studentRepo.UpsertBulkAsync(students, context.CycleCode, ct)
            .ConfigureAwait(false);

        var allRejects = new List<RowReject>(rejects);
        foreach (var skipped in result.Skipped)
        {
            string reason = skipped.Reason ?? ImportErrorCodes.CycleMismatch;
            string detail = reason == RosterArchiveCodes.IdentityConflict
                ? $"التلميذ «{skipped.Code}» له سجل مؤرشف لهذا الموسم ولم يُحدّث."
                : $"التلميذ «{skipped.Code}» ينتمي لسلك آخر ولم يُحدّث.";
            allRejects.Add(new RowReject(
                skipped.RowNumber ?? -1,
                reason,
                detail));
        }

        // M7: a batch that applied only part of the file is not "fully saved".
        ImportSaveState saveState = result.Applied == 0
            ? ImportSaveState.NoneSaved
            : allRejects.Count > 0
                ? ImportSaveState.PartiallySaved
                : ImportSaveState.FullySaved;

        return new ImportCommitResult(
            Kind: Kind,
            FileName: review.FileName,
            CommittedRows: result.Applied,
            SkippedRows: result.Skipped.Count,
            Rejects: allRejects,
            SaveState: saveState)
        {
            StudentCoverage = review.StudentCoverage,
            StudentRosterScope = review.StudentRosterScope,
        };
    }
}
