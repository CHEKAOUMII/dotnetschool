using System.Windows;
using System.Windows.Documents;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentProfilePrintServiceTests
{
    private static StudentProfileDto SeededProfile()
    {
        StudentDto student = new(1, "M42", "تلميذ تجريبي", null, null, "", null, "A", "1", "مدرسة", "2025/2026", "active", "new", "secondary_qualifiant");
        return new StudentProfileDto(student, true, null, [], new Dictionary<string, double> { ["الرياضيات"] = 14 }, true, true, false, 2, 3, [], true, [], true);
    }

    private static readonly IReadOnlyDictionary<string, string> Tabs = new Dictionary<string, string>
    {
        ["guidance"] = "{\"notes\":\"توجيه تجريبي\"}",
        ["economic"] = "{\"notes\":\"اقتصاد تجريبي\"}",
        ["social"] = "{\"notes\":\"اجتماعي تجريبي\"}",
        ["health"] = "{\"health_notes\":\"ملاحظة صحية سرية\",\"psych_notes\":\"ملاحظة نفسية سرية\",\"mood\":5}",
        ["followup"] = "{\"plan_notes\":\"متابعة تجريبية\"}",
    };

    [Fact]
    public void FilledDocumentContainsSectionsAndOmitsHiddenSensitiveTab()
    {
        WpfTestApp.Run(() =>
        {
            StudentProfilePrintRequest request = new(SeededProfile(), "2025/2026", Tabs, new RiskTabViewModel(), null, false);
            FlowDocument document = StudentProfilePrintService.BuildDocument(request, SchoolIdentity.Defaults);
            string text = new TextRange(document.ContentStart, document.ContentEnd).Text;
            Assert.Equal(FlowDirection.RightToLeft, document.FlowDirection);
            Assert.Equal(11, document.Blocks.OfType<Section>().Count());
            Assert.Contains("ملاحظة صحية سرية", text, StringComparison.Ordinal);
            Assert.Contains("ملاحظة نفسية سرية", text, StringComparison.Ordinal);
            Assert.Contains("5 — ممتاز", text, StringComparison.Ordinal);
            Assert.Contains("الرياضيات", text, StringComparison.Ordinal);
            Assert.Contains("مؤشر الخطر", text, StringComparison.Ordinal);
            FlowDocument hidden = StudentProfilePrintService.BuildDocument(request with { HiddenTabs = new HashSet<string> { "health", "social" } }, SchoolIdentity.Defaults);
            string hiddenText = new TextRange(hidden.ContentStart, hidden.ContentEnd).Text;
            Assert.DoesNotContain("ملاحظة صحية سرية", hiddenText, StringComparison.Ordinal);
            Assert.DoesNotContain("ملاحظة نفسية سرية", hiddenText, StringComparison.Ordinal);
            Assert.DoesNotContain("اجتماعي تجريبي", hiddenText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void BlankCardRetainsIdentityAndSectionsButNotPrivateValues()
    {
        WpfTestApp.Run(() =>
        {
            StudentProfilePrintRequest request = new(SeededProfile(), "2025/2026", Tabs, null, null, true);
            FlowDocument document = StudentProfilePrintService.BuildDocument(request, SchoolIdentity.Defaults);
            string text = new TextRange(document.ContentStart, document.ContentEnd).Text;
            Assert.Equal(11, document.Blocks.OfType<Section>().Count());
            Assert.Contains("تلميذ تجريبي", text, StringComparison.Ordinal);
            Assert.Contains("○", text, StringComparison.Ordinal);
            Assert.Contains("معدومة", text, StringComparison.Ordinal);
            Assert.Contains("منخفض جداً", text, StringComparison.Ordinal);
            Assert.Contains("مؤشر الخطر", text, StringComparison.Ordinal);
            Assert.Contains("الصحي والنفسي", text, StringComparison.Ordinal);
            Assert.DoesNotContain("ملاحظة صحية سرية", text, StringComparison.Ordinal);
            Assert.DoesNotContain("اجتماعي تجريبي", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void LongNotesFlowAcrossPages()
    {
        WpfTestApp.Run(() =>
        {
            var tabs = new Dictionary<string, string>(Tabs)
            {
                ["health"] = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["health_notes"] = string.Concat(Enumerable.Repeat("ملاحظة صحية تجريبية طويلة للاختبار. ", 400)),
                }),
            };
            StudentProfilePrintRequest request = new(SeededProfile(), "2025/2026", tabs, null, null, false);
            FlowDocument document = StudentProfilePrintService.BuildDocument(request, SchoolIdentity.Defaults);
            DocumentPaginator paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
            paginator.ComputePageCount();
            Assert.True(paginator.PageCount > 1);
        });
    }

    [Fact]
    public void DocumentWithIssuanceKeyRendersIssuanceReference()
    {
        WpfTestApp.Run(() =>
        {
            StudentProfilePrintRequest request = new(
                SeededProfile(),
                "2025/2026",
                Tabs,
                null,
                null,
                Blank: false,
                IssuanceKey: "ISS-2025-2026-TESTKEY42");

            FlowDocument document = StudentProfilePrintService.BuildDocument(request, SchoolIdentity.Defaults);
            string text = new TextRange(document.ContentStart, document.ContentEnd).Text;

            Assert.Contains("مرجع الإصدار", text, StringComparison.Ordinal);
            Assert.Contains("ISS-2025-2026-TESTKEY42", text, StringComparison.Ordinal);
        });
    }
}
