using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Common.Documents;

public static class PdfDocumentTheme
{
    public const string ArabicFontFamily = "IBM Plex Sans Arabic";
    public const string WarningSymbolSvg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 20 20'><path d='M10 2 L19 18 H1 Z' fill='white' stroke='black' stroke-width='1.5'/><path d='M10 7 V12 M10 14 V15' stroke='black' stroke-width='2'/></svg>";

    public static void PortraitPage(PageDescriptor page, PdfDocumentMetadata metadata)
    {
        page.Size(PageSizes.A4);
        page.Margin(12, Unit.Millimetre);
        ConfigurePage(page, metadata);
    }

    public static void LandscapePage(PageDescriptor page, PdfDocumentMetadata metadata)
    {
        page.Size(PageSizes.A4.Landscape());
        page.Margin(10, Unit.Millimetre);
        ConfigurePage(page, metadata);
    }

    public static IContainer TableCell(IContainer container) =>
        container.Border(0.5f).BorderColor(Colors.Grey.Medium).Padding(3);

    public static IContainer TableHeader(IContainer container) =>
        TableCell(container.Background(Colors.Grey.Lighten3)).DefaultTextStyle(style => style.Bold());

    private static void ConfigurePage(PageDescriptor page, PdfDocumentMetadata metadata)
    {
        page.PageColor(Colors.White);
        page.ContentFromRightToLeft();
        page.DefaultTextStyle(style => style.FontFamily(ArabicFontFamily).FontSize(9).FontColor(Colors.Black));
        page.Header().PaddingBottom(8).Column(header =>
        {
            header.Item().AlignCenter().Text(metadata.Title).FontSize(15).Bold();
            header.Item().AlignCenter().Text($"السنة الدراسية: {metadata.SchoolYear} — {metadata.CapturedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}");
            if (metadata.Context.Length > 0)
            {
                header.Item().AlignCenter().Text(metadata.Context);
            }
            if (metadata.Cycle.Length > 0)
            {
                header.Item().AlignCenter().Text($"السلك: {metadata.Cycle}");
            }
            if (metadata.RowCount is int count)
            {
                header.Item().AlignCenter().Text($"العدد: {count}");
            }
            if (metadata.IsDraft)
            {
                header.Item().AlignCenter().Text("مسودة غير محفوظة").Bold();
            }
        });
        page.Footer().PaddingTop(6).AlignCenter().Text(footer =>
        {
            footer.Span("صفحة ");
            footer.CurrentPageNumber();
            footer.Span(" من ");
            footer.TotalPages();
        });
    }
}
