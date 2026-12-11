// Reader for the confirmed Massar MoyenneCc average workbook (collegial cycle only).
// The template layout is fixed: headers in row 8 (A ر.ت, B رقم التلميذ, C اسم التلميذ,
// D–M subject averages, N المعدل) and student rows from row 9. Columns after N
// (annual/exam columns) are ignored. No other layout is guessed.
using System.Globalization;
using ClosedXML.Excel;
using ClosedXML.Excel.CalcEngine;
using Pencil2.Application.Grades;
using Pencil2.Application.Grading;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public sealed class MassarAverageWorkbookReader : IMassarAverageWorkbookReader
{
    private const int HeaderRow = 8;
    private const int DataStartRow = 9;

    private const int StudentCodeColumn = 2; // B
    private const int StudentNameColumn = 3; // C
    private const int SubjectFirstColumn = 4; // D
    private const int SubjectLastColumn = 13; // M
    private const int AverageColumn = 14; // N

    private const int YearColumn = 7; // G2
    private const int YearRow = 2;
    private const int SemesterColumn = 8; // H3
    private const int SemesterRow = 3;
    private const int LevelColumn = 2; // B5
    private const int SectionColumn = 4; // D5
    private const int MetadataRow = 5;

    public Task<MassarAverageWorkbook> ReadAsync(string path, CancellationToken ct = default) =>
        Task.Run(() => ReadWorkbook(path, ct), ct);

    private static MassarAverageWorkbook ReadWorkbook(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new MassarAverageWorkbookException(
                "يرجى تحديد ملف مسار صالح لقراءة معدلات المراقبة المستمرة.");
        }

        try
        {
            using var workbook = new XLWorkbook(path);
            return ReadWorkbook(workbook, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (MassarAverageWorkbookException)
        {
            throw;
        }
        catch (Exception exception) when (IsWorkbookReadException(exception))
        {
            // Do not leak the file path or library details in the user-facing error.
            throw new MassarAverageWorkbookException(
                "تعذر قراءة ملف مسار المحدد. تأكد من أنه ملف MoyenneCc صالح بصيغة xlsx صادر من مسار.");
        }
    }

    private static bool IsWorkbookReadException(Exception exception) =>
        exception is ClosedXML.Excel.Exceptions.ClosedXMLException
            or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException
            or IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or FileFormatException
        // ClosedXML 0.105.1 keeps PartStructureException internal; match it by name.
        || string.Equals(
            exception.GetType().FullName,
            "ClosedXML.Excel.IO.PartStructureException",
            StringComparison.Ordinal);

    private static MassarAverageWorkbook ReadWorkbook(XLWorkbook workbook, CancellationToken ct)
    {
        var context = new ReadContext();
        var sheets = new List<MassarAverageSheet>();

        foreach (IXLWorksheet worksheet in workbook.Worksheets)
        {
            ct.ThrowIfCancellationRequested();
            MassarAverageSheet? sheet = TryReadSheet(worksheet, context, ct);
            if (sheet is not null)
            {
                sheets.Add(sheet);
            }
        }

        if (sheets.Count == 0)
        {
            throw new MassarAverageWorkbookException(
                "لا يحتوي الملف على ورقة قسم بها سطور تلاميذ قابلة للقراءة. تأكد من أنه ملف MoyenneCc صادر من مسار.");
        }

        return new MassarAverageWorkbook(
            context.SchoolYear!,
            CycleCodes.Collegial,
            context.Semester!.Value,
            sheets);
    }

    private static MassarAverageSheet? TryReadSheet(
        IXLWorksheet worksheet,
        ReadContext context,
        CancellationToken ct)
    {
        int lastRow = worksheet.RangeUsed()?.LastRow().RowNumber() ?? 0;
        if (lastRow < DataStartRow)
        {
            return null;
        }

        // Extra exam columns on the cover do not count as student data.
        if (!HasDataRows(worksheet, lastRow, ct))
        {
            return null;
        }

        ValidateFixedHeaders(worksheet);
        List<string> subjectCodes = ResolveSubjectColumns(worksheet);

        string schoolYear = ImportNormalizer.NormalizeSchoolYear(
            GetCellText(worksheet.Cell(YearRow, YearColumn)))
            ?? throw new MassarAverageWorkbookException(
                "سنة البيانات في الخلية G2 غير صالحة أو مفقودة في ورقة أحد الأقسام. تأكد من أن الملف صادر عن مسار للسنة الدراسية المطلوبة.");

        int semester = ParseSemester(GetCellText(worksheet.Cell(SemesterRow, SemesterColumn)));

        string section = ImportNormalizer.ToLatinDigits(
            GetCellText(worksheet.Cell(MetadataRow, SectionColumn))).Trim();
        if (section.Length == 0)
        {
            throw new MassarAverageWorkbookException(
                "رمز القسم مفقود في الخلية D5 في ورقة أحد الأقسام. أعد تصدير ملف MoyenneCc من مسار ثم حاول مجدداً.");
        }

        string levelCode = ResolveCollegialLevelCode(
            GetCellText(worksheet.Cell(MetadataRow, LevelColumn)))
            ?? throw new MassarAverageWorkbookException(
                "تعذر التعرف على المستوى في الخلية B5. هذه القراءة مخصصة لملفات السلك الثانوي الإعدادي بصيغة MoyenneCc.");

        string? sectionLevelCode = ResolveCollegialLevelCode(section);
        if (sectionLevelCode is null)
        {
            throw new MassarAverageWorkbookException(
                "تعذر التعرف على مستوى القسم في الخلية D5. هذه القراءة مخصصة لملفات السلك الثانوي الإعدادي بصيغة MoyenneCc.");
        }

        if (!string.Equals(levelCode, sectionLevelCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new MassarAverageWorkbookException(
                "يوجد تعارض بين المستوى في الخلية B5 ورمز القسم في الخلية D5 في ورقة أحد الأقسام. أعد تصدير ملف MoyenneCc من مسار ثم حاول مجدداً.");
        }

        if (!context.Sections.Add(SectionKey(section)))
        {
            throw new MassarAverageWorkbookException(
                "يوجد تكرار في رمز القسم بين أوراق الملف. كل ورقة قسم يجب أن تحمل رمز قسم مختلفاً.");
        }

        if (!string.Equals(
                SectionKey(worksheet.Name),
                SectionKey(section),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new MassarAverageWorkbookException(
                "اسم ورقة القسم لا يطابق رمز القسم في الخلية D5. أعد تصدير ملف MoyenneCc من مسار ثم حاول مجدداً.");
        }

        if (context.SchoolYear is null)
        {
            context.SchoolYear = schoolYear;
        }
        else if (!string.Equals(context.SchoolYear, schoolYear, StringComparison.Ordinal))
        {
            throw new MassarAverageWorkbookException(
                "توجد أوراق أقسام بسنة دراسية مختلفة داخل الملف نفسه. اختر ملفاً صادراً من مسار لسنة دراسية واحدة.");
        }

        if (context.Semester is null)
        {
            context.Semester = semester;
        }
        else if (context.Semester.Value != semester)
        {
            throw new MassarAverageWorkbookException(
                "توجد أوراق أقسام بدورة دراسية مختلفة داخل الملف نفسه. اختر ملفاً صادراً من مسار لدورة دراسية واحدة.");
        }

        var rows = new List<MassarAverageReferenceRow>();
        for (int row = DataStartRow; row <= lastRow; row++)
        {
            ct.ThrowIfCancellationRequested();
            if (IsRowBlank(worksheet, row, StudentCodeColumn, AverageColumn))
            {
                continue;
            }

            string studentCode = ImportNormalizer.NormalizeStudentCode(
                GetCellText(worksheet.Cell(row, StudentCodeColumn)));
            if (studentCode.Length == 0)
            {
                throw new MassarAverageWorkbookException(
                    $"يوجد سطر بيانات في الصف {row} بدون رقم تلميذ صالح في العمود B. تحقق من سطر البيانات أو أعد تصدير الملف من مسار.");
            }

            if (!context.StudentCodes.Add(studentCode))
            {
                throw new MassarAverageWorkbookException(
                    $"يوجد تكرار في رقم التلميذ في الصف {row}. كل تلميذ يجب أن يظهر مرة واحدة فقط في الملف.");
            }

            string studentName = ImportNormalizer.Text(
                GetCellText(worksheet.Cell(row, StudentNameColumn)));

            var subjectAverages = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < subjectCodes.Count; index++)
            {
                int column = SubjectFirstColumn + index;
                subjectAverages[subjectCodes[index]] =
                    ParseGrade(worksheet.Cell(row, column), row, column);
            }

            double? average = ParseGrade(
                worksheet.Cell(row, AverageColumn), row, AverageColumn);
            rows.Add(new MassarAverageReferenceRow(
                row, studentCode, studentName, average, subjectAverages));
        }

        return new MassarAverageSheet(worksheet.Name, section, levelCode, rows);
    }

    private static void ValidateFixedHeaders(IXLWorksheet worksheet)
    {
        bool matches =
            HeaderMatches(worksheet, 1, "ر.ت")
            && HeaderMatches(worksheet, StudentCodeColumn, "رقم التلميذ")
            && HeaderMatches(worksheet, StudentNameColumn, "اسم التلميذ")
            && HeaderMatches(worksheet, AverageColumn, "المعدل");

        if (!matches)
        {
            throw new MassarAverageWorkbookException(
                "عناوين الصف 8 لا تطابق قالب ملف معدلات مسار المتوقع في ورقة أحد الأقسام. أعد تصدير الملف من مسار بصيغة MoyenneCc ثم حاول مجدداً.");
        }
    }

    private static bool HeaderMatches(IXLWorksheet worksheet, int column, string expected)
    {
        string actual = ImportNormalizer.NormalizeKey(
            GetCellText(worksheet.Cell(HeaderRow, column)));
        return string.Equals(
            actual,
            ImportNormalizer.NormalizeKey(expected),
            StringComparison.Ordinal);
    }

    private static List<string> ResolveSubjectColumns(IXLWorksheet worksheet)
    {
        var codes = new List<string>(SubjectLastColumn - SubjectFirstColumn + 1);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int column = SubjectFirstColumn; column <= SubjectLastColumn; column++)
        {
            IXLCell cell = worksheet.Cell(HeaderRow, column);
            string header = ImportNormalizer.Text(GetCellText(cell));
            string? code = header.Length == 0
                ? null
                : SubjectCatalog.ResolveCode(header)
                    ?? MassarSubjectAliases.ResolveCode(header);

            if (code is null)
            {
                throw new MassarAverageWorkbookException(
                    $"عمود المادة في الخلية {ColumnLetter(column)}8 غير معروف أو مفقود. أعد تصدير ملف MoyenneCc من مسار ثم حاول مجدداً.");
            }

            if (!seen.Add(code))
            {
                throw new MassarAverageWorkbookException(
                    $"يوجد تكرار لعمود المادة نفسها في الصف 8 عند الخلية {ColumnLetter(column)}8. أعد تصدير ملف MoyenneCc من مسار ثم حاول مجدداً.");
            }

            codes.Add(code);
        }

        return codes;
    }

    private static int ParseSemester(string text)
    {
        return NotesCcSemester.Resolve(text) switch
        {
            NotesCcSemester.First => 1,
            NotesCcSemester.Second => 2,
            _ => throw new MassarAverageWorkbookException(
                "الدورة الدراسية في الخلية H3 غير صالحة أو مفقودة في ورقة أحد الأقسام. تأكد من أن الملف صادر عن مسار لدورة دراسية واحدة معروفة."),
        };
    }

    private static string? ResolveCollegialLevelCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? fromCollegialLevels = CollegialLevels.MatchFromSection(text).Code;
        if (fromCollegialLevels is not null)
        {
            candidates.Add(fromCollegialLevels.ToUpperInvariant());
        }

        string? mappedFromResolver = EducationLevelStageResolver
            .Canonicalize(text, CycleCodes.Collegial) switch
        {
            "1AC" => "1APIC",
            "2AC" => "2APIC",
            "3AC" => "3APIC",
            _ => null,
        };
        if (mappedFromResolver is not null)
        {
            candidates.Add(mappedFromResolver);
        }

        return candidates.Count == 1 ? candidates.Single() : null;
    }

    private static bool HasDataRows(IXLWorksheet worksheet, int lastRow, CancellationToken ct)
    {
        for (int row = DataStartRow; row <= lastRow; row++)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsRowBlank(worksheet, row, StudentCodeColumn, AverageColumn))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsRowBlank(IXLWorksheet worksheet, int row, int firstColumn, int lastColumn)
    {
        for (int column = firstColumn; column <= lastColumn; column++)
        {
            if (!IsCellBlank(worksheet.Cell(row, column)))
            {
                return false;
            }
        }

        return true;
    }

    private static double? ParseGrade(IXLCell cell, int row, int column)
    {
        if (cell.IsEmpty() && !cell.HasFormula)
        {
            return null;
        }

        string columnLetter = ColumnLetter(column);

        if (cell.DataType == XLDataType.Number)
        {
            double value = cell.GetDouble();
            return ValidateGradeRange(value, row, columnLetter);
        }

        if (cell.DataType is XLDataType.DateTime or XLDataType.TimeSpan
            or XLDataType.Boolean or XLDataType.Error)
        {
            throw MalformedGrade(row, columnLetter);
        }

        string text = ImportNormalizer.ToLatinDigits(GetCellText(cell)).Trim();
        if (text.Length == 0)
        {
            if (cell.HasFormula)
            {
                throw MalformedGrade(row, columnLetter);
            }

            return null;
        }

        string normalized = text
            .Replace(',', '.')
            .Replace('\u066B', '.');
        if (!double.TryParse(
                normalized,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed))
        {
            throw MalformedGrade(row, columnLetter);
        }

        return ValidateGradeRange(parsed, row, columnLetter);
    }

    private static double? ValidateGradeRange(double value, int row, string columnLetter)
    {
        if (!double.IsFinite(value))
        {
            throw MalformedGrade(row, columnLetter);
        }

        if (value < 0 || value > 20)
        {
            throw new MassarAverageWorkbookException(
                $"معدل خارج النطاق المسموح (بين 0 و20) في الصف {row} والعمود {columnLetter}. صحح القيمة في مسار ثم أعد تصدير الملف.");
        }

        return value;
    }

    private static MassarAverageWorkbookException MalformedGrade(int row, string columnLetter) =>
        new(
            $"قيمة غير رقمية في الصف {row} والعمود {columnLetter}. أدخل معدلات رقمية بين 0 و20 أو اترك الخلية فارغة، ثم أعد تصدير الملف من مسار.");

    private static string GetCellText(IXLCell cell)
    {
        if (cell.IsEmpty())
        {
            return string.Empty;
        }

        try
        {
            return cell.DataType switch
            {
                XLDataType.DateTime => cell.GetDateTime()
                    .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                XLDataType.Number => cell.GetFormattedString(),
                _ => cell.GetString(),
            };
        }
        catch (ExpressionParseException) when (cell.HasFormula)
        {
            int row = cell.Address.RowNumber;
            string column = ColumnLetter(cell.Address.ColumnNumber);
            throw new MassarAverageWorkbookException(
                $"تعذرت قراءة الصيغة في الصف {row} والعمود {column}. أعد تصدير الملف من مسار.");
        }
    }

    private static bool IsCellBlank(IXLCell cell) =>
        string.IsNullOrWhiteSpace(GetCellText(cell));

    private static string ColumnLetter(int column)
    {
        var letters = new Stack<char>();
        while (column > 0)
        {
            column--;
            letters.Push((char)('A' + (column % 26)));
            column /= 26;
        }

        return new string([.. letters]);
    }

    private static string SectionKey(string? value) =>
        ImportNormalizer.NormalizeSectionCode(value);

    private sealed class ReadContext
    {
        public string? SchoolYear { get; set; }

        public int? Semester { get; set; }

        public HashSet<string> Sections { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> StudentCodes { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
