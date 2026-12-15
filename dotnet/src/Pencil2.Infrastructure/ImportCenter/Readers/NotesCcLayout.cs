// Pencil2 — the fixed NotesCC contract (design §2.2/§2.3): fingerprint, identity
// cells and row geometry shared by the reader and the identity probe.
using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using ClosedXML.Excel.CalcEngine;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;

namespace Pencil2.Infrastructure.ImportCenter.Readers;

public static partial class NotesCcLayout
{
    public const string SheetName = "NotesCC";

    public const int TagRow = 2;
    public const int MinimumTagCount = 10;
    public const int MarkerRow = 15;
    public const int HeaderRow = 16;
    public const int FirstDataRow = 18;
    public const int FirstMarkColumn = 7; // G
    public const int StudentCodeColumn = 3; // C
    public const int MassarIdColumn = 2; // B
    public const int FullNameColumn = 4; // D
    public const int BirthDateColumn = 6; // F
    public const int EmptyCodeLookaheadRows = 5;

    public const string TagValue = "sgs";

    public static readonly Regex MarkerRegex = GetMarkerRegex();

    [GeneratedRegex(@"^#\d+#$", RegexOptions.CultureInvariant)]
    private static partial Regex GetMarkerRegex();

    public static readonly Regex StudentCodeRegex = GetStudentCodeRegex();

    [GeneratedRegex(@"^[A-Z]\d{9}$", RegexOptions.CultureInvariant)]
    private static partial Regex GetStudentCodeRegex();

