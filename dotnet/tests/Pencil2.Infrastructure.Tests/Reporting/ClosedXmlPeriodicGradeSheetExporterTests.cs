using ClosedXML.Excel;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Reporting;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Reporting;

public sealed class ClosedXmlPeriodicGradeSheetExporterTests
{
    [Fact]
    public async Task ExportAsyncWritesRtlWorksheetWithTextMassarCodesAndBlankGradeCells()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-periodic-xlsx-" + Guid.NewGuid().ToString("N"));
        string filePath = Path.Combine(dir, "sheet.xlsx");
        try
        {
            var exporter = new ClosedXmlPeriodicGradeSheetExporter();
            PeriodicGradeSheetDocumentData sheet = BuildSampleSheet();

            await exporter.ExportAsync(sheet, filePath, "ثانوية الفارابي");

            Assert.True(File.Exists(filePath));
            Assert.Empty(Directory.GetFiles(dir, ".periodic-sheet-stage-*"));

            using var workbook = new XLWorkbook(filePath);
            IXLWorksheet ws = workbook.Worksheet("ورقة التنقيط");
            Assert.True(ws.RightToLeft);

            string banner = ws.Cell(1, 1).GetString();
            Assert.Contains("ورقة عمل", banner, StringComparison.Ordinal);
            Assert.Contains("NotesCC", banner, StringComparison.Ordinal);

            Assert.Equal("رمز مسار", ws.Cell(7, 2).GetString());
            Assert.Equal("الفرض 1", ws.Cell(7, 4).GetString());
            Assert.Equal("الفرض 2", ws.Cell(7, 5).GetString());
            Assert.Equal("الأنشطة المندمجة", ws.Cell(7, 6).GetString());
            Assert.Equal("ملاحظات", ws.Cell(7, 7).GetString());

            // Massar codes with leading zeros or scientific notation lookalikes must stay text.
            IXLCell firstCode = ws.Cell(8, 2);
            Assert.Equal(XLDataType.Text, firstCode.DataType);
            Assert.Equal("@", firstCode.Style.NumberFormat.Format);
            Assert.Equal("0012345678", firstCode.GetString());

            IXLCell secondCode = ws.Cell(9, 2);
            Assert.Equal(XLDataType.Text, secondCode.DataType);
            Assert.Equal("12345E01", secondCode.GetString());

            Assert.True(ws.Cell(8, 4).IsEmpty());
            Assert.True(ws.Cell(8, 5).IsEmpty());
            Assert.True(ws.Cell(8, 6).IsEmpty());
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExportAsyncRejectsEmptyClass()
    {
        var exporter = new ClosedXmlPeriodicGradeSheetExporter();
        PeriodicGradeSheetDocumentData emptySheet = BuildSampleSheet() with { Students = [] };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            exporter.ExportAsync(emptySheet, Path.Combine(Path.GetTempPath(), "unused.xlsx")));
    }

    private static PeriodicGradeSheetDocumentData BuildSampleSheet() => new()
    {
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
        CycleLabel = "الثانوي الإعدادي",
        Section = "3APIC-1",
        LevelCode = "3APIC",
        LevelLabel = "الثالثة إعدادي",
        SemesterCode = "1",
        SemesterLabel = "الدورة الأولى",
        SubjectCode = "MATH",
        SubjectLabel = "الرياضيات",
        TeacherId = 7,
        TeacherName = "ذ. رشيد المنصوري",
        ExamCount = 2,
        IncludeIntegratedActivities = true,
        IncludeGuardianSignature = false,
        IsGeneralSheet = false,
        ExamCountSuggestion = new PeriodicExamCountSuggestion(true, 2, "official", null, null),
        Columns =
        [
            new PeriodicGradeSheetColumn("EXAM_1", "الفرض 1", false),
            new PeriodicGradeSheetColumn("EXAM_2", "الفرض 2", false),
            new PeriodicGradeSheetColumn("ACTIVITIES", "الأنشطة المندمجة", true),
        ],
        Students =
        [
            new PeriodicGradeSheetStudentRow(1, "0012345678", "أحمد العمراني", "العمراني", "3APIC-1"),
            new PeriodicGradeSheetStudentRow(2, "12345E01", "سلمى التازي", "التازي", "3APIC-1"),
        ],
        GeneratedAt = new DateTimeOffset(2026, 11, 10, 10, 0, 0, TimeSpan.Zero),
    };
}
