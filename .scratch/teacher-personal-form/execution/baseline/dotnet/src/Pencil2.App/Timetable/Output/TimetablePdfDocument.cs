using Pencil2.App.Common.Documents;
using Pencil2.Application.Timetable;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Timetable.Output;

public sealed class TimetablePdfDocument : IDocument, ISealToggleablePdfDocument
{
    private static readonly string[] Days = [TimetableDays.Monday, TimetableDays.Tuesday, TimetableDays.Wednesday, TimetableDays.Thursday, TimetableDays.Friday, TimetableDays.Saturday];
    private static readonly string[] RedistributionHeaders = ["القسم والمجموعة", "المادة", "الأستاذ الحالي", "الأستاذ المقترح", "الحصص والتوقيت"];
    private static readonly string[] GridHeaders = ["اليوم / الفترة", "08:30–09:30\n(H1 صباح)", "09:30–10:30\n(H2 صباح)", "10:30–11:30\n(H3 صباح)", "11:30–12:30\n(H4 صباح)", "الزوال", "14:30–15:30\n(H1 مساء)", "15:30–16:30\n(H2 مساء)", "16:30–17:30\n(H3 مساء)", "17:30–18:30\n(H4 مساء)"];
    private readonly TimetablePdfSnapshot snapshot;
    private readonly string? _context;

    public TimetablePdfDocument(TimetablePdfSnapshot snapshot, string? context = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        this.snapshot = snapshot;
        _context = context;
        string resourcePrefix = snapshot.Kind switch
        {
            TimetableOutputKind.Teacher => "الأستاذ(ة): ",
            TimetableOutputKind.Class => "القسم: ",
            TimetableOutputKind.Room => "القاعة: ",
            _ => string.Empty,
        };
        string title = snapshot.Kind == TimetableOutputKind.Redistribution ? "إعادة توزيع أقسام المادة" : $"{resourcePrefix}{snapshot.ResourceHeading} — استعمال الزمن الأسبوعي";
        string capturedContext = string.Join(" — ", new[] { context ?? string.Empty, snapshot.HasUnsavedChanges ? string.Empty : "نسخة محفوظة" }.Where(text => text.Length > 0));
        Metadata = new PdfDocumentMetadata
        {
            Kind = snapshot.Kind.ToString(),
            Title = title,
            SchoolYear = snapshot.SchoolYear,
            Cycle = snapshot.CycleCode,
            Context = capturedContext,
            CapturedAt = snapshot.CapturedAt,
            IsDraft = snapshot.HasUnsavedChanges,
            SuggestedFileName = "timetable.pdf",
            Branding = snapshot.Branding,
            ShowSeal = snapshot.ShowSeal,
        };
        InputSize = snapshot.InputSize with { TextCharacters = snapshot.InputSize.TextCharacters + capturedContext.Length + title.Length };
    }

    public PdfDocumentMetadata Metadata { get; }
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new TimetablePdfDocument(
            snapshot with
            {
                ShowSeal = showSeal,
                Branding = snapshot.Branding?.WithSeal(showSeal),
            },
            _context);

