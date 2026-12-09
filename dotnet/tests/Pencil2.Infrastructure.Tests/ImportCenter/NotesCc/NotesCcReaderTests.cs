using System.Globalization;
using ClosedXML.Excel;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter.NotesCc;

public sealed class NotesCcReaderTests
{
    private static readonly string[] AllMarkers =
        ["#1#", "#2#", "#3#", "#5#", "#4#", "#100#"];

    private static readonly int[] GapRows = [18, 20];
    private static readonly string[] GapCodes = ["Z000000001", "Z000000002"];
    private static readonly string[] ExamOneRowKeys =
    [
        "absence.EXAM_1",
        "birth_date",
        "code",
        "full_name",
        "mark.EXAM_1",
        "massar_id",
    ];

    [Fact]
    public void CanReadAcceptsOnlyXlsxAndSkipsLockFiles()
    {
        var reader = new NotesCcReader();

        Assert.True(reader.CanRead("notes.xlsx"));
        Assert.True(reader.CanRead("NOTES.XLSX"));
        Assert.False(reader.CanRead("notes.xls"));
        Assert.False(reader.CanRead("notes.csv"));
        Assert.False(reader.CanRead("~$notes.xlsx"));
        Assert.False(reader.CanRead(string.Empty));
        Assert.Equal(ImportKind.Grades, reader.Kind);
    }

