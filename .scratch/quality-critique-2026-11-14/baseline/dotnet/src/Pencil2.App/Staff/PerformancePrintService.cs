// M6 staff section: tracking-teachers-performance print (rebuild plan §6.6, D-P:
// FlowDocument). Prints the KPIs, the teacher table, the compensation/support block
// and the inspections/activities list, ending with the director signature line.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.UI.Theming;

namespace Pencil2.App.Staff;

public sealed record PerformancePrintRequest(
    PerformanceAnalysis Analysis,
    string SchoolYear,
    string ContextLabel,
    DateTime PrintedAt)
{
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
}

public interface IPerformancePrintService
{
    Task PrintAsync(PerformancePrintRequest request, CancellationToken ct = default);
}

public sealed class FlowDocumentPerformancePrintService : IPerformancePrintService
{
    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentPerformancePrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(PerformancePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = request.Branding;
        if (branding is null && _identityStore is not null)
        {
            SchoolIdentity identity = await _identityStore.GetAsync(ct).ConfigureAwait(true);
            branding = DocumentBrandingSnapshot.FromIdentity(
                identity,
                documentSchoolYear: request.SchoolYear,
                showSeal: request.ShowSeal);
        }

        FlowDocument document = BuildDocument(request, branding);
        PrintDialog dialog = new();
        if (dialog.ShowDialog() == true)
        {
            document.PageWidth = dialog.PrintableAreaWidth;
            document.PageHeight = dialog.PrintableAreaHeight;
            dialog.PrintDocument(
                ((IDocumentPaginatorSource)document).DocumentPaginator, "متابعة الأداء");
        }
    }

    internal static FlowDocument BuildDocument(
        PerformancePrintRequest request,
        DocumentBrandingSnapshot? branding = null)
    {
        DocumentBrandingSnapshot? effectiveBranding = branding ?? request.Branding;
        PerformanceAnalysis analysis = request.Analysis;
        CultureInfo arabic = CultureInfo.GetCultureInfo("ar-MA");
        string printedAt = request.PrintedAt.ToString("dd/MM/yyyy HH:mm", arabic);
        FontFamily font = (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
            ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic");

        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = 12,
            PagePadding = new Thickness(42),
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
        };

        if (effectiveBranding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document,
                effectiveBranding,
                document.Foreground,
                documentSchoolYear: request.SchoolYear);
        }

        document.Blocks.Add(new Paragraph(new Run("تقرير متابعة أداء الأساتذة"))
        {
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });
        document.Blocks.Add(new Paragraph(new Run(
            $"السنة الدراسية: {request.SchoolYear}    السياق: {request.ContextLabel}"))
        {
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });
        document.Blocks.Add(new Paragraph(new Run(
            $"الأساتذة: {analysis.Rows.Count}    المعدل العام: {Average(analysis):0.00}    " +
            $"نسبة النجاح: {PassRate(analysis):0.0}%    التلاميذ: {analysis.Rows.Sum(row => row.StudentsCount)}"))
        {
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        });

        if (analysis.Rows.Count > 0)
        {
            document.Blocks.Add(SectionHeading("ترتيب الأساتذة", font));
            Table table = NewTable(font, 9,
            [
                "الرتبة", "الأستاذ(ة)", "المادة", "الأقسام", "التلاميذ", "المعدل", "النجاح", "التصنيف", "الفرق",
            ]);
            TableRowGroup body = new();
            foreach (TeacherPerformanceRow row in analysis.Rows.OrderBy(item => item.Rank))
            {
                TableRow tableRow = new();
                tableRow.Cells.Add(BodyCell(row.Rank.ToString(CultureInfo.InvariantCulture), font, true));
                tableRow.Cells.Add(BodyCell(row.TeacherName, font, false));
                tableRow.Cells.Add(BodyCell(row.Subject, font, false));
                tableRow.Cells.Add(BodyCell(row.Sections.Count.ToString(CultureInfo.InvariantCulture), font, true));
                tableRow.Cells.Add(BodyCell(row.StudentsCount.ToString(CultureInfo.InvariantCulture), font, true));
                tableRow.Cells.Add(BodyCell(row.Average.ToString("F2", CultureInfo.InvariantCulture), font, true));
                tableRow.Cells.Add(BodyCell(
                    row.PassRate.ToString("F1", CultureInfo.InvariantCulture) + "%", font, true));
                tableRow.Cells.Add(BodyCell(row.Rating, font, true));
                tableRow.Cells.Add(BodyCell(
                    row.SemesterDiff is { } diff
                        ? diff.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)
                        : "—",
                    font,
                    true));
                body.Rows.Add(tableRow);
            }

