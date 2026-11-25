using System.Collections.Immutable;
using System.Text;
using Pencil2.App.Common.Documents;
using Pencil2.App.Councils.Documents;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Councils;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Councils;

public sealed class ClassCouncilPdfDocumentTests
{
    [Fact]
    public void CollectiveAndIndividualDocumentsRenderValidPdf()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            var metadata = new PdfDocumentMetadata
            {
                Kind = "class-council-collective",
                Title = "محضر قرارات مجلس القسم — الدورة الثانية",
                SchoolYear = "2026/2027",
                Context = "القسم: 2BACSPF-1",
                Cycle = "التعليم الثانوي التأهيلي",
                CapturedAt = DateTimeOffset.UtcNow,
                SuggestedFileName = "council.pdf",
                RowCount = 1,
            };

            var row = new ClassCouncilPdfRow(
                "S1", "أحمد بن علي", "2BACSPF-1",
                "14.50", "15.50", "15.00",
                "1 / 25", "3 / 120", "حسن جدا",
                "ينتقل", "معتمد (v1)", "—");

            var collective = new ClassCouncilCollectivePdfDocument(
                metadata,
                "2",
                ImmutableArray.Create(row),
                ImmutableArray.Create(new ClassCouncilDecisionCategoryCount("ينتقل", 1)));

            byte[] collectivePdf = collective.GeneratePdf();
            Assert.True(collectivePdf.Length > 1000);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(collectivePdf, 0, 5));

            var studentDto = new ClassCouncilStudentRowDto(
                1, "S1", "أحمد بن علي", "2BACSPF-1", "2BAC",
                14.5, 15.5, 15.0, "14.50", "15.50", "15.00",
                1, 25, false, 3, 120, false,
                "حسن جدا", "حسن جداً", "ناجح",
                false, false, true, true, null, [],
                [new ClassCouncilHistoryEntry("2025/2026", "1BACSE-1", "1BAC", 14.2, "ينتقل", "approved")],
                "hash", 1, 1, "approved", null, null, null, "ينتقل",
                false, null, null, "principal", DateTime.UtcNow, "principal", DateTime.UtcNow,
                null, false, [], []);

            var individual = new ClassCouncilIndividualPdfDocument(metadata, "2", studentDto);
            byte[] individualPdf = individual.GeneratePdf();
            Assert.True(individualPdf.Length > 1000);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(individualPdf, 0, 5));
        });
    }
}
