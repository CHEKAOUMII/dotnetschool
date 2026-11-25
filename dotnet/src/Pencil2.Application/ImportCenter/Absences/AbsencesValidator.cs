using System.Globalization;
using System.Text.RegularExpressions;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;

namespace Pencil2.Application.ImportCenter.Absences;

public sealed class AbsencesValidator : IKindImportValidator
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    private readonly IStudentRepository _students;
    private readonly IAbsenceRepository _absences;
    private readonly IAcademicWriteGuard? _guard;

    public AbsencesValidator(
        IStudentRepository students,
        IAbsenceRepository absences,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(students);
        ArgumentNullException.ThrowIfNull(absences);
        _students = students;
        _absences = absences;
        _guard = guard;
    }

    public ImportKind Kind => ImportKind.Absences;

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

        ValidationLookupState lookup = await LoadLookupStateAsync(context, metadata, ct).ConfigureAwait(false);
        ValidationAccumulator acc = new();

        foreach (ImportRow row in rows)
        {
            acc.FirstRowSection ??= Value(row.Values, "section");
            acc.FirstRowMonth ??= Value(row.Values, "month");
            EvaluateRow(row, context, lookup, acc);
        }

        EvaluateRosterGaps(lookup, acc);
        return BuildSummary(fileName, rows.Count, lookup, acc);
    }

    private sealed record ValidationLookupState(
        IReadOnlyList<Student> ActiveStudents,
        Dictionary<string, Student> StudentByCode,
        IReadOnlyDictionary<string, string> CodeCycles,
        Dictionary<string, AbsenceDto> StoredByKey,
        HashSet<string> StoredDatedByStudentMonth,
        Dictionary<string, (double Days, double Hours)> DayTotalsByKey,
        string FileSection,
        string NormalizedFileSection,
        string DefaultMonth,
        string? FileLayout);

    private sealed class ValidationAccumulator
    {
        public List<RowReject> Rejects { get; } = [];
        public List<RowReject> Warnings { get; } = [];
        public List<string> Unmappable { get; } = [];
        public List<AbsenceChange> Changes { get; } = [];
        public HashSet<string> SeenKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenStudentCodes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenUnknownStudentCodes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int NewCount { get; set; }
        public int ChangedCount { get; set; }
        public int UnchangedCount { get; set; }
        public int ClearedCount { get; set; }
        public int SkippedBlankCount { get; set; }
        public int ValidRowCount { get; set; }
        public string? FirstRowSection { get; set; }
        public string? FirstRowMonth { get; set; }
    }

    private async Task<ValidationLookupState> LoadLookupStateAsync(
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        CancellationToken ct)
    {
        IReadOnlyList<Student> activeStudents = await _students
            .ListByYearAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);

        Dictionary<string, Student> studentByCode = new(StringComparer.OrdinalIgnoreCase);
        foreach (Student student in activeStudents)
        {
            studentByCode.TryAdd(ImportNormalizer.NormalizeStudentCode(student.Code), student);
        }

        IReadOnlyDictionary<string, string> codeCycles = await _students
            .ListCodeCyclesAsync(context.SchoolYear, ct)
            .ConfigureAwait(false);

        IReadOnlyList<AbsenceDto> storedAbsences = await _absences
            .ListByYearAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);

        Dictionary<string, AbsenceDto> storedByKey = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> storedDatedByStudentMonth = new(StringComparer.OrdinalIgnoreCase);
        foreach (AbsenceDto stored in storedAbsences)
        {
            string canonicalMonth = AbsenceMonth.Canonicalize(stored.Month);
            string key = StoredKey(stored.StudentCode, canonicalMonth, stored.AbsenceType);
            storedByKey.TryAdd(key, stored);

            if (stored.AbsenceDate.HasValue)
            {
                string smKey = StudentMonthKey(stored.StudentCode, canonicalMonth);
                storedDatedByStudentMonth.Add(smKey);
            }
        }

        IReadOnlyList<AbsenceDay> storedDays = await _absences
            .ListDaysAsync(context.SchoolYear, context.CycleCode, null, null, ct)
            .ConfigureAwait(false);

        Dictionary<string, (double Days, double Hours)> dayTotalsByKey = new(StringComparer.OrdinalIgnoreCase);
        foreach (AbsenceDay day in storedDays)
        {
            string m = AbsenceMonth.Canonicalize(day.AbsenceDate.Month.ToString(CultureInfo.InvariantCulture));
            string key = StoredKey(day.StudentCode, m, day.AbsenceType);
            double dayDays = day.IsFullDay ? 1.0 : 0.0;
            double dayHours = day.Hours;

            if (dayTotalsByKey.TryGetValue(key, out (double Days, double Hours) current))
            {
                dayTotalsByKey[key] = (current.Days + dayDays, current.Hours + dayHours);
            }
            else
            {
                dayTotalsByKey[key] = (dayDays, dayHours);
            }
        }

        if (storedDays.Count == 0)
        {
            foreach (AbsenceDto stored in storedAbsences)
            {
                if (stored.AbsenceDate.HasValue)
                {
                    string m = AbsenceMonth.Canonicalize(stored.AbsenceDate.Value.Month.ToString(CultureInfo.InvariantCulture));
                    string key = StoredKey(stored.StudentCode, m, stored.AbsenceType);
                    if (dayTotalsByKey.TryGetValue(key, out (double Days, double Hours) current))
                    {
                        dayTotalsByKey[key] = (current.Days + stored.Days, current.Hours + stored.Hours);
                    }
                    else
                    {
                        dayTotalsByKey[key] = (stored.Days, stored.Hours);
                    }
                }
            }
        }

        string fileSection = Value(metadata, "section")
            ?? Value(metadata, "absence.classGuid")
            ?? Value(metadata, "class")
            ?? string.Empty;
        string normalizedFileSection = ImportNormalizer.NormalizeKey(fileSection);

        string defaultMonth = Value(metadata, "absence.month")
            ?? Value(metadata, "month")
            ?? string.Empty;
        string? fileLayout = Value(metadata, "absence.layout");

        return new ValidationLookupState(
            activeStudents,
            studentByCode,
            codeCycles,
            storedByKey,
            storedDatedByStudentMonth,
            dayTotalsByKey,
            fileSection,
            normalizedFileSection,
            defaultMonth,
            fileLayout);
    }

    private void EvaluateRow(
        ImportRow row,
        ImportContext context,
        ValidationLookupState lookup,
        ValidationAccumulator acc)
    {
        int rowNum = row.RowNumber;
        string code = ImportNormalizer.NormalizeStudentCode(Value(row.Values, "code"));

        if (string.IsNullOrWhiteSpace(code))
        {
            acc.Rejects.Add(new RowReject(rowNum, ImportErrorCodes.UnknownStudent, "رمز التلميذ غير محدد في هذا الصف."));
            return;
        }

        if (_guard is not null)
        {
            string rowMonth = Value(row.Values, "month") ?? lookup.DefaultMonth;
            DateOnly? rowDate = null;
            string? rawDate = Value(row.Values, "absence_date") ?? Value(row.Values, "date");
            if (!string.IsNullOrWhiteSpace(rawDate) && DateOnly.TryParse(rawDate, out DateOnly parsedDate))
            {
                rowDate = parsedDate;
            }

            AcademicWriteIntent intent = rowDate.HasValue
                ? AcademicWriteIntent.ForAbsenceDate(context.SchoolYear, rowDate.Value, lookup.StudentByCode.TryGetValue(code, out Student? st) ? st.Section : null)
                : !string.IsNullOrWhiteSpace(rowMonth)
                    ? AcademicWriteIntent.ForAbsenceMonth(context.SchoolYear, rowMonth, lookup.StudentByCode.TryGetValue(code, out Student? st2) ? st2.Section : null)
                    : AcademicWriteIntent.ForYear(Capability.AbsencesWrite, context.SchoolYear);

            AcademicWriteDecision decision = _guard.Evaluate(intent);
            if (decision.IsRefused)
            {
                acc.Rejects.Add(new RowReject(
                    rowNum,
                    decision.Code ?? AcademicWriteGuardErrorCodes.YearClosed,
                    decision.Reason ?? AcademicWriteGuard.DefaultYearClosedReason));
                return;
            }
        }

        if (!lookup.StudentByCode.TryGetValue(code, out Student? student))
        {
            if (lookup.CodeCycles.TryGetValue(code, out string? owningCycle)
                && !string.Equals(owningCycle, context.CycleCode, StringComparison.OrdinalIgnoreCase))
            {
                if (acc.SeenUnknownStudentCodes.Add(code))
                {
                    acc.Rejects.Add(new RowReject(
                        rowNum,
                        ImportErrorCodes.ForeignCycle,
                        $"التلميذ «{code}» مسجل في سلك تعليمي آخر ({owningCycle}) لهذا الموسم."));
                }
            }
            else
            {
                if (acc.SeenUnknownStudentCodes.Add(code))
                {
                    acc.Rejects.Add(new RowReject(
                        rowNum,
                        ImportErrorCodes.UnknownStudent,
                        $"التلميذ «{code}» غير موجود في سنة الجلسة والسلك المختارين."));
                    acc.Unmappable.Add(code);
                }
            }

            return;
        }

        acc.SeenStudentCodes.Add(code);

        string rawMonth = Value(row.Values, "month") ?? lookup.DefaultMonth;
        if (string.IsNullOrWhiteSpace(rawMonth) || !AbsenceMonth.IsValid(rawMonth))
        {
            acc.Rejects.Add(new RowReject(
                rowNum,
                ImportErrorCodes.InvalidMonth,
                $"صيغة الشهر غير صحيحة: «{rawMonth}».")
            {
                Field = rawMonth,
            });
            return;
        }

        string month = AbsenceMonth.Canonicalize(rawMonth);

        string rowSection = Value(row.Values, "section") ?? lookup.FileSection;
        string normalizedRowSection = ImportNormalizer.NormalizeKey(rowSection);
        string normalizedStudentSection = ImportNormalizer.NormalizeKey(student.Section);
        if (!string.IsNullOrEmpty(normalizedRowSection)
            && !string.IsNullOrEmpty(normalizedStudentSection)
            && !string.Equals(normalizedRowSection, normalizedStudentSection, StringComparison.Ordinal))
        {
            acc.Warnings.Add(new RowReject(
                rowNum,
                ImportErrorCodes.SectionMismatch,
                $"قسم التلميذ في الملف «{rowSection}» يختلف عن قسمه المحفوظ «{student.Section}»."));
        }

        IReadOnlyList<AbsenceEntryParsed> entries = ExtractEntries(row.Values);
        bool rowHasError = false;

        foreach (AbsenceEntryParsed entry in entries)
        {
            if (entry.IsBlank)
            {
                continue;
            }

            string key = StoredKey(code, month, entry.Type);
            if (!acc.SeenKeys.Add(key))
            {
                acc.Rejects.Add(new RowReject(
                    rowNum,
                    ImportErrorCodes.DuplicateStudentMonth,
                    $"تكرر تسجيل غياب التلميذ «{code}» للشهر {month} ونوع الغياب ({entry.Type}) في هذا الملف.")
                {
                    Field = month,
                });
                rowHasError = true;
                break;
            }

            if (!entry.IsValidNumber)
            {
                acc.Rejects.Add(new RowReject(
                    rowNum,
                    ImportErrorCodes.InvalidAbsenceNumber,
                    $"قيمة الغياب غير صالحة في الصف {rowNum} (يجب أن تكون أرقاماً غير سالبة ومضاعفاً لـ 0.5 للأيام).")
                {
                    Field = month,
                });
                rowHasError = true;
                break;
            }

            if (entry.IsOutOfRange)
            {
                acc.Rejects.Add(new RowReject(
                    rowNum,
                    ImportErrorCodes.AbsenceOutOfRange,
                    $"قيمة الغياب خارج النطاق المسموح (الأيام 0..31 والساعات 0..300).")
                {
                    Field = month,
                });
                rowHasError = true;
                break;
            }
        }

        if (rowHasError)
        {
            return;
        }

        acc.ValidRowCount++;

        if (lookup.StoredDatedByStudentMonth.Contains(StudentMonthKey(code, month)))
        {
            acc.Warnings.Add(new RowReject(
                rowNum,
                ImportErrorCodes.ManualRowsOverwritten,
                $"الملف يحتوي على غياب للتلميذ «{code}» للشهر {month}؛ سيتم استبدال السجلات اليدوية المحفوظة لذلك الشهر."));
        }

        foreach (AbsenceEntryParsed entry in entries)
        {
            string key = StoredKey(code, month, entry.Type);
            lookup.StoredByKey.TryGetValue(key, out AbsenceDto? stored);

            if (entry.IsBlank)
            {
                acc.SkippedBlankCount++;
                acc.Changes.Add(new AbsenceChange(
                    rowNum, code, student.FullName, month, entry.Type,
                    stored?.Days, stored?.Hours, null, null,
                    AbsenceChangeKind.SkippedBlank));
                continue;
            }

            double newDays = entry.DaysBlank ? (stored?.Days ?? 0) : entry.Days;
            double newHours = entry.HoursBlank ? (stored?.Hours ?? 0) : entry.Hours;

            if (lookup.DayTotalsByKey.TryGetValue(key, out (double Days, double Hours) dayTotal))
            {
                if (Math.Abs(dayTotal.Days - newDays) > 1e-6 || Math.Abs(dayTotal.Hours - newHours) > 1e-6)
                {
                    acc.Warnings.Add(new RowReject(
                        rowNum,
                        ImportErrorCodes.DayDetailDiffers,
                        $"تفاصيل الغياب اليومي المسجلة للتلميذ «{code}» ({dayTotal.Days} يوم، {dayTotal.Hours} ساعة) تختلف عن مجموع الملف ({newDays} يوم، {newHours} ساعة)."));
                }
            }

            if (newDays == 0 && newHours == 0)
            {
                if (stored != null)
                {
                    acc.ClearedCount++;
                    acc.Changes.Add(new AbsenceChange(
                        rowNum, code, student.FullName, month, entry.Type,
                        stored.Days, stored.Hours, 0, 0,
                        AbsenceChangeKind.Cleared));
                }
                else
                {
                    acc.UnchangedCount++;
                    acc.Changes.Add(new AbsenceChange(
                        rowNum, code, student.FullName, month, entry.Type,
                        null, null, 0, 0,
                        AbsenceChangeKind.Unchanged));
                }
            }
            else if (stored != null)
            {
                if (Math.Abs(stored.Days - newDays) < 1e-6 && Math.Abs(stored.Hours - newHours) < 1e-6)
                {
                    acc.UnchangedCount++;
                    acc.Changes.Add(new AbsenceChange(
                        rowNum, code, student.FullName, month, entry.Type,
                        stored.Days, stored.Hours, newDays, newHours,
                        AbsenceChangeKind.Unchanged));
                }
                else
                {
                    acc.ChangedCount++;
                    acc.Changes.Add(new AbsenceChange(
                        rowNum, code, student.FullName, month, entry.Type,
                        stored.Days, stored.Hours, newDays, newHours,
                        AbsenceChangeKind.Changed));
                }
            }
            else
            {
                acc.NewCount++;
                acc.Changes.Add(new AbsenceChange(
                    rowNum, code, student.FullName, month, entry.Type,
                    null, null, newDays, newHours,
                    AbsenceChangeKind.New));
            }
        }
    }

    private static void EvaluateRosterGaps(ValidationLookupState lookup, ValidationAccumulator acc)
    {
        if (string.IsNullOrEmpty(lookup.NormalizedFileSection))
        {
            return;
        }

        foreach (Student student in lookup.ActiveStudents)
        {
            if (!string.Equals(
                    ImportNormalizer.NormalizeKey(student.Section),
                    lookup.NormalizedFileSection,
                    StringComparison.Ordinal)
                || acc.SeenStudentCodes.Contains(student.Code))
            {
                continue;
            }

            acc.Warnings.Add(new RowReject(
                0,
                ImportErrorCodes.RosterGap,
                $"التلميذ «{student.FullName}» ({student.Code}) مسجل في القسم «{student.Section}» لكنه غير وارد في الملف."));
        }
    }

    private ImportReviewReport BuildSummary(
        string fileName,
        int totalRowCount,
        ValidationLookupState lookup,
        ValidationAccumulator acc)
    {
        string layout = !string.IsNullOrWhiteSpace(lookup.FileLayout)
            ? lookup.FileLayout
            : InferFallbackLayout(fileName);
        string? section = !string.IsNullOrWhiteSpace(lookup.FileSection)
            ? lookup.FileSection
            : acc.FirstRowSection;
        string? month = !string.IsNullOrWhiteSpace(lookup.DefaultMonth)
            ? lookup.DefaultMonth
            : string.Equals(layout, "L3", StringComparison.OrdinalIgnoreCase)
                ? "سنوي"
                : acc.FirstRowMonth;

        AbsenceDiff diff = new(
            acc.NewCount,
            acc.ChangedCount,
            acc.UnchangedCount,
            acc.ClearedCount,
            acc.SkippedBlankCount,
            acc.Changes)
        {
            Section = section,
            Month = month,
            Layout = layout,
        };

        bool canCommit = diff.TotalChanges > 0 && acc.ValidRowCount > 0;

        return new ImportReviewReport(
            Kind,
            fileName,
            totalRowCount,
            acc.ValidRowCount,
            acc.Rejects,
            acc.Unmappable,
            canCommit)
        {
            Warnings = acc.Warnings,
            AbsenceDiff = diff,
        };
    }

    private static string InferFallbackLayout(string fileName)
    {
        if (fileName.Contains("_classe_", StringComparison.OrdinalIgnoreCase))
        {
            return Regex.IsMatch(fileName, @"_mois_\d+", RegexOptions.IgnoreCase)
                ? "L2"
                : "L3";
        }

        if (fileName.Contains("_etab_", StringComparison.OrdinalIgnoreCase))
        {
            return "L4";
        }

        return fileName.StartsWith("export_abs_mois_", StringComparison.OrdinalIgnoreCase)
            ? "L1"
            : "Massar";
    }

    private static string StoredKey(string code, string month, AbsenceType type) =>
        $"{code.Trim().ToUpperInvariant()}|{month.Trim()}|{(int)type}";

    private static string StudentMonthKey(string code, string month) =>
        $"{code.Trim().ToUpperInvariant()}|{month.Trim()}";

    private static string? Value(IReadOnlyDictionary<string, string?> values, string key) =>
        values.TryGetValue(key, out string? val) && !string.IsNullOrWhiteSpace(val) ? val.Trim() : null;

    private static IReadOnlyList<AbsenceEntryParsed> ExtractEntries(
        IReadOnlyDictionary<string, string?> values)
    {
        if (values.TryGetValue("absence_type", out string? rawType) || values.TryGetValue("type", out rawType))
        {
            AbsenceType type = ParseAbsenceType(rawType);
            string? rawDays = Value(values, "days");
            string? rawHours = Value(values, "hours");
            return [ParseEntry(type, rawDays, rawHours)];
        }

        string? jDays = Value(values, "justified_days");
        string? jHours = Value(values, "justified_hours");
        string? uDays = Value(values, "unjustified_days");
        string? uHours = Value(values, "unjustified_hours");

        return [
            ParseEntry(AbsenceType.Justified, jDays, jHours),
            ParseEntry(AbsenceType.Unjustified, uDays, uHours)
        ];
    }

    private static AbsenceEntryParsed ParseEntry(AbsenceType type, string? rawDays, string? rawHours)
    {
        bool daysBlank = string.IsNullOrWhiteSpace(rawDays);
        bool hoursBlank = string.IsNullOrWhiteSpace(rawHours);

        if (daysBlank && hoursBlank)
        {
            return new AbsenceEntryParsed(type, 0, 0, IsBlank: true, IsValidNumber: true, IsOutOfRange: false, DaysBlank: true, HoursBlank: true);
        }

        double days = 0;
        double hours = 0;
        bool valid = true;

        if (!daysBlank)
        {
            string dText = ImportNormalizer.ToLatinDigits(rawDays).Replace(',', '.');
            if (!double.TryParse(dText, NumberStyles.Float, CultureInfo.InvariantCulture, out days)
                || !double.IsFinite(days)
                || days < 0
                || Math.Abs((days * 2) - Math.Round(days * 2)) > 1e-6)
            {
                valid = false;
            }
        }

        if (!hoursBlank)
        {
            string hText = ImportNormalizer.ToLatinDigits(rawHours).Replace(',', '.');
            if (!double.TryParse(hText, NumberStyles.Float, CultureInfo.InvariantCulture, out hours)
                || !double.IsFinite(hours)
                || hours < 0)
            {
                valid = false;
            }
        }

        if (!valid)
        {
            return new AbsenceEntryParsed(type, days, hours, IsBlank: false, IsValidNumber: false, IsOutOfRange: false, DaysBlank: daysBlank, HoursBlank: hoursBlank);
        }

        bool outOfRange = (!daysBlank && (days is < 0 or > 31)) || (!hoursBlank && (hours is < 0 or > 300));
        return new AbsenceEntryParsed(type, days, hours, IsBlank: false, IsValidNumber: true, IsOutOfRange: outOfRange, DaysBlank: daysBlank, HoursBlank: hoursBlank);
    }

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

    private sealed record AbsenceEntryParsed(
        AbsenceType Type,
        double Days,
        double Hours,
        bool IsBlank,
        bool IsValidNumber,
        bool IsOutOfRange,
        bool DaysBlank = false,
        bool HoursBlank = false);
}
