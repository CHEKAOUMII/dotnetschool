// Pencil2 — Massar Absence layout detection and constants for the four Massar absence files:
// L1: Monthly entry template (export_abs_mois_<M>.xlsx)
// L2: Class monthly summary day grid (export_abs_classe_<GUID>_mois_<M>.xlsx)
// L3: Class yearly summary (export_abs_classe_<GUID>_mois_.xlsx)
// L4: Establishment summary (export_abs_etab_<GUID>_mois_.xlsx)
using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public enum MassarAbsenceLayoutKind
{
    L1,
    L2,
    L3,
    L4
}

public static partial class MassarAbsenceLayout
{
    public const string SheetName = "Data";

    public const string LayoutL1 = "L1";
    public const string LayoutL2 = "L2";
    public const string LayoutL3 = "L3";
    public const string LayoutL4 = "L4";

    public const int EmptyCodeLookaheadRows = 4; // current + 4 = 5 consecutive empty rows

    public static readonly Regex StudentCodeRegex = GetStudentCodeRegex();

    [GeneratedRegex(@"^[A-Z]\d{9}$", RegexOptions.CultureInvariant)]
    private static partial Regex GetStudentCodeRegex();

    public static readonly Regex GuidRegex = GetGuidRegex();

    [GeneratedRegex(@"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})")]
    private static partial Regex GetGuidRegex();

    public static readonly Regex MonthFileNameRegex = GetMonthFileNameRegex();

    [GeneratedRegex(@"_mois_(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex GetMonthFileNameRegex();

    public static class MetadataKeys
    {
        public const string Layout = "absence.layout";
        public const string Month = "absence.month";
        public const string ClassGuid = "absence.classGuid";
        public const string Nefstat = "absence.nefstat";
        public const string Session = "absence.session";
        public const string SchoolCode = "school_code";
        public const string SchoolName = "school_name";
        public const string SchoolYear = "schoolYear";
        public const string Level = "level";
        public const string Section = "section";
    }

    public static class RowKeys
    {
        public const string Code = "code";
        public const string MassarId = "massar_id";
        public const string FullName = "full_name";
        public const string Level = "level";
        public const string Section = "section";
        public const string Month = "month";
        public const string JustifiedDays = "justified_days";
        public const string JustifiedHours = "justified_hours";
        public const string UnjustifiedDays = "unjustified_days";
        public const string UnjustifiedHours = "unjustified_hours";
    }

    public static bool CanRead(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        string name = Path.GetFileName(fileName);
        return !name.StartsWith("~$", StringComparison.Ordinal)
            && string.Equals(
                Path.GetExtension(name),
                ".xlsx",
                StringComparison.OrdinalIgnoreCase);
    }

    public static IXLWorksheet? FindDataSheet(XLWorkbook workbook)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        return workbook.Worksheets.FirstOrDefault(
            s => string.Equals(s.Name, SheetName, StringComparison.OrdinalIgnoreCase));
    }

    public static MassarAbsenceLayoutKind DetectLayout(IXLWorksheet sheet, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        if (IsL1Layout(sheet))
        {
            return MassarAbsenceLayoutKind.L1;
        }

        if (IsL2Layout(sheet))
        {
            return MassarAbsenceLayoutKind.L2;
        }

        if (IsL3OrL4Header(sheet))
        {
            if (HasStudentCodesInColumnD(sheet))
            {
                return MassarAbsenceLayoutKind.L3;
            }

            // Looks like L3 summary grid but rows contain classes instead of student codes
            throw new ImportReadException(
                ImportErrorCodes.AbsenceSummaryNotImportable,
                "هذا ملخص على مستوى الأقسام ولا يحتوي على التلاميذ. صدّر ملف القسم من مسار");
        }

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            string fileName = Path.GetFileName(filePath);
            if (fileName.StartsWith("export_abs_etab_", StringComparison.OrdinalIgnoreCase))
            {
                throw new ImportReadException(
                    ImportErrorCodes.AbsenceSummaryNotImportable,
                    "هذا ملخص على مستوى الأقسام ولا يحتوي على التلاميذ. صدّر ملف القسم من مسار");
            }
        }

        throw new ImportTemplateException("ملف غير معروف أو لا يطابق نماذج مسار للغياب.");
    }

