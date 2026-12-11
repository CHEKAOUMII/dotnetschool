using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using PdfColors = QuestPDF.Helpers.Colors;

namespace Pencil2.App.Correspondence.Documents;

public sealed class AbsenceCorrespondencePdfDocument : ISealToggleablePdfDocument
{
    public AbsenceCorrespondencePdfDocument(
        PdfDocumentMetadata metadata,
        AbsenceCorrespondenceDocumentData batch)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Letters.Count == 0)
        {
            throw new ArgumentException("At least one correspondence letter is required.", nameof(batch));
        }

        Metadata = metadata;
        Data = batch;
        int textCharacters = batch.Context.Length
            + batch.Letters.Sum(letter =>
                letter.StudentCode.Length
                + letter.FullName.Length
                + (letter.FamilyName?.Length ?? 0)
                + (letter.Section?.Length ?? 0)
                + letter.LetterType.Length);
        InputSize = new PdfInputSize(batch.Letters.Count, textCharacters);
    }

    public PdfDocumentMetadata Metadata { get; }
    public AbsenceCorrespondenceDocumentData Data { get; }
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new AbsenceCorrespondencePdfDocument(
            Metadata with
            {
                ShowSeal = showSeal,
                Branding = Metadata.Branding?.WithSeal(showSeal),
            },
            Data with
            {
                ShowSeal = showSeal,
                Branding = Metadata.Branding?.WithSeal(showSeal),
            });

    public static PdfDocumentMetadata CreateMetadata(
        AbsenceCorrespondenceDocumentData batch,
        DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        string safeDate = batch.CapturedAt.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return new PdfDocumentMetadata
        {
            Kind = "absence-correspondence",
            Title = "مراسلة المتغيبين",
            SchoolYear = batch.SchoolYear,
            Cycle = batch.CycleLabel,
            Context = batch.Context,
            CapturedAt = batch.CapturedAt,
            SuggestedFileName = $"مراسلات_الغياب_{safeDate}.pdf",
            RowCount = batch.Letters.Count,
            Branding = branding,
            ShowSeal = batch.ShowSeal,
        };
    }

    public void Compose(IDocumentContainer container)
    {
        foreach (AbsenceCorrespondenceLetterData letter in Data.Letters)
        {
            container.Page(page =>
            {
                PdfDocumentTheme.PortraitPage(page, Metadata with { RowCount = null });
                page.Content().Column(column =>
                {
                    ComposeLetter(column, letter);
                    PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
                });
            });
        }
    }

    private static void ComposeLetter(
        ColumnDescriptor column,
        AbsenceCorrespondenceLetterData letter)
    {
        column.Item().PaddingTop(8).AlignCenter()
            .Text(AbsenceCorrespondenceTypes.Label(letter.LetterType))
            .FontSize(18).Bold();
        column.Item().PaddingTop(4).AlignCenter()
            .Text($"بتاريخ: {letter.LetterDate:dd/MM/yyyy}")
            .FontSize(10);

        column.Item().PaddingTop(20).Border(0.5f).BorderColor(PdfColors.Grey.Medium)
            .Background(PdfColors.Grey.Lighten5).Padding(12).Column(details =>
            {
                details.Item().Text($"إلى ولي أمر التلميذ(ة): {letter.FullName}")
                    .FontSize(13).Bold();
                if (!string.IsNullOrWhiteSpace(letter.FamilyName))
                {
                    details.Item().PaddingTop(5)
                        .Text($"الاسم العائلي: {letter.FamilyName}")
                        .FontSize(11);
                }
                details.Item().PaddingTop(5)
                    .Text($"رمز مسار: {letter.StudentCode}")
                    .FontSize(11);
                details.Item().PaddingTop(5)
                    .Text($"القسم: {letter.Section ?? "غير محدد"}")
                    .FontSize(11);
            });

        column.Item().PaddingTop(22).AlignRight().Column(body =>
        {
            foreach (string paragraph in LetterParagraphs(letter))
            {
                body.Item().PaddingBottom(10)
                    .Text(paragraph)
                    .FontSize(12.5f)
                    .LineHeight(1.45f);
            }
        });

        column.Item().PaddingTop(12).Border(0.5f).BorderColor(PdfColors.Grey.Medium)
            .Padding(10).Row(totals =>
            {
                totals.RelativeItem().Column(info =>
                {
                    info.Item().Text("إجمالي ساعات الغياب").Bold();
                    info.Item().AlignCenter().Text(FormatHours(letter.TotalHours)).FontSize(15);
                });
                totals.RelativeItem().Column(info =>
                {
                    info.Item().Text("مبرر").Bold();
                    info.Item().AlignCenter().Text(FormatHours(letter.JustifiedHours)).FontSize(15);
                });
                totals.RelativeItem().Column(info =>
                {
                    info.Item().Text("غير مبرر").Bold();
                    info.Item().AlignCenter().Text(FormatHours(letter.UnjustifiedHours)).FontSize(15);
                });
            });

        column.Item().PaddingTop(34).AlignCenter()
            .Text("وتقبلوا أسمى عبارات التقدير والاحترام.")
            .FontSize(11.5f);
    }

    internal static IReadOnlyList<string> LetterParagraphs(
        AbsenceCorrespondenceLetterData letter)
    {
        if (string.Equals(
            letter.LetterType,
            AbsenceCorrespondenceTypes.Convocation,
            StringComparison.OrdinalIgnoreCase))
        {
            return
            [
                "سلام تام بوجود مولانا الإمام،",
                $"نفيدكم بأن التلميذ(ة) {letter.FullName} سجل(ت) ما مجموعه {FormatHours(letter.TotalHours)} من الغياب خلال السنة الدراسية {letter.SchoolYear}، منها {FormatHours(letter.UnjustifiedHours)} غير مبررة.",
                "نرجو منكم الحضور إلى إدارة المؤسسة في أقرب وقت ممكن للتدارس في وضعية الغياب والاتفاق على ما يلزم من تدابير للمواكبة والانتظام.",
                $"وقد تم توجيه هذا الاستدعاء بعد تجاوز عتبة {FormatHours(letter.MinimumHours)}."
            ];
        }

        return
        [
            "سلام تام بوجود مولانا الإمام،",
            $"نلفت انتباهكم إلى تسجيل التلميذ(ة) {letter.FullName} لما مجموعه {FormatHours(letter.TotalHours)} من الغياب خلال السنة الدراسية {letter.SchoolYear}، منها {FormatHours(letter.UnjustifiedHours)} غير مبررة.",
            "نأمل منكم متابعة مواظبة التلميذ(ة) على الدراسة، وتقديم ما يلزم من وثائق لتبرير الغياب عند الاقتضاء.",
            $"صدرت هذه المراسلة بعد تجاوز عتبة {FormatHours(letter.MinimumHours)}."
        ];
    }

    internal static string FormatHours(double hours) =>
        $"{hours.ToString("0.##", CultureInfo.InvariantCulture)} ساعة";
}

