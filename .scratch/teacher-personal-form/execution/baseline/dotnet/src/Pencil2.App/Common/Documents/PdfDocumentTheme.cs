using System.Globalization;
using System.Collections.Immutable;
using Pencil2.Application.SettingsMin;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Common.Documents;

public static class PdfDocumentTheme
{
    public const string ArabicFontFamily = "IBM Plex Sans Arabic";
    public const string WarningSymbolSvg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 20 20'><path d='M10 2 L19 18 H1 Z' fill='white' stroke='black' stroke-width='1.5'/><path d='M10 7 V12 M10 14 V15' stroke='black' stroke-width='2'/></svg>";

    private const float PxToPt = 0.75f;
    private const float MaxHeaderLogoWidthPt = 92f;
    private const float MaxHeaderLogoHeightPt = 78f;
    private const float MaxSealWidthPt = 92f;
    private const float MaxSealHeightPt = 92f;
    private const float MaxSignatureWidthPt = 96f;
    private const float MaxSignatureHeightPt = 44f;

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

    public static void ComposeApprovalFooter(ColumnDescriptor column, PdfDocumentMetadata metadata)
    {
        if (metadata.Branding is not { } branding)
        {
            return;
        }

        byte[]? sealBytes = ValidImageBytes(branding.SealBytes);
        byte[]? signatureBytes = ValidImageBytes(branding.SignatureBytes);
        bool showSeal = (metadata.ShowSeal || branding.ShowSeal) && sealBytes is not null;
        string issueDateText = metadata.CapturedAt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        string cityPrefix = string.IsNullOrWhiteSpace(branding.City)
            ? $"في {issueDateText}"
            : $"حُرر بـ: {branding.City.Trim()}، في {issueDateText}";
        string directorTitle = string.IsNullOrWhiteSpace(branding.DirectorTitle)
            ? "مدير(ة) المؤسسة"
            : branding.DirectorTitle.Trim();

        column.Item().PaddingTop(14).ShowEntire().Column(footer =>
        {
            footer.Item().BorderTop(0.75f).BorderColor(Colors.Grey.Lighten1).PaddingTop(8).Row(row =>
            {
                // Right column in RTL: City + Date
                row.RelativeItem(1).AlignRight().PaddingTop(6).Text(cityPrefix).FontSize(9.5f);

                // Center column: Seal only when enabled and present
                row.RelativeItem(1).AlignCenter().Element(center =>
                {
                    if (showSeal)
                    {
                        float widthPt = Math.Min(MaxSealWidthPt, ResolvePoints(DocumentBrandingSnapshot.DefaultSealBasePx, branding.SealScale));
                        float heightPt = Math.Min(MaxSealHeightPt, ResolvePoints(DocumentBrandingSnapshot.DefaultSealBasePx, branding.SealScale));
                        center.AlignCenter().MaxWidth(widthPt).MaxHeight(heightPt)
                            .Image(sealBytes!).FitArea();
                    }
                });

                // Left column in RTL: Director Title, optional legacy Signature, Director Name
                row.RelativeItem(1).AlignLeft().Column(sig =>
                {
                    sig.Item().AlignCenter().Text(directorTitle).FontSize(9.5f).Bold();
                    if (signatureBytes is not null)
                    {
                        float sigW = Math.Min(MaxSignatureWidthPt, ResolvePoints(DocumentBrandingSnapshot.DefaultSignatureMaxWidthPx, branding.SignatureScale));
                        float sigH = Math.Min(MaxSignatureHeightPt, ResolvePoints(DocumentBrandingSnapshot.DefaultSignatureMaxHeightPx, branding.SignatureScale));
                        sig.Item().PaddingTop(3).AlignCenter().MaxWidth(sigW).MaxHeight(sigH)
                            .Image(signatureBytes).FitArea();
                    }

                    string signer = string.IsNullOrWhiteSpace(branding.DirectorName)
                        ? "............................"
                        : branding.DirectorName.Trim();
                    sig.Item().PaddingTop(4).AlignCenter().Text(signer).FontSize(9);
                });
            });

            if (!string.IsNullOrWhiteSpace(branding.FooterText))
            {
                footer.Item().PaddingTop(6).AlignCenter()
                    .Text(branding.FooterText.Trim()).FontSize(8).FontColor(Colors.Grey.Darken2);
            }
        });
    }

