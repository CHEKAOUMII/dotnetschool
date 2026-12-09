using ClosedXML.Excel;
using Pencil2.Application.ImportCenter;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class ReadersTests
{
    [Fact]
    public async Task StatusKindReadsTheStatusColumn()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"test-status-{Guid.NewGuid():N}.csv");
        try
        {
            string csvContent = "رمز مسار,الاسم الكامل,الوضعية\r\n" +
                                "S0001001,يوسف بنعلي,منقطع\r\n" +
                                "S0001002,مريم الفاسي,غير ملتحق\r\n";
            await File.WriteAllTextAsync(tempFile, csvContent, System.Text.Encoding.UTF8);

            var rows = await new CsvReader().ReadAsync(tempFile, Pencil2.Application.ImportCenter.ImportKind.StudentStatus);

            Assert.Equal(2, rows.Count);
            Assert.Equal("منقطع", rows[0].Values["status"]);
            Assert.Equal("غير ملتحق", rows[1].Values["status"]);
            Assert.DoesNotContain("__source_row", rows[0].Values);
            Assert.DoesNotContain("__sheet_year", rows[0].Values);
            Assert.DoesNotContain("__sheet_school", rows[0].Values);
            Assert.DoesNotContain("__section_from_sheet_name", rows[0].Values);
            Assert.DoesNotContain("__level_from_sheet_name", rows[0].Values);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void CanReadIdentifiesSupportedExtensions()
    {
        var csvReader = new CsvReader();
        var xlsxReader = new XlsxReader();
        var xlsReader = new XlsReader();

        Assert.True(csvReader.CanRead("data.csv"));
        Assert.True(csvReader.CanRead("data.tsv"));
        Assert.False(csvReader.CanRead("data.xlsx"));

        Assert.True(xlsxReader.CanRead("data.xlsx"));
        Assert.False(xlsxReader.CanRead("data.xls"));
        Assert.False(xlsxReader.CanRead("data.csv"));

        Assert.True(xlsReader.CanRead("data.xls"));
        Assert.False(xlsReader.CanRead("data.xlsx"));
    }

    [Fact]
    public async Task CsvReaderReadsCommaSeparatedArabicContent()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"test-csv-{Guid.NewGuid():N}.csv");
        try
        {
            string csvContent = "رمز مسار,النسب,الاسم,الجنس,القسم,تاريخ الازدياد\r\n" +
                                "S0001001,بنعلي,يوسف,ذكر,1BACSE-1,2008-03-12\r\n" +
                                "S0001002,الفاسي,مريم,أنثى,1BACSE-1,2008-07-21\r\n";
            await File.WriteAllTextAsync(tempFile, csvContent, System.Text.Encoding.UTF8);

            var reader = new CsvReader();
            var rows = await reader.ReadAsync(tempFile);

            Assert.Equal(2, rows.Count);
            Assert.Equal("S0001001", rows[0].Values["code"]);
            Assert.Equal("يوسف", rows[0].Values["firstName"]);
            Assert.Equal("بنعلي", rows[0].Values["familyName"]);
            Assert.Equal("1BACSE-1", rows[0].Values["section"]);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task XlsxReaderNormalizesAMalformedWorkbookToInvalidDataException()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"test-bad-xlsx-{Guid.NewGuid():N}.xlsx");
        try
        {
            await File.WriteAllTextAsync(tempFile, "not a zip archive");

            await Assert.ThrowsAsync<InvalidDataException>(
                () => new XlsxReader().ReadAsync(tempFile));
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch (IOException)
            {
                // best effort: the failed workbook load may still hold the file briefly
            }
        }
    }

    [Fact]
    public async Task XlsReaderNormalizesAMalformedWorkbookToInvalidDataException()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"test-bad-xls-{Guid.NewGuid():N}.xls");
        try
        {
            await File.WriteAllTextAsync(tempFile, "not a compound document");

            await Assert.ThrowsAsync<InvalidDataException>(
                () => new XlsReader().ReadAsync(tempFile));
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch (IOException)
            {
                // best effort: the failed workbook load may still hold the file briefly
            }
        }
    }

    [Fact]
    public async Task XlsxReaderReadsWorkbookPreservingLeadingZeros()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"test-xlsx-{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var workbook = new XLWorkbook())
            {
                var ws = workbook.Worksheets.Add("لائحة التلاميذ");
                ws.Cell(1, 1).Value = "المؤسسة: ثانوية ابن سينا";
                ws.Cell(2, 1).Value = "المستوى: الأولى بكالوريا";
                ws.Cell(3, 1).Value = "رمز مسار";
                ws.Cell(3, 2).Value = "النسب";
                ws.Cell(3, 3).Value = "الاسم";
                ws.Cell(3, 4).Value = "القسم";

                ws.Cell(4, 1).SetValue("0012345"); // leading zeros preserved as string
                ws.Cell(4, 2).Value = "العلوي";
                ws.Cell(4, 3).Value = "أحمد";
                ws.Cell(4, 4).Value = "1BAC-1";

                workbook.SaveAs(tempFile);
            }

            var reader = new XlsxReader();
            var rows = await reader.ReadAsync(tempFile);

            Assert.Single(rows);
            Assert.Equal("0012345", rows[0].Values["code"]);
            Assert.Equal("أحمد", rows[0].Values["firstName"]);
            Assert.Equal("العلوي", rows[0].Values["familyName"]);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task CsvReaderAddsMassarProvenanceUsingLogicalRecordNumbers()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"test-csv-provenance-{Guid.NewGuid():N}");
        string fileName = "2099-2100 Filename School.csv";
        string tempFile = Path.Combine(directory, fileName);
        Directory.CreateDirectory(directory);
        try
        {
            string csvContent = "المؤسسة: Explicit School\r\n" +
                                "السنة الدراسية: 2025/2026\r\n" +
                                "رمز مسار,الاسم الكامل\r\n" +
                                "\r\n" +
                                "S0001001,\"يوسف\r\nبنعلي\"\r\n";
            await File.WriteAllTextAsync(tempFile, csvContent, System.Text.Encoding.UTF8);

            ImportRow row = Assert.Single(
                await new CsvReader().ReadAsync(tempFile, ImportKind.MassarStudents));

            Assert.Equal(1, row.RowNumber);
            Assert.Equal("2099-2100 Filename School", row.Values["__sheet"]);
            Assert.Equal("5", row.Values["__source_row"]);
            Assert.Equal("2025/2026", row.Values["__sheet_year"]);
            Assert.Equal("Explicit School", row.Values["__sheet_school"]);
            Assert.Equal("2025/2026", row.Values["schoolYear"]);
            Assert.Equal("Explicit School", row.Values["school_name"]);
            Assert.Equal("2099-2100 Filename School", row.Values["section"]);
            Assert.Equal("2099-2100 Filename School", row.Values["level"]);
            Assert.Equal("true", row.Values["__section_from_sheet_name"]);
            Assert.Equal("true", row.Values["__level_from_sheet_name"]);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }

            Directory.Delete(directory);
        }
    }

    [Fact]
    public async Task CsvReaderDoesNotInferMassarMetadataFromItsFileName()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"test-csv-filename-{Guid.NewGuid():N}");
        string fileName = "2099-2100 Filename School.csv";
        string tempFile = Path.Combine(directory, fileName);
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(
                tempFile,
                "code,fullName\r\nS0001001,يوسف بنعلي\r\n",
                System.Text.Encoding.UTF8);

            ImportRow row = Assert.Single(
                await new CsvReader().ReadAsync(tempFile, ImportKind.MassarStudents));

            Assert.Equal("2", row.Values["__source_row"]);
            Assert.DoesNotContain("__sheet_year", row.Values);
            Assert.DoesNotContain("__sheet_school", row.Values);
            Assert.DoesNotContain("schoolYear", row.Values);
            Assert.True(string.IsNullOrWhiteSpace(row.Values["school_name"]));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }

            Directory.Delete(directory);
        }
    }

    [Fact]
    public async Task XlsxReaderAddsMassarProvenanceAndKeepsGlobalRowNumbers()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"test-xlsx-provenance-{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var workbook = new XLWorkbook())
            {
                var hidden = workbook.Worksheets.Add("Hidden");
                hidden.Cell(1, 1).Value = "code";
                hidden.Cell(1, 2).Value = "fullName";
                hidden.Cell(2, 1).Value = "HIDDEN";
                hidden.Cell(2, 2).Value = "مخفي";
                hidden.Visibility = XLWorksheetVisibility.Hidden;

                var first = workbook.Worksheets.Add("First");
                first.Cell(1, 1).Value = "المؤسسة: Explicit School";
                first.Cell(2, 1).Value = "السنة الدراسية: 2025/2026";
                first.Cell(3, 1).Value = "code";
                first.Cell(3, 2).Value = "fullName";
                first.Cell(5, 1).Value = "FIRST";
                first.Cell(5, 2).Value = "الأول";

                var second = workbook.Worksheets.Add("Second");
                second.Cell(1, 1).Value = "code";
                second.Cell(1, 2).Value = "fullName";
                second.Cell(1, 3).Value = "section";
                second.Cell(2, 1).Value = "SECOND";
                second.Cell(2, 2).Value = "الثاني";
                second.Cell(2, 3).Value = "Explicit Section";

                workbook.SaveAs(tempFile);
            }

            var rows = await new XlsxReader().ReadAsync(tempFile, ImportKind.MassarStudents);

            Assert.Collection(
                rows,
                first =>
                {
                    Assert.Equal(1, first.RowNumber);
                    Assert.Equal("FIRST", first.Values["code"]);
                    Assert.Equal("First", first.Values["__sheet"]);
                    Assert.Equal("5", first.Values["__source_row"]);
                    Assert.Equal("2025/2026", first.Values["__sheet_year"]);
                    Assert.Equal("Explicit School", first.Values["__sheet_school"]);
                    Assert.Equal("true", first.Values["__section_from_sheet_name"]);
                    Assert.Equal("true", first.Values["__level_from_sheet_name"]);
                },
                second =>
                {
                    Assert.Equal(2, second.RowNumber);
                    Assert.Equal("SECOND", second.Values["code"]);
                    Assert.Equal("Second", second.Values["__sheet"]);
                    Assert.Equal("2", second.Values["__source_row"]);
                    Assert.DoesNotContain("__sheet_year", second.Values);
                    Assert.DoesNotContain("__sheet_school", second.Values);
                    Assert.Equal("Explicit Section", second.Values["section"]);
                    Assert.Equal("Explicit Section", second.Values["level"]);
                    Assert.DoesNotContain("__section_from_sheet_name", second.Values);
                    Assert.DoesNotContain("__level_from_sheet_name", second.Values);
                });
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task XlsReaderSkipsHiddenSheetsOnlyForMassarStudents()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"test-xls-provenance-{Guid.NewGuid():N}");
        string openXmlPath = Path.Combine(directory, "workbook.xlsx");
        string xlsPath = Path.Combine(directory, "workbook.xls");
        Directory.CreateDirectory(directory);
        try
        {
            using (var workbook = new XLWorkbook())
            {
                var visible = workbook.Worksheets.Add("Visible");
                visible.Cell(1, 1).Value = "code";
                visible.Cell(1, 2).Value = "status";
                visible.Cell(3, 1).Value = "VISIBLE";
                visible.Cell(3, 2).Value = "active";

                var hidden = workbook.Worksheets.Add("Hidden");
                hidden.Cell(1, 1).Value = "code";
                hidden.Cell(1, 2).Value = "status";
                hidden.Cell(2, 1).Value = "HIDDEN";
                hidden.Cell(2, 2).Value = "inactive";
                hidden.Visibility = XLWorksheetVisibility.Hidden;

                workbook.SaveAs(openXmlPath);
            }

            File.Copy(openXmlPath, xlsPath);

            var massarRows = await new XlsReader().ReadAsync(xlsPath, ImportKind.MassarStudents);
            ImportRow massarRow = Assert.Single(massarRows);
            Assert.Equal("VISIBLE", massarRow.Values["code"]);
            Assert.Equal("3", massarRow.Values["__source_row"]);
            Assert.Equal("Visible", massarRow.Values["__sheet"]);

            var statusRows = await new XlsReader().ReadAsync(xlsPath, ImportKind.StudentStatus);
            Assert.Collection(
                statusRows,
                row => Assert.Equal("VISIBLE", row.Values["code"]),
                row => Assert.Equal("HIDDEN", row.Values["code"]));
            Assert.All(statusRows, row => Assert.DoesNotContain("__source_row", row.Values));
        }
        finally
        {
            if (File.Exists(openXmlPath))
            {
                File.Delete(openXmlPath);
            }

            if (File.Exists(xlsPath))
            {
                File.Delete(xlsPath);
            }

            Directory.Delete(directory);
        }
    }
}