internal static class AbsenceCorrespondenceFlowDocumentBuilder
{
    public static FlowDocument Build(
        AbsenceCorrespondenceDocumentData batch,
        DocumentBrandingSnapshot? branding,
        bool showSeal)
    {
        ArgumentNullException.ThrowIfNull(batch);
        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = FlowDocumentPrintHelper.ResolveDocumentFont(),
            FontSize = 13,
            PageWidth = 793.7,
            PageHeight = 1122.5,
            PagePadding = new Thickness(45),
            ColumnWidth = double.PositiveInfinity,
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
            Background = Brushes.White,
        };

        bool addedPageBreak = false;
        foreach (AbsenceCorrespondenceLetterData letter in batch.Letters)
        {
            if (addedPageBreak)
            {
                document.Blocks.Add(new Paragraph
                {
                    BreakPageBefore = true,
                    Margin = new Thickness(0),
                });
            }

            if (branding is not null)
            {
                FlowDocumentBrandingBuilder.AddLetterhead(
                    document, branding, document.Foreground, letter.SchoolYear);
            }

            AddLetterBlocks(document, letter);

            if (branding is not null)
            {
                // Keep signatures and issue date for printed letters; the seal remains optional.
                FlowDocumentBrandingBuilder.AddApprovalFooter(
                    document, branding, batch.CapturedAt, showSeal, document.Foreground);
            }
            addedPageBreak = true;
        }

