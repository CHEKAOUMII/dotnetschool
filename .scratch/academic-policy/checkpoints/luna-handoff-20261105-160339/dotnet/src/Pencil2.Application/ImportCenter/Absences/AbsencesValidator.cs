using System.Globalization;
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

        // Query active students in the current cycle and year
        IReadOnlyList<Student> activeStudents = await _students
            .ListByYearAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);

        var studentByCode = new Dictionary<string, Student>(StringComparer.OrdinalIgnoreCase);
        foreach (Student student in activeStudents)
        {
            studentByCode.TryAdd(ImportNormalizer.NormalizeStudentCode(student.Code), student);
        }

        // Query all code->cycle entries for the year to distinguish foreign cycle from unknown student
        IReadOnlyDictionary<string, string> codeCycles = await _students
            .ListCodeCyclesAsync(context.SchoolYear, ct)
            .ConfigureAwait(false);

        // Query existing absences for the year and cycle to compute diffs and check manual overwrite
        IReadOnlyList<AbsenceDto> storedAbsences = await _absences
            .ListByYearAsync(context.SchoolYear, context.CycleCode, ct)
            .ConfigureAwait(false);

        var storedByKey = new Dictionary<string, AbsenceDto>(StringComparer.OrdinalIgnoreCase);
        var storedDatedByStudentMonth = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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

        // Query day rows if available to check DAY_DETAIL_DIFFERS warning
        IReadOnlyList<AbsenceDay> storedDays = await _absences
            .ListDaysAsync(context.SchoolYear, context.CycleCode, null, null, ct)
            .ConfigureAwait(false);

        var dayTotalsByKey = new Dictionary<string, (double Days, double Hours)>(StringComparer.OrdinalIgnoreCase);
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

        // Also incorporate any dated AbsenceDto rows into dayTotalsByKey if dayRows were not present in absence_days table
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

        var rejects = new List<RowReject>();
        var warnings = new List<RowReject>();
        var unmappable = new List<string>();
        var changes = new List<AbsenceChange>();

        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenStudentCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenUnknownStudentCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int newCount = 0;
        int changedCount = 0;
        int unchangedCount = 0;
        int clearedCount = 0;
        int skippedBlankCount = 0;
        int validRowCount = 0;

        foreach (ImportRow row in rows)
        {
            int rowNum = row.RowNumber;
            string code = ImportNormalizer.NormalizeStudentCode(Value(row.Values, "code"));

            if (string.IsNullOrWhiteSpace(code))
            {
                rejects.Add(new RowReject(rowNum, ImportErrorCodes.UnknownStudent, "رمز التلميذ غير محدد في هذا الصف."));
                continue;
            }

            if (_guard is not null)
            {
                string rowMonth = Value(row.Values, "month") ?? defaultMonth;
                DateOnly? rowDate = null;
                string? rawDate = Value(row.Values, "absence_date") ?? Value(row.Values, "date");
                if (!string.IsNullOrWhiteSpace(rawDate) && DateOnly.TryParse(rawDate, out DateOnly parsedDate))
                {
                    rowDate = parsedDate;
                }

                AcademicWriteIntent intent = rowDate.HasValue
                    ? AcademicWriteIntent.ForAbsenceDate(context.SchoolYear, rowDate.Value, studentByCode.TryGetValue(code, out Student? st) ? st.Section : null)
                    : !string.IsNullOrWhiteSpace(rowMonth)
                        ? AcademicWriteIntent.ForAbsenceMonth(context.SchoolYear, rowMonth, studentByCode.TryGetValue(code, out Student? st2) ? st2.Section : null)
                        : AcademicWriteIntent.ForYear(Capability.AbsencesWrite, context.SchoolYear);

                AcademicWriteDecision decision = _guard.Evaluate(intent);
                if (decision.IsRefused)
                {
                    rejects.Add(new RowReject(
                        rowNum,
                        decision.Code ?? AcademicWriteGuardErrorCodes.YearClosed,
                        decision.Reason ?? AcademicWriteGuard.DefaultYearClosedReason));
                    continue;
                }
            }

            if (!studentByCode.TryGetValue(code, out Student? student))
            {
                if (codeCycles.TryGetValue(code, out string? owningCycle)
                    && !string.Equals(owningCycle, context.CycleCode, StringComparison.OrdinalIgnoreCase))
                {
                    if (seenUnknownStudentCodes.Add(code))
                    {
                        rejects.Add(new RowReject(
                            rowNum,
                            ImportErrorCodes.ForeignCycle,
                            $"التلميذ «{code}» مسجل في سلك تعليمي آخر ({owningCycle}) لهذا الموسم."));
                    }
                }
                else
                {
                    if (seenUnknownStudentCodes.Add(code))
                    {
                        rejects.Add(new RowReject(
                            rowNum,
                            ImportErrorCodes.UnknownStudent,
                            $"التلميذ «{code}» غير موجود في السنة والسلك النشطين."));
                        unmappable.Add(code);
                    }
                }

                continue;
            }

            seenStudentCodes.Add(code);

            // Month validation
            string rawMonth = Value(row.Values, "month") ?? defaultMonth;
            if (string.IsNullOrWhiteSpace(rawMonth) || !AbsenceMonth.IsValid(rawMonth))
            {
                rejects.Add(new RowReject(
                    rowNum,
                    ImportErrorCodes.InvalidMonth,
                    $"صيغة الشهر غير صحيحة: «{rawMonth}».")
                {
                    Field = rawMonth,
                });
                continue;
            }

            string month = AbsenceMonth.Canonicalize(rawMonth);

            // Section mismatch warning
            string rowSection = Value(row.Values, "section") ?? fileSection;
            string normalizedRowSection = ImportNormalizer.NormalizeKey(rowSection);
            string normalizedStudentSection = ImportNormalizer.NormalizeKey(student.Section);
            if (!string.IsNullOrEmpty(normalizedRowSection)
                && !string.IsNullOrEmpty(normalizedStudentSection)
                && !string.Equals(normalizedRowSection, normalizedStudentSection, StringComparison.Ordinal))
            {
                warnings.Add(new RowReject(
                    rowNum,
                    ImportErrorCodes.SectionMismatch,
                    $"قسم التلميذ في الملف «{rowSection}» يختلف عن قسمه المحفوظ «{student.Section}»."));
            }

            // Extract entries for this row
            var entries = ExtractEntries(row.Values, month);
            bool rowHasError = false;

            // Pre-validate entries for duplicate within file, format, bounds
            foreach (var entry in entries)
            {
                if (entry.IsBlank)
                {
                    continue;
                }

                string key = StoredKey(code, month, entry.Type);
                if (!seenKeys.Add(key))
                {
                    rejects.Add(new RowReject(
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
                    rejects.Add(new RowReject(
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
                    rejects.Add(new RowReject(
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
                continue;
            }

            validRowCount++;

            // Check manual rows overwritten warning
            if (storedDatedByStudentMonth.Contains(StudentMonthKey(code, month)))
            {
                warnings.Add(new RowReject(
                    rowNum,
                    ImportErrorCodes.ManualRowsOverwritten,
                    $"الملف يحتوي على غياب للتلميذ «{code}» للشهر {month}؛ سيتم استبدال السجلات اليدوية المحفوظة لذلك الشهر."));
            }

            // Process diffs and day-detail checks for each valid entry
            foreach (var entry in entries)
            {
                string key = StoredKey(code, month, entry.Type);
                storedByKey.TryGetValue(key, out AbsenceDto? stored);

                if (entry.IsBlank)
                {
                    skippedBlankCount++;
                    changes.Add(new AbsenceChange(
                        rowNum, code, student.FullName, month, entry.Type,
                        stored?.Days, stored?.Hours, null, null,
                        AbsenceChangeKind.SkippedBlank));
                    continue;
                }

                // D3: One counter of a pair is blank and the other is filled: the blank counter keeps its stored value (or 0)
                double newDays = entry.DaysBlank ? (stored?.Days ?? 0) : entry.Days;
                double newHours = entry.HoursBlank ? (stored?.Hours ?? 0) : entry.Hours;

                // Day detail differs check
                if (dayTotalsByKey.TryGetValue(key, out (double Days, double Hours) dayTotal))
                {
                    if (Math.Abs(dayTotal.Days - newDays) > 1e-6 || Math.Abs(dayTotal.Hours - newHours) > 1e-6)
                    {
                        warnings.Add(new RowReject(
                            rowNum,
                            ImportErrorCodes.DayDetailDiffers,
                            $"تفاصيل الغياب اليومي المسجلة للتلميذ «{code}» ({dayTotal.Days} يوم، {dayTotal.Hours} ساعة) تختلف عن مجموع الملف ({newDays} يوم، {newHours} ساعة)."));
                    }
                }

                if (newDays == 0 && newHours == 0)
                {
                    if (stored != null)
                    {
                        clearedCount++;
                        changes.Add(new AbsenceChange(
                            rowNum, code, student.FullName, month, entry.Type,
                            stored.Days, stored.Hours, 0, 0,
                            AbsenceChangeKind.Cleared));
                    }
                    else
                    {
                        unchangedCount++;
                        changes.Add(new AbsenceChange(
                            rowNum, code, student.FullName, month, entry.Type,
                            null, null, 0, 0,
                            AbsenceChangeKind.Unchanged));
                    }
                }
                else if (stored != null)
                {
                    if (Math.Abs(stored.Days - newDays) < 1e-6 && Math.Abs(stored.Hours - newHours) < 1e-6)
                    {
                        unchangedCount++;
                        changes.Add(new AbsenceChange(
                            rowNum, code, student.FullName, month, entry.Type,
                            stored.Days, stored.Hours, newDays, newHours,
                            AbsenceChangeKind.Unchanged));
                    }
                    else
                    {
                        changedCount++;
                        changes.Add(new AbsenceChange(
                            rowNum, code, student.FullName, month, entry.Type,
                            stored.Days, stored.Hours, newDays, newHours,
                            AbsenceChangeKind.Changed));
                    }
                }
                else
                {
                    newCount++;
                    changes.Add(new AbsenceChange(
                        rowNum, code, student.FullName, month, entry.Type,
                        null, null, newDays, newHours,
                        AbsenceChangeKind.New));
                }
            }
        }

        // Roster gap check: students belonging to the target section not present in the file
        if (!string.IsNullOrEmpty(normalizedFileSection))
        {
            foreach (Student student in activeStudents)
            {
                if (string.Equals(ImportNormalizer.NormalizeKey(student.Section), normalizedFileSection, StringComparison.Ordinal)
                    && !seenStudentCodes.Contains(student.Code))
                {
                    warnings.Add(new RowReject(
                        0,
                        ImportErrorCodes.RosterGap,
                        $"التلميذ «{student.FullName}» ({student.Code}) مسجل في القسم «{student.Section}» لكنه غير وارد في الملف."));
                }
            }
        }

        var diff = new AbsenceDiff(newCount, changedCount, unchangedCount, clearedCount, skippedBlankCount, changes);
        bool canCommit = diff.TotalChanges > 0 && validRowCount > 0;

        return new ImportReviewReport(
            Kind,
            fileName,
            rows.Count,
            validRowCount,
            rejects,
            unmappable,
            canCommit)
        {
            Warnings = warnings,
            AbsenceDiff = diff,
        };
    }

    private static string StoredKey(string code, string month, AbsenceType type) =>
        $"{code.Trim().ToUpperInvariant()}|{month.Trim()}|{(int)type}";

    private static string StudentMonthKey(string code, string month) =>
        $"{code.Trim().ToUpperInvariant()}|{month.Trim()}";

    private static string? Value(IReadOnlyDictionary<string, string?> values, string key) =>
        values.TryGetValue(key, out string? val) && !string.IsNullOrWhiteSpace(val) ? val.Trim() : null;

    private static IReadOnlyList<AbsenceEntryParsed> ExtractEntries(
        IReadOnlyDictionary<string, string?> values,
        string month)
    {
        // Case 1: single absence type specified directly in row
        if (values.TryGetValue("absence_type", out string? rawType) || values.TryGetValue("type", out rawType))
        {
            AbsenceType type = ParseAbsenceType(rawType);
            string? rawDays = Value(values, "days");
            string? rawHours = Value(values, "hours");
            return [ParseEntry(type, rawDays, rawHours)];
        }

        // Case 2: standard Massar format with both justified and unjustified columns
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
