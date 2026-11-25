using System.Text;
using Pencil2.App.Common.Documents;
using Pencil2.App.Orientation.Documents;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Orientation;

public sealed class OrientationDocumentExportTests
{
    private const string Year = "2026/2027";
    private const string CurrentSchool = "إعدادية ابن خلدون";

    [Fact]
    public void EmptySnapshotIsRejectedByPdfDocument()
    {
        var summary = new OrientationKpiSummary(0, 0, 0, 0, 0, 0, [], []);
        OrientationDocumentSnapshot empty = OrientationDocumentSnapshot.Capture(
            Year,
            CycleCodes.Collegial,
            "الثانوي الإعدادي",
            CurrentSchool,
            OrientationExportGroupMode.FilteredList,
            "الكل",
            [],
            summary,
            new Dictionary<string, string>(),
            DateTimeOffset.UnixEpoch,
            showSeal: false);

        Assert.Throws<ArgumentException>(() => new OrientationPdfDocument(empty));
    }

    [Theory]
    [InlineData(OrientationExportGroupMode.FilteredList)]
    [InlineData(OrientationExportGroupMode.ByClass)]
    [InlineData(OrientationExportGroupMode.ByStream)]
    [InlineData(OrientationExportGroupMode.ByReceivingInstitution)]
    public void GroupedModesAndSealToggleProduceValidPdf(OrientationExportGroupMode mode)
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            var cases = new List<OrientationCaseDto>
            {
                new(
                    1, "D001", "تلميذ أول", "M", "3APIC-1", "3APIC", CurrentSchool,
                    10, Year, CycleCodes.Collegial, "3APIC",
                    [new OrientationChoiceEntry(1, "TCS", "ثانوية الفارابي")],
                    "TCS", "ثانوية الفارابي", null, null, null, null,
                    "TCLSH", "ثانوية الفارابي", OrientationDecisionStatus.Approved,
                    "تعديل المسلك حسب المعدل", DiffersFromChoices: true, IsTransferred: true,
                    12.5, 5, null, 1, "المدير",
                    new DateTime(2027, 6, 15, 8, 0, 0, DateTimeKind.Utc),
                    new DateTime(2027, 6, 15, 8, 0, 0, DateTimeKind.Utc)),
            };

            var streamLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["TCS"] = "الجذع المشترك العلمي",
                ["TCLSH"] = "الجذع المشترك للآداب والعلوم الإنسانية",
            };

            var summary = OrientationService.ComputeSummary(cases, CurrentSchool, streamLabels);
            var branding = DocumentBrandingSnapshot.Empty with
            {
                SchoolName = CurrentSchool,
                SealBytes = [1, 2, 3],
                DocumentSchoolYear = Year,
                ShowSeal = true,
            };

            OrientationDocumentSnapshot snapshot = OrientationDocumentSnapshot.Capture(
                Year,
                CycleCodes.Collegial,
                "الثانوي الإعدادي",
                CurrentSchool,
                mode,
                "نطاق الاختبار",
                cases,
                summary,
                streamLabels,
                DateTimeOffset.UnixEpoch,
                showSeal: true,
                branding: branding);

            var doc = new OrientationPdfDocument(snapshot);
            Assert.True(doc.CanToggleSeal);
            ISealToggleablePdfDocument withoutSeal = doc.WithSeal(false);
            Assert.False(withoutSeal.Metadata.ShowSeal);

            byte[] pdf = doc.GeneratePdf();
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
            Assert.True(pdf.Length > 1000);

            System.Windows.Documents.FlowDocument flow = FlowDocumentOrientationPrintService.BuildDocument(snapshot);
            System.Windows.Documents.DocumentPaginator paginator = ((System.Windows.Documents.IDocumentPaginatorSource)flow).DocumentPaginator;
            paginator.ComputePageCount();
            Assert.True(paginator.PageCount >= 1);
        });
    }
}