        return document;
    }

    private static void AddLetterBlocks(
        FlowDocument document,
        AbsenceCorrespondenceLetterData letter)
    {
        document.Blocks.Add(new Paragraph(new Run(
            AbsenceCorrespondenceTypes.Label(letter.LetterType)))
        {
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 10, 0, 4),
        });
        document.Blocks.Add(new Paragraph(new Run($"بتاريخ: {letter.LetterDate:dd/MM/yyyy}"))
        {
            TextAlignment = TextAlignment.Center,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 16),
        });

        Border details = new()
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 18),
            Background = Brushes.WhiteSmoke,
        };
        StackPanel detailsPanel = new();
        detailsPanel.Children.Add(new TextBlock(new Run($"إلى ولي أمر التلميذ(ة): {letter.FullName}"))
        {
            FontWeight = FontWeights.Bold,
            FontSize = 14,
            TextAlignment = TextAlignment.Right,
        });
        if (!string.IsNullOrWhiteSpace(letter.FamilyName))
        {
            detailsPanel.Children.Add(new TextBlock(new Run($"الاسم العائلي: {letter.FamilyName}"))
            {
                Margin = new Thickness(0, 4, 0, 0),
                FontSize = 12,
                TextAlignment = TextAlignment.Right,
            });
        }
        detailsPanel.Children.Add(new TextBlock(new Run($"رمز مسار: {letter.StudentCode}     القسم: {letter.Section ?? "غير محدد"}"))
        {
            Margin = new Thickness(0, 6, 0, 0),
            FontSize = 12,
            TextAlignment = TextAlignment.Right,
        });
        details.Child = detailsPanel;
        document.Blocks.Add(new BlockUIContainer(details));

        foreach (string paragraph in AbsenceCorrespondencePdfDocument.LetterParagraphs(letter))
        {
            document.Blocks.Add(new Paragraph(new Run(paragraph))
            {
                LineHeight = 30,
                TextAlignment = TextAlignment.Right,
                Margin = new Thickness(0, 0, 0, 8),
            });
        }

        Table totals = new() { CellSpacing = 0, Margin = new Thickness(0, 10, 0, 18) };
        totals.Columns.Add(new TableColumn());
        totals.Columns.Add(new TableColumn());
        totals.Columns.Add(new TableColumn());
        TableRowGroup group = new();
        TableRow row = new();
        row.Cells.Add(TotalCell("إجمالي الغياب", letter.TotalHours));
        row.Cells.Add(TotalCell("مبرر", letter.JustifiedHours));
        row.Cells.Add(TotalCell("غير مبرر", letter.UnjustifiedHours));
        group.Rows.Add(row);
        totals.RowGroups.Add(group);
        document.Blocks.Add(totals);
        document.Blocks.Add(new Paragraph(new Run("وتقبلوا أسمى عبارات التقدير والاحترام."))
        {
            TextAlignment = TextAlignment.Center,
            FontSize = 12,
        });
    }

    private static TableCell TotalCell(string label, double value)
    {
        Paragraph content = new();
        content.Inlines.Add(new Run($"{label}\n")
        {
            FontWeight = FontWeights.Bold,
        });
        content.Inlines.Add(new Run(AbsenceCorrespondencePdfDocument.FormatHours(value)));
        return new TableCell(content)
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(8),
            TextAlignment = TextAlignment.Center,
            Background = Brushes.WhiteSmoke,
        };
    }
}
