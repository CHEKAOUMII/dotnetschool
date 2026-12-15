using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Orientation.Documents;

public interface IOrientationPrintService
{
    Task PrintAsync(OrientationDocumentSnapshot snapshot, CancellationToken ct = default);
}

public sealed class FlowDocumentOrientationPrintService : IOrientationPrintService
{
    private static readonly string[] TableHeaders =
    [
        "#",
        "رمز مسار",
        "الاسم الكامل",
        "القسم",
        "الرغبة 1",
        "الرغبة 2",
        "المسلك النهائي",
        "مؤسسة الاستقبال",
        "الحالة",
        "سبب الاختلاف",
    ];

    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentOrientationPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(OrientationDocumentSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            snapshot.ToPdfMetadata(),
            _identityStore,
            ct).ConfigureAwait(true);

        FlowDocument document = BuildDocument(snapshot with { Branding = branding });
        await FlowDocumentPrintHelper.PrintWithDialogAsync(document, OrientationDocumentSnapshot.DocumentTitle,
            snapshot.ToPdfMetadata() with { Branding = branding }, ct: ct).ConfigureAwait(true);
    }

    internal static FlowDocument BuildDocument(OrientationDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        string date = FlowDocumentPrintHelper.FormatArabicDate(snapshot.CapturedAt);
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();

        FlowDocument document = FlowDocumentPrintHelper.CreateDocument(font, fontSize: 11, pagePadding: 36);
        FlowDocumentPrintHelper.AddLetterhead(document, snapshot.Branding, snapshot.DocumentSchoolYear);

        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            OrientationDocumentSnapshot.DocumentTitle, 18, FontWeights.Bold, 4));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"سنة الوثيقة: {snapshot.DocumentSchoolYear}   |   السلك: {snapshot.CycleLabel}   |   النطاق: {snapshot.FilterContext}   |   التاريخ: {date}",
            10, FontWeights.Normal, 8));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"المجموع: {snapshot.Summary.TotalStudents}   •   بدون طلب: {snapshot.Summary.NoRequestCount}   •   قيد المراجعة: {snapshot.Summary.UnderReviewCount}   •   معتمد: {snapshot.Summary.ApprovedCount}   •   منتقلون: {snapshot.Summary.TransferredCount}",
            10, FontWeights.SemiBold, 12));

        int globalIndex = 1;
        foreach (IGrouping<string, (OrientationCaseDto Case, OrientationPdfRow Row)> group in GroupRows(snapshot))
        {
            if (snapshot.GroupMode != OrientationExportGroupMode.FilteredList)
            {
                document.Blocks.Add(new Paragraph(new Run($"{group.Key} ({group.Count()})"))
                {
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 8, 0, 4),
                });
            }

            Table table = BuildDataTable(group, ref globalIndex);
            document.Blocks.Add(table);
        }

        if (snapshot.Summary.StreamStats.Count > 0)
        {
            document.Blocks.Add(new Paragraph(new Run("توزيع المسالك النهائية"))
            {
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 4),
            });
            document.Blocks.Add(BuildStreamStatsTable(snapshot.Summary.StreamStats));
        }

        FlowDocumentPrintHelper.AddApprovalFooter(
            document, snapshot.Branding, snapshot.CapturedAt, snapshot.ShowSeal);

        return document;
    }

    private static Table BuildDataTable(
        IEnumerable<(OrientationCaseDto Case, OrientationPdfRow Row)> rows,
        ref int globalIndex)
    {
        double[] colWidths = [28, 76, 120, 62, 110, 100, 105, 98, 72, 95];
        Table table = FlowDocumentPrintHelper.CreateTable(
            colWidths.Select(FlowDocumentPrintHelper.FixedWidth),
            margin: new Thickness(0, 0, 0, 8),
            borderBrush: ThemeBrushes.Get("Pencil.Print.Border", Colors.Gray),
            borderThickness: new Thickness(0.5));

        FlowDocumentPrintHelper.AddHeaderRow(
            table,
            ThemeBrushes.Get("Pencil.Print.HeaderBg", Colors.WhiteSmoke),
            TableHeaders.Select(h => CreateCell(h, isHeader: true)));

        TableRowGroup body = new();
        foreach ((_, OrientationPdfRow r) in rows)
        {
            TableRow tr = new();
            tr.Cells.Add(CreateCell((globalIndex++).ToString(CultureInfo.InvariantCulture)));
            tr.Cells.Add(CreateCell(r.StudentCode));
            tr.Cells.Add(CreateCell(r.FullName));
            tr.Cells.Add(CreateCell(r.Section));
            tr.Cells.Add(CreateCell(r.Choice1Display));
            tr.Cells.Add(CreateCell(r.Choice2Display));
            tr.Cells.Add(CreateCell(r.AssignedStreamDisplay));
            tr.Cells.Add(CreateCell(r.ReceivingInstitution));
            tr.Cells.Add(CreateCell(r.StatusLabel));
            tr.Cells.Add(CreateCell(r.DeviationReason));
            body.Rows.Add(tr);
        }

        table.RowGroups.Add(body);
        return table;
    }

    private static Table BuildStreamStatsTable(IReadOnlyList<OrientationStreamStat> stats)
    {
        Table statsTable = FlowDocumentPrintHelper.CreateTable(
            [FlowDocumentPrintHelper.FixedWidth(240), FlowDocumentPrintHelper.FixedWidth(80)],
            margin: new Thickness(0, 0, 0, 10),
            borderBrush: ThemeBrushes.Get("Pencil.Print.Border", Colors.Gray),
            borderThickness: new Thickness(0.5));

        FlowDocumentPrintHelper.AddHeaderRow(
            statsTable,
            ThemeBrushes.Get("Pencil.Print.HeaderBg", Colors.WhiteSmoke),
            [CreateCell("المسلك النهائي", isHeader: true), CreateCell("العدد", isHeader: true)]);

        TableRowGroup body = new();
        foreach (OrientationStreamStat stat in stats)
        {
            TableRow tr = new();
            tr.Cells.Add(CreateCell($"{stat.StreamLabel} ({stat.StreamCode})"));
            tr.Cells.Add(CreateCell(stat.Count.ToString(CultureInfo.InvariantCulture)));
            body.Rows.Add(tr);
        }

        statsTable.RowGroups.Add(body);
        return statsTable;
    }

    private static IEnumerable<IGrouping<string, (OrientationCaseDto Case, OrientationPdfRow Row)>> GroupRows(
        OrientationDocumentSnapshot snapshot)
    {
        IEnumerable<(OrientationCaseDto Case, OrientationPdfRow Row)> paired =
            snapshot.SourceCases.Zip(snapshot.Rows, (c, r) => (c, r));

        return snapshot.GroupMode switch
        {
            OrientationExportGroupMode.ByClass => paired.GroupBy(p => string.IsNullOrWhiteSpace(p.Case.Section) ? "بدون قسم" : p.Case.Section!),
            OrientationExportGroupMode.ByStream => paired.GroupBy(p => OrientationDocumentSnapshot.FormatStream(p.Case.AssignedStream, snapshot.StreamLabels)),
            OrientationExportGroupMode.ByReceivingInstitution => paired.GroupBy(p => string.IsNullOrWhiteSpace(p.Case.ReceivingInstitution) ? "غير محددة" : p.Case.ReceivingInstitution!),
            _ => paired.GroupBy(_ => "الكل"),
        };
    }

    private static TableCell CreateCell(string text, bool isHeader = false)
    {
        var p = new Paragraph(new Run(text))
        {
            Margin = new Thickness(3, 2, 3, 2),
            FontWeight = isHeader ? FontWeights.Bold : FontWeights.Normal,
            FontSize = isHeader ? 10 : 9.5,
        };
        return new TableCell(p)
        {
            BorderBrush = ThemeBrushes.Get("Pencil.Print.Border", Colors.LightGray),
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(2),
        };
    }
}
