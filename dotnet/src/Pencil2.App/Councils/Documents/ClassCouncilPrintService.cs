using System.Collections.Immutable;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.App.Services;
using Pencil2.Application.Councils;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Councils.Documents;

public sealed record ClassCouncilCollectivePrintRequest(
    string DocumentSchoolYear,
    string CycleLabel,
    string TermCode,
    string SectionCode,
    IReadOnlyList<ClassCouncilStudentRowDto> Rows,
    IReadOnlyList<ClassCouncilDecisionCategoryCount> SummaryCounts,
    DateTimeOffset CapturedAt,
    bool IsDraft,
    bool ShowSeal = false);

public sealed record ClassCouncilIndividualPrintRequest(
    string DocumentSchoolYear,
    string CycleLabel,
    string TermCode,
    ClassCouncilStudentRowDto Student,
    DateTimeOffset CapturedAt,
    bool IsDraft,
    bool ShowSeal = false);

public interface IClassCouncilPrintService
{
    Task PreviewCollectivePdfAsync(ClassCouncilCollectivePrintRequest request, CancellationToken ct = default);
    Task PrintCollectiveAsync(ClassCouncilCollectivePrintRequest request, CancellationToken ct = default);
    Task PreviewIndividualPdfAsync(ClassCouncilIndividualPrintRequest request, CancellationToken ct = default);
    Task PrintIndividualAsync(ClassCouncilIndividualPrintRequest request, CancellationToken ct = default);
}

public sealed class FlowDocumentClassCouncilPrintService : IClassCouncilPrintService
{
    private readonly IDocumentOutputService _outputService;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly IMessageService? _messages;

    public FlowDocumentClassCouncilPrintService(
        IDocumentOutputService outputService,
        ISchoolIdentityStore? identityStore = null,
        IMessageService? messages = null)
    {
        ArgumentNullException.ThrowIfNull(outputService);
        _outputService = outputService;
        _identityStore = identityStore;
        _messages = messages;
    }

    public async Task PreviewCollectivePdfAsync(ClassCouncilCollectivePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Rows.Count == 0)
        {
            return;
        }

        PdfDocumentMetadata metadata = BuildCollectiveMetadata(request);
        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(metadata, _identityStore, ct).ConfigureAwait(true);
        metadata = metadata with { Branding = branding };

        ImmutableArray<ClassCouncilPdfRow> pdfRows = request.Rows.Select(ToPdfRow).ToImmutableArray();
        var doc = new ClassCouncilCollectivePdfDocument(
            metadata,
            request.TermCode,
            pdfRows,
            [.. request.SummaryCounts]);

