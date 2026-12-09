using System.Globalization;
using ClosedXML.Excel;

namespace Pencil2.Infrastructure.Tests.ImportCenter.NotesCc;

/// <summary>
/// Builds a synthetic workbook that reproduces the observed Massar NotesCC layout (design §11):
/// hidden marker rows/columns, the hidden <c>Data</c> sheet, workbook/sheet protection, merged
/// assessment headers and data validation. Only synthetic codes and names are written.
/// </summary>
public sealed class NotesCcWorkbookBuilder
{
    public const int FirstDataRow = 18;
    public const int LastLayoutColumn = 35; // AI
    public const int FirstMarkColumn = 7; // G
    public const int MaxAssessmentBlocks = 10;

    private static readonly int[] HiddenColumns = [2, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26];
    private static readonly int[] ZeroWidthColumns = [28, 30, 32];
    private static readonly int[] HiddenRows = [1, 2, 5, 8, 15];

    private static readonly Dictionary<string, string> DefaultAssessmentHeaders = new(StringComparer.Ordinal)
    {
        ["#1#"] = "الفرض الأول",
        ["#2#"] = "الفرض الثاني",
        ["#3#"] = "الفرض الثالث",
        ["#5#"] = "الفرض الرابع",
        ["#6#"] = "الفرض الشفهي",
        ["#4#"] = "الأنشطة المندمجة",
        ["#100#"] = "ملاحظات الأستاذ",
    };

    public string SheetName { get; set; } = "NotesCC";

    public string DataSheetName { get; set; } = "Data";

    public IReadOnlyList<string> Markers { get; set; } = ["#1#"];

    public Dictionary<string, string> AssessmentHeaders { get; } =
        new(DefaultAssessmentHeaders, StringComparer.Ordinal);

    public string SchoolCode { get; set; } = "10401E";

    public string ClassId { get; set; } = "00000000-0000-4000-8000-000000000001";

    public string TeachingType { get; set; } = "1";

    public string SessionId { get; set; } = "1";

    public string SubjectCode { get; set; } = "#0011#";

    public string YearId { get; set; } = "19";

    public string LevelCode { get; set; } = "2A31101110";

    public string SchoolName { get; set; } = "ثانوية اختبار";

    public string LevelLabel { get; set; } = "الأولى إعدادي";

    public string ClassLabel { get; set; } = "1APIC-1";

    public string TeacherName { get; set; } = "أستاذ اختبار";

    public string SessionLabel { get; set; } = "الدورة الأولى";

    public string SubjectLabel { get; set; } = "اللغة العربية";

    public string YearLabel { get; set; } = "2026/2027";

    public int FormatThroughRow { get; set; } = 204;

    public bool ProtectWorkbook { get; set; } = true;

    public bool ProtectSheet { get; set; } = true;

    public List<NotesCcFixtureStudent> Students { get; } = [];

    public NotesCcFixtureStudent AddStudent(
        string? code = null,
        string? fullName = null,
        string? birthDate = null)
    {
        int index = Students.Count + 1;
        var student = new NotesCcFixtureStudent
        {
            Code = code ?? string.Create(CultureInfo.InvariantCulture, $"Z{index:D9}"),
            FullName = fullName ?? string.Create(CultureInfo.InvariantCulture, $"تلميذ {index}"),
            MassarId = 10_000_000 + index,
            BirthDate = birthDate ?? "2008-01-01",
        };
        Students.Add(student);
        return student;
    }

