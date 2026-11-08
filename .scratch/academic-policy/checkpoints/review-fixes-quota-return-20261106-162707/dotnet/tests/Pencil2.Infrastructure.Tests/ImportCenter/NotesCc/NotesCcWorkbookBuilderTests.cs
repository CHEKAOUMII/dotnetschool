using ClosedXML.Excel;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter.NotesCc;

public sealed class NotesCcWorkbookBuilderTests
{
    [Fact]
    public void GeneratedWorkbookPreservesTheHiddenLayout()
    {
        var builder = new NotesCcWorkbookBuilder
        {
            Markers = ["#1#", "#2#", "#3#", "#5#", "#4#", "#100#"],
        };

        builder.AddStudent().WithMark("#1#", 12.5);
        builder.AddStudent().WithAbsence("#1#");

        string path = builder.SaveToTemp("notescc-builder");
        try
        {
            using var workbook = new XLWorkbook(path);
            var sheet = workbook.Worksheet("NotesCC");
            var data = workbook.Worksheet("Data");

            Assert.Equal(XLWorksheetVisibility.Hidden, data.Visibility);
            Assert.Equal(" ", data.Cell("A1").GetString());
            Assert.Equal("مبرر", data.Cell("A2").GetString());

            foreach (int row in new[] { 1, 2, 5, 8, 15 })
            {
                Assert.True(sheet.Row(row).IsHidden, $"row {row} must be hidden");
            }

            foreach (int column in new[] { 2, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26 })
            {
                Assert.True(sheet.Column(column).IsHidden, $"column {column} must be hidden");
            }

            Assert.Equal(0, sheet.Column(28).Width);
            Assert.Equal(0, sheet.Column(30).Width);
            Assert.Equal(0, sheet.Column(32).Width);

            int tagCount = sheet.Range(2, 1, 2, NotesCcWorkbookBuilder.LastLayoutColumn)
                .Cells()
                .Count(cell => cell.GetString() == "sgs");
            Assert.True(tagCount >= 10, "the row-2 fingerprint needs at least ten sgs tags");
            Assert.Equal(10, sheet.Cell("G2").GetValue<int>());

            string[] markers = ["#1#", "#2#", "#3#", "#5#", "#4#", "#100#"];
            for (int index = 0; index < markers.Length; index++)
            {
                int column = NotesCcWorkbookBuilder.FirstMarkColumn + (index * 2);
                Assert.Equal(markers[index], sheet.Cell(15, column).GetString());
                Assert.True(sheet.Range(15, column, 15, column + 1).IsMerged());
            }

            Assert.Equal(builder.SchoolCode, sheet.Cell("C5").GetString());
            Assert.Equal(builder.ClassId, sheet.Cell("E5").GetString());
            Assert.Equal(builder.TeachingType, sheet.Cell("G5").GetString());
            Assert.Equal(builder.SessionId, sheet.Cell("I5").GetString());
            Assert.Equal(builder.SubjectCode, sheet.Cell("K5").GetString());
            Assert.Equal(builder.YearId, sheet.Cell("M5").GetString());
            Assert.Equal(builder.LevelCode, sheet.Cell("O5").GetString());

            Assert.Equal(builder.SchoolName, sheet.Cell("O7").GetString());
            Assert.Equal(builder.LevelLabel, sheet.Cell("D9").GetString());
            Assert.Equal(builder.ClassLabel, sheet.Cell("I9").GetString());
            Assert.Equal(builder.TeacherName, sheet.Cell("O9").GetString());
            Assert.Equal(builder.SessionLabel, sheet.Cell("D11").GetString());
            Assert.Equal(builder.SubjectLabel, sheet.Cell("O11").GetString());
            Assert.Equal(builder.YearLabel, sheet.Cell("D13").GetString());

            Assert.Equal("ID", sheet.Cell("B16").GetString());
            Assert.Equal("رقم التلميذ", sheet.Cell("C16").GetString());
            Assert.Equal("إسم التلميذ", sheet.Cell("D16").GetString());
            Assert.Equal("تاريخ الإزدياد", sheet.Cell("F16").GetString());
            Assert.Equal("النقطة", sheet.Cell("G17").GetString());
            Assert.Equal("التغيب", sheet.Cell("H17").GetString());

            Assert.Equal("Z000000001", sheet.Cell("C18").GetString());
            Assert.Equal("تلميذ 1", sheet.Cell("D18").GetString());
            Assert.Equal("10000001", sheet.Cell("B18").GetString());
            Assert.Equal("2008-01-01", sheet.Cell("F18").GetString());
            Assert.Equal(12.5, sheet.Cell("G18").GetValue<double>());
            Assert.Equal(" ", sheet.Cell("H18").GetString());

            Assert.Equal("Z000000002", sheet.Cell("C19").GetString());
            Assert.Equal("مبرر", sheet.Cell("H19").GetString());

            Assert.Equal(10, sheet.DataValidations.Count());

            Assert.Equal(204, sheet.LastRowUsed(XLCellsUsedOptions.All)!.RowNumber());
            Assert.True(
                ((IXLProtectable<IXLSheetProtection, XLSheetProtectionElements>)sheet)
                .Protection.IsProtected);
            Assert.True(
                ((IXLProtectable<IXLWorkbookProtection, XLWorkbookProtectionElements>)workbook)
                .Protection.IsProtected);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
