using System.Collections.Immutable;
using System.Globalization;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Grades.Documents;

public enum ExamPaperTrackingReportMode
{
    FilteredAll = 0,
    PendingOnly = 1,
}

public sealed record ExamPaperTrackingReportRow(
    string TeacherName,
    string SubjectLabel,
    string Section,
    string LevelLabel,
    ImmutableArray<string> ExamStatuses,
    int ExpectedCount,
    int ReceivedCount,
    int PendingCount,
    string Note);

public sealed record ExamPaperTrackingDocumentSelection
{
    public required string DocumentSchoolYear { get; init; }
    public required string CycleCode { get; init; }
    public required string CycleLabel { get; init; }
    public required string Semester { get; init; }
    public required string FilterContext { get; init; }
    public required ExamPaperTrackingReportMode ReportMode { get; init; }
    public required int MaxExamColumns { get; init; }
    public required ExamPaperTrackingKpis Kpis { get; init; }
    public required IReadOnlyList<ExamPaperTrackingRow> Rows { get; init; }
}

public sealed record ExamPaperTrackingDocumentSnapshot(
    ImmutableArray<ExamPaperTrackingReportRow> Rows,
    string DocumentSchoolYear,
    string CycleCode,
    string CycleLabel,
    string Semester,
    string FilterContext,
    ExamPaperTrackingReportMode ReportMode,
    int MaxExamColumns,
    ExamPaperTrackingKpis Kpis,
    DateTimeOffset CapturedAt,
    bool ShowSeal,
    PdfInputSize InputSize,
    DocumentBrandingSnapshot? Branding = null) : IDocumentOutputSnapshot
{
    public const string DocumentKind = "exam-paper-tracking";
    public const string TitleAll = "تتبع تسلم أوراق التحرير";
    public const string TitlePending = "كشف أوراق التحرير المنتظرة";

    public string DocumentTitle => ReportMode == ExamPaperTrackingReportMode.PendingOnly ? TitlePending : TitleAll;
    public string SuggestedFileName => ReportMode == ExamPaperTrackingReportMode.PendingOnly
        ? "exam-paper-tracking-pending.pdf"
        : "exam-paper-tracking.pdf";
    public string SemesterLabel => Semester == "2" ? "الدورة الثانية" : "الدورة الأولى";
    public int RowCount => Rows.Length;

    public static ExamPaperTrackingDocumentSnapshot Capture(
        ExamPaperTrackingDocumentSelection selection,
        DateTimeOffset capturedAt,
        bool showSeal,
        DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(selection.Rows);

        int columns = Math.Clamp(selection.MaxExamColumns, ExamPaperTrackingService.MinDisplayExamColumns, 12);
        List<ExamPaperTrackingRow> targetRows = selection.ReportMode == ExamPaperTrackingReportMode.PendingOnly
            ? selection.Rows.Where(r => r.HasPending).ToList()
            : selection.Rows.ToList();

        ExamPaperTrackingKpis kpis = ExamPaperTrackingService.ComputeKpis(targetRows);

        var rowBuilder = ImmutableArray.CreateBuilder<ExamPaperTrackingReportRow>(targetRows.Count);
        int textChars = 0;

        foreach (ExamPaperTrackingRow source in targetRows)
        {
            var statuses = ImmutableArray.CreateBuilder<string>(columns);
            for (int i = 0; i < columns; i++)
            {
                string statusText = i < source.Cells.Count
                    ? CompactCellLabel(source.Cells[i])
                    : ExamPaperTrackingService.StatusNotRequiredLabel;
                statuses.Add(statusText);
                textChars += statusText.Length;
            }

            string note = source.MissingDataReason ?? string.Empty;
            if (note.Length == 0 && source.Cells.Any(c => c.NeedsReview && !string.IsNullOrWhiteSpace(c.ReviewReason)))
            {
                note = string.Join("؛ ", source.Cells
                    .Where(c => c.NeedsReview && !string.IsNullOrWhiteSpace(c.ReviewReason))
                    .Select(c => c.ReviewReason!));
            }

            var row = new ExamPaperTrackingReportRow(
                TeacherName: string.IsNullOrWhiteSpace(source.TeacherName) ? "—" : source.TeacherName,
                SubjectLabel: string.IsNullOrWhiteSpace(source.SubjectLabel) ? "—" : source.SubjectLabel,
                Section: string.IsNullOrWhiteSpace(source.Section) ? "—" : source.Section,
                LevelLabel: string.IsNullOrWhiteSpace(source.LevelLabel) ? "—" : source.LevelLabel,
                ExamStatuses: statuses.ToImmutable(),
                ExpectedCount: source.RowExpectedCount,
                ReceivedCount: source.RowReceivedCount,
                PendingCount: source.RowPendingCount,
                Note: note);

            rowBuilder.Add(row);
            textChars += row.TeacherName.Length + row.SubjectLabel.Length + row.Section.Length
                + row.LevelLabel.Length + row.Note.Length;
        }

        string title = selection.ReportMode == ExamPaperTrackingReportMode.PendingOnly ? TitlePending : TitleAll;
        textChars += DocumentKind.Length + title.Length + selection.DocumentSchoolYear.Length
            + selection.CycleLabel.Length + selection.FilterContext.Length;

        return new ExamPaperTrackingDocumentSnapshot(
            rowBuilder.ToImmutable(),
            selection.DocumentSchoolYear,
            selection.CycleCode,
            selection.CycleLabel,
            selection.Semester,
            selection.FilterContext,
            selection.ReportMode,
            columns,
            kpis,
            capturedAt,
            showSeal,
            new PdfInputSize(targetRows.Count, textChars),
            branding);
    }

    public PdfDocumentMetadata ToPdfMetadata() => new()
    {
        Kind = DocumentKind,
        Title = DocumentTitle,
        SchoolYear = DocumentSchoolYear,
        Context = $"{SemesterLabel} — {FilterContext}",
        Cycle = CycleLabel,
        CapturedAt = CapturedAt,
        SuggestedFileName = SuggestedFileName,
        RowCount = Rows.Length,
        ShowSeal = ShowSeal,
        Branding = Branding,
    };

    public ExamPaperTrackingPdfDocument ToPdfDocument() => new(this);

    private static string CompactCellLabel(ExamPaperCell cell) =>
        cell.Status switch
        {
            ExamPaperCellStatus.Received when cell.NeedsReview => "متسلم (مراجعة)",
            ExamPaperCellStatus.Received => ExamPaperTrackingService.StatusReceivedLabel,
            ExamPaperCellStatus.Pending => ExamPaperTrackingService.StatusPendingLabel,
            ExamPaperCellStatus.MissingData => ExamPaperTrackingService.StatusMissingDataLabel,
            _ => ExamPaperTrackingService.StatusNotRequiredLabel,
        };
}