    public XLWorkbook Build()
    {
        if (Markers.Count > MaxAssessmentBlocks)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Markers),
                Markers.Count,
                $"A NotesCC sheet holds at most {MaxAssessmentBlocks} assessment blocks.");
        }

        if (FormatThroughRow < FirstDataRow)
        {
            throw new ArgumentOutOfRangeException(
                nameof(FormatThroughRow),
                FormatThroughRow,
                $"The layout starts at row {FirstDataRow}.");
        }

        var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet(SheetName);
        var data = workbook.AddWorksheet(DataSheetName);

        data.Visibility = XLWorksheetVisibility.Hidden;
        data.Cell("A1").Value = " ";
        data.Cell("A2").Value = "مبرر";

        sheet.RightToLeft = true;

        WriteColumnMap(sheet);
        WriteTagRow(sheet);
        WriteIdentity(sheet);
        WriteLabels(sheet);
        WriteHeaders(sheet);
        int lastDataRow = WriteStudents(sheet);
        WriteDataValidation(sheet, data, lastDataRow);
        FormatTrailingRows(sheet, lastDataRow);
        HideContractParts(sheet);

        if (ProtectSheet)
        {
            sheet.Protect();
        }

        if (ProtectWorkbook)
        {
            workbook.Protect();
        }

        return workbook;
    }

    public string Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var workbook = Build();
        workbook.SaveAs(path);
        return path;
    }

    public string SaveToTemp(string prefix = "notescc")
    {
        string fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"{prefix}-{Guid.NewGuid():N}.xlsx");
        return Save(Path.Combine(Path.GetTempPath(), fileName));
    }

    private static void WriteColumnMap(IXLWorksheet sheet)
    {
        for (int column = 1; column <= LastLayoutColumn; column++)
        {
            sheet.Cell(1, column).Value = ColumnLetter(column);
        }
    }

    private static void WriteTagRow(IXLWorksheet sheet)
    {
        for (int column = 1; column <= LastLayoutColumn; column++)
        {
            sheet.Cell(2, column).Value = "sgs";
        }

        sheet.Cell(2, 7).Value = 10;
    }

    private void WriteIdentity(IXLWorksheet sheet)
    {
        sheet.Cell("C5").Value = SchoolCode;
        sheet.Cell("E5").Value = ClassId;
        sheet.Cell("G5").Value = TeachingType;
        sheet.Cell("I5").Value = SessionId;
        sheet.Cell("K5").Value = SubjectCode;
        sheet.Cell("M5").Value = YearId;
        sheet.Cell("O5").Value = LevelCode;
    }

    private void WriteLabels(IXLWorksheet sheet)
    {
        sheet.Cell("O7").Value = SchoolName;
        sheet.Cell("D9").Value = LevelLabel;
        sheet.Cell("I9").Value = ClassLabel;
        sheet.Cell("O9").Value = TeacherName;
        sheet.Cell("D11").Value = SessionLabel;
        sheet.Cell("O11").Value = SubjectLabel;
        sheet.Cell("D13").Value = YearLabel;
    }

    private void WriteHeaders(IXLWorksheet sheet)
    {
        sheet.Cell("B16").Value = "ID";
        sheet.Cell("C16").Value = "رقم التلميذ";
        sheet.Cell("D16").Value = "إسم التلميذ";
        sheet.Cell("F16").Value = "تاريخ الإزدياد";

        for (int block = 0; block < Markers.Count; block++)
        {
            string marker = Markers[block];
            int markColumn = FirstMarkColumn + (block * 2);
            int absenceColumn = markColumn + 1;

            sheet.Range(15, markColumn, 15, absenceColumn).Merge();
            sheet.Cell(15, markColumn).Value = marker;

            string header = AssessmentHeaderFor(marker);
            sheet.Cell(16, markColumn).Value = header;
            sheet.Cell(16, absenceColumn).Value = header;

            sheet.Cell(17, markColumn).Value = "النقطة";
            sheet.Cell(17, absenceColumn).Value = "التغيب";
        }
    }

    private int WriteStudents(IXLWorksheet sheet)
    {
        for (int index = 0; index < Students.Count; index++)
        {
            int row = FirstDataRow + index;
            NotesCcFixtureStudent student = Students[index];

            sheet.Cell(row, 2).Value = student.MassarId.ToString(CultureInfo.InvariantCulture);
            sheet.Cell(row, 3).Value = student.Code;
            sheet.Cell(row, 4).Value = student.FullName;
            sheet.Cell(row, 6).Value = student.BirthDate;

            for (int block = 0; block < Markers.Count; block++)
            {
                string marker = Markers[block];
                int markColumn = FirstMarkColumn + (block * 2);
                int absenceColumn = markColumn + 1;

                if (student.Marks.TryGetValue(marker, out NotesCcFixtureMark? mark))
                {
                    WriteMark(sheet.Cell(row, markColumn), mark);
                    if (mark.Absence is not null)
                    {
                        sheet.Cell(row, absenceColumn).Value = mark.Absence;
                    }

                    continue;
                }

                if (!IsIgnoredMarker(marker))
                {
                    // The real export writes a single space for every present student.
                    sheet.Cell(row, absenceColumn).Value = " ";
                }
            }
        }

        return FirstDataRow + Students.Count - 1;
    }

    private static void WriteMark(IXLCell cell, NotesCcFixtureMark mark)
    {
        if (mark.FormulaA1 is not null)
        {
            // ClosedXML saves formula cells without a cached value, matching
            // the uncached-formula workbook shape under test.
            cell.FormulaA1 = mark.FormulaA1;
        }
        else if (mark.RawText is not null)
        {
            cell.Value = mark.RawText;
        }
        else if (mark.Value is double value)
        {
            cell.Value = value;
        }
    }

    private void WriteDataValidation(IXLWorksheet sheet, IXLWorksheet data, int lastDataRow)
    {
        if (Students.Count == 0)
        {
            return;
        }

        int firstRow = FirstDataRow;
        int lastRow = lastDataRow;

        for (int block = 0; block < Markers.Count; block++)
        {
            if (IsIgnoredMarker(Markers[block]))
            {
                continue;
            }

            int markColumn = FirstMarkColumn + (block * 2);
            int absenceColumn = markColumn + 1;

            IXLDataValidation markValidation = sheet
                .Range(firstRow, markColumn, lastRow, markColumn)
                .CreateDataValidation();
            markValidation.Decimal.Between(0, 20);
            markValidation.ErrorTitle = "النقطة";
            markValidation.ErrorMessage = "النقطة يجب أن تكون بين 0 و 20.";
            markValidation.ShowErrorMessage = true;

            IXLDataValidation absenceValidation = sheet
                .Range(firstRow, absenceColumn, lastRow, absenceColumn)
                .CreateDataValidation();
            absenceValidation.List(data.Range("A1:A2"));
            absenceValidation.ErrorTitle = "التغيب";
            absenceValidation.ErrorMessage = "اختر قيمة من القائمة.";
            absenceValidation.ShowErrorMessage = true;
        }
    }

    private void FormatTrailingRows(IXLWorksheet sheet, int lastDataRow)
    {
        int firstTrailingRow = Math.Max(FirstDataRow, lastDataRow + 1);
        if (firstTrailingRow > FormatThroughRow)
        {
            return;
        }

        IXLRange trailing = sheet.Range(
            firstTrailingRow,
            2,
            FormatThroughRow,
            LastLayoutColumn - 2);

        trailing.Style.Font.FontName = "Arial";
        trailing.Style.Font.FontSize = 11;

        if (FirstDataRow <= FormatThroughRow)
        {
            sheet.Range(FirstDataRow, 7, FormatThroughRow, 33)
                .Style.Protection.Locked = false;
        }
    }

    private static void HideContractParts(IXLWorksheet sheet)
    {
        foreach (int row in HiddenRows)
        {
            sheet.Row(row).Hide();
        }

        foreach (int column in HiddenColumns)
        {
            sheet.Column(column).Hide();
        }

        foreach (int column in ZeroWidthColumns)
        {
            sheet.Column(column).Width = 0;
        }
    }

    private string AssessmentHeaderFor(string marker) =>
        AssessmentHeaders.TryGetValue(marker, out string? header) ? header : marker;

    private static bool IsIgnoredMarker(string marker) =>
        string.Equals(marker, "#100#", StringComparison.Ordinal);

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
}

