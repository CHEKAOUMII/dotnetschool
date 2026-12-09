using System.IO;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Pencil2.App.Common.Documents;
using Pencil2.App.Services;
using Pencil2.App.Staff;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Reporting;
using Xunit;

namespace Pencil2.App.Tests.Staff;

public sealed class StaffOfficeExportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"pencil2-office-tests-{Guid.NewGuid():N}");

    public StaffOfficeExportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void ExcelExportPreservesIdentifiersAsTextAvoidsFormulasAndMergesSignatures()
    {
        StaffDocumentContent content = CreateMinutesContent(
            ppr: "0012345",
            cin: "=SUM(A1)",
            phone: "+2126000001",
            address: "@foo -1");
        string path = Path.Combine(_dir, "minutes.xlsx");

        new OpenXmlStaffOfficeExporter().Write(
            path, content.ToOfficeDocument(DocumentBrandingSnapshot.Empty), StaffOfficeFormat.Excel, CancellationToken.None);

        using var workbook = new XLWorkbook(path);
        IXLWorksheet sheet = Assert.Single(workbook.Worksheets);
        Assert.True(sheet.RightToLeft);

        IXLRange used = sheet.RangeUsed()!;
        Assert.All(used.CellsUsed(), cell => Assert.False(cell.HasFormula));

        IXLCell[] dataCells = used.CellsUsed().Where(c => c.GetString() is "0012345" or "=SUM(A1)" or "+2126000001" or "@foo -1").ToArray();
        Assert.Equal(4, dataCells.Length);
        Assert.All(dataCells, cell => Assert.Equal("@", cell.Style.NumberFormat.Format));

        Assert.Contains(sheet.MergedRanges, range =>
            range.RangeAddress.FirstAddress.ColumnNumber == 1
            && range.RangeAddress.LastAddress.ColumnNumber == content.Headers.Count
            && range.FirstCell().GetString().Contains("توقيع", StringComparison.Ordinal));
    }

    [Fact]
    public void WordExportSetsRightToLeftOnArabicRunsStripsIllegalXmlCharsAndOmitsRtlForFrench()
    {
        StaffDocumentContent arabicContent = CreateMinutesContent(
            ppr: "12345",
            cin: "AB12",
            phone: "0600000001",
            address: "شارع\u0000\u0007\u001F النصر");
        string arabicPath = Path.Combine(_dir, "arabic.docx");

        var exporter = new OpenXmlStaffOfficeExporter();
        exporter.Write(
            arabicPath, arabicContent.ToOfficeDocument(DocumentBrandingSnapshot.Empty), StaffOfficeFormat.Word, CancellationToken.None);

        using (WordprocessingDocument doc = WordprocessingDocument.Open(arabicPath, isEditable: false))
        {
            Body body = doc.MainDocumentPart!.Document.Body!;
            Run[] runs = body.Descendants<Run>().ToArray();
            Assert.NotEmpty(runs);
            Assert.All(runs, run => Assert.NotNull(run.RunProperties?.GetFirstChild<RightToLeftText>()));
            string allText = string.Concat(runs.Select(r => r.InnerText));
            Assert.Contains("شارع النصر", allText, StringComparison.Ordinal);
            Assert.DoesNotContain('\u0007', allText);
        }

        StaffDocumentContent frenchContent = StaffDocumentContent.Certificate(new WorkCertificate
        {
            SchoolYear = "2026/2027",
            Number = 4,
            TeacherId = 1,
            IssueDate = new DateOnly(2026, 11, 29),
            Language = WorkCertificateLanguage.French,
            EmployeeName = "Salma Amine",
            Gender = "2",
        });
        string frenchPath = Path.Combine(_dir, "french.docx");

        exporter.Write(
            frenchPath, frenchContent.ToOfficeDocument(DocumentBrandingSnapshot.Empty), StaffOfficeFormat.Word, CancellationToken.None);

        using (WordprocessingDocument doc = WordprocessingDocument.Open(frenchPath, isEditable: false))
        {
            Run[] runs = doc.MainDocumentPart!.Document.Body!.Descendants<Run>().ToArray();
            Assert.NotEmpty(runs);
            Assert.All(runs, run => Assert.Null(run.RunProperties?.GetFirstChild<RightToLeftText>()));
        }
    }

    [Fact]
    public void UnsupportedFormatThrowsArgumentOutOfRangeWithoutCreatingTargetOrTempFile()
    {
        StaffDocumentContent content = CreateMinutesContent("12345", "AB12", "0600000001", "الرباط");
        string targetPath = Path.Combine(_dir, "unsupported.bin");

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OpenXmlStaffOfficeExporter().Write(
                targetPath, content.ToOfficeDocument(DocumentBrandingSnapshot.Empty), (StaffOfficeFormat)999, CancellationToken.None));

        Assert.False(File.Exists(targetPath));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task StaffDocumentOutputRoutesExportThroughSaveDialogAndExporterPorts()
    {
        StaffDocumentContent content = CreateMinutesContent("12345", "AB12", "0600000001", "الرباط");
        string selectedPath = Path.Combine(_dir, "routed.xlsx");
        var exporter = new RecordingExporter();
        var dialog = new FixedSaveDialog(selectedPath);
        var messages = new StubMessages();
        var output = new StaffDocumentOutput(
            new UnusedPreviews(),
            new FixedIdentityStore(),
            messages,
            TimeProvider.System,
            exporter,
            dialog);

        await output.ShowAsync(content, StaffOutputFormat.Excel, CancellationToken.None);

        Assert.Equal(1, dialog.Calls);
        Assert.Equal(".xlsx", dialog.LastExtension);
        Assert.Equal(selectedPath, exporter.LastPath);
        Assert.Equal(StaffOfficeFormat.Excel, exporter.LastFormat);
        Assert.Single(messages.Toasts);
    }

    private sealed class RecordingExporter : IStaffOfficeExporter
    {
        public string? LastPath { get; private set; }
        public StaffOfficeFormat LastFormat { get; private set; }
        public void Write(string path, StaffOfficeDocument document, StaffOfficeFormat format, CancellationToken ct)
        {
            LastPath = path;
            LastFormat = format;
        }
    }

    private sealed class FixedSaveDialog(string? result) : IStaffSaveFileDialog
    {
        public int Calls { get; private set; }
        public string? LastExtension { get; private set; }
        public string? ShowSaveDialog(string filter, string defaultExtension, string suggestedFileName)
        {
            Calls++;
            LastExtension = defaultExtension;
            return result;
        }
    }

    private sealed class UnusedPreviews : IDocumentOutputService
    {
        public Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(PreviewAdmission.Accepted);
        public Task CloseAsync() => Task.CompletedTask;
    }

    private sealed class FixedIdentityStore : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(SchoolIdentity.Defaults);
        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubMessages : IMessageService
    {
        public List<string> Toasts { get; } = [];
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) => Toasts.Add(message);
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    private static StaffMinutesStaffDocument CreateMinutesContent(string ppr, string cin, string phone, string address)
    {
        var teacher = new Teacher
        {
            Id = 1,
            SchoolYear = "2026/2027",
            FullName = "فاطمة الزهراء",
            Subject = "الرياضيات",
            Ppr = ppr,
            Cin = cin,
            Phone = phone,
            Address = address,
        };
        IReadOnlyList<StaffMinutesRosterRow> rows = StaffMinutesRoster.BuildTeaching([teacher], "الرياضيات");
        return StaffDocumentContent.Minutes(
            new StaffMinutesType(StaffMinutesKind.TeachingEntry, "دخول"),
            "2026/2027",
            new DateOnly(2026, 11, 29),
            StaffMinutesLayout.DefaultFor(StaffMinutesKind.TeachingEntry),
            rows,
            "الرياضيات");
    }
}
