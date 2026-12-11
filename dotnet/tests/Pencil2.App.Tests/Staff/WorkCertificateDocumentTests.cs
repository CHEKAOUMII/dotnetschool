using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Documents;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using Pencil2.App.Common.Documents;
using Pencil2.App.Staff;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Domain.Staff;
using Pencil2.Infrastructure.Reporting;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Staff;

public sealed class WorkCertificateDocumentTests
{
    [Theory]
    [InlineData(WorkCertificateLanguage.Arabic, "2", "يشهد مدير المؤسسة أن السيدة", "تعمل بمؤسسة")]
    [InlineData(WorkCertificateLanguage.Arabic, "1", "يشهد مدير المؤسسة أن السيد:", "يعمل بمؤسسة")]
    [InlineData(WorkCertificateLanguage.Arabic, null, "يشهد مدير المؤسسة بصحة البيانات", "مؤسسة العمل")]
    [InlineData(WorkCertificateLanguage.French, "2", "atteste que Madame", "Exerce ses fonctions")]
    [InlineData(WorkCertificateLanguage.French, null, "La direction de l’établissement atteste", "Établissement d’affectation")]
    public void CertificateRendersOnOnePageAndPrintsTheStoredIssueDetails(
        WorkCertificateLanguage language, string? gender, string introduction, string workplace)
    {
        WpfTestApp.Run(() =>
        {
            var entry = new WorkCertificate
            {
                SchoolYear = "2026/2027",
                Number = 3,
                TeacherId = 1,
                IssueDate = new DateOnly(2026, 11, 29),
                Language = language,
                Gender = gender,
                EmployeeName = "سلمى أمين",
                Cin = "AB123456",
                Ppr = "1234567",
                Cadre = "أستاذة التعليم الثانوي الإعدادي",
                Function = "التدريس",
                HireDate = "2008-09-05",
            };
            var branding = DocumentBrandingSnapshot.Empty with
            {
                SchoolName = "الثانوية التأهيلية النموذجية",
                Directorate = "إقليم الصويرة",
                City = "الصويرة",
            };
            StaffDocumentContent content = StaffDocumentContent.Certificate(entry);
            var metadata = new PdfDocumentMetadata
            {
                Kind = content.Kind,
                Title = content.Title,
                Context = content.Context,
                SchoolYear = content.SchoolYear,
                CapturedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
                SuggestedFileName = "work-certificate.pdf",
                Branding = branding,
            };
            PdfFontRegistry.EnsureRegistered();
            byte[] pdf = content.CreatePdfDocument(metadata).GeneratePdf();
            Assert.Equal(1, Regex.Count(Encoding.Latin1.GetString(pdf), @"/Type\s*/Page\b"));

            FlowDocument print = StaffDocumentOutput.BuildPrintDocument(content, branding);
            print.PageWidth = 740;
            print.PageHeight = 1060;
            DocumentPaginator paginator = ((IDocumentPaginatorSource)print).DocumentPaginator;
            paginator.ComputePageCount();
            Assert.Equal(1, paginator.PageCount);

            string text = new TextRange(print.ContentStart, print.ContentEnd).Text;
            Assert.Contains(introduction, text, StringComparison.Ordinal);
            Assert.Contains(workplace, text, StringComparison.Ordinal);
            Assert.Contains(branding.Directorate, text, StringComparison.Ordinal);
            Assert.Contains("26x27/3", text, StringComparison.Ordinal);
            Assert.Contains("AB123456", text, StringComparison.Ordinal);
            Assert.Contains("05-09-2008", text, StringComparison.Ordinal);
            Assert.Contains("2026-11-29", text, StringComparison.Ordinal);
            Assert.DoesNotContain("2026-12-01", text, StringComparison.Ordinal);
            if (language == WorkCertificateLanguage.Arabic && gender is null)
            {
                Assert.Contains("المعني(ة) بالأمر", text, StringComparison.Ordinal);
            }
        });
    }

    [Theory]
    [InlineData(WorkCertificateLanguage.Arabic, null, "يشهد مدير المؤسسة بصحة البيانات", "مؤسسة العمل", "المعني(ة) بالأمر", "حُرر بـالصويرة في:", "عن مدير الأكاديمية وبتفويض منه")]
    [InlineData(WorkCertificateLanguage.French, null, "La direction de l’établissement atteste", "Établissement d’affectation", "la personne intéressée", "Fait à الصويرة, le", "Pour le directeur de l’académie et par délégation")]
    public void OfficeExportsMatchCanonicalWorkCertificateDocument(
        WorkCertificateLanguage language,
        string? gender,
        string introduction,
        string workplace,
        string purposeSnippet,
        string issuePlace,
        string delegation)
    {
        var entry = new WorkCertificate
        {
            SchoolYear = "2026/2027",
            Number = 5,
            TeacherId = 1,
            IssueDate = new DateOnly(2026, 11, 29),
            Language = language,
            Gender = gender,
            EmployeeName = "سلمى أمين",
            Cin = "AB123456",
            Ppr = "1234567",
            Cadre = "أستاذة التعليم الثانوي الإعدادي",
            Function = "التدريس",
            HireDate = "2008-09-05",
        };
        var branding = DocumentBrandingSnapshot.Empty with
        {
            SchoolName = "الثانوية التأهيلية النموذجية",
            Directorate = "إقليم الصويرة",
            City = "الصويرة",
        };
        StaffDocumentContent content = StaffDocumentContent.Certificate(entry);
        string dir = Path.Combine(Path.GetTempPath(), $"pencil2-cert-office-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string wordPath = Path.Combine(dir, "cert.docx");
            string excelPath = Path.Combine(dir, "cert.xlsx");
            var exporter = new OpenXmlStaffOfficeExporter();
            exporter.Write(wordPath, content.ToOfficeDocument(branding), StaffOfficeFormat.Word, CancellationToken.None);
            exporter.Write(excelPath, content.ToOfficeDocument(branding), StaffOfficeFormat.Excel, CancellationToken.None);

            string wordText;
            using (WordprocessingDocument doc = WordprocessingDocument.Open(wordPath, isEditable: false))
            {
                wordText = doc.MainDocumentPart!.Document.Body!.InnerText;
            }

            string excelText;
            using (var wb = new XLWorkbook(excelPath))
            {
                excelText = string.Join('\n', wb.Worksheets.Single().RangeUsed()!.CellsUsed().Select(c => c.GetString()));
            }

            foreach (string rendered in new[] { wordText, excelText })
            {
                Assert.Contains(introduction, rendered, StringComparison.Ordinal);
                Assert.Contains(workplace, rendered, StringComparison.Ordinal);
                Assert.Contains(purposeSnippet, rendered, StringComparison.Ordinal);
                Assert.Contains(branding.Directorate, rendered, StringComparison.Ordinal);
                Assert.Contains(issuePlace, rendered, StringComparison.Ordinal);
                Assert.Contains(delegation, rendered, StringComparison.Ordinal);
                Assert.Contains("05-09-2008", rendered, StringComparison.Ordinal);
                Assert.Contains("2026-11-29", rendered, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
