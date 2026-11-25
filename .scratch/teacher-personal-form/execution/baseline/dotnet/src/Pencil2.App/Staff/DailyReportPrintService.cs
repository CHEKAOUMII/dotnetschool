// M6 staff section: daily-report print (rebuild plan §6.5a, D-P: FlowDocument).
// Official A4 institutional Daily Report covering Teachers, Compensations, Students,
// and Day Log (Activities & Visits), ending with the signature block.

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

public sealed record DailyReportPrintRequest(
    DailyReportDto Report,
    string ContextLabel,
    DateTime PrintedAt)
{
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
}

public interface IDailyReportPrintService
{
    Task PrintAsync(DailyReportPrintRequest request, CancellationToken ct = default);
}

public sealed class FlowDocumentDailyReportPrintService : IDailyReportPrintService
{
    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentDailyReportPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(DailyReportPrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = request.Branding;
        if (branding is null && _identityStore is not null)
        {
            SchoolIdentity identity = await _identityStore.GetAsync(ct).ConfigureAwait(true);
            branding = DocumentBrandingSnapshot.FromIdentity(
                identity,
                documentSchoolYear: request.Report.SchoolYear,
                showSeal: request.ShowSeal);
        }

        FlowDocument document = BuildDocument(request, branding);
        PrintDialog dialog = new();
        if (dialog.ShowDialog() == true)
        {
            document.PageWidth = dialog.PrintableAreaWidth;
            document.PageHeight = dialog.PrintableAreaHeight;
            dialog.PrintDocument(
                ((IDocumentPaginatorSource)document).DocumentPaginator, "التقرير اليومي");
        }
    }

