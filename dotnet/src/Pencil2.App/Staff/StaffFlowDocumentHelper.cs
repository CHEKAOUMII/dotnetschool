using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;

namespace Pencil2.App.Staff;

internal static class StaffFlowDocumentHelper
{
    public static FlowDocument CreateDocument(FlowDirection direction, double fontSize, double pagePadding) => new()
    {
        FlowDirection = direction,
        FontFamily = FlowDocumentPrintHelper.ResolveDocumentFont(),
        FontSize = fontSize,
        Foreground = Brushes.Black,
        Background = Brushes.White,
        PagePadding = new Thickness(pagePadding),
        ColumnWidth = double.PositiveInfinity,
    };

    public static Span LeftToRight(string value) =>
        new(new Run(value)) { FlowDirection = FlowDirection.LeftToRight };

    public static string PlaceholderOrTrim(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "—" : text.Trim();

    public static Table CreateStarTable(IEnumerable<double> columnWeights)
    {
        var table = new Table { CellSpacing = 0 };
        foreach (double weight in columnWeights)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(weight, GridUnitType.Star) });
        }
        table.RowGroups.Add(new TableRowGroup());
        return table;
    }

    public static TableRow CreateHeaderRow(
        IEnumerable<string> cells,
        Thickness padding,
        double borderThickness = 0.5,
        TextAlignment? alignment = null) =>
        CreateRow(cells.Select(cell => (Inline)new Run(cell)), padding, borderThickness, bold: true, Brushes.Gainsboro, alignment);

    public static TableRow CreateDataRow(
        IEnumerable<Inline> cells,
        Thickness padding,
        double borderThickness = 0.5,
        TextAlignment? alignment = null) =>
        CreateRow(cells, padding, borderThickness, bold: false, Brushes.White, alignment);

    private static TableRow CreateRow(
        IEnumerable<Inline> cells,
        Thickness padding,
        double borderThickness,
        bool bold,
        Brush background,
        TextAlignment? alignment)
    {
        var row = new TableRow { Background = background };
        var thickness = new Thickness(borderThickness);
        FontWeight weight = bold ? FontWeights.Bold : FontWeights.Normal;
        foreach (Inline inline in cells)
        {
            var paragraph = new Paragraph(inline) { Margin = new Thickness(0) };
            if (alignment is { } resolved)
            {
                paragraph.TextAlignment = resolved;
            }
            row.Cells.Add(new TableCell(paragraph)
            {
                BorderBrush = Brushes.Gray,
                BorderThickness = thickness,
                Padding = padding,
                FontWeight = weight,
            });
        }
        return row;
    }
}
