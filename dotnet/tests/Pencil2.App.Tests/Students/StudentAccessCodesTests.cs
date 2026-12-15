using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Pencil2.App.Navigation;
using Pencil2.App.Students;
using Pencil2.App.Students.Documents;
using Pencil2.App.Students.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.Students;

public sealed class StudentAccessCodesTests
{
    private const string SamplePassword = " 001Ab ";
    private static readonly string[][] WorkbookRows =
    [
        ["رقم التلميذ", "الإسم و النسب", "تاريخ الإزدياد", "الجنس", "الرمز السري"],
        ["T000000001", "تلميذ تجريبي", "01/01/2013", "ذكر", SamplePassword],
        ["T000000002", "تلميذة تجريبية", "25/12/2013", "أنثى", ""],
    ];

    [Fact]
    public async Task MassarLayoutPreservesMissingAndExactPasswordsAndNumberFilter()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        string refreshedPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.AddWorksheet("Sheet1");
                sheet.Cell("E4").Value = "السنة الدراسية";
                sheet.Cell("F4").Value = "2026/2027";
                sheet.Cell("B6").Value = "المستوى :";
                sheet.Cell("D6").Value = "الأولى إعدادي مسار دولي";
                sheet.Cell("E6").Value = "القسم :";
                sheet.Cell("F6").Value = "1APIC-1";
                sheet.Cell("B10").InsertData(WorkbookRows);
                workbook.AddWorksheet("Sheet2");
                workbook.SaveAs(path);
            }

            var reader = new MassarStudentAccessWorkbook();
            var students = await reader.ReadAsync(path);
            Assert.Collection(students, first =>
            {
                Assert.Equal("2026/2027", first.Scope.SchoolYear);
                Assert.Equal("الأولى إعدادي مسار دولي", first.Scope.Level);
                Assert.Equal("1APIC-1", first.Scope.Section);
                Assert.Equal("T000000001@taalim.ma", first.Username);
                Assert.Equal(SamplePassword, first.Password);
            }, second => Assert.Empty(second.Password));

            using var viewModel = new StudentAccessCodesViewModel(reader, null!, null!, new RecordingErrorSink());
            await viewModel.LoadAsync(path, CancellationToken.None);
            Assert.Equal(StudentAccessReport.MaskedPassword, viewModel.Rows[0].Password);
            Assert.Equal(StudentAccessReport.MissingPassword, viewModel.Rows[1].Password);
            viewModel.SelectedCodeFilter = viewModel.CodeFilters[2];
            Assert.Equal(2, Assert.Single(viewModel.Rows).Number);
            viewModel.SelectedCodeFilter = viewModel.CodeFilters[1];
            viewModel.StudentNumber = "1";
            viewModel.ShowPasswords = true;
            Assert.Equal(SamplePassword, Assert.Single(viewModel.Rows).Password);

            WpfTestApp.Run(() =>
            {
                var view = new StudentAccessCodesView { DataContext = viewModel };
                view.Measure(new Size(1050, 700));
                view.Arrange(new Rect(0, 0, 1050, 700));
                Assert.True(view.IsMeasureValid);
                view.DataContext = null;
            });

            using (var refreshed = new XLWorkbook(path))
            {
                refreshed.Worksheet(1).Cell("F11").Clear();
                refreshed.SaveAs(refreshedPath);
            }
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-2));
            await viewModel.LoadAsync([refreshedPath, path], CancellationToken.None);
            Assert.Equal(2, viewModel.Rows.Count);
            Assert.All(viewModel.Rows, row => Assert.Equal(StudentAccessReport.MissingPassword, row.Password));
            Assert.False(viewModel.ShowPasswords);
            Assert.True(new PageRegistry().CanAccess("directeur", "students-access-codes"));
            Assert.False(new PageRegistry().CanAccess("viewer", "students-access-codes"));
            Assert.Equal(typeof(StudentAccessCodesView), PageRegistrations.Find("students-access-codes")?.ViewType);
        }
        finally
        {
            File.Delete(path);
            File.Delete(refreshedPath);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExportsRespectPasswordOptionForBothLayouts(bool cards)
    {
        var scope = new Application.Students.StudentAccessScope("2026/2027", "الأولى إعدادي", "1APIC-1");
        var pupil = new Application.Students.StudentAccessEntry(scope, "T000000001", "تلميذ تجريبي", "", "ذكر",
            "T000000001@taalim.ma", SamplePassword);
        Dictionary<string, byte[]>? photos = cards ? new() { [pupil.Code] = CreateTestPhoto() } : null;
        var hidden = new StudentAccessReport([new NumberedEntry(1, pupil)], cards, false, false, true, photos);
        var visible = new StudentAccessReport([new NumberedEntry(1, pupil)], cards, true, false, true, photos);

        foreach (StudentAccessExportFormat format in Enum.GetValues<StudentAccessExportFormat>())
        {
            string hiddenText = ReadExport(hidden, format);
            string visibleText = ReadExport(visible, format);
            Assert.Contains(StudentAccessReport.MaskedPassword, hiddenText, StringComparison.Ordinal);
            Assert.DoesNotContain(SamplePassword, hiddenText, StringComparison.Ordinal);
            Assert.Contains(SamplePassword, visibleText, StringComparison.Ordinal);
            Assert.Equal(cards, visibleText.Contains(StudentAccessReport.Portal, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task RowRevealLayoutToggleExportLabelAndClearFiltersWork()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.AddWorksheet("Sheet1");
                sheet.Cell("E4").Value = "السنة الدراسية";
                sheet.Cell("F4").Value = "2026/2027";
                sheet.Cell("B6").Value = "المستوى :";
                sheet.Cell("D6").Value = "الأولى إعدادي مسار دولي";
                sheet.Cell("E6").Value = "القسم :";
                sheet.Cell("F6").Value = "1APIC-1";
                sheet.Cell("B10").InsertData(new string[][]
                {
                    ["رقم التلميذ", "الإسم و النسب", "تاريخ الإزدياد", "الجنس", "الرمز السري"],
                    ["G155049846", "الرفاعي يونس", "03-06-2009", "ذكر", "Ab1234"],
                    ["G172115068", "العوني ريان", "22-07-2011", "ذكر", "Xy9876"],
                    ["G179142202", "لقطايبي رياض", "30-06-2014", "ذكر", ""],
                    ["G183122721", "العبروقي حليمة", "26-03-2015", "أنثى", ""],
                    ["G192081497", "ازعيبط ايمان", "06-03-2014", "أنثى", "Mn4567"],
                });
                workbook.SaveAs(path);
            }

            var reader = new MassarStudentAccessWorkbook();
            using var viewModel = new StudentAccessCodesViewModel(reader, null!, null!, new RecordingErrorSink());
            await viewModel.LoadAsync(path, CancellationToken.None);

            Assert.Equal(5, viewModel.DisplayedCount);
            Assert.Equal(5, viewModel.TotalCount);
            Assert.Equal(2, viewModel.MissingCount);
            Assert.True(viewModel.HasMissingCodes);
            Assert.True(viewModel.IsListLayout);
            Assert.False(viewModel.CardLayout);
            Assert.Equal("تصدير Excel", viewModel.ExportButtonLabel);

            viewModel.ExportFormat = StudentAccessExportFormat.Word;
            Assert.Equal("تصدير Word", viewModel.ExportButtonLabel);
            viewModel.ExportFormat = StudentAccessExportFormat.Text;
            Assert.Equal("تصدير نص", viewModel.ExportButtonLabel);
            viewModel.ExportFormat = StudentAccessExportFormat.Excel;

            viewModel.CardLayout = true;
            Assert.False(viewModel.IsListLayout);
            viewModel.IsListLayout = true;
            Assert.False(viewModel.CardLayout);

            // Toggle password reveal for a single row without exposing siblings.
            Assert.True(viewModel.ToggleRowPasswordCommand.CanExecute(viewModel.Rows[0]));
            Assert.False(viewModel.ToggleRowPasswordCommand.CanExecute(viewModel.Rows[2]));
            viewModel.ToggleRowPasswordCommand.Execute(viewModel.Rows[0]);
            Assert.Equal("Ab1234", viewModel.Rows[0].Password);
            Assert.Equal(StudentAccessReport.MaskedPassword, viewModel.Rows[1].Password);
            viewModel.ToggleRowPasswordCommand.Execute(viewModel.Rows[0]);
            Assert.Equal(StudentAccessReport.MaskedPassword, viewModel.Rows[0].Password);

            // Filter to empty then clear filters while preserving the workbook.
            viewModel.Search = "غيرموجود";
            Assert.True(viewModel.IsEmpty);
            Assert.Equal(0, viewModel.DisplayedCount);
            viewModel.ClearFiltersCommand.Execute(null);
            Assert.False(viewModel.IsEmpty);
            Assert.Equal(5, viewModel.DisplayedCount);

            // Visual layout check in both Dark and Light themes (plus compact width).
            string themePath = Path.Combine(Path.GetTempPath(), $"pencil2-access-theme-{Guid.NewGuid():N}.json");
            try
            {
                WpfTestApp.Run(() =>
                {
                    var themes = new ThemeManager(themePath);
                    try
                    {
                        foreach ((AppTheme theme, int width) in new[]
                        {
                            (AppTheme.Dark, 1380),
                            (AppTheme.Light, 1380),
                            (AppTheme.Dark, 720),
                        })
                        {
                            themes.SetTheme(theme);
                            var view = new StudentAccessCodesView { DataContext = viewModel };
                            view.Measure(new Size(width, 760));
                            view.Arrange(new Rect(0, 0, width, 760));
                            view.UpdateLayout();
                            Assert.True(view.IsMeasureValid);
                            view.DataContext = null;
                        }
                    }
                    finally
                    {
                        themes.SetTheme(AppTheme.Light);
                    }
                });
            }
            finally
            {
                File.Delete(themePath);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Finding 4 (T28): the non-production tenant mark must appear in the actual
    // generated Word, Excel and text files, next to the school name.
    [Theory]
    [InlineData("تدريب")]
    [InlineData("تجربة")]
    [InlineData("عرض توضيحي")]
    public void ExportsIncludeNonProductionTenantMarkInEveryFormat(string mark)
    {
        var scope = new Application.Students.StudentAccessScope("2026/2027", "الأولى إعدادي", "1APIC-1");
        var pupil = new Application.Students.StudentAccessEntry(scope, "T000000001", "تلميذ تجريبي", "", "ذكر",
            "T000000001@taalim.ma", SamplePassword);
        var report = new StudentAccessReport([new NumberedEntry(1, pupil)], cards: false, includePasswords: false, printDate: false, pageNumbers: false);
        DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(
                SchoolIdentity.Defaults with { SchoolName = "مدرسة تجريبية" })
            .WithTenantPin(Guid.Parse("11111111-1111-1111-1111-111111111111"), "DEMO-A", 1, mark);

        foreach (StudentAccessExportFormat format in Enum.GetValues<StudentAccessExportFormat>())
        {
            string text = ReadExport(report, format, branding);
            Assert.Contains("مدرسة تجريبية", text, StringComparison.Ordinal);
            Assert.Contains(mark, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ProductionExportHasNoTenantMarkInAnyFormat()
    {
        var scope = new Application.Students.StudentAccessScope("2026/2027", "الأولى إعدادي", "1APIC-1");
        var pupil = new Application.Students.StudentAccessEntry(scope, "T000000001", "تلميذ تجريبي", "", "ذكر",
            "T000000001@taalim.ma", SamplePassword);
        var report = new StudentAccessReport([new NumberedEntry(1, pupil)], cards: false, includePasswords: false, printDate: false, pageNumbers: false);
        DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(
            SchoolIdentity.Defaults with { SchoolName = "مدرسة تجريبية" });
        Assert.Empty(branding.TenantMark);

        foreach (StudentAccessExportFormat format in Enum.GetValues<StudentAccessExportFormat>())
        {
            string text = ReadExport(report, format, branding);
            Assert.Contains("مدرسة تجريبية", text, StringComparison.Ordinal);
            Assert.DoesNotContain("تدريب", text, StringComparison.Ordinal);
            Assert.DoesNotContain("تجربة", text, StringComparison.Ordinal);
            Assert.DoesNotContain("عرض توضيحي", text, StringComparison.Ordinal);
        }
    }

    private static string ReadExport(StudentAccessReport report, StudentAccessExportFormat format, DocumentBrandingSnapshot? branding = null)
    {
        using var stream = new MemoryStream(StudentAccessOutput.BuildExport(report, format, branding));
        if (format == StudentAccessExportFormat.Word)
        {
            using var document = WordprocessingDocument.Open(stream, false);
            Assert.Empty(new OpenXmlValidator().Validate(document).Select(error => error.Description));
            Assert.Equal(report.Cards, document.MainDocumentPart!.ImageParts.Any());
            return document.MainDocumentPart!.Document.InnerText;
        }
        if (format == StudentAccessExportFormat.Excel)
        {
            using var workbook = new XLWorkbook(stream);
            Assert.Equal(report.Cards, workbook.Worksheet(1).Pictures.Count > 0);
            return string.Join("\n", workbook.Worksheet(1).CellsUsed().Select(cell => cell.GetString()));
        }
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static byte[] CreateTestPhoto()
    {
        var pixels = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr24, null, new byte[12], 6);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