    internal static FlowDocument BuildDocument(
        DailyReportPrintRequest request,
        DocumentBrandingSnapshot? branding = null)
    {
        DocumentBrandingSnapshot? effectiveBranding = branding ?? request.Branding;
        DailyReportDto report = request.Report;
        CultureInfo arabic = CultureInfo.GetCultureInfo("ar-MA");
        string dateText = report.Date.ToString("dd/MM/yyyy", arabic);
        string printedAt = request.PrintedAt.ToString("dd/MM/yyyy HH:mm", arabic);
        string contextText = DailyReportService.FormatCycleLabel(request.ContextLabel);
        int compensatedTodayCount = (report.CompensatedToday ?? []).Count;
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
                documentSchoolYear: report.SchoolYear);
        }

        document.Blocks.Add(new Paragraph(new Run("التقرير اليومي للمؤسسة"))
        {
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });
        document.Blocks.Add(new Paragraph(new Run(
            $"التاريخ: {dateText}    السلك: {contextText}    السنة الدراسية: {report.SchoolYear}"))
        {
            FontSize = 13,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });
        document.Blocks.Add(new Paragraph(new Run(
            $"أساتذة غائبون: {report.AbsentTeachers}    تأخرات: {report.Lates}    ساعات ضائعة: {report.LostHours:0}    " +
            $"حصص معوّضة اليوم: {compensatedTodayCount}    تلاميذ غائبون: {report.AbsentStudents}    " +
            $"أنشطة وزيارات: {report.Tags.Count}"))
        {
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        });

        AddHeading(document, "1. غياب وتأخر الأساتذة والحصص المتضررة", font);
        if (report.Absences.Count == 0)
        {
            AddParagraph(document, "✓ لا توجد غيابات للأساتذة مسجلة في هذا اليوم.", font);
        }
        else
        {
            Table absences = NewTable(font, 5,
                ["الأستاذ(ة)", "المادة", "الحصص والأقسام المتضررة", "السبب", "السلك"]);
            TableRowGroup body = new();
            foreach (DailyReportAbsenceRow row in report.Absences)
            {
                List<DailyReportSessionRow> teacherSessions = report.SessionsNeedingCompensation
                    .Where(s => string.Equals(s.TeacherName, row.TeacherName, StringComparison.Ordinal))
                    .ToList();
                string sessionsSummary = teacherSessions.Count > 0
                    ? string.Join(" · ", teacherSessions.Select(s => $"{s.PeriodSlot} ({s.Section})"))
                    : string.Join("، ", row.AffectedSections);

                TableRow tableRow = new();
                tableRow.Cells.Add(BodyCell(row.TeacherName, font, false));
                tableRow.Cells.Add(BodyCell(row.Subject, font, false));
                tableRow.Cells.Add(BodyCell(sessionsSummary, font, true));
                tableRow.Cells.Add(BodyCell(row.Reason ?? "—", font, false));
                tableRow.Cells.Add(BodyCell(DailyReportService.FormatCycleLabel(row.LinkedCycleLabel), font, true));
                body.Rows.Add(tableRow);
            }

            absences.RowGroups.Add(body);
            document.Blocks.Add(absences);
        }

        if (report.Tardiness.Count > 0)
        {
            AddHeading(document, "تأخرات الأساتذة", font);
            Table lates = NewTable(font, 4, ["الأستاذ(ة)", "وقت الوصول", "المدة", "السبب"]);
            TableRowGroup body = new();
            foreach (DailyReportTardinessRow row in report.Tardiness)
            {
                TableRow tableRow = new();
                tableRow.Cells.Add(BodyCell(row.TeacherName, font, false));
                tableRow.Cells.Add(BodyCell(row.ArrivalTime ?? "—", font, true));
                tableRow.Cells.Add(BodyCell(row.LateDuration is { } minutes ? $"{minutes} دقيقة" : "—", font, true));
                tableRow.Cells.Add(BodyCell(row.Reason ?? "—", font, false));
                body.Rows.Add(tableRow);
            }

            lates.RowGroups.Add(body);
            document.Blocks.Add(lates);
        }

        IReadOnlyList<DailyReportCompensatedSessionRow> compensatedToday = report.CompensatedToday ?? [];
        if (compensatedToday.Count > 0)
        {
            AddHeading(document, "الحصص التعويضية المنجزة اليوم", font);
            Table compTable = NewTable(font, 4, ["الأستاذ(ة)", "القسم", "الحصة", "عن غياب بتاريخ"]);
            TableRowGroup body = new();
            foreach (DailyReportCompensatedSessionRow row in compensatedToday)
            {
                TableRow tableRow = new();
                tableRow.Cells.Add(BodyCell(row.TeacherName, font, false));
                tableRow.Cells.Add(BodyCell(row.Section, font, true));
                tableRow.Cells.Add(BodyCell(
                    string.IsNullOrWhiteSpace(row.PeriodTime) ? row.PeriodSlot : $"{row.PeriodSlot} ({row.PeriodTime})",
                    font, true));
                tableRow.Cells.Add(BodyCell(row.AbsenceDate.ToString("dd/MM/yyyy", arabic), font, true));
                body.Rows.Add(tableRow);
            }

            compTable.RowGroups.Add(body);
            document.Blocks.Add(compTable);
        }

        AddHeading(document, "2. ملخص غياب التلاميذ والحصص اليومي حسب الأقسام", font);
        IReadOnlyList<DailyReportStudentSectionRow> studentSections = report.StudentSections ?? [];
        if (studentSections.Count == 0)
        {
            AddParagraph(document, "✓ لم يُسجّل غياب للتلاميذ في هذا اليوم.", font);
        }
        else
        {
            Table studentsTable = NewTable(font, 5,
                ["القسم", "عدد الغائبين", "غير مبرر (س)", "مبرر (س)", "ملاحظات / حصص غير منجزة"]);
            TableRowGroup body = new();
            foreach (DailyReportStudentSectionRow row in studentSections)
            {
                List<string> notes = [];
                if (row.UnheldSlots.Count > 0)
                {
                    notes.Add($"غير منجزة: {string.Join("، ", row.UnheldSlots)}");
                }

                if (row.FullDayStudents.Count > 0)
                {
                    notes.Add($"يوم كامل: {string.Join("، ", row.FullDayStudents)}");
                }

                TableRow tableRow = new();
                tableRow.Cells.Add(BodyCell(row.Section, font, true));
                tableRow.Cells.Add(BodyCell($"{row.AbsentStudents}", font, true));
                tableRow.Cells.Add(BodyCell($"{row.UnjustifiedHours:0.#}", font, true));
                tableRow.Cells.Add(BodyCell($"{row.JustifiedHours:0.#}", font, true));
                tableRow.Cells.Add(BodyCell(notes.Count == 0 ? "—" : string.Join(" | ", notes), font, false));
                body.Rows.Add(tableRow);
            }

            studentsTable.RowGroups.Add(body);
            document.Blocks.Add(studentsTable);
        }

        AddHeading(document, "3. سجل اليوم (الأنشطة، الزيارات، والوقائع)", font);
        if (report.Tags.Count == 0)
        {
            AddParagraph(document, "لا توجد أنشطة أو زيارات مسجلة في هذا اليوم.", font);
        }
        else
        {
            foreach (DailyReportTagRow tag in report.Tags)
            {
                string time = string.IsNullOrEmpty(tag.EventTime) ? string.Empty : $" [{tag.EventTime}]";
                string title = string.IsNullOrWhiteSpace(tag.Title) ? string.Empty : $" — {tag.Title}";
                string mentions = tag.Mentions.Count == 0
                    ? string.Empty
                    : $"  ({string.Join("، ", tag.Mentions)})";
                document.Blocks.Add(new Paragraph(new Run(
                    $"• {tag.TagLabel}{time}{title}{mentions}"))
                {
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 0, 2),
                });
                if (!string.IsNullOrWhiteSpace(tag.NoteText))
                {
                    document.Blocks.Add(new Paragraph(new Run(tag.NoteText))
                    {
                        FontSize = 10,
                        Margin = new Thickness(16, 0, 0, 6),
                        Foreground = ThemeBrushes.Get("Pencil.TextMuted", Colors.DimGray),
                    });
                }
            }
        }

        Table signature = new() { CellSpacing = 0, Margin = new Thickness(0, 20, 0, 0) };
        signature.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        if (effectiveBranding is null)
        {
            signature.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        }

        TableRow signatureRow = new();
        signatureRow.Cells.Add(SignatureCell("الناظر(ة) / الحارس(ة) العام(ة)", font));
        if (effectiveBranding is null)
        {
            signatureRow.Cells.Add(SignatureCell("المدير(ة)", font));
        }

        TableRowGroup group = new();
        group.Rows.Add(signatureRow);
        signature.RowGroups.Add(group);
        document.Blocks.Add(signature);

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
            document.Blocks.Add(new Paragraph(new Run(
                $"تاريخ الطباعة: {printedAt}   برنامج التدبير المدرسي — {report.SchoolYear}"))
            {
                FontSize = 9,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 16, 0, 0),
                Foreground = ThemeBrushes.Get("Pencil.TextMuted", Colors.DimGray),
            });
        }

        return document;
    }

    private static void AddHeading(FlowDocument document, string text, FontFamily font) =>
        document.Blocks.Add(new Paragraph(new Run(text))
        {
            FontFamily = font,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 12, 0, 4),
        });

    private static void AddParagraph(FlowDocument document, string text, FontFamily font) =>
        document.Blocks.Add(new Paragraph(new Run(text))
        {
            FontFamily = font,
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 4),
        });

    private static Table NewTable(FontFamily font, int columns, IReadOnlyList<string> headers)
    {
        Table table = new() { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 4) };
        for (int i = 0; i < columns; i++)
        {
            table.Columns.Add(new TableColumn
            {
                Width = i == 0 ? new GridLength(1.4, GridUnitType.Star) : new GridLength(1, GridUnitType.Star),
            });
        }

        TableRow header = new() { Background = ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke) };
        foreach (string text in headers)
        {
            TableCell cell = new(new Paragraph(new Run(text))
            {
                FontFamily = font,
                FontWeight = FontWeights.Bold,
                FontSize = 10,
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
            FontSize = 10,
            TextAlignment = centered ? TextAlignment.Center : TextAlignment.Right,
            Margin = new Thickness(2),
        });
        StyleCell(cell, header: false);
        return cell;
    }

    private static TableCell SignatureCell(string text, FontFamily font)
    {
        TableCell cell = new(new Paragraph(new Run(text))
        {
            FontFamily = font,
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(24, 8, 24, 8),
        });
        cell.BorderBrush = ThemeBrushes.Get("Pencil.Border", Colors.LightGray);
        cell.BorderThickness = new Thickness(0, 1, 0, 0);
        return cell;
    }

    private static void StyleCell(TableCell cell, bool header)
    {
        cell.BorderBrush = ThemeBrushes.Get("Pencil.Border", Colors.LightGray);
        cell.BorderThickness = new Thickness(header ? 1 : 0, 0, 1, 1);
        cell.Padding = new Thickness(4, 2, 4, 2);
    }
}