    public static bool IsL1Layout(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        string e2 = sheet.Cell(2, 5).GetString().Trim(); // E2
        if (!Guid.TryParse(e2, out _))
        {
            return false;
        }

        string f2 = ImportNormalizer.ToLatinDigits(sheet.Cell(2, 6).GetString().Trim()); // F2
        if (!int.TryParse(f2, out int month) || month < 1 || month > 12)
        {
            return false;
        }

        string f10 = sheet.Cell(10, 6).GetString();
        string g10 = sheet.Cell(10, 7).GetString();
        string h10 = sheet.Cell(10, 8).GetString();
        string i10 = sheet.Cell(10, 9).GetString();
        string combined = $"{f10} {g10} {h10} {i10}";

        return (combined.Contains("الأيام", StringComparison.OrdinalIgnoreCase) || combined.Contains("الايام", StringComparison.OrdinalIgnoreCase))
            && combined.Contains("الساعات", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsL2Layout(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        int matchedDays = 0;
        for (int col = 5; col <= 35; col++) // E..AI (1..31)
        {
            int expected = col - 4;
            int? actual = GetCellInt(sheet.Cell(10, col));
            if (actual == expected)
            {
                matchedDays++;
            }
        }

        if (matchedDays < 28)
        {
            return false;
        }

        string aj10 = sheet.Cell(10, 36).GetString().Trim();
        return aj10.Contains("المجموع", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsL3OrL4Header(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        int monthCount = 0;
        int lastCol = sheet.LastColumnUsed(XLCellsUsedOptions.Contents)?.ColumnNumber() ?? 50;
        for (int col = 1; col <= lastCol; col++)
        {
            string text = sheet.Cell(12, col).GetString().Trim();
            if (ParseArabicMonth(text).HasValue)
            {
                monthCount++;
            }
        }

        if (monthCount < 2)
        {
            return false;
        }

        string row13Text = string.Join(" ", sheet.Row(13).CellsUsed().Select(c => c.GetString()));
        return row13Text.Contains("مبرر", StringComparison.OrdinalIgnoreCase)
            || row13Text.Contains("غير مبرر", StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasStudentCodesInColumnD(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        int lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
        int maxCheckRow = Math.Min(lastRow, 30);
        for (int r = 15; r <= maxCheckRow; r++)
        {
            string raw = sheet.Cell(r, 4).GetString(); // D
            string code = ImportNormalizer.NormalizeStudentCode(raw);
            if (IsStudentCode(code))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsStudentCode(string? value) =>
        !string.IsNullOrEmpty(value) && StudentCodeRegex.IsMatch(value);

    public static int? GetCellInt(IXLCell cell)
    {
        if (cell.DataType == XLDataType.Number)
        {
            return (int)Math.Round(cell.GetDouble());
        }

        string text = ImportNormalizer.ToLatinDigits(cell.GetString()).Trim();
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result))
        {
            return result;
        }

        return null;
    }

    public static int? ParseArabicMonth(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string folded = ImportNormalizer.FoldArabic(text).ToLowerInvariant();

        if (int.TryParse(ImportNormalizer.ToLatinDigits(text).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
            && n is >= 1 and <= 12)
        {
            return n;
        }

        if (folded.Contains("شتنبر") || folded.Contains("سبتمبر"))
        {
            return 9;
        }

        if (folded.Contains("اكتوبر"))
        {
            return 10;
        }

        if (folded.Contains("نونبر") || folded.Contains("نوفمبر"))
        {
            return 11;
        }

        if (folded.Contains("دجنبر") || folded.Contains("ديسمبر"))
        {
            return 12;
        }

        if (folded.Contains("يناير"))
        {
            return 1;
        }

        if (folded.Contains("فبراير"))
        {
            return 2;
        }

        if (folded.Contains("مارس"))
        {
            return 3;
        }

        if (folded.Contains("ابريل"))
        {
            return 4;
        }

        if (folded.Contains("ماي"))
        {
            return 5;
        }

        if (folded.Contains("يونيو"))
        {
            return 6;
        }

        if (folded.Contains("يوليوز") || folded.Contains("يوليو"))
        {
            return 7;
        }

        if (folded.Contains("غشت") || folded.Contains("اغسطس"))
        {
            return 8;
        }

        return null;
    }

    public static string? ExtractMonthFromFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string fileName = Path.GetFileName(path);
        var match = MonthFileNameRegex.Match(fileName);
        if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)
            && m is >= 1 and <= 12)
        {
            return m.ToString(CultureInfo.InvariantCulture);
        }

        return null;
    }

    public static string? ExtractGuidFromFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string fileName = Path.GetFileName(path);
        var match = GuidRegex.Match(fileName);
        return match.Success ? match.Groups[1].Value : null;
    }

    public sealed record MonthBlock(
        int Month,
        int StartColumn,
        int JustifiedDaysCol,
        int JustifiedHoursCol,
        int UnjustifiedDaysCol,
        int UnjustifiedHoursCol);

    public static IReadOnlyList<MonthBlock> FindMonthBlocks(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        var blocks = new List<MonthBlock>();
        int lastCol = sheet.LastColumnUsed(XLCellsUsedOptions.Contents)?.ColumnNumber() ?? 50;

        for (int col = 1; col <= lastCol; col++)
        {
            string text = sheet.Cell(12, col).GetString().Trim();
            if (text.Length == 0)
            {
                continue;
            }

            int? month = ParseArabicMonth(text);
            if (month.HasValue)
            {
                blocks.Add(new MonthBlock(
                    Month: month.Value,
                    StartColumn: col,
                    JustifiedDaysCol: col,
                    JustifiedHoursCol: col + 1,
                    UnjustifiedDaysCol: col + 2,
                    UnjustifiedHoursCol: col + 3));
            }
        }

        return blocks;
    }

    public static int? FindL3TotalsColumn(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        int lastCol = sheet.LastColumnUsed(XLCellsUsedOptions.Contents)?.ColumnNumber() ?? 50;
        for (int col = 1; col <= lastCol; col++)
        {
            string text = sheet.Cell(12, col).GetString().Trim();
            if (text.Contains("المجموع", StringComparison.OrdinalIgnoreCase))
            {
                return col;
            }
        }

        if (sheet.LastColumnUsed()?.ColumnNumber() >= 47)
        {
            return 47;
        }

        return null;
    }

    public static (int UnjustifiedDaysCol, int JustifiedDaysCol, int UnjustifiedHoursCol, int JustifiedHoursCol)
        ResolveL2TotalColumns(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        // Fixed fallback: AJ=36, AK=37, AL=38, AM=39
        int unjDays = 36;
        int justDays = 37;
        int unjHours = 38;
        int justHours = 39;

        string label4 = sheet.Cell("AA4").GetString().Trim();
        string label5 = sheet.Cell("AA5").GetString().Trim();

        IXLCell unjSwatchCell;
        IXLCell justSwatchCell;

        bool row4IsUnj = label4.Contains("غير مبرر", StringComparison.OrdinalIgnoreCase);
        bool row5IsUnj = label5.Contains("غير مبرر", StringComparison.OrdinalIgnoreCase);

        if (row4IsUnj)
        {
            unjSwatchCell = sheet.Cell("AE4");
            justSwatchCell = sheet.Cell("AE5");
        }
        else if (row5IsUnj)
        {
            unjSwatchCell = sheet.Cell("AE5");
            justSwatchCell = sheet.Cell("AE4");
        }
        else if (label4.Contains("مبرر", StringComparison.OrdinalIgnoreCase))
        {
            justSwatchCell = sheet.Cell("AE4");
            unjSwatchCell = sheet.Cell("AE5");
        }
        else if (label5.Contains("مبرر", StringComparison.OrdinalIgnoreCase))
        {
            justSwatchCell = sheet.Cell("AE5");
            unjSwatchCell = sheet.Cell("AE4");
        }
        else
        {
            unjSwatchCell = sheet.Cell("AE4");
            justSwatchCell = sheet.Cell("AE5");
        }

        if (unjSwatchCell.Style.Fill.PatternType == XLFillPatternValues.None
            || justSwatchCell.Style.Fill.PatternType == XLFillPatternValues.None)
        {
            return (unjDays, justDays, unjHours, justHours);
        }

        XLColor unjColor = unjSwatchCell.Style.Fill.BackgroundColor;
        XLColor justColor = justSwatchCell.Style.Fill.BackgroundColor;

        if (unjColor.ColorType != XLColorType.Color || justColor.ColorType != XLColorType.Color)
        {
            return (unjDays, justDays, unjHours, justHours);
        }

        if (unjColor.Color.IsEmpty || justColor.Color.IsEmpty)
        {
            return (unjDays, justDays, unjHours, justHours);
        }

        int? foundUnjDays = null;
        int? foundJustDays = null;
        int? foundUnjHours = null;
        int? foundJustHours = null;

        for (int col = 36; col <= 39; col++)
        {
            IXLCell cell = sheet.Cell(11, col);
            string text = cell.GetString().Trim();
            XLColor cellColor = cell.Style.Fill.BackgroundColor;

            if (cellColor.ColorType != XLColorType.Color)
            {
                continue;
            }

            bool isDays = text.Contains("يوم", StringComparison.OrdinalIgnoreCase);
            bool isHours = text.Contains("ساعة", StringComparison.OrdinalIgnoreCase);

            bool isUnj = ColorsMatch(cellColor, unjColor);
            bool isJust = ColorsMatch(cellColor, justColor);

            if (isUnj && isDays)
            {
                foundUnjDays = col;
            }
            else if (isJust && isDays)
            {
                foundJustDays = col;
            }
            else if (isUnj && isHours)
            {
                foundUnjHours = col;
            }
            else if (isJust && isHours)
            {
                foundJustHours = col;
            }
        }

        if (foundUnjDays.HasValue && foundJustDays.HasValue &&
            foundUnjHours.HasValue && foundJustHours.HasValue)
        {
            return (foundUnjDays.Value, foundJustDays.Value, foundUnjHours.Value, foundJustHours.Value);
        }

        return (unjDays, justDays, unjHours, justHours);
    }

    private static bool ColorsMatch(XLColor c1, XLColor c2)
    {
        if (c1 == null || c2 == null)
        {
            return false;
        }

        if (c1.ColorType != c2.ColorType)
        {
            return false;
        }

        if (c1.ColorType == XLColorType.Color)
        {
            return c1.Color.ToArgb() == c2.Color.ToArgb();
        }

        if (c1.ColorType == XLColorType.Theme)
        {
            return c1.ThemeColor == c2.ThemeColor;
        }

        if (c1.ColorType == XLColorType.Indexed)
        {
            return c1.Indexed == c2.Indexed;
        }

        return c1.Equals(c2);
    }

    public static string? ReadRawValue(IXLCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);

        if (cell.IsEmpty())
        {
            return null;
        }

        if (cell.DataType == XLDataType.Number)
        {
            double number = cell.GetDouble();
            if (!double.IsFinite(number))
            {
                return null;
            }

            return number == Math.Truncate(number) && Math.Abs(number) < 1e15
                ? ((long)number).ToString(CultureInfo.InvariantCulture)
                : number.ToString("G", CultureInfo.InvariantCulture);
        }

        string text = ImportNormalizer.ToLatinDigits(cell.GetString()).Trim();
        return text.Length == 0 ? null : text;
    }

    public static string? ReadMassarId(IXLCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);

        if (cell.IsEmpty())
        {
            return null;
        }

        if (cell.DataType == XLDataType.Number)
        {
            double value = cell.GetDouble();
            if (!double.IsFinite(value))
            {
                return null;
            }

            return value == Math.Truncate(value) && Math.Abs(value) < 1e15
                ? ((long)value).ToString(CultureInfo.InvariantCulture)
                : value.ToString("R", CultureInfo.InvariantCulture);
        }

        string text = ImportNormalizer.ToLatinDigits(cell.GetString()).Trim();
        return text.Length == 0
            ? null
            : Regex.Replace(text, @"\.0+$", string.Empty);
    }

    public static string? CombineNames(string? part1, string? part2)
    {
        string p1 = ImportNormalizer.Text(part1);
        string p2 = ImportNormalizer.Text(part2);

        if (p1.Length > 0 && p2.Length > 0)
        {
            return $"{p1} {p2}";
        }

        if (p1.Length > 0)
        {
            return p1;
        }

        if (p2.Length > 0)
        {
            return p2;
        }

        return null;
    }

    public static bool AreCodesEmpty(IXLWorksheet sheet, int column, int firstRow, int count)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        for (int offset = 0; offset < count; offset++)
        {
            string raw = sheet.Cell(firstRow + offset, column).GetString();
            if (ImportNormalizer.NormalizeStudentCode(raw).Length > 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Header-only metadata for L1–L3, shared by the full reader and the
    /// lightweight identity probe so both describe the same workbook from the
    /// same cells. L4 establishment summaries stay refused by
    /// <see cref="DetectLayout"/> (<see cref="ImportErrorCodes.AbsenceSummaryNotImportable"/>).
    /// </summary>
    public static IReadOnlyDictionary<string, string?> ReadHeaderMetadata(IXLWorksheet sheet, string path)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return DetectLayout(sheet, path) switch
        {
            MassarAbsenceLayoutKind.L1 => ReadL1Header(sheet),
            MassarAbsenceLayoutKind.L2 => ReadL2Header(sheet, path),
            MassarAbsenceLayoutKind.L3 => ReadL3Header(sheet, path),
            _ => throw new ImportReadException(
                ImportErrorCodes.AbsenceSummaryNotImportable,
                "هذا ملخص على مستوى الأقسام ولا يحتوي على التلاميذ. صدّر ملف القسم من مسار"),
        };
    }

    public static Dictionary<string, string?> ReadL1Header(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        string schoolCode = ImportNormalizer.Text(sheet.Cell("C2").GetString());
        string classGuid = ImportNormalizer.Text(sheet.Cell("E2").GetString());
        string month = ImportNormalizer.ToLatinDigits(sheet.Cell("F2").GetString()).Trim();
        string nefstat = ImportNormalizer.Text(sheet.Cell("H2").GetString());
        string session = ImportNormalizer.Text(sheet.Cell("I2").GetString());

        string schoolName = ImportNormalizer.Text(sheet.Cell("D5").GetString());
        string schoolYear = ImportNormalizer.Text(sheet.Cell("G5").GetString());
        string level = ImportNormalizer.Text(sheet.Cell("D6").GetString());
        string section = ImportNormalizer.Text(sheet.Cell("G6").GetString());

        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [MetadataKeys.Layout] = LayoutL1,
            [MetadataKeys.Month] = month,
            [MetadataKeys.ClassGuid] = classGuid,
            [MetadataKeys.Nefstat] = nefstat.Length > 0 ? nefstat : null,
            [MetadataKeys.Session] = session.Length > 0 ? session : null,
            [MetadataKeys.SchoolCode] = schoolCode.Length > 0 ? schoolCode : null,
            [MetadataKeys.SchoolName] = schoolName,
            [MetadataKeys.SchoolYear] = schoolYear,
            [MetadataKeys.Level] = level,
            [MetadataKeys.Section] = section,
        };
    }

    public static Dictionary<string, string?> ReadL2Header(IXLWorksheet sheet, string path)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string? fileMonth = ExtractMonthFromFileName(path);
        string? cellMonth = ParseArabicMonth(sheet.Cell("C7").GetString())?.ToString(CultureInfo.InvariantCulture);

        if (fileMonth != null && cellMonth != null && !string.Equals(fileMonth, cellMonth, StringComparison.Ordinal))
        {
            throw new ImportTemplateException(
                $"Month in filename ({fileMonth}) does not match month in cell C7 ({cellMonth}).");
        }

        string month = fileMonth ?? cellMonth
            ?? throw new ImportTemplateException("لا يمكن تحديد الشهر في ملف ملخص الغياب الشهري (L2).");

        string? classGuid = ExtractGuidFromFileName(path);
        string schoolName = ImportNormalizer.Text(sheet.Cell("C5").GetString());
        string schoolYear = ImportNormalizer.Text(sheet.Cell("H5").GetString());
        string level = ImportNormalizer.Text(sheet.Cell("C6").GetString());
        string section = ImportNormalizer.Text(sheet.Cell("H6").GetString());

        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [MetadataKeys.Layout] = LayoutL2,
            [MetadataKeys.Month] = month,
            [MetadataKeys.ClassGuid] = classGuid,
            [MetadataKeys.Nefstat] = null,
            [MetadataKeys.Session] = null,
            [MetadataKeys.SchoolCode] = null,
            [MetadataKeys.SchoolName] = schoolName,
            [MetadataKeys.SchoolYear] = schoolYear,
            [MetadataKeys.Level] = level,
            [MetadataKeys.Section] = section,
        };
    }

    public static Dictionary<string, string?> ReadL3Header(IXLWorksheet sheet, string path)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string? classGuid = ExtractGuidFromFileName(path);
        string schoolName = ImportNormalizer.Text(sheet.Cell("D6").GetString());
        string schoolYear = ImportNormalizer.Text(sheet.Cell("G6").GetString());
        string level = ImportNormalizer.Text(sheet.Cell("D8").GetString());
        string section = ImportNormalizer.Text(sheet.Cell("G8").GetString());

        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [MetadataKeys.Layout] = LayoutL3,
            [MetadataKeys.Month] = null,
            [MetadataKeys.ClassGuid] = classGuid,
            [MetadataKeys.Nefstat] = null,
            [MetadataKeys.Session] = null,
            [MetadataKeys.SchoolCode] = null,
            [MetadataKeys.SchoolName] = schoolName,
            [MetadataKeys.SchoolYear] = schoolYear,
            [MetadataKeys.Level] = level,
            [MetadataKeys.Section] = section,
        };
    }

    public static bool IsWorkbookFormatException(Exception exception) =>
        exception is ClosedXML.Excel.Exceptions.ClosedXMLException
            or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException
            or FileFormatException
        || string.Equals(
            exception.GetType().FullName,
            "ClosedXML.Excel.IO.PartStructureException",
            StringComparison.Ordinal);
}