/// <summary>A synthetic student row in a <see cref="NotesCcWorkbookBuilder"/> workbook.</summary>
public sealed class NotesCcFixtureStudent
{
    public string Code { get; set; } = string.Empty;

    public string FullName { get; set; } = string.Empty;

    public long MassarId { get; set; }

    public string BirthDate { get; set; } = "2008-01-01";

    public Dictionary<string, NotesCcFixtureMark> Marks { get; } = new(StringComparer.Ordinal);

    public NotesCcFixtureStudent WithMark(string marker, double value, string? absence = " ")
    {
        Marks[marker] = new NotesCcFixtureMark { Value = value, Absence = absence };
        return this;
    }

    public NotesCcFixtureStudent WithRawMark(string marker, string rawText, string? absence = " ")
    {
        Marks[marker] = new NotesCcFixtureMark { RawText = rawText, Absence = absence };
        return this;
    }

    public NotesCcFixtureStudent WithFormulaMark(string marker, string formulaA1, string? absence = " ")
    {
        Marks[marker] = new NotesCcFixtureMark { FormulaA1 = formulaA1, Absence = absence };
        return this;
    }

    public NotesCcFixtureStudent WithAbsence(string marker, string absence = "مبرر")
    {
        Marks[marker] = new NotesCcFixtureMark { Absence = absence };
        return this;
    }

    public NotesCcFixtureStudent WithEmptyCells(string marker)
    {
        Marks[marker] = new NotesCcFixtureMark { Absence = null };
        return this;
    }
}

/// <summary>The values of one assessment block for a synthetic student.</summary>
public sealed class NotesCcFixtureMark
{
    public double? Value { get; init; }

    public string? FormulaA1 { get; init; }

    public string? RawText { get; init; }

    public string? Absence { get; init; } = " ";
}