    [GeneratedRegex(@"\.0+$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingZeroDecimalRegex { get; }

    /// <summary>Identity cells, in the order documented by design §2.2.</summary>
    public static readonly IReadOnlyList<NotesCcIdentityCell> IdentityCells =
    [
        new(NotesCcMetadataKeys.SchoolCode, "C5"),
        new(NotesCcMetadataKeys.ClassId, "E5"),
        new(NotesCcMetadataKeys.TeachingType, "G5"),
        new(NotesCcMetadataKeys.SubjectCode, "K5"),
        new(NotesCcMetadataKeys.YearId, "M5"),
        new(NotesCcMetadataKeys.LevelCode, "O5"),
        new(NotesCcMetadataKeys.SchoolName, "O7"),
        new(NotesCcMetadataKeys.LevelLabel, "D9"),
        new(NotesCcMetadataKeys.Section, "I9"),
        new(NotesCcMetadataKeys.Teacher, "O9"),
        new(NotesCcMetadataKeys.Session, "D11"),
        new(NotesCcMetadataKeys.SubjectLabel, "O11"),
        new(NotesCcMetadataKeys.YearLabel, "D13"),
    ];

    public static bool CanRead(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        string name = System.IO.Path.GetFileName(fileName);
        return !name.StartsWith("~$", StringComparison.Ordinal)
            && string.Equals(
                System.IO.Path.GetExtension(name),
                ".xlsx",
                StringComparison.OrdinalIgnoreCase);
    }

    public static IXLWorksheet? FindSheet(XLWorkbook workbook)
    {
        ArgumentNullException.ThrowIfNull(workbook);
        return workbook.Worksheets.FirstOrDefault(
            sheet => string.Equals(sheet.Name, SheetName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Finds the NotesCC sheet and fails closed when the fingerprint is absent.</summary>
    public static IXLWorksheet OpenVerifiedSheet(XLWorkbook workbook)
    {
        IXLWorksheet sheet = FindSheet(workbook)
            ?? throw new ImportTemplateException(
                "The workbook is not a Massar NotesCC export: the NotesCC sheet is missing.");
        EnsureFingerprint(sheet);
        return sheet;
    }

    /// <summary>
    /// A NotesCC workbook has the hidden <c>sgs</c> tag row and at least one
    /// <c>#N#</c> assessment marker. Anything else is a different template.
    /// </summary>
    public static void EnsureFingerprint(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        if (CountTagCells(sheet) < MinimumTagCount)
        {
            throw new ImportTemplateException(
                "The workbook is not a Massar NotesCC export: the sgs tag row is missing.");
        }

        if (ReadMarkers(sheet).Count == 0)
        {
            throw new ImportTemplateException(
                "The workbook is not a Massar NotesCC export: no #N# assessment marker was found.");
        }
    }

    public static int CountTagCells(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        int count = 0;
        foreach (IXLCell cell in sheet.Row(TagRow).CellsUsed(XLCellsUsedOptions.Contents))
        {
            if (string.Equals(cell.GetString().Trim(), TagValue, StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Row-15 <c>#N#</c> markers, ordered by column.</summary>
    public static IReadOnlyList<NotesCcMarker> ReadMarkers(IXLWorksheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        var markers = new List<NotesCcMarker>();
        int lastColumn = sheet.LastColumnUsed(XLCellsUsedOptions.Contents)?.ColumnNumber() ?? 0;
        for (int column = 1; column <= lastColumn; column++)
        {
            string text = sheet.Cell(MarkerRow, column).GetString().Trim();
            if (MarkerRegex.IsMatch(text))
            {
                markers.Add(new NotesCcMarker(column, text));
            }
        }

        return markers;
    }

    /// <summary>
    /// The <c>massar.*</c> identity keys plus the existing preflight keys. The
    /// values are trimmed and never include student data.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> ReadMetadata(IXLWorksheet sheet) =>
        ReadMetadata(sheet, ReadMarkers(sheet));

    public static IReadOnlyDictionary<string, string?> ReadMetadata(
        IXLWorksheet sheet,
        IReadOnlyList<NotesCcMarker> markers)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(markers);

        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (NotesCcIdentityCell identity in IdentityCells)
        {
            metadata[identity.MetadataKey] = ReadCellText(sheet.Cell(identity.Address));
        }

        metadata[NotesCcMetadataKeys.Markers] = string.Join(
            ";",
            markers.Select(marker => $"{ColumnLetter(marker.Column)}:{marker.Marker}"));

        // Row 16 is the human-readable label; the preflight cross-checks it and
        // only warns, because the marker id is authoritative (design §3.2).
        metadata[NotesCcMetadataKeys.AssessmentHeaders] = string.Join(
            ";",
            markers.Select(marker =>
                $"{ColumnLetter(marker.Column)}:{ReadCellText(sheet.Cell(HeaderRow, marker.Column))}"));

        // The generic preflight reads these four keys; the NotesCC branch will also
        // use the massar.* copies (design §2.2).
        metadata[NotesCcMetadataKeys.SchoolYear] = metadata[NotesCcMetadataKeys.YearLabel];
        metadata[NotesCcMetadataKeys.Level] = metadata[NotesCcMetadataKeys.LevelLabel];
        metadata[NotesCcMetadataKeys.ClassSection] = metadata[NotesCcMetadataKeys.Section];
        metadata[NotesCcMetadataKeys.SchoolNameLegacy] = metadata[NotesCcMetadataKeys.SchoolName];

        return metadata;
    }

    public static string ReadCellText(IXLCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);

        if (cell.DataType == XLDataType.DateTime)
        {
            return cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return ImportNormalizer.Text(cell.GetString());
    }

    /// <summary>Column C normalized to the importer's code shape (trimmed, upper).</summary>
    public static string ReadStudentCode(IXLWorksheet sheet, int row)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        return ImportNormalizer.NormalizeStudentCode(sheet.Cell(row, StudentCodeColumn).GetString());
    }

    public static bool IsStudentCode(string? value) =>
        !string.IsNullOrEmpty(value) && StudentCodeRegex.IsMatch(value);

    public static bool AreStudentCodesEmpty(IXLWorksheet sheet, int firstRow, int count)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        for (int offset = 0; offset < count; offset++)
        {
            if (ReadStudentCode(sheet, firstRow + offset).Length > 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Column B, invariant integer text (the student's Massar internal id).</summary>
    public static string? ReadMassarId(IXLCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);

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
            : TrailingZeroDecimalRegex.Replace(text, string.Empty);
    }

    public static string? ReadFullName(IXLCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        string text = ImportNormalizer.Text(cell.GetString());
        return text.Length == 0 ? null : text;
    }

    /// <summary>Column F kept as text; a real date cell is normalized to ISO.</summary>
    public static string? ReadBirthDate(IXLCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);

        if (cell.DataType == XLDataType.DateTime)
        {
            return cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (cell.DataType == XLDataType.Number)
        {
            double serial = cell.GetDouble();
            string iso = ImportNormalizer.ExcelDateToIso(serial);
            return iso.Length > 0 ? iso : serial.ToString("R", CultureInfo.InvariantCulture);
        }

        string text = ImportNormalizer.Text(cell.GetString());
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// A mark is a number; unparseable text is preserved under <c>.raw</c> so the
    /// validator can reject only that cell. Numbers use round-trip formatting
    /// (design §2.2, R2.4). Formulas with no usable result follow the same
    /// cell-scoped rejection path.
    /// </summary>
    public static NotesCcMarkValue ReadMark(IXLCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);

        string text;
        try
        {
            text = cell.GetString();
        }
        catch (ExpressionParseException) when (cell.HasFormula)
        {
            return new NotesCcMarkValue(null, UnresolvedFormulaRaw(cell));
        }
        if (cell.DataType == XLDataType.Number)
        {
            double number = cell.GetDouble();
            return double.IsFinite(number)
                ? new NotesCcMarkValue(number.ToString("R", CultureInfo.InvariantCulture), null)
                : new NotesCcMarkValue(null, ImportNormalizer.Text(text));
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return cell.HasFormula
                ? new NotesCcMarkValue(null, UnresolvedFormulaRaw(cell))
                : new NotesCcMarkValue(null, null);
        }

        double? parsed = ImportNormalizer.ParseStrictNumber(text);
        if (parsed.HasValue)
        {
            return new NotesCcMarkValue(
                parsed.Value.ToString("R", CultureInfo.InvariantCulture),
                null);
        }

        string raw = ImportNormalizer.Text(text);
        return new NotesCcMarkValue(null, raw.Length == 0 ? null : raw);
    }

    private static string UnresolvedFormulaRaw(IXLCell cell) =>
        "=" + ImportNormalizer.Text(cell.FormulaA1);

    /// <summary>Column k+1 kept raw: empty and a single space both mean present.</summary>
    public static string? ReadAbsence(IXLCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        string text = cell.GetString();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    public static string ColumnLetter(int column)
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

    public static bool IsWorkbookFormatException(Exception exception) =>
        exception is ClosedXML.Excel.Exceptions.ClosedXMLException
            or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException
            or FileFormatException
        // ClosedXML 0.105.1 keeps PartStructureException internal; match it by name.
        || string.Equals(
            exception.GetType().FullName,
            "ClosedXML.Excel.IO.PartStructureException",
            StringComparison.Ordinal);
}

/// <summary>One row-15 marker and the column it occupies.</summary>
public sealed record NotesCcMarker(int Column, string Marker);

/// <summary>A validated mark value or its raw unparseable text.</summary>
public sealed record NotesCcMarkValue(string? Value, string? Raw);

/// <summary>Maps one identity cell address to its metadata key.</summary>
public sealed record NotesCcIdentityCell(string MetadataKey, string Address);
