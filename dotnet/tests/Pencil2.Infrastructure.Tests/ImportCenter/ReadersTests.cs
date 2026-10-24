using ClosedXML.Excel;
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
}