    [Fact]
    public async Task ReadsEveryIdentityKeyAndTheMarkerOrder()
    {
        var builder = new NotesCcWorkbookBuilder
        {
            Markers = AllMarkers,
            SchoolCode = "10401E",
            ClassId = "11111111-2222-4333-8444-555555555555",
            TeachingType = "1",
            SubjectCode = "#0019#",
            YearId = "19",
            LevelCode = "3A31101110",
            SchoolName = "ثانوية اختبار",
            LevelLabel = "الأولى باكالوريا",
            ClassLabel = "1BAC-2",
            TeacherName = "أستاذ اختبار",
            SessionLabel = "الدورة الثانية",
            SubjectLabel = "الرياضيات",
            YearLabel = "2026/2027",
        };

        string path = builder.SaveToTemp("notescc-identity");
        try
        {
            ImportReadResult result = await new NotesCcReader().ReadWithMetadataAsync(path);

            Assert.Equal("10401E", result.Metadata[NotesCcMetadataKeys.SchoolCode]);
            Assert.Equal("11111111-2222-4333-8444-555555555555", result.Metadata[NotesCcMetadataKeys.ClassId]);
            Assert.Equal("1", result.Metadata[NotesCcMetadataKeys.TeachingType]);
            Assert.Equal("#0019#", result.Metadata[NotesCcMetadataKeys.SubjectCode]);
            Assert.Equal("19", result.Metadata[NotesCcMetadataKeys.YearId]);
            Assert.Equal("3A31101110", result.Metadata[NotesCcMetadataKeys.LevelCode]);
            Assert.Equal("ثانوية اختبار", result.Metadata[NotesCcMetadataKeys.SchoolName]);
            Assert.Equal("الأولى باكالوريا", result.Metadata[NotesCcMetadataKeys.LevelLabel]);
            Assert.Equal("1BAC-2", result.Metadata[NotesCcMetadataKeys.Section]);
            Assert.Equal("أستاذ اختبار", result.Metadata[NotesCcMetadataKeys.Teacher]);
            Assert.Equal("الدورة الثانية", result.Metadata[NotesCcMetadataKeys.Session]);
            Assert.Equal("الرياضيات", result.Metadata[NotesCcMetadataKeys.SubjectLabel]);
            Assert.Equal("2026/2027", result.Metadata[NotesCcMetadataKeys.YearLabel]);

            // The generic preflight keys mirror the file's own labels.
            Assert.Equal("2026/2027", result.Metadata[NotesCcMetadataKeys.SchoolYear]);
            Assert.Equal("الأولى باكالوريا", result.Metadata[NotesCcMetadataKeys.Level]);
            Assert.Equal("1BAC-2", result.Metadata[NotesCcMetadataKeys.ClassSection]);
            Assert.Equal("ثانوية اختبار", result.Metadata[NotesCcMetadataKeys.SchoolNameLegacy]);

            Assert.Equal(
                "G:#1#;I:#2#;K:#3#;M:#5#;O:#4#;Q:#100#",
                result.Metadata[NotesCcMetadataKeys.Markers]);
            Assert.Equal(
                "G:الفرض الأول;I:الفرض الثاني;K:الفرض الثالث;M:الفرض الرابع;O:الأنشطة المندمجة;Q:ملاحظات الأستاذ",
                result.Metadata[NotesCcMetadataKeys.AssessmentHeaders]);

            Assert.Empty(result.Rows);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ReadsStudentRowsWithExcelRowNumbersAndIdentityColumns()
    {
        var builder = new NotesCcWorkbookBuilder { Markers = ["#1#"] };
        builder.AddStudent("Z000000001", "تلميذ 1", "2008-01-01").WithMark("#1#", 12.5);
        builder.AddStudent("Z000000002", "تلميذ 2", "2008-02-02").WithAbsence("#1#");

        string path = builder.SaveToTemp("notescc-rows");
        try
        {
            IReadOnlyList<ImportRow> rows = await new NotesCcReader().ReadAsync(path);

            Assert.Equal(2, rows.Count);
            Assert.Equal(18, rows[0].RowNumber);
            Assert.Equal(19, rows[1].RowNumber);

            Assert.Equal("Z000000001", rows[0].Values["code"]);
            Assert.Equal("10000001", rows[0].Values["massar_id"]);
            Assert.Equal("تلميذ 1", rows[0].Values["full_name"]);
            Assert.Equal("2008-01-01", rows[0].Values["birth_date"]);
            Assert.Equal("12.5", rows[0].Values["mark.EXAM_1"]);
            Assert.Equal(" ", rows[0].Values["absence.EXAM_1"]);

            Assert.Equal("Z000000002", rows[1].Values["code"]);
            Assert.Null(rows[1].Values["mark.EXAM_1"]);
            Assert.Equal("مبرر", rows[1].Values["absence.EXAM_1"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ReadsMarksAtFullPrecisionIndependentOfTheOsCulture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
            CultureInfo.CurrentUICulture = new CultureInfo("fr-FR");

            var builder = new NotesCcWorkbookBuilder { Markers = ["#1#"] };
            builder.AddStudent("Z000000001").WithMark("#1#", 12.3456789);
            builder.AddStudent("Z000000002").WithRawMark("#1#", "12,5");
            builder.AddStudent("Z000000003").WithMark("#1#", 0);

            string path = builder.SaveToTemp("notescc-culture");
            try
            {
                IReadOnlyList<ImportRow> rows = await new NotesCcReader().ReadAsync(path);

                Assert.Equal("12.3456789", rows[0].Values["mark.EXAM_1"]);
                Assert.Equal("12.5", rows[1].Values["mark.EXAM_1"]);
                Assert.Equal("0", rows[2].Values["mark.EXAM_1"]);
            }
            finally
            {
                File.Delete(path);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    [Fact]
    public async Task StopsBeforeTheTrailingFormattedRows()
    {
        var builder = new NotesCcWorkbookBuilder { Markers = ["#1#"], FormatThroughRow = 204 };
        builder.AddStudent("Z000000001").WithMark("#1#", 10);

        string path = builder.SaveToTemp("notescc-trailing");
        try
        {
            using (var workbook = new XLWorkbook(path))
            {
                Assert.Equal(204, workbook.Worksheet("NotesCC").LastRowUsed(XLCellsUsedOptions.All)!.RowNumber());
            }

            IReadOnlyList<ImportRow> rows = await new NotesCcReader().ReadAsync(path);

            ImportRow row = Assert.Single(rows);
            Assert.Equal(18, row.RowNumber);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ToleratesOneBlankStudentCodeButStopsAfterFive()
    {
        var builder = new NotesCcWorkbookBuilder { Markers = ["#1#"] };
        builder.AddStudent("Z000000001").WithMark("#1#", 10);
        builder.AddStudent(code: string.Empty); // row 19: one blank code
        builder.AddStudent("Z000000002").WithMark("#1#", 11); // row 20: still read
        builder.AddStudent(code: string.Empty); // row 21: five blank codes follow

        string path = builder.SaveToTemp("notescc-gap");
        try
        {
            IReadOnlyList<ImportRow> rows = await new NotesCcReader().ReadAsync(path);

            Assert.Equal(GapRows, rows.Select(row => row.RowNumber));
            Assert.Equal(GapCodes, rows.Select(row => row.Values["code"]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task SkipsTheNotesBlockAndUnknownMarkers()
    {
        var builder = new NotesCcWorkbookBuilder { Markers = ["#1#", "#100#", "#9#"] };
        builder.AddStudent("Z000000001")
            .WithMark("#1#", 10)
            .WithMark("#100#", 15)
            .WithMark("#9#", 8);

        string path = builder.SaveToTemp("notescc-ignored");
        try
        {
            ImportReadResult result = await new NotesCcReader().ReadWithMetadataAsync(path);

            ImportRow row = Assert.Single(result.Rows);
            Assert.Equal(
                ExamOneRowKeys,
                row.Values.Keys.Order(StringComparer.Ordinal));
            Assert.Equal("10", row.Values["mark.EXAM_1"]);
            Assert.Equal("G:#1#;I:#100#;K:#9#", result.Metadata[NotesCcMetadataKeys.Markers]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task KeepsAnInvalidMarkAsRawSoOnlyThatCellCanBeRejected()
    {
        var builder = new NotesCcWorkbookBuilder { Markers = ["#1#"] };
        builder.AddStudent("Z000000001").WithRawMark("#1#", "12,5x");
        builder.AddStudent("Z000000002").WithEmptyCells("#1#");

        string path = builder.SaveToTemp("notescc-raw");
        try
        {
            IReadOnlyList<ImportRow> rows = await new NotesCcReader().ReadAsync(path);

            Assert.Null(rows[0].Values["mark.EXAM_1"]);
            Assert.Equal("12,5x", rows[0].Values["mark.EXAM_1.raw"]);
            Assert.Null(rows[1].Values["mark.EXAM_1"]);
            Assert.Null(rows[1].Values["absence.EXAM_1"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task UnresolvedFormulaMarkIsRawWhileUsableFormulasBlanksAndZeroKeepTheirValues()
    {
        var builder = new NotesCcWorkbookBuilder { Markers = ["#1#"] };
        // Formula cells saved by ClosedXML carry no cached value. This one
        // evaluates to an empty string, so it has no usable mark value.
        builder.AddStudent("Z000000001").WithFormulaMark("#1#", "\"\"");
        builder.AddStudent("Z000000002").WithFormulaMark("#1#", "1+1");
        builder.AddStudent("Z000000003").WithFormulaMark("#1#", "\"12.5\"");
        builder.AddStudent("Z000000004").WithEmptyCells("#1#");
        builder.AddStudent("Z000000005").WithMark("#1#", 0);

        string path = builder.SaveToTemp("notescc-formula");
        try
        {
            IReadOnlyList<ImportRow> rows = await new NotesCcReader().ReadAsync(path);

            Assert.Equal(5, rows.Count);

            // Unresolved formula: preserved under .raw so only this cell is
            // rejected by the validator, instead of looking like a blank mark.
            Assert.Null(rows[0].Values["mark.EXAM_1"]);
            Assert.Equal("=\"\"", rows[0].Values["mark.EXAM_1.raw"]);

            // Supported formulas with a usable value keep that value.
            Assert.Equal("2", rows[1].Values["mark.EXAM_1"]);
            Assert.False(rows[1].Values.ContainsKey("mark.EXAM_1.raw"));
            Assert.Equal("12.5", rows[2].Values["mark.EXAM_1"]);
            Assert.False(rows[2].Values.ContainsKey("mark.EXAM_1.raw"));

            // A genuinely blank cell stays blank, and literal zero stays zero.
            Assert.Null(rows[3].Values["mark.EXAM_1"]);
            Assert.False(rows[3].Values.ContainsKey("mark.EXAM_1.raw"));
            Assert.Equal("0", rows[4].Values["mark.EXAM_1"]);
            Assert.False(rows[4].Values.ContainsKey("mark.EXAM_1.raw"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task UnreadableFormulaDoesNotDiscardAnotherMarkInTheSameRow()
    {
        var builder = new NotesCcWorkbookBuilder { Markers = ["#1#", "#2#"] };
        builder.AddStudent("Z000000001").WithFormulaMark("#1#", "1+1").WithMark("#2#", 14);
        string path = builder.SaveToTemp("notescc-unreadable-formula");
        try
        {
            WorkbookFormulaFixture.ReplaceUncachedFormula(
                path, NotesCcLayout.SheetName, "G18", WorkbookFormulaFixture.ExternalReference);
            ImportRow row = Assert.Single(await new NotesCcReader().ReadAsync(path));

            Assert.Null(row.Values["mark.EXAM_1"]);
            Assert.NotEmpty(row.Values["mark.EXAM_1.raw"]!);
            Assert.Equal("14", row.Values["mark.EXAM_2"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task NonNotesCcWorkbooksFailWithTemplateUnknown()
    {
        var builder = new NotesCcWorkbookBuilder { Markers = [] };
        string missingMarkers = builder.SaveToTemp("notescc-no-markers");

        string genericPath = Path.Combine(Path.GetTempPath(), $"generic-{Guid.NewGuid():N}.xlsx");
        using (var workbook = new XLWorkbook())
        {
            workbook.AddWorksheet("Feuille1").Cell("A1").Value = "x";
            workbook.SaveAs(genericPath);
        }

        string tooFewTags = Path.Combine(Path.GetTempPath(), $"tags-{Guid.NewGuid():N}.xlsx");
        using (var workbook = new XLWorkbook())
        {
            var sheet = workbook.AddWorksheet("NotesCC");
            for (int column = 1; column <= 9; column++)
            {
                sheet.Cell(2, column).Value = "sgs";
            }

            sheet.Cell(15, 7).Value = "#1#";
            workbook.SaveAs(tooFewTags);
        }

        try
        {
            await Assert.ThrowsAsync<ImportTemplateException>(
                () => new NotesCcReader().ReadWithMetadataAsync(missingMarkers));
            await Assert.ThrowsAsync<ImportTemplateException>(
                () => new NotesCcReader().ReadWithMetadataAsync(genericPath));
            await Assert.ThrowsAsync<ImportTemplateException>(
                () => new NotesCcReader().ReadWithMetadataAsync(tooFewTags));
        }
        finally
        {
            File.Delete(missingMarkers);
            File.Delete(genericPath);
            File.Delete(tooFewTags);
        }
    }

    [Fact]
    public async Task RejectsLockFilesNonXlsxAndMalformedWorkbooks()
    {
        var reader = new NotesCcReader();
        string malformed = Path.Combine(Path.GetTempPath(), $"malformed-{Guid.NewGuid():N}.xlsx");
        await File.WriteAllTextAsync(malformed, "not a zip");

        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(
                () => reader.ReadWithMetadataAsync("~$notes.xlsx"));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => reader.ReadWithMetadataAsync("notes.csv"));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => reader.ReadWithMetadataAsync(malformed));
            await Assert.ThrowsAsync<ArgumentException>(
                () => reader.ReadAsync("notes.xlsx", ImportKind.MassarStudents));
        }
        finally
        {
            try
            {
                if (File.Exists(malformed))
                {
                    File.Delete(malformed);
                }
            }
            catch (IOException)
            {
                // The failed workbook load may still hold the file briefly.
            }
        }
    }
}
