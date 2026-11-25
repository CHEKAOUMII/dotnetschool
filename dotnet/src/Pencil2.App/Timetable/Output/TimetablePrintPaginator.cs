using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Pencil2.App.Timetable.Output;

/// <summary>Repeats report context on every physical page, including automatic overflow.</summary>
public sealed class TimetablePrintPaginator : DocumentPaginator, IDocumentPaginatorSource
{
    private readonly DocumentPaginator _inner;
    private readonly string _heading;
    private readonly Typeface _typeface;

    public TimetablePrintPaginator(FlowDocument document, TimetablePdfSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _inner = ((IDocumentPaginatorSource)document).DocumentPaginator;
        _typeface = new Typeface(document.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _heading = $"سنة الوثيقة: {snapshot.DocumentSchoolYear} — {snapshot.CycleCode} — {snapshot.ResourceHeading} — {(snapshot.HasUnsavedChanges ? "مسودة غير محفوظة" : TimetablePdfSnapshot.SavedVersion)}";
        if (snapshot.Kind == TimetableOutputKind.Redistribution)
        {
            _heading += "\nالقسم والمجموعة | المادة | الأستاذ الحالي | الأستاذ المقترح | الحصص والتوقيت";
        }
    }

    public TimetablePrintPaginator(FlowDocument document, TimetablePrintRequest request)
        : this(
            document,
            TimetablePdfSnapshot.Capture(
                request ?? throw new ArgumentNullException(nameof(request)),
                request.CapturedAt ?? TimeProvider.System.GetLocalNow()))
    {
    }

    public DocumentPaginator DocumentPaginator => this;
    public override bool IsPageCountValid => _inner.IsPageCountValid;
    public override int PageCount => _inner.PageCount;
    public override Size PageSize { get => _inner.PageSize; set => _inner.PageSize = value; }
    public override IDocumentPaginatorSource Source => this;
    public override void ComputePageCount() => _inner.ComputePageCount();

    public override DocumentPage GetPage(int pageNumber)
    {
        DocumentPage page = _inner.GetPage(pageNumber);
        if (page == DocumentPage.Missing)
        {
            return page;
        }
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(page.Size));
            context.DrawRectangle(new VisualBrush(page.Visual), null, new Rect(page.Size));
            var heading = new FormattedText($"{_heading} — {pageNumber + 1}", CultureInfo.GetCultureInfo("ar"),
                FlowDirection.RightToLeft, _typeface, 11, Brushes.Black, 1)
            {
                MaxTextWidth = Math.Max(1, page.Size.Width - 72),
                TextAlignment = TextAlignment.Center,
            };
            context.DrawText(heading, new Point(36, 12));
        }
        return new DocumentPage(visual, page.Size, page.BleedBox, page.ContentBox);
    }
}
