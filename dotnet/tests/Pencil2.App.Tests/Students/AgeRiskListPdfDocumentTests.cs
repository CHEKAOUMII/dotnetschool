using Pencil2.App.Students;
using Pencil2.App.Common.Documents;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Students;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class AgeRiskListPdfDocumentTests
{
    [Fact]
    public void PdfUsesRtlRiskColumnsAndTheConfiguredCutoff()
    {
        var dto = new StudentDto(
            1, "M1", "أحمد", null, "2009-01-01", "م", "m", "1AC-1",
            "1AC", "م", "2025/2026", "active", "new",
            "secondary_collegial");
        LevelAgePolicy policy = LevelAgePolicy.Default with
        {
            CompulsorySchoolingMaxAge = 18,
        };
        StudentAgeEvaluation evaluation = new(
            "1AC", 16, true, 12, 4, CompulsorySchoolingStatus.WithinCompulsoryAge,
            true, 2, 2, RiskLevel.Critical, RiskLevel.Risk, RiskLevel.Critical,
            "فارق +4 · تكرار");
        StudentListDocumentSnapshot snapshot = StudentListDocumentSnapshot.Capture(
            new StudentListDocumentSelection
            {
                Rows = [dto],
                DocumentSchoolYear = "2025/2026",
                AgeRiskFilter = "critical",
                AgeEvaluations = new Dictionary<string, StudentAgeEvaluation> { ["M1"] = evaluation },
                Policy = policy,
            },
            DateTimeOffset.UtcNow,
            showSeal: false);

        AgeRiskListPdfDocument document = snapshot.ToAgeRiskPdfDocument();
        Assert.Single(document.Rows);
        Assert.Contains("حد", document.Rows[0].CompulsoryStatus);
        Assert.Contains("18", document.Rows[0].CompulsoryStatus);
        byte[] pdf = WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            return document.GeneratePdf();
        });
        Assert.True(pdf.Length > 100);
    }

    [Fact]
    public void PdfRepetitionFieldDistinguishesUnavailableHistoryFromKnownZero()
    {
        StudentDto unavailableStudent = Student("M1");
        StudentDto knownStudent = Student("M2");
        StudentAgeEvaluation unavailable = new(
            "1AC", null, false, 12, null, CompulsorySchoolingStatus.Unknown,
            false, 0, 0, null, null, null, "سجل التكرار غير متاح");
        StudentAgeEvaluation knownZero = unavailable with
        {
            HistoryAvailable = true,
            ReasonText = string.Empty,
        };
        StudentListDocumentSnapshot snapshot = StudentListDocumentSnapshot.Capture(
            new StudentListDocumentSelection
            {
                Rows = [unavailableStudent, knownStudent],
                DocumentSchoolYear = "2025/2026",
                AgeEvaluations = new Dictionary<string, StudentAgeEvaluation>
                {
                    ["M1"] = unavailable,
                    ["M2"] = knownZero,
                },
                Policy = LevelAgePolicy.Default,
            },
            DateTimeOffset.UtcNow,
            showSeal: false);

        AgeRiskListPdfDocument document = snapshot.ToAgeRiskPdfDocument();

        Assert.Equal(AgeRiskReportText.RepetitionUnavailable, document.Rows[0].RepetitionText);
        Assert.Equal("0/0", document.Rows[1].RepetitionText);
        Assert.False(document.Rows[0].HistoryAvailable);
        Assert.True(document.Rows[1].HistoryAvailable);
    }

    private static StudentDto Student(string code) => new(
        1, code, "أحمد", null, null, "م", "m", "1AC-1",
        "1AC", "م", "2025/2026", "active", "new",
        "secondary_collegial");
}
