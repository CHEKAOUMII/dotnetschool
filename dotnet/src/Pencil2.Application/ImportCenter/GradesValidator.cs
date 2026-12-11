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

        if (!TryResolveMetadataHeader(
                metadata,
                out NotesCcSubjectResolution subject,
                out string? semester,
                out List<AssessmentLookup> columns,
                out string? preflightCode,
                out string? preflightMessage))
        {
            return new ImportReviewReport(
                Kind,
                fileName,
                rows.Count,
                0,
                [new RowReject(0, preflightCode!, preflightMessage!)],
                [],
                CanCommit: false);
        }

        ValidationLookupState lookup = await LoadLookupStateAsync(
            subject, semester!, columns, context, metadata, ct).ConfigureAwait(false);

        RowValidationAccumulator rowAcc = new();
        EvaluateRowHeaders(rows, context, lookup, rowAcc);

        Dictionary<string, Dictionary<string, GradeImportCell>> storedByStudent =
            await LoadStoredCellsAsync(lookup, rowAcc.LastRowByCode, context, ct).ConfigureAwait(false);

        CellValidationAccumulator cellAcc = new();
        EvaluateCells(lookup, rowAcc.LastRowByCode, storedByStudent, rowAcc.Rejects, cellAcc);

        return BuildSummary(fileName, rows.Count, metadata, context, lookup, rowAcc, cellAcc);
    }

    private sealed record ValidationLookupState(
        NotesCcSubjectResolution Subject,
        string Semester,
        List<AssessmentLookup> Columns,
        IReadOnlyList<Student> Students,
        Dictionary<string, Student> StudentByCode,
        HashSet<string> KnownSections,
        string FileSection,
        string NormalizedFileSection);

    private sealed record AssessmentLookup(
        NotesCcAssessment Assessment,
        string MarkKey,
        string RawMarkKey,
        string AbsenceKey);

    private sealed class RowValidationAccumulator
    {
        public List<RowReject> Rejects { get; } = [];
        public List<RowReject> Warnings { get; } = [];
        public List<string> Unmappable { get; } = [];
        public Dictionary<string, ImportRow> LastRowByCode { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> Seen { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class CellValidationAccumulator
    {
        public int NewCount { get; set; }
        public int ChangedCount { get; set; }
        public int UnchangedCount { get; set; }
        public int KeptCount { get; set; }
        public int RejectedCells { get; set; }
        public List<GradeChange> Changes { get; } = [];
    }

    private static bool TryResolveMetadataHeader(
        IReadOnlyDictionary<string, string?> metadata,
        out NotesCcSubjectResolution subject,
        out string? semester,
        out List<AssessmentLookup> columns,
        out string? errorCode,
        out string? errorMessage)
    {
        subject = NotesCcSubjectResolver.Resolve(metadata);
        semester = NotesCcSemester.Resolve(Value(metadata, NotesCcMetadataKeys.Session));
        columns = ResolveAssessmentColumns(metadata, out bool hasUnknownMarker);

        if (!subject.IsResolved || semester is null || hasUnknownMarker || columns.Count == 0)
        {
            errorCode = !subject.IsResolved
                ? ImportErrorCodes.SubjectUnresolved
                : semester is null
                    ? ImportErrorCodes.SemesterUnresolved
                    : ImportErrorCodes.AssessmentUnresolved;
            errorMessage = errorCode switch
            {
                ImportErrorCodes.SubjectUnresolved => "تعذر تحديد المادة من بيانات الملف.",
                ImportErrorCodes.SemesterUnresolved => "تعذر تحديد الدورة من بيانات الملف.",
                _ => "تعذر تحديد أعمدة التقييم من بيانات الملف.",
            };
            return false;
        }

        errorCode = null;
        errorMessage = null;
        return true;
    }

    private async Task<ValidationLookupState> LoadLookupStateAsync(
        NotesCcSubjectResolution subject,
        string semester,
        List<AssessmentLookup> columns,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        CancellationToken ct)
    {
        IReadOnlyList<Student> students = await _students
            .ListByYearAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);

        Dictionary<string, Student> studentByCode = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> knownSections = new(StringComparer.Ordinal);
        foreach (Student student in students)
        {
            studentByCode.TryAdd(ImportNormalizer.NormalizeStudentCode(student.Code), student);
            string section = ImportNormalizer.NormalizeKey(student.Section);
            if (section.Length > 0)
            {
                knownSections.Add(section);
            }
        }

        string fileSection = Value(metadata, NotesCcMetadataKeys.Section) ?? string.Empty;
        string normalizedFileSection = ImportNormalizer.NormalizeKey(fileSection);

        return new ValidationLookupState(
            subject,
            semester,
            columns,
            students,
            studentByCode,
            knownSections,
            fileSection,
            normalizedFileSection);
    }

    private void EvaluateRowHeaders(
        IReadOnlyList<ImportRow> rows,
        ImportContext context,
        ValidationLookupState lookup,
        RowValidationAccumulator acc)
    {
        if (lookup.NormalizedFileSection.Length > 0 && !lookup.KnownSections.Contains(lookup.NormalizedFileSection))
        {
            acc.Warnings.Add(new RowReject(
                0,
                ImportErrorCodes.SectionUnknown,
                $"القسم «{lookup.FileSection}» غير معروف في سنة الجلسة والسلك المختارين."));
        }

        foreach (ImportRow row in rows)
        {
            string code = ImportNormalizer.NormalizeStudentCode(
                row.Values.TryGetValue("code", out string? rawCode) ? rawCode : null);

            if (code.Length == 0 || !lookup.StudentByCode.TryGetValue(code, out Student? student))
            {
                acc.Rejects.Add(new RowReject(
                    row.RowNumber,
                    ImportErrorCodes.UnknownStudentCodes,
                    $"التلميذ «{code}» غير موجود في سنة الجلسة والسلك المختارين."));

                if (code.Length > 0)
                {
                    acc.Unmappable.Add(code);
                }

                continue;
            }

            if (_guard is not null)
            {
                AcademicWriteDecision decision = _guard.Evaluate(AcademicWriteIntent.ForGradeEntry(
                    context.SchoolYear,
                    section: student?.Section,
                    subjectCode: lookup.Subject.Code,
                    termCode: lookup.Semester));
                if (decision.IsRefused)
                {
                    acc.Rejects.Add(new RowReject(
                        row.RowNumber,
                        decision.Code ?? AcademicWriteGuardErrorCodes.YearClosed,
                        decision.Reason ?? AcademicWriteGuard.DefaultYearClosedReason));
                    continue;
                }
            }

            if (acc.Seen.TryGetValue(code, out _))
            {
                acc.Warnings.Add(new RowReject(
                    row.RowNumber,
                    ImportErrorCodes.DuplicateGrade,
                    "رمز التلميذ مكرر في الملف؛ سيتم اعتماد آخر صف."));
            }

            acc.Seen[code] = row.RowNumber;
            acc.LastRowByCode[code] = row;

            row.Values.TryGetValue("full_name", out string? fileNameValue);
            if (!NamesMatch(fileNameValue, student!.FullName))
            {
                acc.Warnings.Add(new RowReject(
                    row.RowNumber,
                    ImportErrorCodes.StudentNameMismatch,
                    "اسم التلميذ في الملف يختلف عن الاسم المحفوظ."));
            }

            if (lookup.NormalizedFileSection.Length > 0
                && !string.Equals(
                    lookup.NormalizedFileSection,
                    ImportNormalizer.NormalizeKey(student.Section),
                    StringComparison.Ordinal))
            {
                acc.Warnings.Add(new RowReject(
                    row.RowNumber,
                    ImportErrorCodes.StudentSectionMismatch,
                    $"القسم في الملف «{lookup.FileSection}» يختلف عن قسم التلميذ المحفوظ «{student.Section}»."));
            }
        }
    }

    private async Task<Dictionary<string, Dictionary<string, GradeImportCell>>> LoadStoredCellsAsync(
        ValidationLookupState lookup,
        Dictionary<string, ImportRow> lastRowByCode,
        ImportContext context,
        CancellationToken ct)
    {
        Dictionary<string, Dictionary<string, GradeImportCell>> storedByStudent = new(StringComparer.OrdinalIgnoreCase);
        if (lastRowByCode.Count == 0)
        {
            return storedByStudent;
        }

        List<string> codes = lastRowByCode.Keys.ToList();
        IReadOnlyList<GradeImportCell> stored = await _grades.ListImportCellsAsync(
            context.SchoolYear,
            context.CycleCode,
            codes,
            lookup.Subject.Code!,
            lookup.Semester,
            ct).ConfigureAwait(false);

        foreach (GradeImportCell cell in stored)
        {
            string code = ImportNormalizer.NormalizeStudentCode(cell.StudentCode);
            if (!storedByStudent.TryGetValue(code, out Dictionary<string, GradeImportCell>? byAssessment))
            {
                storedByStudent[code] = byAssessment = new Dictionary<string, GradeImportCell>(StringComparer.Ordinal);
            }

            if (!byAssessment.TryGetValue(cell.Assessment, out GradeImportCell? existing)
                || cell.GradeId >= existing.GradeId)
            {
                byAssessment[cell.Assessment] = cell;
            }
        }

        return storedByStudent;
    }

    private static void EvaluateCells(
        ValidationLookupState lookup,
        Dictionary<string, ImportRow> lastRowByCode,
        Dictionary<string, Dictionary<string, GradeImportCell>> storedByStudent,
        List<RowReject> cellRejects,
        CellValidationAccumulator acc)
    {
        List<ImportRow> orderedRows = lastRowByCode.Values
            .OrderBy(row => row.RowNumber)
            .ToList();

        foreach (ImportRow row in orderedRows)
        {
            string code = ImportNormalizer.NormalizeStudentCode(
                row.Values.TryGetValue("code", out string? rawCode) ? rawCode : null);
            Student student = lookup.StudentByCode[code];
            Dictionary<string, GradeImportCell>? storedByAssessment =
                storedByStudent.TryGetValue(code, out Dictionary<string, GradeImportCell>? found)
                    ? found
                    : null;

            foreach (AssessmentLookup assessmentLookup in lookup.Columns)
            {
                NotesCcAssessment assessment = assessmentLookup.Assessment;
                row.Values.TryGetValue(assessmentLookup.MarkKey, out string? markText);
                row.Values.TryGetValue(assessmentLookup.RawMarkKey, out string? rawMark);
                row.Values.TryGetValue(assessmentLookup.AbsenceKey, out string? absenceText);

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
                        || !GradeValues.IsInRange(mark.Value, student.CycleCode);
                }

                if (invalidMark)
                {
                    cellRejects.Add(CellReject(
                        row.RowNumber,
                        assessment,
                        ImportErrorCodes.InvalidGrade,
                        $"نقطة {assessment.HeaderAr} غير صالحة؛ يجب أن تكون رقماً بين 0 و{GradeValues.MaximumForCycle(student.CycleCode)}."));
                    acc.RejectedCells++;
                    continue;
                }

                if (invalidAbsence)
                {
                    cellRejects.Add(CellReject(
                        row.RowNumber,
                        assessment,
                        ImportErrorCodes.InvalidAbsence,
                        $"قيمة الغياب في {assessment.HeaderAr} غير صالحة؛ المسموح فارغ أو «مبرر»."));
                    acc.RejectedCells++;
                    continue;
                }

                if (mark.HasValue && justified)
                {
                    cellRejects.Add(CellReject(
                        row.RowNumber,
                        assessment,
                        ImportErrorCodes.AbsenceWithMark,
                        $"لا يمكن تسجيل غياب مبرر مع نقطة في {assessment.HeaderAr}."));
                    acc.RejectedCells++;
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
                        acc.KeptCount++;
                    }

                    continue;
                }

                double? newGrade = writesMark ? mark : null;
                string? newAbsence = writesAbsence ? GradeValues.JustifiedAbsence : null;
                if (stored is null)
                {
                    acc.NewCount++;
                }
                else if (stored.Grade == newGrade
                    && string.Equals(stored.Absence, newAbsence, StringComparison.Ordinal))
                {
                    acc.UnchangedCount++;
                    continue;
                }
                else
                {
                    acc.ChangedCount++;
                }

                acc.Changes.Add(new GradeChange(
                    row.RowNumber,
                    code,
                    student.FullName,
                    assessment.HeaderAr,
                    stored?.Grade,
                    stored?.Absence,
                    newGrade,
                    newAbsence,
                    assessment.Code));
            }
        }
    }

    private static ImportReviewReport BuildSummary(
        string fileName,
        int totalRowCount,
        IReadOnlyDictionary<string, string?> metadata,
        ImportContext context,
        ValidationLookupState lookup,
        RowValidationAccumulator rowAcc,
        CellValidationAccumulator cellAcc)
    {
        GradeDiff diff = new(
            Destination(metadata, context, lookup.Subject, lookup.Semester),
            lookup.Columns.Select(item => item.Assessment.HeaderAr).ToList(),
            cellAcc.NewCount,
            cellAcc.ChangedCount,
            cellAcc.UnchangedCount,
            cellAcc.KeptCount,
            cellAcc.RejectedCells,
            cellAcc.Changes);

        return new ImportReviewReport(
            ImportKind.Grades,
            fileName,
            totalRowCount,
            rowAcc.LastRowByCode.Count,
            rowAcc.Rejects,
            rowAcc.Unmappable,
            CanCommit: cellAcc.NewCount + cellAcc.ChangedCount > 0)
        {
            Warnings = rowAcc.Warnings,
            Diff = diff,
            // Pure metadata resolutions from this fresh validation; the
            // committer reuses them instead of resolving subject/semester a
            // second time (direct calls without a payload still resolve).
            ValidationPayload = lookup.Subject.Code is not null && lookup.Subject.Label is not null
                ? new GradesValidationPayload(lookup.Subject.Code, lookup.Subject.Label, lookup.Semester)
                : null,
        };
    }

    private static List<AssessmentLookup> ResolveAssessmentColumns(
        IReadOnlyDictionary<string, string?> metadata,
        out bool hasUnknownMarker)
    {
        hasUnknownMarker = false;
        var columns = new List<AssessmentLookup>();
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

            columns.Add(new AssessmentLookup(
                assessment,
                $"mark.{assessment.Code}",
                $"mark.{assessment.Code}.raw",
                $"absence.{assessment.Code}"));
        }

        return columns;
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

/// <summary>
/// Subject/semester resolved by <see cref="GradesValidator"/> from the reader
/// metadata during fresh validation. Purely derived (no database state); the
/// committer falls back to resolving the metadata itself when it is absent
/// (direct calls build reviews by hand).
/// </summary>
internal sealed record GradesValidationPayload(
    string SubjectCode,
    string SubjectLabel,
    string Semester) : IImportValidationPayload;