    public static IReadOnlyList<IReadOnlyList<TimetablePdfActivity>> AssignTracks(IEnumerable<TimetablePdfActivity> activities)
    {
        var tracks = new List<List<TimetablePdfActivity>>();
        foreach (var activity in activities.OrderBy(a => a.StartPeriodIndex).ThenByDescending(a => a.Duration))
        {
            var track = tracks.FirstOrDefault(t => t.All(a => a.StartPeriodIndex + a.Duration <= activity.StartPeriodIndex || activity.StartPeriodIndex + activity.Duration <= a.StartPeriodIndex));
            if (track is null)
            {
                track = [];
                tracks.Add(track);
            }
            track.Add(activity);
        }
        return tracks;
    }

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        PdfDocumentTheme.LandscapePage(page, Metadata);
        page.Content().Column(column =>
        {
            if (snapshot.Kind == TimetableOutputKind.Redistribution)
            {
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(c => { for (int i = 0; i < 5; i++) { c.RelativeColumn(); } });
                    table.Header(h => { foreach (string s in RedistributionHeaders) { h.Cell().Element(PdfDocumentTheme.TableHeader).Text(s); } });
                    foreach (var row in snapshot.RedistributionRows)
                    {
                        foreach (string s in new[] { row.FormattedGroup, row.SubjectName, row.OriginalTeacherLabel, row.TargetTeacher, $"{row.WeeklyPeriodsCount} — {string.Join("، ", row.TimeChips)}" }) { table.Cell().Element(PdfDocumentTheme.TableCell).Text(s); }
                    }
                });
            }
            else
            {
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(c => { c.RelativeColumn(); for (int i = 0; i < 4; i++) { c.RelativeColumn(); } c.RelativeColumn(0.35f); for (int i = 0; i < 4; i++) { c.RelativeColumn(); } });
                    table.Header(h => { foreach (string s in GridHeaders) { h.Cell().Element(PdfDocumentTheme.TableHeader).ContentFromLeftToRight().AlignCenter().Text(s); } });
                    uint row = 1;
                    foreach (string day in Days)
                    {
                        var morning = AssignTracks(snapshot.Activities.Where(a => a.Day == day && a.DayPeriod == DayPeriod.Morning));
                        var afternoon = AssignTracks(snapshot.Activities.Where(a => a.Day == day && a.DayPeriod == DayPeriod.Afternoon));
                        int count = Math.Max(1, Math.Max(morning.Count, afternoon.Count));
                        for (int i = 0; i < count; i++)
                        {
                            // A track can continue on a later page; keep its day visible.
                            table.Cell().Row(row + (uint)i).Column(1).Element(PdfDocumentTheme.TableHeader).Text(day);
                            table.Cell().Row(row + (uint)i).Column(6).Element(PdfDocumentTheme.TableCell).Text("—");
                            AddTrack(table, row + (uint)i, 2, i < morning.Count ? morning[i] : []);
                            AddTrack(table, row + (uint)i, 7, i < afternoon.Count ? afternoon[i] : []);
                        }
                        row += (uint)count;
                    }
                });
                AddSummary(column);
            }

            PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
        });
    });

    private void AddTrack(TableDescriptor table, uint row, uint firstColumn, IReadOnlyList<TimetablePdfActivity> track)
    {
        int slot = 1;
        while (slot <= 4)
        {
            var activity = track.FirstOrDefault(a => a.StartPeriodIndex == slot);
            int span = activity is null ? 1 : Math.Clamp(activity.Duration, 1, 5 - slot);
            var cell = table.Cell().Row(row).Column(firstColumn + (uint)slot - 1).ColumnSpan((uint)span).ShowEntire().Element(PdfDocumentTheme.TableCell);
            if (activity is not null)
            {
                cell.Column(c =>
                {
                    c.Item().Text(LessonText(activity));
                    if (activity.HasClash)
                    {
                        c.Item().Row(r => { r.ConstantItem(10).Height(10).Svg(PdfDocumentTheme.WarningSymbolSvg); r.RelativeItem().Text("تعارض"); });
                    }
                });
            }
            slot += span;
        }
    }

    private string LessonText(TimetablePdfActivity a)
    {
        var parts = new List<string> { a.Subject };
        if (snapshot.Kind == TimetableOutputKind.Class)
        {
            parts.AddRange(a.GroupLabels.Select(g => StudentGroupReference.Parse(g).Subgroup).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase));
        }
        else { parts.Add(a.Groups); }
        if (snapshot.Kind != TimetableOutputKind.Teacher) { parts.Add(a.Teacher); }
        if (snapshot.Kind != TimetableOutputKind.Room) { parts.Add(a.Room); }
        if (a.Duration > 1) { parts.Add($"{a.Duration} س"); }
        return string.Join(" | ", parts.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    private void AddSummary(ColumnDescriptor column)
    {
        var activities = snapshot.Activities;
        if (snapshot.Kind == TimetableOutputKind.Teacher)
        {
            column.Item().PaddingTop(8).Text($"إجمالي الحصص: {activities.Sum(activity => activity.Duration)} ساعة");
            column.Item().PaddingTop(8).Text($"الأقسام المسندة: {string.Join("، ", activities.SelectMany(a => a.Classes).Distinct(StringComparer.OrdinalIgnoreCase))}");
        }
        else if (snapshot.Kind == TimetableOutputKind.Class)
        {
            column.Item().PaddingTop(8).Text("المواد والأساتذة").Bold();
            foreach (var pair in activities.Select(a => (a.Subject, a.Teacher)).Distinct()) { column.Item().Text($"{pair.Subject} — {pair.Teacher}"); }
        }
        else if (snapshot.Kind == TimetableOutputKind.Room)
        {
            int occupied = activities.SelectMany(a => Enumerable.Range(a.StartPeriodIndex, Math.Clamp(a.Duration, 1, 5 - a.StartPeriodIndex)).Select(p => (a.Day, a.DayPeriod, p))).Distinct().Count();
            column.Item().PaddingTop(8).Text($"استغلال القاعة: {occupied} / 48 ({occupied / 48.0 * 100:F1}%) — الساعات المشغولة: {occupied} ساعة — الحجوزات: {activities.Length}").Bold();
            foreach (var group in activities.GroupBy(a => (a.Groups, a.Subject, a.Teacher))) { column.Item().Text($"{group.Key.Groups} — {group.Key.Subject} — {group.Key.Teacher} — {group.Sum(a => a.Duration)} ساعة"); }
        }
    }
}

