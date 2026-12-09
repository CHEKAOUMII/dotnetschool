// Pencil2 — Massar Absence Reader Unit Tests (Phase A1).
// Tests L1 (blank and filled), L2 (zero totals, positive totals with swatches, month disagreement),
// L3 (multi-month, 10 month blocks, self-check), L4 (establishment summary rejection),
// lock files, unknown templates, and hidden sheets.
using System.Globalization;
using System.Security.Cryptography;
using ClosedXML.Excel;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class MassarAbsenceReaderTests
{
    private const string SampleSchoolCode = "10401E";
    private const string SampleSchoolName = "ثانوية اختبار";
    private const string SampleSchoolYear = "2026/2027";
    private const string SampleLevel = "الأولى إعدادي عام";
    private const string SampleSection = "1APIC-1";
    private const string SampleClassGuid = "bc7abddf-5b85-4b5d-b848-15dfab6ef794";
    private const string SampleNefstat = "2A31101110";
    private const string SampleSession = "1";

    [Fact]
    public void CanReadAcceptsOnlyXlsxAndSkipsLockFiles()
    {
        var reader = new MassarAbsenceReader();

        Assert.Equal(ImportKind.Absences, reader.Kind);
        Assert.True(reader.CanRead("export_abs_mois_10.xlsx"));
        Assert.True(reader.CanRead("EXPORT_ABS_MOIS_10.XLSX"));
        Assert.True(reader.CanRead($"export_abs_classe_{SampleClassGuid}_mois_10.xlsx"));
        Assert.True(reader.CanRead($"export_abs_classe_{SampleClassGuid}_mois_.xlsx"));
        Assert.False(reader.CanRead("export_abs.xls"));
        Assert.False(reader.CanRead("export_abs.csv"));
        Assert.False(reader.CanRead("~$export_abs_mois_10.xlsx"));
        Assert.False(reader.CanRead(string.Empty));
        Assert.False(reader.CanRead("   "));
    }

    [Fact]
    public async Task LockFileRejectedWithInvalidDataException()
    {
        var reader = new MassarAbsenceReader();
        string tempFile = Path.Combine(Path.GetTempPath(), $"~${Guid.NewGuid():N}.xlsx");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.ReadWithMetadataAsync(tempFile));

        Assert.Contains("lock", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NonXlsxFileRejectedWithInvalidDataException()
    {
        var reader = new MassarAbsenceReader();
        string tempFile = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.csv");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(
            () => reader.ReadWithMetadataAsync(tempFile));

        Assert.Contains(".xlsx", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnknownWorkbookStructureThrowsImportTemplateException()
    {
        using var workbook = new XLWorkbook();
        workbook.AddWorksheet("UnknownSheet");

        string path = SaveWorkbook(workbook, "unknown.xlsx");
        try
        {
            var reader = new MassarAbsenceReader();
            var ex = await Assert.ThrowsAsync<ImportTemplateException>(
                () => reader.ReadWithMetadataAsync(path));

            Assert.Contains("غير معروف", ex.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task ReadAsyncThrowsArgumentExceptionWhenKindIsNotAbsences()
    {
        var reader = new MassarAbsenceReader();
        await Assert.ThrowsAsync<ArgumentException>(
            () => reader.ReadAsync("test.xlsx", ImportKind.Grades));
    }

    [Fact]
    public async Task L1BlankTemplateReadsMetadataAndNullCounters()
    {
        using var workbook = BuildL1Workbook(
            students:
            [
                new L1Student("10000001", "G123456789", "العلوي", "محمد", null, null, null, null),
                new L1Student("10000002", "G123456790", "بناني", "فاطمة", null, null, null, null),
            ]);

        string path = SaveWorkbook(workbook, "export_abs_mois_10.xlsx");
        try
        {
            var reader = new MassarAbsenceReader();
            ImportReadResult result = await reader.ReadWithMetadataAsync(path);

            Assert.Equal(MassarAbsenceLayout.LayoutL1, result.Metadata[MassarAbsenceLayout.MetadataKeys.Layout]);
            Assert.Equal("10", result.Metadata[MassarAbsenceLayout.MetadataKeys.Month]);
            Assert.Equal(SampleClassGuid, result.Metadata[MassarAbsenceLayout.MetadataKeys.ClassGuid]);
            Assert.Equal(SampleNefstat, result.Metadata[MassarAbsenceLayout.MetadataKeys.Nefstat]);
            Assert.Equal(SampleSession, result.Metadata[MassarAbsenceLayout.MetadataKeys.Session]);
            Assert.Equal(SampleSchoolCode, result.Metadata[MassarAbsenceLayout.MetadataKeys.SchoolCode]);
            Assert.Equal(SampleSchoolName, result.Metadata[MassarAbsenceLayout.MetadataKeys.SchoolName]);
            Assert.Equal(SampleSchoolYear, result.Metadata[MassarAbsenceLayout.MetadataKeys.SchoolYear]);
            Assert.Equal(SampleLevel, result.Metadata[MassarAbsenceLayout.MetadataKeys.Level]);
            Assert.Equal(SampleSection, result.Metadata[MassarAbsenceLayout.MetadataKeys.Section]);

            Assert.Equal(2, result.Rows.Count);

            ImportRow row1 = result.Rows[0];
            Assert.Equal(11, row1.RowNumber);
            Assert.Equal("G123456789", row1.Values[MassarAbsenceLayout.RowKeys.Code]);
            Assert.Equal("10000001", row1.Values[MassarAbsenceLayout.RowKeys.MassarId]);
            Assert.Equal("العلوي محمد", row1.Values[MassarAbsenceLayout.RowKeys.FullName]);
            Assert.Equal(SampleLevel, row1.Values[MassarAbsenceLayout.RowKeys.Level]);
            Assert.Equal(SampleSection, row1.Values[MassarAbsenceLayout.RowKeys.Section]);
            Assert.Equal("10", row1.Values[MassarAbsenceLayout.RowKeys.Month]);
            Assert.Null(row1.Values[MassarAbsenceLayout.RowKeys.JustifiedDays]);
            Assert.Null(row1.Values[MassarAbsenceLayout.RowKeys.JustifiedHours]);
            Assert.Null(row1.Values[MassarAbsenceLayout.RowKeys.UnjustifiedDays]);
            Assert.Null(row1.Values[MassarAbsenceLayout.RowKeys.UnjustifiedHours]);

            ImportRow row2 = result.Rows[1];
            Assert.Equal(12, row2.RowNumber);
            Assert.Equal("G123456790", row2.Values[MassarAbsenceLayout.RowKeys.Code]);
            Assert.Null(row2.Values[MassarAbsenceLayout.RowKeys.JustifiedDays]);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task L1FilledTemplateReadsNumbersCorrectly()
    {
        using var workbook = BuildL1Workbook(
            students:
            [
                new L1Student("10000001", "G123456789", "العلوي", "محمد", "2", "4", "0", "6"),
                new L1Student("10000002", "G123456790", "بناني", "فاطمة", "0", "0", "1.5", "12"),
            ]);

        string path = SaveWorkbook(workbook, "export_abs_mois_10.xlsx");
        try
        {
            var reader = new MassarAbsenceReader();
            ImportReadResult result = await reader.ReadWithMetadataAsync(path);

            Assert.Equal(2, result.Rows.Count);

            ImportRow row1 = result.Rows[0];
            Assert.Equal("2", row1.Values[MassarAbsenceLayout.RowKeys.JustifiedDays]);
            Assert.Equal("4", row1.Values[MassarAbsenceLayout.RowKeys.JustifiedHours]);
            Assert.Equal("0", row1.Values[MassarAbsenceLayout.RowKeys.UnjustifiedDays]);
            Assert.Equal("6", row1.Values[MassarAbsenceLayout.RowKeys.UnjustifiedHours]);

            ImportRow row2 = result.Rows[1];
            Assert.Equal("0", row2.Values[MassarAbsenceLayout.RowKeys.JustifiedDays]);
            Assert.Equal("0", row2.Values[MassarAbsenceLayout.RowKeys.JustifiedHours]);
            Assert.Equal("1.5", row2.Values[MassarAbsenceLayout.RowKeys.UnjustifiedDays]);
            Assert.Equal("12", row2.Values[MassarAbsenceLayout.RowKeys.UnjustifiedHours]);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task L2ZeroTotalsAndHiddenStyleSheetIgnored()
    {
        using var workbook = BuildL2Workbook(
            month: 10,
            monthName: "أكتوبر",
            addHiddenStyleSheet: true,
            students:
            [
                new L2Student("G123456789", "العلوي", "محمد", 0, 0, 0, 0),
            ]);

        string fileName = $"export_abs_classe_{SampleClassGuid}_mois_10.xlsx";
        string path = SaveWorkbook(workbook, fileName);
        try
        {
            var reader = new MassarAbsenceReader();
            ImportReadResult result = await reader.ReadWithMetadataAsync(path);

            Assert.Equal(MassarAbsenceLayout.LayoutL2, result.Metadata[MassarAbsenceLayout.MetadataKeys.Layout]);
            Assert.Equal("10", result.Metadata[MassarAbsenceLayout.MetadataKeys.Month]);
            Assert.Equal(SampleClassGuid, result.Metadata[MassarAbsenceLayout.MetadataKeys.ClassGuid]);
            Assert.Equal(SampleSchoolName, result.Metadata[MassarAbsenceLayout.MetadataKeys.SchoolName]);
            Assert.Equal(SampleSchoolYear, result.Metadata[MassarAbsenceLayout.MetadataKeys.SchoolYear]);
            Assert.Equal(SampleLevel, result.Metadata[MassarAbsenceLayout.MetadataKeys.Level]);
            Assert.Equal(SampleSection, result.Metadata[MassarAbsenceLayout.MetadataKeys.Section]);

            Assert.Single(result.Rows);
            ImportRow row = result.Rows[0];
            Assert.Equal(12, row.RowNumber);
            Assert.Equal("G123456789", row.Values[MassarAbsenceLayout.RowKeys.Code]);
            Assert.Null(row.Values[MassarAbsenceLayout.RowKeys.MassarId]);
            Assert.Equal("العلوي محمد", row.Values[MassarAbsenceLayout.RowKeys.FullName]);
            Assert.Equal("10", row.Values[MassarAbsenceLayout.RowKeys.Month]);
            Assert.Equal("0", row.Values[MassarAbsenceLayout.RowKeys.JustifiedDays]);
            Assert.Equal("0", row.Values[MassarAbsenceLayout.RowKeys.JustifiedHours]);
            Assert.Equal("0", row.Values[MassarAbsenceLayout.RowKeys.UnjustifiedDays]);
            Assert.Equal("0", row.Values[MassarAbsenceLayout.RowKeys.UnjustifiedHours]);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task L2PositiveTotalsWithSwatches()
    {
        using var workbook = BuildL2Workbook(
            month: 10,
            monthName: "أكتوبر",
            addSwatches: true,
            students:
            [
                new L2Student("G123456789", "العلوي", "محمد", UnjustifiedDays: 3, JustifiedDays: 1, UnjustifiedHours: 8, JustifiedHours: 2),
            ]);

        string fileName = $"export_abs_classe_{SampleClassGuid}_mois_10.xlsx";
        string path = SaveWorkbook(workbook, fileName);
        try
        {
            var reader = new MassarAbsenceReader();
            ImportReadResult result = await reader.ReadWithMetadataAsync(path);

            Assert.Single(result.Rows);
            ImportRow row = result.Rows[0];
            Assert.Equal("3", row.Values[MassarAbsenceLayout.RowKeys.UnjustifiedDays]);
            Assert.Equal("1", row.Values[MassarAbsenceLayout.RowKeys.JustifiedDays]);
            Assert.Equal("8", row.Values[MassarAbsenceLayout.RowKeys.UnjustifiedHours]);
            Assert.Equal("2", row.Values[MassarAbsenceLayout.RowKeys.JustifiedHours]);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public void L2ThemeColorsFallsBackToFixedColumnsWithoutException()
    {
        using var workbook = BuildL2Workbook(
            10, "أكتوبر",
            [new L2Student("G123456789", "العلوي", "محمد", 1, 2, 3, 4)]);

        IXLWorksheet sheet = workbook.Worksheet(MassarAbsenceLayout.SheetName);
        sheet.Cell("AE4").Style.Fill.SetBackgroundColor(XLColor.FromTheme(XLThemeColor.Accent1));
        sheet.Cell("AE5").Style.Fill.SetBackgroundColor(XLColor.FromTheme(XLThemeColor.Accent2));

        var (unjDays, justDays, unjHours, justHours) = MassarAbsenceLayout.ResolveL2TotalColumns(sheet);

        Assert.Equal(36, unjDays);
        Assert.Equal(37, justDays);
        Assert.Equal(38, unjHours);
        Assert.Equal(39, justHours);
    }

    [Fact]
    public void L2SwappedLegendRowsMapsSwatchesCorrectly()
    {
        using var workbook = BuildL2Workbook(
            10, "أكتوبر",
            [new L2Student("G123456789", "العلوي", "محمد", 1, 2, 3, 4)]);

        IXLWorksheet sheet = workbook.Worksheet(MassarAbsenceLayout.SheetName);
        // Swapped legend: AA4 is "مبرر" (Yellow), AA5 is "غير مبرر" (Red)
        sheet.Cell("AA4").Value = "مبرر";
        sheet.Cell("AE4").Style.Fill.SetBackgroundColor(XLColor.Yellow);
        sheet.Cell("AA5").Value = "غير مبرر";
        sheet.Cell("AE5").Style.Fill.SetBackgroundColor(XLColor.Red);

        // Columns: 36=Yellow(justified days), 37=Red(unjustified days), 38=Yellow(justified hours), 39=Red(unjustified hours)
        sheet.Cell(11, 36).Value = "يوم";
        sheet.Cell(11, 36).Style.Fill.SetBackgroundColor(XLColor.Yellow);
        sheet.Cell(11, 37).Value = "يوم";
        sheet.Cell(11, 37).Style.Fill.SetBackgroundColor(XLColor.Red);
        sheet.Cell(11, 38).Value = "ساعة";
        sheet.Cell(11, 38).Style.Fill.SetBackgroundColor(XLColor.Yellow);
        sheet.Cell(11, 39).Value = "ساعة";
        sheet.Cell(11, 39).Style.Fill.SetBackgroundColor(XLColor.Red);

        var (unjDays, justDays, unjHours, justHours) = MassarAbsenceLayout.ResolveL2TotalColumns(sheet);

        Assert.Equal(37, unjDays);
        Assert.Equal(36, justDays);
        Assert.Equal(39, unjHours);
        Assert.Equal(38, justHours);
    }

    [Fact]
    public async Task L2MonthNameVsFileNameDisagreementThrowsImportTemplateException()
    {
        using var workbook = BuildL2Workbook(
            month: 11,
            monthName: "نونبر", // Month 11 in cell C7
            students: [new L2Student("G123456789", "العلوي", "محمد", 0, 0, 0, 0)]);

        // Filename says month 10!
        string fileName = $"export_abs_classe_{SampleClassGuid}_mois_10.xlsx";
        string path = SaveWorkbook(workbook, fileName);
        try
        {
            var reader = new MassarAbsenceReader();
            var ex = await Assert.ThrowsAsync<ImportTemplateException>(
                () => reader.ReadWithMetadataAsync(path));

            Assert.Contains("Month in filename", ex.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task L3MultiMonthEmitsRowsPerStudentPerMonth()
    {
        using var workbook = BuildL3Workbook(
            students:
            [
                new L3Student(
                    Code: "G123456789",
                    Surname: "العلوي",
                    FirstName: "محمد",
                    MonthValues:
                    [
                        // Month 9 has absences, others 0
                        new L3MonthData(9, JustifiedDays: 1, JustifiedHours: 2, UnjustifiedDays: 3, UnjustifiedHours: 4),
                        new L3MonthData(10, 0, 0, 0, 0),
                        new L3MonthData(11, 0, 0, 0, 0),
                        new L3MonthData(12, 0, 0, 0, 0),
                        new L3MonthData(1, 0, 0, 0, 0),
                        new L3MonthData(2, 0, 0, 0, 0),
                        new L3MonthData(3, 0, 0, 0, 0),
                        new L3MonthData(4, 0, 0, 0, 0),
                        new L3MonthData(5, 0, 0, 0, 0),
                        new L3MonthData(6, 0, 0, 0, 0),
                    ]),
                new L3Student(
                    Code: "G987654321",
                    Surname: "التازي",
                    FirstName: "علي",
                    MonthValues:
                    [
                        new L3MonthData(9, 0, 0, 0, 0),
                        new L3MonthData(10, 0, 0, 0, 0),
                        new L3MonthData(11, 0, 0, 0, 0),
                        new L3MonthData(12, 0, 0, 0, 0),
                        new L3MonthData(1, 0, 0, 0, 0),
                        new L3MonthData(2, 0, 0, 0, 0),
                        new L3MonthData(3, 0, 0, 0, 0),
                        new L3MonthData(4, 0, 0, 0, 0),
                        new L3MonthData(5, 0, 0, 0, 0),
                        new L3MonthData(6, 0, 0, 0, 0),
                    ]),
            ]);

        string fileName = $"export_abs_classe_{SampleClassGuid}_mois_.xlsx";
        string path = SaveWorkbook(workbook, fileName);
        try
        {
            var reader = new MassarAbsenceReader();
            ImportReadResult result = await reader.ReadWithMetadataAsync(path);

            Assert.Equal(MassarAbsenceLayout.LayoutL3, result.Metadata[MassarAbsenceLayout.MetadataKeys.Layout]);
            Assert.Null(result.Metadata[MassarAbsenceLayout.MetadataKeys.Month]);
            Assert.Equal(SampleClassGuid, result.Metadata[MassarAbsenceLayout.MetadataKeys.ClassGuid]);
            Assert.Equal(SampleSchoolName, result.Metadata[MassarAbsenceLayout.MetadataKeys.SchoolName]);
            Assert.Equal(SampleSchoolYear, result.Metadata[MassarAbsenceLayout.MetadataKeys.SchoolYear]);
            Assert.Equal(SampleLevel, result.Metadata[MassarAbsenceLayout.MetadataKeys.Level]);
            Assert.Equal(SampleSection, result.Metadata[MassarAbsenceLayout.MetadataKeys.Section]);

            // 2 students * 10 months = 20 rows
            Assert.Equal(20, result.Rows.Count);

            // Student 1 Month 9
            ImportRow s1m9 = result.Rows[0];
            Assert.Equal(15, s1m9.RowNumber);
            Assert.Equal("G123456789", s1m9.Values[MassarAbsenceLayout.RowKeys.Code]);
            Assert.Equal("العلوي محمد", s1m9.Values[MassarAbsenceLayout.RowKeys.FullName]);
            Assert.Equal("9", s1m9.Values[MassarAbsenceLayout.RowKeys.Month]);
            Assert.Equal("1", s1m9.Values[MassarAbsenceLayout.RowKeys.JustifiedDays]);
            Assert.Equal("2", s1m9.Values[MassarAbsenceLayout.RowKeys.JustifiedHours]);
            Assert.Equal("3", s1m9.Values[MassarAbsenceLayout.RowKeys.UnjustifiedDays]);
            Assert.Equal("4", s1m9.Values[MassarAbsenceLayout.RowKeys.UnjustifiedHours]);

            // Student 1 Month 10
            ImportRow s1m10 = result.Rows[1];
            Assert.Equal(15, s1m10.RowNumber);
            Assert.Equal("10", s1m10.Values[MassarAbsenceLayout.RowKeys.Month]);
            Assert.Equal("0", s1m10.Values[MassarAbsenceLayout.RowKeys.JustifiedDays]);

            // Student 2 Month 9
            ImportRow s2m9 = result.Rows[10];
            Assert.Equal(16, s2m9.RowNumber);
            Assert.Equal("G987654321", s2m9.Values[MassarAbsenceLayout.RowKeys.Code]);
            Assert.Equal("التازي علي", s2m9.Values[MassarAbsenceLayout.RowKeys.FullName]);
            Assert.Equal("9", s2m9.Values[MassarAbsenceLayout.RowKeys.Month]);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task L3SelfCheckTotalsMismatchThrowsImportTemplateException()
    {
        using var workbook = BuildL3Workbook(
            students:
            [
                new L3Student(
                    Code: "G123456789",
                    Surname: "العلوي",
                    FirstName: "محمد",
                    MonthValues:
                    [
                        new L3MonthData(9, JustifiedDays: 1, JustifiedHours: 2, UnjustifiedDays: 3, UnjustifiedHours: 4),
                        new L3MonthData(10, 0, 0, 0, 0),
                        new L3MonthData(11, 0, 0, 0, 0),
                        new L3MonthData(12, 0, 0, 0, 0),
                        new L3MonthData(1, 0, 0, 0, 0),
                        new L3MonthData(2, 0, 0, 0, 0),
                        new L3MonthData(3, 0, 0, 0, 0),
                        new L3MonthData(4, 0, 0, 0, 0),
                        new L3MonthData(5, 0, 0, 0, 0),
                        new L3MonthData(6, 0, 0, 0, 0),
                    ],
                    OverrideTotals: (JustifiedDays: 99, JustifiedHours: 2, UnjustifiedDays: 3, UnjustifiedHours: 4)),
            ]);

        string fileName = $"export_abs_classe_{SampleClassGuid}_mois_.xlsx";
        string path = SaveWorkbook(workbook, fileName);
        try
        {
            var reader = new MassarAbsenceReader();
            var ex = await Assert.ThrowsAsync<ImportTemplateException>(
                () => reader.ReadWithMetadataAsync(path));

            Assert.Contains("self-check failed", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task L3SelfCheckWithDecimalCommaParsesAndPasses()
    {
        using var workbook = BuildL3Workbook(
            [
                new L3Student(
                    "G100000001", "علوي", "محمد",
                    [
                        new L3MonthData(9, JustifiedDays: 0, JustifiedHours: 0, UnjustifiedDays: 0, UnjustifiedHours: 0),
                        new L3MonthData(10, 0, 0, 0, 0),
                        new L3MonthData(11, 0, 0, 0, 0),
                        new L3MonthData(12, 0, 0, 0, 0),
                        new L3MonthData(1, 0, 0, 0, 0),
                        new L3MonthData(2, 0, 0, 0, 0),
                        new L3MonthData(3, 0, 0, 0, 0),
                        new L3MonthData(4, 0, 0, 0, 0),
                        new L3MonthData(5, 0, 0, 0, 0),
                        new L3MonthData(6, 0, 0, 0, 0),
                    ]),
            ]);

        IXLWorksheet sheet = workbook.Worksheet(MassarAbsenceLayout.SheetName);
        sheet.Cell(15, 7).Value = "0,5";
        sheet.Cell(15, 47).Value = 0.5;

        string fileName = $"export_abs_classe_{SampleClassGuid}_mois_.xlsx";
        string path = SaveWorkbook(workbook, fileName);
        try
        {
            var reader = new MassarAbsenceReader();
            ImportReadResult result = await reader.ReadWithMetadataAsync(path);
            Assert.NotNull(result);
            ImportRow row9 = result.Rows.First(r => r.Values["month"] == "9");
            Assert.Equal("0,5", row9.Values["justified_days"]);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task L4EstablishmentSummaryThrowsImportReadExceptionWithAbsenceSummaryNotImportable()
    {
        using var workbook = BuildL4Workbook();

        string fileName = $"export_abs_etab_{SampleClassGuid}_mois_.xlsx";
        string path = SaveWorkbook(workbook, fileName);
        try
        {
            var reader = new MassarAbsenceReader();
            var ex = await Assert.ThrowsAsync<ImportReadException>(
                () => reader.ReadWithMetadataAsync(path));

            Assert.Equal(ImportErrorCodes.AbsenceSummaryNotImportable, ex.Code);
            Assert.Contains("هذا ملخص على مستوى الأقسام", ex.Message);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task StopAtFiveConsecutiveEmptyCodeCells()
    {
        using var workbook = BuildL1Workbook(
            students:
            [
                new L1Student("10000001", "G123456789", "العلوي", "محمد", "1", "2", "0", "0"),
                new L1Student("10000002", "G123456790", "بناني", "فاطمة", "0", "0", "0", "0"),
            ]);

        IXLWorksheet sheet = workbook.Worksheet("Data");
        // Rows 13, 14, 15, 16, 17 are empty (5 consecutive empty code cells)
        // Add an orphan student at row 18
        sheet.Cell(18, 3).Value = "G999999999";
        sheet.Cell(18, 4).Value = "يتيم";
        sheet.Cell(18, 5).Value = "سعيد";

        string path = SaveWorkbook(workbook, "export_abs_mois_10.xlsx");
        try
        {
            var reader = new MassarAbsenceReader();
            ImportReadResult result = await reader.ReadWithMetadataAsync(path);

            Assert.Equal(2, result.Rows.Count);
            Assert.DoesNotContain(result.Rows, r => r.Values[MassarAbsenceLayout.RowKeys.Code] == "G999999999");
        }
        finally
        {
            DeleteFile(path);
        }
    }

    // --- Identity probe (F09): header-only read bound to the workbook bytes ---

    [Fact]
    public async Task ProbeL1IdentityMatchesReaderMetadataAndHashesTheSameBytes()
    {
        using var workbook = BuildL1Workbook(
            [new L1Student("10000001", "G123456789", "العلوي", "محمد", "1", "2", "0", "0")]);

        string path = SaveWorkbook(workbook, "export_abs_mois_10.xlsx");
        try
        {
            var probe = new MassarAbsenceIdentityProbe();
            MassarAbsenceIdentityProbeResult result = await probe.ReadIdentityAsync(path);

            Assert.Equal(MassarAbsenceLayout.LayoutL1, result.Identity.Layout);
            Assert.Equal(SampleSchoolCode, result.Identity.SchoolCode);
            Assert.Equal(SampleSchoolName, result.Identity.SchoolName);
            Assert.Equal(SampleSchoolYear, result.Identity.SchoolYear);
            Assert.Equal(SampleLevel, result.Identity.Level);
            Assert.Equal(SampleSection, result.Identity.Section);
            Assert.Equal("10", result.Identity.Month);
            Assert.Equal(SampleClassGuid, result.Identity.ClassGuid);
            Assert.Equal(SampleNefstat, result.Identity.Nefstat);
            Assert.Equal(SampleSession, result.Identity.Session);

            // Fingerprint is the SHA-256 of the exact probed bytes (probe -> preview binding).
            string expectedHash;
            using (var stream = File.OpenRead(path))
            {
                expectedHash = Convert.ToHexString(SHA256.HashData(stream));
            }

            Assert.Equal(expectedHash, result.SourceSha256);

            // Probe identity and full-reader metadata describe the same header.
            ImportReadResult read = await new MassarAbsenceReader().ReadWithMetadataAsync(path);
            Assert.Equal(
                MassarAbsenceIdentity.FromMetadata(read.Metadata),
                result.Identity);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task ProbeL2IdentityHasNoSchoolCodeOrNefstat()
    {
        using var workbook = BuildL2Workbook(
            10, "أكتوبر", [new L2Student("G123456789", "العلوي", "محمد", 0, 0, 0, 0)]);

        string path = SaveWorkbook(workbook, $"export_abs_classe_{SampleClassGuid}_mois_10.xlsx");
        try
        {
            MassarAbsenceIdentityProbeResult result =
                await new MassarAbsenceIdentityProbe().ReadIdentityAsync(path);

            Assert.Equal(MassarAbsenceLayout.LayoutL2, result.Identity.Layout);
            Assert.Equal("10", result.Identity.Month);
            Assert.Equal(string.Empty, result.Identity.SchoolCode);
            Assert.Equal(string.Empty, result.Identity.Nefstat);
            Assert.Equal(SampleSchoolYear, result.Identity.SchoolYear);
            Assert.Equal(SampleLevel, result.Identity.Level);
            Assert.Equal(SampleSection, result.Identity.Section);
            Assert.NotNull(result.SourceSha256);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task ProbeL3IdentityIsYearlyWithoutMonth()
    {
        using var workbook = BuildL3Workbook(
            [new L3Student("G123456789", "العلوي", "محمد", [new L3MonthData(9, 1, 2, 3, 4)])]);

        string path = SaveWorkbook(workbook, $"export_abs_classe_{SampleClassGuid}_mois_.xlsx");
        try
        {
            MassarAbsenceIdentityProbeResult result =
                await new MassarAbsenceIdentityProbe().ReadIdentityAsync(path);

            Assert.Equal(MassarAbsenceLayout.LayoutL3, result.Identity.Layout);
            Assert.Equal(string.Empty, result.Identity.Month);
            Assert.Equal(SampleClassGuid, result.Identity.ClassGuid);
            Assert.Equal(SampleSchoolYear, result.Identity.SchoolYear);
            Assert.Equal(SampleLevel, result.Identity.Level);
            Assert.Equal(SampleSection, result.Identity.Section);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task ProbeRefusesL4EstablishmentSummary()
    {
        using var workbook = BuildL4Workbook();

        string path = SaveWorkbook(workbook, $"export_abs_etab_{SampleClassGuid}_mois_.xlsx");
        try
        {
            ImportReadException ex = await Assert.ThrowsAsync<ImportReadException>(
                () => new MassarAbsenceIdentityProbe().ReadIdentityAsync(path));

            Assert.Equal(ImportErrorCodes.AbsenceSummaryNotImportable, ex.Code);
        }
        finally
        {
            DeleteFile(path);
        }
    }

    [Fact]
    public async Task ProbeUnknownTemplateThrowsImportTemplateException()
    {
        using var workbook = new XLWorkbook();
        workbook.AddWorksheet("UnknownSheet");

        string path = SaveWorkbook(workbook, "unknown.xlsx");
        try
        {
            await Assert.ThrowsAsync<ImportTemplateException>(
                () => new MassarAbsenceIdentityProbe().ReadIdentityAsync(path));
        }
        finally
        {
            DeleteFile(path);
        }
    }

    // --- Synthetic Workbook Builders ---

    private sealed record L1Student(
        string InternalId,
        string Code,
        string Surname,
        string FirstName,
        string? JustifiedDays,
        string? JustifiedHours,
        string? UnjustifiedDays,
        string? UnjustifiedHours);

    private static XLWorkbook BuildL1Workbook(IReadOnlyList<L1Student> students)
    {
        var workbook = new XLWorkbook();
        IXLWorksheet sheet = workbook.AddWorksheet(MassarAbsenceLayout.SheetName);
        sheet.RightToLeft = true;

        // Identity row 2
        sheet.Cell("C2").Value = SampleSchoolCode;
        sheet.Cell("E2").Value = SampleClassGuid;
        sheet.Cell("F2").Value = 10;
        sheet.Cell("G2").Value = 19;
        sheet.Cell("H2").Value = SampleNefstat;
        sheet.Cell("I2").Value = SampleSession;

        // Labels
        sheet.Cell("C5").Value = "مؤسسة  :";
        sheet.Cell("D5").Value = SampleSchoolName;
        sheet.Cell("F5").Value = "السنة الدراسية";
        sheet.Cell("G5").Value = SampleSchoolYear;
        sheet.Cell("C6").Value = "المستوى :";
        sheet.Cell("D6").Value = SampleLevel;
        sheet.Cell("F6").Value = "القسم :";
        sheet.Cell("G6").Value = SampleSection;
        sheet.Cell("C7").Value = "الشهر:";
        sheet.Cell("D7").Value = "أكتوبر";
        sheet.Cell("F7").Value = "الدورة :";
        sheet.Cell("G7").Value = "الدورة الأولى";

        // Headers rows 9-10
        sheet.Cell("B9").Value = "ر.ت";
        sheet.Cell("C9").Value = "رقم التلميذ";
        sheet.Cell("D9").Value = "النسب بالعربية";
        sheet.Cell("E9").Value = "الإسم بالعربية";
        sheet.Cell("F9").Value = "غياب مبرر";
        sheet.Cell("H9").Value = "غياب غير مبرر";

        sheet.Cell("F10").Value = "عدد الأيام";
        sheet.Cell("G10").Value = "عدد الساعات";
        sheet.Cell("H10").Value = "عدد الأيام";
        sheet.Cell("I10").Value = "عدد الساعات";

        // Students from row 11
        for (int i = 0; i < students.Count; i++)
        {
            int r = 11 + i;
            L1Student s = students[i];
            sheet.Cell(r, 1).Value = s.InternalId;
            sheet.Cell(r, 2).Value = i + 1;
            sheet.Cell(r, 3).Value = s.Code;
            sheet.Cell(r, 4).Value = s.Surname;
            sheet.Cell(r, 5).Value = s.FirstName;

            if (s.JustifiedDays != null)
            {
                sheet.Cell(r, 6).Value = s.JustifiedDays;
            }

            if (s.JustifiedHours != null)
            {
                sheet.Cell(r, 7).Value = s.JustifiedHours;
            }

            if (s.UnjustifiedDays != null)
            {
                sheet.Cell(r, 8).Value = s.UnjustifiedDays;
            }

            if (s.UnjustifiedHours != null)
            {
                sheet.Cell(r, 9).Value = s.UnjustifiedHours;
            }
        }

        return workbook;
    }

    private sealed record L2Student(
        string Code,
        string Surname,
        string FirstName,
        double UnjustifiedDays,
        double JustifiedDays,
        double UnjustifiedHours,
        double JustifiedHours);

    private static XLWorkbook BuildL2Workbook(
        int month,
        string monthName,
        IReadOnlyList<L2Student> students,
        bool addSwatches = false,
        bool addHiddenStyleSheet = false)
    {
        var workbook = new XLWorkbook();
        IXLWorksheet sheet = workbook.AddWorksheet(MassarAbsenceLayout.SheetName);
        sheet.RightToLeft = true;

        if (addHiddenStyleSheet)
        {
            IXLWorksheet styleSheet = workbook.AddWorksheet("Style");
            styleSheet.Visibility = XLWorksheetVisibility.Hidden;
        }

        // Labels
        sheet.Cell("N1").Value = "ملخص الغياب الشهري للمؤسسة";
        sheet.Cell("C5").Value = SampleSchoolName;
        sheet.Cell("H5").Value = SampleSchoolYear;
        sheet.Cell("C6").Value = SampleLevel;
        sheet.Cell("H6").Value = SampleSection;
        sheet.Cell("C7").Value = monthName;

        // Legend
        sheet.Cell("AA4").Value = "غير مبرر";
        sheet.Cell("AA5").Value = "مبرر";

        if (addSwatches)
        {
            sheet.Cell("AE4").Style.Fill.SetBackgroundColor(XLColor.Red);
            sheet.Cell("AE5").Style.Fill.SetBackgroundColor(XLColor.Yellow);
        }

        // Row 10: A..D + E..AI (1..31) + AJ..AM (المجموع)
        sheet.Cell("A10").Value = "ر.ت";
        sheet.Cell("B10").Value = "رقم التلميذ";
        sheet.Cell("C10").Value = "النسب بالعربية";
        sheet.Cell("D10").Value = "الإسم بالعربية";

        for (int day = 1; day <= 31; day++)
        {
            sheet.Cell(10, 4 + day).Value = day;
        }

        sheet.Cell("AJ10").Value = "المجموع";

        // Row 11: Totals subheaders
        sheet.Cell("AJ11").Value = "يوم";
        sheet.Cell("AK11").Value = "يوم";
        sheet.Cell("AL11").Value = "ساعة";
        sheet.Cell("AM11").Value = "ساعة";

        if (addSwatches)
        {
            sheet.Cell("AJ11").Style.Fill.SetBackgroundColor(XLColor.Red);
            sheet.Cell("AK11").Style.Fill.SetBackgroundColor(XLColor.Yellow);
            sheet.Cell("AL11").Style.Fill.SetBackgroundColor(XLColor.Red);
            sheet.Cell("AM11").Style.Fill.SetBackgroundColor(XLColor.Yellow);
        }

        // Students from row 12
        for (int i = 0; i < students.Count; i++)
        {
            int r = 12 + i;
            L2Student s = students[i];
            sheet.Cell(r, 1).Value = i + 1;
            sheet.Cell(r, 2).Value = s.Code;
            sheet.Cell(r, 3).Value = s.Surname;
            sheet.Cell(r, 4).Value = s.FirstName;

            sheet.Cell(r, 36).Value = s.UnjustifiedDays; // AJ
            sheet.Cell(r, 37).Value = s.JustifiedDays;   // AK
            sheet.Cell(r, 38).Value = s.UnjustifiedHours; // AL
            sheet.Cell(r, 39).Value = s.JustifiedHours;   // AM
        }

        return workbook;
    }

    private sealed record L3MonthData(
        int Month,
        double JustifiedDays,
        double JustifiedHours,
        double UnjustifiedDays,
        double UnjustifiedHours);

    private sealed record L3Student(
        string Code,
        string Surname,
        string FirstName,
        IReadOnlyList<L3MonthData> MonthValues,
        (double JustifiedDays, double JustifiedHours, double UnjustifiedDays, double UnjustifiedHours)? OverrideTotals = null);

    private static XLWorkbook BuildL3Workbook(IReadOnlyList<L3Student> students)
    {
        var workbook = new XLWorkbook();
        IXLWorksheet sheet = workbook.AddWorksheet(MassarAbsenceLayout.SheetName);
        sheet.RightToLeft = true;

        // Title and Labels
        sheet.Cell("G2").Value = "ملخص الغياب السنوي للمؤسسة";
        sheet.Cell("D6").Value = SampleSchoolName;
        sheet.Cell("G6").Value = SampleSchoolYear;
        sheet.Cell("D8").Value = SampleLevel;
        sheet.Cell("G8").Value = SampleSection;

        // Month names in row 12
        sheet.Cell("B12").Value = "ر.ت";
        sheet.Cell("D12").Value = "رقم التلميذ";
        sheet.Cell("E12").Value = "النسب بالعربية";
        sheet.Cell("F12").Value = "الإسم بالعربية";

        var monthCols = new (int Col, string Name)[]
        {
            (7, "شتنبر"),
            (11, "أكتوبر"),
            (15, "نونبر"),
            (19, "دجنبر"),
            (23, "يناير"),
            (27, "فبراير"),
            (31, "مارس"),
            (35, "أبريل"),
            (39, "ماي"),
            (43, "يونيو"),
        };

        foreach (var (col, name) in monthCols)
        {
            sheet.Cell(12, col).Value = name;

            // Row 13
            sheet.Cell(13, col).Value = "مبرر";
            sheet.Cell(13, col + 1).Value = "مبرر";
            sheet.Cell(13, col + 2).Value = "غير مبرر";
            sheet.Cell(13, col + 3).Value = "غير مبرر";

            // Row 14
            sheet.Cell(14, col).Value = "الأيام";
            sheet.Cell(14, col + 1).Value = "الساعات";
            sheet.Cell(14, col + 2).Value = "الأيام";
            sheet.Cell(14, col + 3).Value = "الساعات";
        }

        // Totals at AU (col 47)
        sheet.Cell(12, 47).Value = "المجموع";
        sheet.Cell(13, 47).Value = "مبرر";
        sheet.Cell(13, 48).Value = "مبرر";
        sheet.Cell(13, 49).Value = "غير مبرر";
        sheet.Cell(13, 50).Value = "غير مبرر";
        sheet.Cell(14, 47).Value = "الأيام";
        sheet.Cell(14, 48).Value = "الساعات";
        sheet.Cell(14, 49).Value = "الأيام";
        sheet.Cell(14, 50).Value = "الساعات";

        // Students from row 15
        for (int i = 0; i < students.Count; i++)
        {
            int r = 15 + i;
            L3Student s = students[i];
            sheet.Cell(r, 2).Value = i + 1;
            sheet.Cell(r, 4).Value = s.Code;
            sheet.Cell(r, 5).Value = s.Surname;
            sheet.Cell(r, 6).Value = s.FirstName;

            double sumJd = 0, sumJh = 0, sumUd = 0, sumUh = 0;

            for (int m = 0; m < s.MonthValues.Count && m < monthCols.Length; m++)
            {
                int col = monthCols[m].Col;
                L3MonthData mv = s.MonthValues[m];
                sheet.Cell(r, col).Value = mv.JustifiedDays;
                sheet.Cell(r, col + 1).Value = mv.JustifiedHours;
                sheet.Cell(r, col + 2).Value = mv.UnjustifiedDays;
                sheet.Cell(r, col + 3).Value = mv.UnjustifiedHours;

                sumJd += mv.JustifiedDays;
                sumJh += mv.JustifiedHours;
                sumUd += mv.UnjustifiedDays;
                sumUh += mv.UnjustifiedHours;
            }

            // Totals in AU..AX
            if (s.OverrideTotals.HasValue)
            {
                sheet.Cell(r, 47).Value = s.OverrideTotals.Value.JustifiedDays;
                sheet.Cell(r, 48).Value = s.OverrideTotals.Value.JustifiedHours;
                sheet.Cell(r, 49).Value = s.OverrideTotals.Value.UnjustifiedDays;
                sheet.Cell(r, 50).Value = s.OverrideTotals.Value.UnjustifiedHours;
            }
            else
            {
                sheet.Cell(r, 47).Value = sumJd;
                sheet.Cell(r, 48).Value = sumJh;
                sheet.Cell(r, 49).Value = sumUd;
                sheet.Cell(r, 50).Value = sumUh;
            }
        }

        return workbook;
    }

    private static XLWorkbook BuildL4Workbook()
    {
        var workbook = new XLWorkbook();
        IXLWorksheet sheet = workbook.AddWorksheet(MassarAbsenceLayout.SheetName);
        sheet.RightToLeft = true;

        sheet.Cell("G2").Value = "ملخص الغياب السنوي للمؤسسة";
        sheet.Cell("D6").Value = SampleSchoolName;
        sheet.Cell("G6").Value = SampleSchoolYear;

        // Row 12 has month names
        sheet.Cell("B12").Value = "المستوى";
        sheet.Cell("E12").Value = "القسم";

        var monthCols = new (int Col, string Name)[]
        {
            (7, "شتنبر"),
            (11, "أكتوبر"),
            (15, "نونبر"),
        };

        foreach (var (col, name) in monthCols)
        {
            sheet.Cell(12, col).Value = name;
            sheet.Cell(13, col).Value = "مبرر";
            sheet.Cell(13, col + 1).Value = "مبرر";
            sheet.Cell(13, col + 2).Value = "غير مبرر";
            sheet.Cell(13, col + 3).Value = "غير مبرر";
            sheet.Cell(14, col).Value = "الأيام";
            sheet.Cell(14, col + 1).Value = "الساعات";
            sheet.Cell(14, col + 2).Value = "الأيام";
            sheet.Cell(14, col + 3).Value = "الساعات";
        }

        // Row 15 contains a class row instead of student code in D
        sheet.Cell(15, 2).Value = "الأولى إعدادي"; // B
        sheet.Cell(15, 5).Value = "1APIC-1";       // E
        // Col D is empty

        return workbook;
    }

    private static string SaveWorkbook(XLWorkbook workbook, string fileName)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}_{fileName}");
        workbook.SaveAs(path);
        return path;
    }

    private static void DeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }
}
