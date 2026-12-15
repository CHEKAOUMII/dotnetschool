// M6 staff section: teachers-list print (rebuild plan §6.1: grouped by specialty,
// surplus marks, signature column; D-P FlowDocument). Prints every filtered teacher
// (not just the current page), matching the legacy full-list print.

using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Teachers;

public sealed record TeacherPrintRow(
    string FullName,
    string? Ppr,
    string? Subject,
    string? Cadre,
    string? Grade,
    string? Phone,
    bool IsSurplus);

public sealed record TeacherPrintRequest(
    IReadOnlyList<TeacherPrintRow> Rows,
    string SchoolYear,
    string FilterLabel,
    DateTime PrintedAt)
{
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
    public TeacherListDocumentSnapshot? Snapshot { get; init; }
}

public interface ITeacherListPrintService
{
    Task PrintAsync(TeacherPrintRequest request, CancellationToken ct = default);
}

public sealed class FlowDocumentTeacherListPrintService : ITeacherListPrintService
{
    private static readonly string[] TableHeaders =
        ["#", "ر.ت", "الاسم الكامل", "الإطار", "الدرجة", "الهاتف", "فائض", "التوقيع"];

    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentTeacherListPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(TeacherPrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        TeacherListDocumentSnapshot snapshot = TeacherListDocumentSnapshot.FromPrintRequest(request);
        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            snapshot.ToPdfMetadata(),
            _identityStore,
            ct).ConfigureAwait(true);

        FlowDocument document = BuildDocument(snapshot with { Branding = branding });
        await FlowDocumentPrintHelper.PrintWithDialogAsync(document, TeacherListDocumentSnapshot.DocumentTitle,
            snapshot.ToPdfMetadata() with { Branding = branding }, ct: ct).ConfigureAwait(true);
    }

    internal static FlowDocument BuildDocument(
        TeacherPrintRequest request,
        DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        return BuildDocument(TeacherListDocumentSnapshot.FromPrintRequest(request, branding));
    }

    internal static FlowDocument BuildDocument(TeacherListDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        DocumentBrandingSnapshot? effectiveBranding = snapshot.Branding;
        CultureInfo arabic = FlowDocumentPrintHelper.ArabicCulture;
        string date = FlowDocumentPrintHelper.FormatArabicDate(snapshot.CapturedAt);
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();

        FlowDocument document = FlowDocumentPrintHelper.CreateDocument(font, fontSize: 12, pagePadding: 42);
        FlowDocumentPrintHelper.AddLetterhead(document, effectiveBranding, snapshot.DocumentSchoolYear);

        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            TeacherListDocumentSnapshot.DocumentTitle, 20, FontWeights.Bold, 4));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            snapshot.FilterLabel, 13, FontWeights.Normal, 4));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"سنة الوثيقة: {snapshot.DocumentSchoolYear}   العدد: {snapshot.PrintRows.Length}   التاريخ: {date}",
            10.5, FontWeights.Normal, 10));

        foreach (IGrouping<string, TeacherPrintRow> group in snapshot.PrintRows
            .GroupBy(row => string.IsNullOrWhiteSpace(row.Subject) ? "غير محدد" : row.Subject!.Trim())
            .OrderBy(group => group.Key, StringComparer.Create(arabic, ignoreCase: false)))
        {
            document.Blocks.Add(new Paragraph(new Run($"المادة: {group.Key}  ({group.Count()})"))
            {
                FontFamily = font,
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 10, 0, 4),
            });

            Table table = FlowDocumentPrintHelper.CreateTable(
            [
                FlowDocumentPrintHelper.FixedWidth(32),
                FlowDocumentPrintHelper.FixedWidth(70),
                FlowDocumentPrintHelper.StarWidth(1.6),
                FlowDocumentPrintHelper.FixedWidth(90),
                FlowDocumentPrintHelper.FixedWidth(80),
                FlowDocumentPrintHelper.FixedWidth(100),
                FlowDocumentPrintHelper.FixedWidth(55),
                FlowDocumentPrintHelper.FixedWidth(90),
            ]);

            Thickness cellPadding = new(3, 2, 3, 2);
            FlowDocumentPrintHelper.AddHeaderRow(
                table,
                ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke),
                TableHeaders.Select(text => FlowDocumentPrintHelper.HeaderCell(
                    text, font, fontSize: 9.5, cellPadding: cellPadding)));

            TableRowGroup body = new();
            int index = 1;
            foreach (TeacherPrintRow row in group.OrderBy(item => item.FullName, StringComparer.Create(arabic, false)))
            {
                TableRow tableRow = new();
                tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(index.ToString(CultureInfo.InvariantCulture), font, true, fontSize: 9.5, cellPadding: cellPadding));
                tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.Ppr ?? "—", font, true, fontSize: 9.5, cellPadding: cellPadding));
                tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.FullName, font, false, fontSize: 9.5, cellPadding: cellPadding));
                tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.Cadre ?? "—", font, true, fontSize: 9.5, cellPadding: cellPadding));
                tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.Grade ?? "—", font, true, fontSize: 9.5, cellPadding: cellPadding));
                tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.Phone ?? "—", font, true, fontSize: 9.5, cellPadding: cellPadding));
                tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.IsSurplus ? "فائض" : "", font, true, fontSize: 9.5, cellPadding: cellPadding));
                tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell("", font, true, fontSize: 9.5, cellPadding: cellPadding));
                body.Rows.Add(tableRow);
                index++;
            }

            table.RowGroups.Add(body);
            document.Blocks.Add(table);
        }

        if (effectiveBranding is not null)
        {
            FlowDocumentPrintHelper.AddApprovalFooter(
                document,
                effectiveBranding,
                snapshot.CapturedAt,
                snapshot.ShowSeal,
                includeBrandingShowSeal: true);
        }
        else
        {
            FlowDocumentPrintHelper.AddLegacyFooter(
                document,
                $"تاريخ الطباعة: {date}   برنامج التدبير المدرسي — {snapshot.DocumentSchoolYear}",
                fontSize: 9,
                topMargin: 16,
                foreground: ThemeBrushes.Get("Pencil.TextMuted", Colors.DimGray));
        }

        return document;
    }
}
