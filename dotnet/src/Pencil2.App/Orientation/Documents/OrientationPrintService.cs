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
        FlowDocumentPrintHelper.PrintWithDialog(document, OrientationDocumentSnapshot.DocumentTitle);
    }

    internal static FlowDocument BuildDocument(OrientationDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        CultureInfo arabic = CultureInfo.GetCultureInfo("ar-MA");
        string date = snapshot.CapturedAt.DateTime.ToString("dd/MM/yyyy", arabic);
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();

        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = 11,
            PagePadding = new Thickness(36),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };

        if (snapshot.Branding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document,
                snapshot.Branding,
                document.Foreground,
                documentSchoolYear: snapshot.DocumentSchoolYear);
        }

        document.Blocks.Add(new Paragraph(new Run(OrientationDocumentSnapshot.DocumentTitle))
        {
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });

        document.Blocks.Add(new Paragraph(new Run(
            $"سنة الوثيقة: {snapshot.DocumentSchoolYear}   |   السلك: {snapshot.CycleLabel}   |   النطاق: {snapshot.FilterContext}   |   التاريخ: {date}"))
        {
            FontSize = 10,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });

        document.Blocks.Add(new Paragraph(new Run(
            $"المجموع: {snapshot.Summary.TotalStudents}   •   بدون طلب: {snapshot.Summary.NoRequestCount}   •   قيد المراجعة: {snapshot.Summary.UnderReviewCount}   •   معتمد: {snapshot.Summary.ApprovedCount}   •   منتقلون: {snapshot.Summary.TransferredCount}"))
        {
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        });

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

        if (snapshot.Branding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(document, snapshot.Branding, snapshot.CapturedAt, snapshot.ShowSeal, document.Foreground);
        }

        return document;
    }

    private static Table BuildDataTable(
        IEnumerable<(OrientationCaseDto Case, OrientationPdfRow Row)> rows,
        ref int globalIndex)
    {
        Table table = new()
        {
            CellSpacing = 0,
            BorderBrush = ThemeBrushes.Get("Pencil.Print.Border", Colors.Gray),
            BorderThickness = new Thickness(0.5),
            Margin = new Thickness(0, 0, 0, 8),
        };

        double[] colWidths = [28, 76, 120, 62, 110, 100, 105, 98, 72, 95];
        foreach (double width in colWidths)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(width) });
        }

        TableRowGroup headerGroup = new();
        TableRow headerRow = new()
        {
            Background = ThemeBrushes.Get("Pencil.Print.HeaderBg", Colors.WhiteSmoke),
        };
        foreach (string h in TableHeaders)
        {
            headerRow.Cells.Add(CreateCell(h, isHeader: true));
        }

        headerGroup.Rows.Add(headerRow);
        table.RowGroups.Add(headerGroup);

        TableRowGroup bodyGroup = new();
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
            bodyGroup.Rows.Add(tr);
        }

        table.RowGroups.Add(bodyGroup);
        return table;
    }

    private static Table BuildStreamStatsTable(IReadOnlyList<OrientationStreamStat> stats)
    {
        Table statsTable = new()
        {
            CellSpacing = 0,
            BorderBrush = ThemeBrushes.Get("Pencil.Print.Border", Colors.Gray),
            BorderThickness = new Thickness(0.5),
            Margin = new Thickness(0, 0, 0, 10),
        };
        statsTable.Columns.Add(new TableColumn { Width = new GridLength(240) });
        statsTable.Columns.Add(new TableColumn { Width = new GridLength(80) });

        TableRowGroup headerGroup = new();
        TableRow headerRow = new()
        {
            Background = ThemeBrushes.Get("Pencil.Print.HeaderBg", Colors.WhiteSmoke),
        };
        headerRow.Cells.Add(CreateCell("المسلك النهائي", isHeader: true));
        headerRow.Cells.Add(CreateCell("العدد", isHeader: true));
        headerGroup.Rows.Add(headerRow);
        statsTable.RowGroups.Add(headerGroup);

        TableRowGroup bodyGroup = new();
        foreach (OrientationStreamStat stat in stats)
        {
            TableRow tr = new();
            tr.Cells.Add(CreateCell($"{stat.StreamLabel} ({stat.StreamCode})"));
            tr.Cells.Add(CreateCell(stat.Count.ToString(CultureInfo.InvariantCulture)));
            bodyGroup.Rows.Add(tr);
        }

        statsTable.RowGroups.Add(bodyGroup);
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