            table.RowGroups.Add(body);
            document.Blocks.Add(table);
        }
        else
        {
            document.Blocks.Add(new Paragraph(new Run("لا توجد معطيات تطابق الفلاتر الحالية.")) { FontSize = 11 });
        }

        document.Blocks.Add(SectionHeading("التعويض والدعم", font));
        document.Blocks.Add(new Paragraph(new Run(
            $"نسبة التعويض: {analysis.CompSupport.CompletionPercent}%    " +
            $"قيد الانتظار: {analysis.CompSupport.Pending}    " +
            $"حصص الدعم: {analysis.CompSupport.SupportSessions}    " +
            $"ساعات الدعم: {analysis.CompSupport.SupportHours:0.#}"))
        {
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 2),
        });
        if (analysis.CompSupport.TopSections.Count > 0)
        {
            document.Blocks.Add(new Paragraph(new Run(
                "أكثر الأقسام دعماً: " + string.Join("، ",
                    analysis.CompSupport.TopSections.Select(section =>
                        $"{section.Section} ({section.Average:0.#} س)"))))
            {
                FontSize = 10,
                Margin = new Thickness(0, 0, 0, 4),
                Foreground = ThemeBrushes.Get("Pencil.TextMuted", Colors.DimGray),
            });
        }

        document.Blocks.Add(SectionHeading("الزيارات والأنشطة", font));
        if (analysis.Activities.Count == 0)
        {
            document.Blocks.Add(new Paragraph(new Run("لا توجد زيارات أو أنشطة مسجلة.")) { FontSize = 11 });
        }
        else
        {
            foreach (PerformanceActivityItem activity in analysis.Activities)
            {
                string date = activity.Date?.ToString("dd/MM/yyyy", arabic) ?? "—";
                string kind = activity.Kind == "inspection" ? "زيارة تفتيشية" : "نشاط";
                document.Blocks.Add(new Paragraph(new Run($"• {date} — {kind}: {activity.Title}"))
                {
                    FontSize = 10.5,
                    Margin = new Thickness(0, 0, 0, 2),
                });
            }
        }

        if (effectiveBranding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(
                document,
                effectiveBranding,
                new DateTimeOffset(request.PrintedAt),
                request.ShowSeal || effectiveBranding.ShowSeal,
                document.Foreground);
        }
        else
        {
            Table signature = new() { CellSpacing = 0, Margin = new Thickness(0, 24, 0, 0) };
            signature.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            TableRow signatureRow = new();
            TableCell signatureCell = new(new Paragraph(new Run("المدير(ة)"))
            {
                FontFamily = font,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(24, 8, 24, 8),
            })
            {
                BorderBrush = ThemeBrushes.Get("Pencil.Border", Colors.LightGray),
                BorderThickness = new Thickness(0, 1, 0, 0),
            };
            signatureRow.Cells.Add(signatureCell);
            TableRowGroup signatureGroup = new();
            signatureGroup.Rows.Add(signatureRow);
            signature.RowGroups.Add(signatureGroup);
            document.Blocks.Add(signature);

            document.Blocks.Add(new Paragraph(new Run(
                $"تاريخ الطباعة: {printedAt}   برنامج التدبير المدرسي — {request.SchoolYear}"))
            {
                FontSize = 9,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 16, 0, 0),
                Foreground = ThemeBrushes.Get("Pencil.TextMuted", Colors.DimGray),
            });
        }

        return document;
    }

    private static double Average(PerformanceAnalysis analysis) =>
        analysis.Rows.Count == 0 ? 0 : Math.Round(analysis.Rows.Average(row => row.Average), 2);

    private static double PassRate(PerformanceAnalysis analysis) =>
        analysis.Rows.Count == 0 ? 0 : Math.Round(analysis.Rows.Average(row => row.PassRate), 1);

    private static Paragraph SectionHeading(string text, FontFamily font) =>
        new(new Run(text))
        {
            FontFamily = font,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 12, 0, 4),
        };

    private static Table NewTable(FontFamily font, int columns, IReadOnlyList<string> headers)
    {
        Table table = new() { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 4) };
        for (int i = 0; i < columns; i++)
        {
            table.Columns.Add(new TableColumn
            {
                Width = i is 1 or 2 ? new GridLength(1.4, GridUnitType.Star) : new GridLength(1, GridUnitType.Star),
            });
        }

        TableRow header = new() { Background = ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke) };
        foreach (string text in headers)
        {
            TableCell cell = new(new Paragraph(new Run(text))
            {
                FontFamily = font,
                FontWeight = FontWeights.Bold,
                FontSize = 9.5,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(2),
            });
            StyleCell(cell, header: true);
            header.Cells.Add(cell);
        }

        TableRowGroup group = new();
        group.Rows.Add(header);
        table.RowGroups.Add(group);
        return table;
    }

    private static TableCell BodyCell(string? text, FontFamily font, bool centered)
    {
        TableCell cell = new(new Paragraph(new Run(string.IsNullOrWhiteSpace(text) ? "—" : text))
        {
            FontFamily = font,
            FontSize = 9.5,
            TextAlignment = centered ? TextAlignment.Center : TextAlignment.Right,
            Margin = new Thickness(2),
        });
        StyleCell(cell, header: false);
        return cell;
    }

    private static void StyleCell(TableCell cell, bool header)
    {
        cell.BorderBrush = ThemeBrushes.Get("Pencil.Border", Colors.LightGray);
        cell.BorderThickness = new Thickness(header ? 1 : 0, 0, 1, 1);
        cell.Padding = new Thickness(3, 2, 3, 2);
    }
}