    private static void ConfigurePage(PageDescriptor page, PdfDocumentMetadata metadata)
    {
        page.PageColor(Colors.White);
        page.ContentFromRightToLeft();
        page.DefaultTextStyle(style => style.FontFamily(ArabicFontFamily).FontSize(9).FontColor(Colors.Black));
        page.Header().PaddingBottom(8).Column(header =>
        {
            if (metadata.Branding is { } branding)
            {
                header.Item().ShowOnce().PaddingBottom(6).Element(container =>
                    ComposeLetterhead(container, branding, metadata));
            }

            header.Item().AlignCenter().Text(metadata.Title).FontSize(15).Bold();
            string docYear = !string.IsNullOrWhiteSpace(metadata.SchoolYear)
                ? metadata.SchoolYear
                : metadata.Branding?.DocumentSchoolYear ?? string.Empty;
            string yearLine = string.IsNullOrWhiteSpace(docYear)
                ? metadata.CapturedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
                : $"السنة الدراسية: {docYear} — {metadata.CapturedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}";
            header.Item().AlignCenter().Text(yearLine);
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

    private static void ComposeLetterhead(
        IContainer container,
        DocumentBrandingSnapshot branding,
        PdfDocumentMetadata metadata)
    {
        string docYear = !string.IsNullOrWhiteSpace(metadata.SchoolYear)
            ? metadata.SchoolYear
            : branding.DocumentSchoolYear;
        byte[]? ministryLogoBytes = ValidImageBytes(branding.MinistryLogoBytes);
        byte[]? institutionLogoBytes = ValidImageBytes(branding.InstitutionLogoBytes);

        container.BorderBottom(0.75f).BorderColor(Colors.Grey.Medium).PaddingBottom(6).Row(row =>
        {
            // Right column in RTL: Administrative hierarchy
            row.RelativeItem(1.1f).AlignRight().Column(right =>
            {
                AddNonEmptyLine(right, branding.Country, 9f, bold: true);
                AddNonEmptyLine(right, branding.Ministry, 8.2f);
                AddNonEmptyLine(right, branding.Academy, 8.2f);
                AddNonEmptyLine(right, branding.Directorate, 8.2f);
            });

            // Center column: Ministry logo only when present
            if (ministryLogoBytes is not null)
            {
                float widthPt = Math.Min(MaxHeaderLogoWidthPt, ResolvePoints(DocumentBrandingSnapshot.DefaultLogoBasePx, branding.MinistryLogoScale));
                float heightPt = Math.Min(MaxHeaderLogoHeightPt, ResolvePoints(DocumentBrandingSnapshot.DefaultLogoBasePx, branding.MinistryLogoScale));
                row.ConstantItem(Math.Max(68f, widthPt + 8f)).AlignCenter().AlignMiddle()
                    .MaxWidth(widthPt).MaxHeight(heightPt)
                    .Image(ministryLogoBytes).FitArea();
            }

            // Left column in RTL: School details + optional Institution Logo alongside
            row.RelativeItem(1.1f).AlignLeft().Row(left =>
            {
                left.RelativeItem().AlignLeft().Column(info =>
                {
                    AddNonEmptyLine(info, branding.SchoolName, 9.5f, bold: true, alignLeft: true);
                    if (!string.IsNullOrWhiteSpace(branding.SchoolCode))
                    {
                        AddNonEmptyLine(info, $"ر.م: {branding.SchoolCode.Trim()}", 8.2f, alignLeft: true);
                    }
                    if (!string.IsNullOrWhiteSpace(docYear))
                    {
                        AddNonEmptyLine(info, $"السنة الدراسية: {docYear}", 8.2f, alignLeft: true);
                    }
                    if (!string.IsNullOrWhiteSpace(branding.DocumentRef))
                    {
                        AddNonEmptyLine(info, $"مرجع: {branding.DocumentRef.Trim()}", 8f, alignLeft: true);
                    }
                });

                if (institutionLogoBytes is not null)
                {
                    float widthPt = Math.Min(MaxHeaderLogoWidthPt, ResolvePoints(DocumentBrandingSnapshot.DefaultLogoBasePx, branding.InstitutionLogoScale));
                    float heightPt = Math.Min(MaxHeaderLogoHeightPt, ResolvePoints(DocumentBrandingSnapshot.DefaultLogoBasePx, branding.InstitutionLogoScale));
                    left.ConstantItem(Math.Min(MaxHeaderLogoWidthPt, widthPt + 4f)).PaddingRight(6).AlignCenter().AlignMiddle()
                        .MaxWidth(widthPt).MaxHeight(heightPt)
                        .Image(institutionLogoBytes).FitArea();
                }
            });
        });
    }

    private static void AddNonEmptyLine(ColumnDescriptor column, string? value, float fontSize, bool bold = false, bool alignLeft = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        IContainer item = alignLeft ? column.Item().AlignLeft() : column.Item().AlignRight();
        TextSpanDescriptor span = item.Text(value.Trim()).FontSize(fontSize);
        if (bold)
        {
            span.Bold();
        }
    }

    private static float ResolvePoints(int basePx, int scalePercent) =>
        DocumentBrandingSnapshot.ResolvePixelSize(basePx, scalePercent) * PxToPt;

    private static byte[]? ValidImageBytes(ImmutableArray<byte> bytes) =>
        FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(bytes) is null ? null : bytes.ToArray();
}
