using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Staff;

/// <summary>
/// Header contract from .scratch/sidebar-page-headers/spec.md for the staff,
/// settings and stage-rules pages: print-only pages keep «طباعة» in the header
/// (PDF preview still needs a separate implementation), document previews for
/// work certificates and minutes stay contextual next to the record, and the
/// remaining headers offer no PDF preview or import action.
/// </summary>
public sealed class StaffPageHeaderTests
{
    [Theory]
    [InlineData("PerformanceView.xaml")]
    [InlineData("DailyReportView.xaml")]
    [InlineData("CompensationView.xaml")]
    public void PrintOnlyStaffHeadersKeepPrintAndOfferNoPdfPreviewOrImport(string viewFile)
    {
        string header = HeaderSection(ReadStaffView(viewFile));

        Assert.Contains("{Binding PrintCommand}", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Ui.Button.PreviewPdf", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Ui.Button.ImportData", header, StringComparison.Ordinal);
        Assert.DoesNotContain("PdfPreviewCommand", header, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("InspectorsView.xaml")]
    [InlineData("StaffAttendanceView.xaml")]
    [InlineData("WorkCertificatesView.xaml")]
    [InlineData("StaffMinutesView.xaml")]
    public void StaffDocumentHeadersOfferNoPdfPreviewOrImport(string viewFile)
    {
        string header = HeaderSection(ReadStaffView(viewFile));

        Assert.Contains("{Binding RefreshCommand}", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Ui.Button.PreviewPdf", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Ui.Button.ImportData", header, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("WorkCertificatesView.xaml")]
    [InlineData("StaffMinutesView.xaml")]
    public void WorkCertificateAndMinutePreviewsStayNextToTheDocument(string viewFile)
    {
        // «معاينة PDF» remains a contextual per-document action in the body,
        // not a header action, for staff-work-certificates and staff-minutes.
        Assert.Contains("StaffDocumentActions", ReadStaffView(viewFile), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Staff", "PerformanceView.xaml")]
    [InlineData("Staff", "DailyReportView.xaml")]
    [InlineData("Staff", "CompensationView.xaml")]
    [InlineData("Staff", "InspectorsView.xaml")]
    [InlineData("Staff", "StaffAttendanceView.xaml")]
    [InlineData("Settings", "SchoolIdentityView.xaml")]
    [InlineData("StageRules", "StageRulesView.xaml")]
    public void MultiActionHeadersWrapInsideThePageScaffoldActions(string folder, string viewFile)
    {
        string header = HeaderSection(ReadView(folder, viewFile));

        Assert.StartsWith("<WrapPanel", header.Trim(), StringComparison.Ordinal);
        Assert.DoesNotContain("Ui.Button.PreviewPdf", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Ui.Button.ImportData", header, StringComparison.Ordinal);
    }

    private static string ReadStaffView(string viewFile) => ReadView("Staff", viewFile);

    private static string ReadView(string folder, string viewFile)
    {
        string path = Path.Combine(
            SolutionPaths.Root, "src", "Pencil2.App", folder, "Views", viewFile);
        return File.ReadAllText(path);
    }

    private static string HeaderSection(string xaml)
    {
        const string openTag = "<ui:PageScaffold.Actions>";
        const string closeTag = "</ui:PageScaffold.Actions>";
        int start = xaml.IndexOf(openTag, StringComparison.Ordinal);
        Assert.True(start >= 0, "View has no PageScaffold.Actions section.");
        start += openTag.Length;
        int end = xaml.IndexOf(closeTag, start, StringComparison.Ordinal);
        Assert.True(end > start, "View has no closing PageScaffold.Actions tag.");
        return xaml[start..end];
    }
}
