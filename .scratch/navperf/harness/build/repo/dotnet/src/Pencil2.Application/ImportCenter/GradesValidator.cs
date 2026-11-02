// Pencil2 — NotesCC grade validation (design §5). The validator turns a parsed
// sheet into a per-cell diff; it never writes. A row-scope reject (unknown code)
// drops that student, while a cell-scope reject keeps the student's other marks.
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;

namespace Pencil2.Application.ImportCenter;

public sealed class GradesValidator : IKindImportValidator
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private readonly IStudentRepository _students;
    private readonly IGradeStore _grades;
    private readonly IAcademicWriteGuard? _guard;

    public GradesValidator(
        IStudentRepository students,
        IGradeStore grades,
        IAcademicWriteGuard? guard = null)
    {
        _students = students;
        _grades = grades;
        _guard = guard;
    }

    public ImportKind Kind => ImportKind.Grades;

    public Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        CancellationToken ct = default) =>
        ValidateAsync(rows, fileName, context, EmptyMetadata, ct);

    public async Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(context);
        metadata ??= EmptyMetadata;

        NotesCcSubjectResolution subject = NotesCcSubjectResolver.Resolve(metadata);
        string? semester = NotesCcSemester.Resolve(Value(metadata, NotesCcMetadataKeys.Session));
        var columns = ResolveAssessmentColumns(metadata, out bool hasUnknownMarker);
        if (!subject.IsResolved || semester is null || hasUnknownMarker || columns.Count == 0)
        {
            string code = !subject.IsResolved
                ? ImportErrorCodes.SubjectUnresolved
                : semester is null
                    ? ImportErrorCodes.SemesterUnresolved
                    : ImportErrorCodes.AssessmentUnresolved;
            string message = code switch
            {
                ImportErrorCodes.SubjectUnresolved => "تعذر تحديد المادة من بيانات الملف.",
                ImportErrorCodes.SemesterUnresolved => "تعذر تحديد الدورة من بيانات الملف.",
                _ => "تعذر تحديد أعمدة التقييم من بيانات الملف.",
            };
            return new ImportReviewReport(
                Kind,
                fileName,
                rows.Count,
                0,
                new[] { new RowReject(0, code, message) },
                Array.Empty<string>(),
                CanCommit: false);
        }

        IReadOnlyList<Student> students = await _students
            .ListByYearAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);
        var studentByCode = new Dictionary<string, Student>(StringComparer.OrdinalIgnoreCase);
        var knownSections = new HashSet<string>(StringComparer.Ordinal);
        foreach (Student student in students)
        {
            studentByCode.TryAdd(ImportNormalizer.NormalizeStudentCode(student.Code), student);
            string section = ImportNormalizer.NormalizeKey(student.Section);
            if (section.Length > 0)
            {
                knownSections.Add(section);
            }
        }

        var rejects = new List<RowReject>();
        var warnings = new List<RowReject>();
        var unmappable = new List<string>();
        var lastRowByCode = new Dictionary<string, ImportRow>(StringComparer.OrdinalIgnoreCase);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string fileSection = Value(metadata, NotesCcMetadataKeys.Section) ?? string.Empty;
        string normalizedFileSection = ImportNormalizer.NormalizeKey(fileSection);
        if (normalizedFileSection.Length > 0 && !knownSections.Contains(normalizedFileSection))
        {
            warnings.Add(new RowReject(
                0,
                ImportErrorCodes.SectionUnknown,
                $"القسم «{fileSection}» غير معروف في السنة والسلك النشطين."));
        }

        foreach (ImportRow row in rows)
        {
            string code = ImportNormalizer.NormalizeStudentCode(
                row.Values.TryGetValue("code", out string? rawCode) ? rawCode : null);
            if (code.Length == 0 || !studentByCode.TryGetValue(code, out Student? student))
            {
                rejects.Add(new RowReject(
                    row.RowNumber,
                    ImportErrorCodes.UnknownStudentCodes,
                    $"التلميذ «{code}» غير موجود في السنة والسلك النشطين."));
                if (code.Length > 0)
                {
                    unmappable.Add(code);
                }

                continue;
            }

            if (_guard is not null)
            {
                AcademicWriteDecision decision = _guard.Evaluate(AcademicWriteIntent.ForGrade(
                    context.SchoolYear,
                    section: student?.Section,
                    subjectCode: subject.Code,
                    termCode: semester));
                if (decision.IsRefused)
                {
                    rejects.Add(new RowReject(
                        row.RowNumber,
                        decision.Code ?? AcademicWriteGuardErrorCodes.YearClosed,
                        decision.Reason ?? AcademicWriteGuard.DefaultYearClosedReason));
                    continue;
                }
            }

            if (seen.TryGetValue(code, out _))
            {
                warnings.Add(new RowReject(
                    row.RowNumber,
                    ImportErrorCodes.DuplicateGrade,
                    "رمز التلميذ مكرر في الملف؛ سيتم اعتماد آخر صف."));
            }

            seen[code] = row.RowNumber;
            lastRowByCode[code] = row;

            row.Values.TryGetValue("full_name", out string? fileNameValue);
            if (!NamesMatch(fileNameValue, student!.FullName))
            {
                warnings.Add(new RowReject(
                    row.RowNumber,
                    ImportErrorCodes.StudentNameMismatch,
                    "اسم التلميذ في الملف يختلف عن الاسم المحفوظ."));
            }

            if (normalizedFileSection.Length > 0
                && !string.Equals(
                    normalizedFileSection,
                    ImportNormalizer.NormalizeKey(student.Section),
                    StringComparison.Ordinal))
            {
                warnings.Add(new RowReject(
                    row.RowNumber,
                    ImportErrorCodes.StudentSectionMismatch,
                    $"القسم في الملف «{fileSection}» يختلف عن قسم التلميذ المحفوظ «{student.Section}»."));
            }
        }

        List<ImportRow> orderedRows = lastRowByCode.Values
            .OrderBy(row => row.RowNumber)
            .ToList();
        var storedByStudent = new Dictionary<string, Dictionary<string, GradeImportCell>>(
            StringComparer.OrdinalIgnoreCase);
        if (orderedRows.Count > 0)
        {
            List<string> codes = lastRowByCode.Keys.ToList();
            IReadOnlyList<GradeImportCell> stored = await _grades.ListImportCellsAsync(
                context.SchoolYear,
                context.CycleCode,
                codes,
                subject.Code!,
                semester!,
                ct).ConfigureAwait(false);
            foreach (GradeImportCell cell in stored)
            {
                string code = ImportNormalizer.NormalizeStudentCode(cell.StudentCode);
                if (!storedByStudent.TryGetValue(code, out Dictionary<string, GradeImportCell>? byAssessment))
                {
                    storedByStudent[code] = byAssessment =
                        new Dictionary<string, GradeImportCell>(StringComparer.Ordinal);
                }

                // Stored duplicates are rare (the backfill normally merges them);
                // the latest id wins, mirroring the "last row wins" rule.
                if (!byAssessment.TryGetValue(cell.Assessment, out GradeImportCell? existing)
                    || cell.GradeId >= existing.GradeId)
                {
                    byAssessment[cell.Assessment] = cell;
                }
            }
        }

        int newCount = 0;
        int changedCount = 0;
        int unchangedCount = 0;
        int keptCount = 0;
        int rejectedCells = 0;
        var changes = new List<GradeChange>();

        foreach (ImportRow row in orderedRows)
        {
            string code = ImportNormalizer.NormalizeStudentCode(
                row.Values.TryGetValue("code", out string? rawCode) ? rawCode : null);
            Student student = studentByCode[code];
            Dictionary<string, GradeImportCell>? storedByAssessment =
                storedByStudent.TryGetValue(code, out Dictionary<string, GradeImportCell>? found)
                    ? found
                    : null;

            foreach ((NotesCcAssessmentColumn column, NotesCcAssessment assessment) in columns)
            {
                row.Values.TryGetValue($"mark.{assessment.Code}", out string? markText);
                row.Values.TryGetValue($"mark.{assessment.Code}.raw", out string? rawMark);
                row.Values.TryGetValue($"absence.{assessment.Code}", out string? absenceText);

                string absence = ImportNormalizer.Text(absenceText);
                bool justified = absence.Length > 0
                    && string.Equals(
                        ImportNormalizer.NormalizeKey(absence),
                        ImportNormalizer.NormalizeKey("مبرر"),
                        StringComparison.Ordinal);
                bool invalidAbsence = absence.Length > 0 && !justified;

                double? mark = null;
                bool invalidMark = !string.IsNullOrWhiteSpace(rawMark);
                if (!invalidMark && !string.IsNullOrWhiteSpace(markText))
                {
                    mark = ImportNormalizer.ParseStrictNumber(markText);
                    invalidMark = mark is null
                        || !double.IsFinite(mark.Value)
                        || mark.Value < 0
                        || mark.Value > 20;
                }

                if (invalidMark)
                {
                    rejects.Add(CellReject(
                        row.RowNumber,
                        assessment,
                        ImportErrorCodes.InvalidGrade,
                        $"نقطة {assessment.HeaderAr} غير صالحة؛ يجب أن تكون رقماً بين 0 و20."));
                    rejectedCells++;
                    continue;
                }

                if (invalidAbsence)
                {
                    rejects.Add(CellReject(
                        row.RowNumber,
                        assessment,
                        ImportErrorCodes.InvalidAbsence,
                        $"قيمة الغياب في {assessment.HeaderAr} غير صالحة؛ المسموح فارغ أو «مبرر»."));
                    rejectedCells++;
                    continue;
                }

                if (mark.HasValue && justified)
                {
                    rejects.Add(CellReject(
                        row.RowNumber,
                        assessment,
                        ImportErrorCodes.AbsenceWithMark,
                        $"لا يمكن تسجيل غياب مبرر مع نقطة في {assessment.HeaderAr}."));
                    rejectedCells++;
                    continue;
                }

                GradeImportCell? stored = storedByAssessment is not null
                    && storedByAssessment.TryGetValue(assessment.Code, out GradeImportCell? foundStored)
                        ? foundStored
                        : null;
                bool writesMark = mark.HasValue;
                bool writesAbsence = !mark.HasValue && justified;
                bool writesNothing = !writesMark && !writesAbsence;

                if (writesNothing)
                {
                    if (stored is not null && (stored.Grade is not null || stored.Absence is not null))
                    {
                        keptCount++;
                    }

                    continue;
                }

                double? newGrade = writesMark ? mark : null;
                string? newAbsence = writesAbsence ? GradeValues.JustifiedAbsence : null;
                if (stored is null)
                {
                    newCount++;
                }
                else if (stored.Grade == newGrade
                    && string.Equals(stored.Absence, newAbsence, StringComparison.Ordinal))
                {
                    unchangedCount++;
                    continue;
                }
                else
                {
                    changedCount++;
                }

                changes.Add(new GradeChange(
                    row.RowNumber,
                    code,
                    student.FullName,
                    assessment.HeaderAr,
                    stored?.Grade,
                    stored?.Absence,
                    newGrade,
                    newAbsence));
            }
        }

        var diff = new GradeDiff(
            Destination(metadata, context, subject, semester),
            columns.Select(item => item.Assessment.HeaderAr).ToList(),
            newCount,
            changedCount,
            unchangedCount,
            keptCount,
            rejectedCells,
            changes);

        return new ImportReviewReport(
            Kind,
            fileName,
            rows.Count,
            lastRowByCode.Count,
            rejects,
            unmappable,
            CanCommit: newCount + changedCount > 0)
        {
            Warnings = warnings,
            Diff = diff,
        };
    }

    private static List<(NotesCcAssessmentColumn Column, NotesCcAssessment Assessment)> ResolveAssessmentColumns(
        IReadOnlyDictionary<string, string?> metadata,
        out bool hasUnknownMarker)
    {
        hasUnknownMarker = false;
        var result = new List<(NotesCcAssessmentColumn, NotesCcAssessment)>();
        var seenCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (NotesCcAssessmentColumn column in NotesCcMetadata.ReadAssessmentColumns(metadata))
        {
            NotesCcAssessment? assessment = NotesCcAssessments.ResolveMarker(column.Marker);
            if (assessment is null)
            {
                hasUnknownMarker = true;
                continue;
            }

            if (assessment.IsIgnored || !seenCodes.Add(assessment.Code))
            {
                continue;
            }

            result.Add((column, assessment));
        }

        return result;
    }

    private static RowReject CellReject(
        int rowNumber,
        NotesCcAssessment assessment,
        string code,
        string detail) =>
        new(rowNumber, code, detail) { Field = assessment.Code };

    private static string Destination(
        IReadOnlyDictionary<string, string?> metadata,
        ImportContext context,
        NotesCcSubjectResolution subject,
        string semester)
    {
        string session = Value(metadata, NotesCcMetadataKeys.Session) ?? semester;
        string year = NotesCcYear.Resolve(
            Value(metadata, NotesCcMetadataKeys.YearLabel),
            Value(metadata, NotesCcMetadataKeys.YearId)).SchoolYear ?? context.SchoolYear;
        string section = Value(metadata, NotesCcMetadataKeys.Section) ?? string.Empty;
        string subjectLabel = subject.Label ?? subject.Code ?? string.Empty;
        string cycleLabel = ImportPreflight.CycleLabelAr(context.CycleCode);
        return string.Join(
            " · ",
            new[] { section, subjectLabel, session, year, cycleLabel }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static bool NamesMatch(string? fileValue, string? storedValue)
    {
        string file = LookupNormalizer.Normalize(fileValue);
        string stored = LookupNormalizer.Normalize(storedValue);
        if (file.Length == 0 || stored.Length == 0 || string.Equals(file, stored, StringComparison.Ordinal))
        {
            return true;
        }

        // Massar sometimes exports the family/personal name in the other order.
        string[] fileParts = file.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] storedParts = stored.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fileParts.Length == storedParts.Length
            && fileParts.OrderBy(part => part, StringComparer.Ordinal)
                .SequenceEqual(storedParts.OrderBy(part => part, StringComparer.Ordinal), StringComparer.Ordinal);
    }

    private static string? Value(IReadOnlyDictionary<string, string?> metadata, string key) =>
        metadata.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? ImportNormalizer.Text(value)
            : null;
}
