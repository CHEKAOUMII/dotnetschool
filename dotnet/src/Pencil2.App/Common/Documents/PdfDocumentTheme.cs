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
    private const float MaxSignatureWidthPt = 96f;
    private const float MaxSignatureHeightPt = 44f;
    private sealed record ScaledImage(byte[] Bytes, float Width, float Height);
    private enum LineWeight { Regular, Bold }
    private enum LineAlignment { Right, Left }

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

        ScaledImage? seal = metadata.ShowSeal
            ? ReadScaledImage(branding.SealBytes,
                DocumentBrandingSnapshot.ResolvePixelSize(DocumentBrandingSnapshot.DefaultSealBasePx, branding.SealScale))
            : null;
        byte[]? signatureBytes = ValidImageBytes(branding.SignatureBytes);
        string cityPrefix = DocumentBrandingFormatter.FormatIssueDateLine(branding, metadata.CapturedAt);
        string directorTitle = DocumentBrandingFormatter.FormatDirectorTitle(branding);

        column.Item().PaddingTop(14).ShowEntire().Column(footer =>
        {
            footer.Item().BorderTop(0.75f).BorderColor(Colors.Grey.Lighten1).PaddingTop(8).Row(row =>
            {
                row.RelativeItem(1).AlignRight().PaddingTop(6).Text(cityPrefix).FontSize(9.5f);

                row.RelativeItem(1).AlignCenter().Element(center =>
                {
                    if (seal is not null)
                    {
                        DrawImage(center, seal);
                    }
                });

                row.RelativeItem(1).AlignLeft().Column(sig =>
                {
                    sig.Item().AlignCenter().Text(directorTitle).FontSize(9.5f).Bold();
                    if (signatureBytes is not null)
                    {
                        var signatureSizePx = DocumentBrandingFormatter.ResolveSignatureSizePx(
                            branding,
                            MaxSignatureWidthPt / PxToPt,
                            MaxSignatureHeightPt / PxToPt);
                        float signatureWidthPt = (float)signatureSizePx.Width * PxToPt;
                        float signatureHeightPt = (float)signatureSizePx.Height * PxToPt;
                        sig.Item().PaddingTop(3).AlignCenter().MaxWidth(signatureWidthPt).MaxHeight(signatureHeightPt)
                            .Image(signatureBytes).FitArea();
                    }

                    string signer = DocumentBrandingFormatter.FormatDirectorName(branding);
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
                    ComposeLetterhead(container, branding, metadata.SchoolYear));
            }

            header.Item().AlignCenter().Text(metadata.Title).FontSize(15).Bold();
            string docYear = (!string.IsNullOrWhiteSpace(metadata.SchoolYear)
                ? metadata.SchoolYear
                : metadata.Branding?.DocumentSchoolYear ?? string.Empty).Trim();
            string yearLine = string.IsNullOrWhiteSpace(docYear) ? "" : $"سنة الوثيقة: {docYear}";
            if (metadata.ShowCaptureDate)
            {
                string timestamp = metadata.CapturedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
                yearLine = yearLine.Length == 0 ? timestamp : $"{yearLine} — {timestamp}";
            }
            if (yearLine.Length > 0)
            {
                header.Item().AlignCenter().Text(yearLine);
            }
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
        if (metadata.ShowPageNumbers)
        {
            page.Footer().PaddingTop(6).AlignCenter().Text(footer =>
            {
                footer.Span("صفحة ");
                footer.CurrentPageNumber();
                footer.Span(" من ");
                footer.TotalPages();
            });
        }
    }

    internal static void ComposeLetterhead(
        IContainer container,
        DocumentBrandingSnapshot branding,
        string schoolYear,
        int? maxMinistryLogoHeightPx = null)
    {
        string docYear = (!string.IsNullOrWhiteSpace(schoolYear) ? schoolYear : branding.DocumentSchoolYear).Trim();
        MinistryLogoImage? ministry = MinistryLogoImage.Read(branding, maxMinistryLogoHeightPx);
        ScaledImage? school = ReadScaledImage(branding.InstitutionLogoBytes,
            DocumentBrandingSnapshot.ResolvePixelSize(DocumentBrandingSnapshot.DefaultLogoBasePx, branding.InstitutionLogoScale));

        container.ContentFromRightToLeft()
            .BorderBottom(0.75f).BorderColor(Colors.Grey.Medium).PaddingBottom(6).Row(row =>
        {
            row.RelativeItem(1.1f).AlignRight().Column(right =>
            {
                AddNonEmptyLine(right, branding.Country, 9f, LineWeight.Bold);
                AddNonEmptyLine(right, branding.Ministry, 8.2f);
                AddNonEmptyLine(right, branding.Academy, 8.2f);
                AddNonEmptyLine(right, branding.Directorate, 8.2f);
            });

            if (ministry is not null)
            {
                var image = new ScaledImage(ministry.GetPdfBytes(),
                    (float)ministry.Size.Width * PxToPt, (float)ministry.Size.Height * PxToPt);
                DrawImage(row.ConstantItem(image.Width + 8).AlignCenter().AlignTop(), image);
            }

            // Large school logos sit above the details to leave room for long school names.
            row.RelativeItem(1.1f).AlignLeft().Element(left =>
            {
                if (school is null)
                {
                    ComposeSchoolDetails(left);
                }
                else if (school.Width > FlowDocumentBrandingBuilder.SideBySideSchoolLogoWidthPx * PxToPt)
                {
                    left.Column(stack =>
                    {
                        DrawImage(stack.Item().AlignLeft().PaddingBottom(4), school);
                        ComposeSchoolDetails(stack.Item());
                    });
                }
                else
                {
                    left.Row(side =>
                    {
                        ComposeSchoolDetails(side.RelativeItem().AlignLeft());
                        DrawImage(side.ConstantItem(school.Width + 6).PaddingRight(6).AlignMiddle(), school);
                    });
                }
            });
        });

        void ComposeSchoolDetails(IContainer target) => target.Column(info =>
        {
            AddNonEmptyLine(info, branding.SchoolName, 9.5f, LineWeight.Bold, LineAlignment.Left);
            if (!string.IsNullOrWhiteSpace(branding.TenantMark))
            {
                // Non-production tenant mark (T28): training/demo documents must
                // never pass as production documents.
                AddNonEmptyLine(info, branding.TenantMark.Trim(), 9f, LineWeight.Bold, LineAlignment.Left);
            }
            if (!string.IsNullOrWhiteSpace(branding.SchoolCode))
            {
                AddNonEmptyLine(info, $"ر.م: {branding.SchoolCode.Trim()}", 8.2f, alignment: LineAlignment.Left);
            }
            if (!string.IsNullOrWhiteSpace(docYear))
            {
                AddNonEmptyLine(info, $"سنة الوثيقة: {docYear}", 8.2f, alignment: LineAlignment.Left);
            }
            if (!string.IsNullOrWhiteSpace(branding.DocumentRef))
            {
                AddNonEmptyLine(info, $"مرجع: {branding.DocumentRef.Trim()}", 8f, alignment: LineAlignment.Left);
            }
        });
    }

    private static ScaledImage? ReadScaledImage(ImmutableArray<byte> bytes, int sizePx)
    {
        if (FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(bytes) is not { } bitmap)
        {
            return null;
        }

        float slotSize = sizePx * PxToPt;
        var size = FlowDocumentBrandingBuilder.FitImage(bitmap, slotSize, slotSize);
        return new ScaledImage(bytes.ToArray(), (float)size.Width, (float)size.Height);
    }

    private static void DrawImage(IContainer container, ScaledImage image) =>
        container.MaxWidth(image.Width).MaxHeight(image.Height).Image(image.Bytes).FitArea();

    private static void AddNonEmptyLine(
        ColumnDescriptor column,
        string? value,
        float fontSize,
        LineWeight weight = LineWeight.Regular,
        LineAlignment alignment = LineAlignment.Right)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        IContainer item = alignment == LineAlignment.Left ? column.Item().AlignLeft() : column.Item().AlignRight();
        TextSpanDescriptor span = item.Text(value.Trim()).FontSize(fontSize);
        if (weight == LineWeight.Bold)
        {
            span.Bold();
        }
    }

    private static byte[]? ValidImageBytes(ImmutableArray<byte> bytes) =>
        FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(bytes) is null ? null : bytes.ToArray();
}
