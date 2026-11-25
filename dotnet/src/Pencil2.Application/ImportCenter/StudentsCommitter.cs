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
        if (validRows.Count == 0)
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
            };
        }

        var students = new List<StudentBulkUpsert>(validRows.Count);
        var rejects = new List<RowReject>(review.Rejects);

        foreach (var row in validRows)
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
            row.Values.TryGetValue("section", out string? section);
            row.Values.TryGetValue("level", out string? rawLevel);
            string level = MassarTemplateMatcher.NormalizeLevel(rawLevel);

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
            allRejects.Add(new RowReject(
                skipped.RowNumber ?? -1,
                "CYCLE_MISMATCH",
                $"التلميذ «{skipped.Code}» ينتمي لسلك آخر ولم يُحدّث."));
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
        };
    }
}