        PreviewAdmission admission = await _outputService
            .TryOpenPreviewAsync(new PdfPreviewRequest(metadata, doc, doc.InputSize), ct)
            .ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(admission, _messages);
    }

    public async Task PrintCollectiveAsync(ClassCouncilCollectivePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Rows.Count == 0)
        {
            return;
        }

        PdfDocumentMetadata metadata = BuildCollectiveMetadata(request);
        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(metadata, _identityStore, ct).ConfigureAwait(true);
        FlowDocument doc = BuildCollectiveFlowDocument(request, branding);
        FlowDocumentPrintHelper.PrintWithDialog(doc, metadata.Title);
    }

    public async Task PreviewIndividualPdfAsync(ClassCouncilIndividualPrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PdfDocumentMetadata metadata = BuildIndividualMetadata(request);
        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(metadata, _identityStore, ct).ConfigureAwait(true);
        metadata = metadata with { Branding = branding };

        var doc = new ClassCouncilIndividualPdfDocument(metadata, request.TermCode, request.Student);
        PreviewAdmission admission = await _outputService
            .TryOpenPreviewAsync(new PdfPreviewRequest(metadata, doc, doc.InputSize), ct)
            .ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(admission, _messages);
    }

    public async Task PrintIndividualAsync(ClassCouncilIndividualPrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        PdfDocumentMetadata metadata = BuildIndividualMetadata(request);
        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(metadata, _identityStore, ct).ConfigureAwait(true);
        FlowDocument doc = BuildIndividualFlowDocument(request, branding);
        FlowDocumentPrintHelper.PrintWithDialog(doc, metadata.Title);
    }

    private static PdfDocumentMetadata BuildCollectiveMetadata(ClassCouncilCollectivePrintRequest request)
    {
        string termLabel = request.TermCode == "2" ? "الدورة الثانية" : "الدورة الأولى";
        string sectionLabel = string.IsNullOrWhiteSpace(request.SectionCode) ? "كل الأقسام" : request.SectionCode;
        return new PdfDocumentMetadata
        {
            Kind = "class-council-collective",
            Title = $"محضر قرارات مجلس القسم — {termLabel}",
            SchoolYear = request.DocumentSchoolYear,
            Context = $"القسم: {sectionLabel}",
            Cycle = request.CycleLabel,
            CapturedAt = request.CapturedAt,
            SuggestedFileName = $"class-council-{sectionLabel}-t{request.TermCode}-{request.DocumentSchoolYear.Replace('/', '-')}.pdf",
            IsDraft = request.IsDraft,
            RowCount = request.Rows.Count,
            ShowSeal = request.ShowSeal,
        };
    }

    private static PdfDocumentMetadata BuildIndividualMetadata(ClassCouncilIndividualPrintRequest request)
    {
        string termLabel = request.TermCode == "2" ? "الدورة الثانية" : "الدورة الأولى";
        return new PdfDocumentMetadata
        {
            Kind = "class-council-individual",
            Title = $"قرار مجلس القسم الفردي — {termLabel}",
            SchoolYear = request.DocumentSchoolYear,
            Context = $"{request.Student.StudentName} ({request.Student.StudentCode}) — {request.Student.SectionCode}",
            Cycle = request.CycleLabel,
            CapturedAt = request.CapturedAt,
            SuggestedFileName = $"council-decision-{request.Student.StudentCode}-t{request.TermCode}-{request.DocumentSchoolYear.Replace('/', '-')}.pdf",
            IsDraft = request.IsDraft,
            RowCount = 1,
            ShowSeal = request.ShowSeal,
        };
    }

    internal static ClassCouncilPdfRow ToPdfRow(ClassCouncilStudentRowDto r) =>
        new(
            r.StudentCode,
            r.StudentName,
            r.SectionCode,
            r.Term1Text,
            r.Term2Text,
            r.GeneralText,
            ClassCouncilIndividualPdfDocument.FormatRank(r.ClassRank, r.ClassCohortSize, r.IsClassTie),
            ClassCouncilIndividualPdfDocument.FormatRank(r.LevelRank, r.LevelCohortSize, r.IsLevelTie),
            r.Mention ?? "—",
            r.DecisionLabel ?? "—",
            $"{ClassCouncilIndividualPdfDocument.StatusLabel(r.DecisionState)} (v{r.Revision})",
            r.MissingReasons.Count > 0 ? string.Join("؛ ", r.MissingReasons) : (r.CouncilNote ?? "—"));

    internal static FlowDocument BuildCollectiveFlowDocument(
        ClassCouncilCollectivePrintRequest request,
        DocumentBrandingSnapshot? branding)
    {
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();
        FlowDocument document = CreateBaseDocument(font);
        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document,
                branding,
                document.Foreground,
                documentSchoolYear: request.DocumentSchoolYear);
        }

        string termLabel = request.TermCode == "2" ? "الدورة الثانية" : "الدورة الأولى";
        AddCenterParagraph(document, $"قرارات مجلس القسم — {termLabel}", 18, FontWeights.Bold, 4);
        AddCenterParagraph(document, $"القسم: {request.SectionCode}   |   سنة الوثيقة: {request.DocumentSchoolYear}   |   السلك: {request.CycleLabel}", 12, FontWeights.Normal, 10);

        if (request.IsDraft)
        {
            AddCenterParagraph(document, "تتضمن هذه النسخة حالات غير معتمدة نهائياً", 11, FontWeights.Bold, 8);
        }

        Table table = new() { CellSpacing = 0 };
        bool isTerm2 = request.TermCode == "2";
        string[] headers = isTerm2
            ? ["#", "رمز مسار", "الاسم الكامل", "الدورة 1", "الدورة 2", "المعدل العام", "رتبة القسم", "رتبة المستوى", "الميزة", "القرار", "الحالة"]
            : ["#", "رمز مسار", "الاسم الكامل", "الدورة 1", "رتبة القسم", "رتبة المستوى", "الميزة", "القرار", "الحالة"];

        foreach (string _ in headers)
        {
            table.Columns.Add(new TableColumn());
        }

        TableRowGroup head = new();
        TableRow headerRow = new() { Background = ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke) };
        foreach (string h in headers)
        {
            headerRow.Cells.Add(MakeCell(h, font, bold: true));
        }

        head.Rows.Add(headerRow);
        table.RowGroups.Add(head);

        TableRowGroup body = new();
        for (int i = 0; i < request.Rows.Count; i++)
        {
            ClassCouncilPdfRow r = ToPdfRow(request.Rows[i]);
            TableRow row = new();
            string[] cols = isTerm2
                ? [(i + 1).ToString(CultureInfo.InvariantCulture), r.StudentCode, r.StudentName, r.Term1Text, r.Term2Text, r.GeneralText, r.ClassRankText, r.LevelRankText, r.MentionText, r.DecisionText, r.StatusText]
                : [(i + 1).ToString(CultureInfo.InvariantCulture), r.StudentCode, r.StudentName, r.Term1Text, r.ClassRankText, r.LevelRankText, r.MentionText, r.DecisionText, r.StatusText];

            foreach (string value in cols)
            {
                row.Cells.Add(MakeCell(value, font, bold: false));
            }

            body.Rows.Add(row);
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);

        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(
                document,
                branding,
                request.CapturedAt,
                request.ShowSeal,
                document.Foreground);
        }

        return document;
    }

    internal static FlowDocument BuildIndividualFlowDocument(
        ClassCouncilIndividualPrintRequest request,
        DocumentBrandingSnapshot? branding)
    {
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();
        FlowDocument document = CreateBaseDocument(font);
        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document,
                branding,
                document.Foreground,
                documentSchoolYear: request.DocumentSchoolYear);
        }

        ClassCouncilStudentRowDto s = request.Student;
        string termLabel = request.TermCode == "2" ? "الدورة الثانية" : "الدورة الأولى";
        AddCenterParagraph(document, $"قرار مجلس القسم الفردي — {termLabel}", 18, FontWeights.Bold, 4);
        AddCenterParagraph(document, $"سنة الوثيقة: {request.DocumentSchoolYear}   |   السلك: {request.CycleLabel}", 12, FontWeights.Normal, 12);

        document.Blocks.Add(new Paragraph(new Run(
            $"التلميذ(ة): {s.StudentName} ({s.StudentCode}) — القسم: {s.SectionCode} — المستوى: {s.LevelCode ?? "—"}"))
        { FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });

        string avgLine = request.TermCode == "2"
            ? $"معدل الدورة 1: {s.Term1Text} | معدل الدورة 2: {s.Term2Text} | المعدل العام: {s.GeneralText}"
            : $"معدل الدورة 1: {s.Term1Text}";
        document.Blocks.Add(new Paragraph(new Run(avgLine)) { FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
        document.Blocks.Add(new Paragraph(new Run(
            $"رتبة القسم: {ClassCouncilIndividualPdfDocument.FormatRank(s.ClassRank, s.ClassCohortSize, s.IsClassTie)} | رتبة المستوى: {ClassCouncilIndividualPdfDocument.FormatRank(s.LevelRank, s.LevelCohortSize, s.IsLevelTie)} | الميزة: {s.Mention ?? "—"}"))
        { FontSize = 12, Margin = new Thickness(0, 0, 0, 10) });

        document.Blocks.Add(new Paragraph(new Run(
            $"القرار: {s.DecisionLabel ?? "غير مسجل"} ({ClassCouncilIndividualPdfDocument.StatusLabel(s.DecisionState)} — الإصدار #{s.Revision})"))
        { FontSize = 14, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) });

        if (!string.IsNullOrWhiteSpace(s.OverrideReason))
        {
            document.Blocks.Add(new Paragraph(new Run($"سبب التجاوز: {s.OverrideReason}")) { FontSize = 11 });
        }

        if (!string.IsNullOrWhiteSpace(s.CouncilNote))
        {
            document.Blocks.Add(new Paragraph(new Run($"ملاحظة المجلس: {s.CouncilNote}")) { FontSize = 11 });
        }

        if (branding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(
                document,
                branding,
                request.CapturedAt,
                request.ShowSeal,
                document.Foreground);
        }

        return document;
    }

    private static FlowDocument CreateBaseDocument(FontFamily font) =>
        new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = 11,
            PagePadding = new Thickness(36),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };

    private static void AddCenterParagraph(FlowDocument doc, string text, double fontSize, FontWeight weight, double bottomMargin)
    {
        doc.Blocks.Add(new Paragraph(new Run(text))
        {
            FontSize = fontSize,
            FontWeight = weight,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, bottomMargin),
        });
    }

    private static TableCell MakeCell(string text, FontFamily font, bool bold)
    {
        Paragraph p = new(new Run(string.IsNullOrWhiteSpace(text) ? "—" : text))
        {
            FontFamily = font,
            FontSize = 10,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            Margin = new Thickness(0),
        };
        return new TableCell(p)
        {
            BorderBrush = ThemeBrushes.Get("Pencil.Border", Colors.LightGray),
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(4, 3, 4, 3),
        };
    }
}