public sealed class ExamPaperTrackingPdfDocument : ISealToggleablePdfDocument
{
    public ExamPaperTrackingPdfDocument(ExamPaperTrackingDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Rows.IsDefaultOrEmpty)
        {
            throw new ArgumentException("Rows must not be empty.", nameof(snapshot));
        }

        Snapshot = snapshot;
        Metadata = snapshot.ToPdfMetadata();
    }

    public ExamPaperTrackingDocumentSnapshot Snapshot { get; }
    public PdfDocumentMetadata Metadata { get; }
    public PdfInputSize InputSize => Snapshot.InputSize;
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new ExamPaperTrackingPdfDocument(
            Snapshot with
            {
                ShowSeal = showSeal,
                Branding = Snapshot.Branding?.WithSeal(showSeal),
            });

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        if (Snapshot.MaxExamColumns > 4)
        {
            PdfDocumentTheme.LandscapePage(page, Metadata);
        }
        else
        {
            PdfDocumentTheme.PortraitPage(page, Metadata);
        }

        page.Content().Column(column =>
        {
            column.Item().PaddingBottom(6).Border(0.5f).BorderColor(Colors.Grey.Medium)
                .Background(Colors.Grey.Lighten4).Padding(6).Row(kpi =>
                {
                    kpi.RelativeItem().AlignCenter().Text($"المتوقع: {Snapshot.Kpis.ExpectedCount}").Bold();
                    kpi.RelativeItem().AlignCenter().Text($"المتوصل به: {Snapshot.Kpis.ReceivedCount}").Bold();
                    kpi.RelativeItem().AlignCenter().Text($"في الانتظار: {Snapshot.Kpis.PendingCount}").Bold();
                    kpi.RelativeItem().AlignCenter().Text($"نسبة الإنجاز: {Snapshot.Kpis.CompletionPercent.ToString("0.0", CultureInfo.InvariantCulture)}%");
                    if (Snapshot.Kpis.NeedsReviewCount > 0)
                    {
                        kpi.RelativeItem().AlignCenter().Text($"يحتاج مراجعة: {Snapshot.Kpis.NeedsReviewCount}");
                    }
                });

            column.Item().Table(table =>
            {
                int examCols = Snapshot.MaxExamColumns;
                table.ColumnsDefinition(columns =>
                {
                    columns.RelativeColumn(0.45f); // #
                    columns.RelativeColumn(1.6f);  // Teacher
                    columns.RelativeColumn(1.3f);  // Subject
                    columns.RelativeColumn(0.95f); // Section
                    columns.RelativeColumn(1.1f);  // Level
                    for (int i = 0; i < examCols; i++)
                    {
                        columns.RelativeColumn(0.85f);
                    }
                    columns.RelativeColumn(1.4f);  // Note
                });

                table.Header(header =>
                {
                    header.Cell().Element(PdfDocumentTheme.TableHeader).Text("#");
                    header.Cell().Element(PdfDocumentTheme.TableHeader).Text("الأستاذ");
                    header.Cell().Element(PdfDocumentTheme.TableHeader).Text("المادة");
                    header.Cell().Element(PdfDocumentTheme.TableHeader).Text("القسم");
                    header.Cell().Element(PdfDocumentTheme.TableHeader).Text("المستوى");
                    for (int i = 1; i <= examCols; i++)
                    {
                        header.Cell().Element(PdfDocumentTheme.TableHeader).Text($"ف{i}");
                    }
                    header.Cell().Element(PdfDocumentTheme.TableHeader).Text("ملاحظات");
                });

                for (int i = 0; i < Snapshot.Rows.Length; i++)
                {
                    ExamPaperTrackingReportRow row = Snapshot.Rows[i];
                    table.Cell().Element(PdfDocumentTheme.TableCell).Text((i + 1).ToString(CultureInfo.InvariantCulture));
                    table.Cell().Element(PdfDocumentTheme.TableCell).Text(row.TeacherName);
                    table.Cell().Element(PdfDocumentTheme.TableCell).Text(row.SubjectLabel);
                    table.Cell().Element(PdfDocumentTheme.TableCell).Text(row.Section);
                    table.Cell().Element(PdfDocumentTheme.TableCell).Text(row.LevelLabel);
                    for (int c = 0; c < examCols; c++)
                    {
                        string status = c < row.ExamStatuses.Length ? row.ExamStatuses[c] : "-";
                        table.Cell().Element(PdfDocumentTheme.TableCell).Text(status);
                    }
                    table.Cell().Element(PdfDocumentTheme.TableCell).Text(string.IsNullOrWhiteSpace(row.Note) ? "—" : row.Note);
                }
            });

            PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
        });
    });
}
