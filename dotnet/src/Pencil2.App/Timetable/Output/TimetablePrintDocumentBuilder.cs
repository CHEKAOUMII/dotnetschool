using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable.Output;

public static class TimetablePrintDocumentBuilder
{
    private static readonly string[] StandardDays =
    [
        TimetableDays.Monday,
        TimetableDays.Tuesday,
        TimetableDays.Wednesday,
        TimetableDays.Thursday,
        TimetableDays.Friday,
        TimetableDays.Saturday,
    ];

    public static FlowDocument BuildDocument(TimetablePrintRequest request, DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        TimetablePdfSnapshot snapshot = TimetablePdfSnapshot.Capture(
            request,
            request.CapturedAt ?? TimeProvider.System.GetLocalNow());
        return BuildDocument(snapshot, branding);
    }

    public static FlowDocument BuildDocument(TimetablePdfSnapshot snapshot, DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var document = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
                ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic"),
            FontSize = 11,
            Foreground = Brushes.Black,
            Background = Brushes.White,
            PageWidth = 1122.52,
            PageHeight = 793.70,
            PagePadding = new Thickness(36, 56, 36, 36),
            ColumnWidth = 1050,
        };

        DocumentBrandingSnapshot? effectiveBranding = branding ?? snapshot.Branding;
        if (effectiveBranding is not null)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(
                document,
                effectiveBranding,
                Brushes.Black,
                documentSchoolYear: snapshot.DocumentSchoolYear);
        }

        if (snapshot.Kind == TimetableOutputKind.Redistribution)
        {
            AddRedistribution(document, snapshot);
        }
        else
        {
            AddWeeklySchedule(document, snapshot);
        }

        if (effectiveBranding is not null)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(
                document,
                effectiveBranding,
                snapshot.CapturedAt,
                snapshot.ShowSeal || effectiveBranding.ShowSeal,
                Brushes.Black);
        }

        return document;
    }

    private static void AddHeading(FlowDocument document, TimetablePdfSnapshot snapshot, bool pageBreak)
    {
        string savedStatus = snapshot.HasUnsavedChanges ? "مسودة غير محفوظة" : TimetablePdfSnapshot.SavedVersion;
        string hoursText = snapshot.Kind == TimetableOutputKind.Teacher || snapshot.TotalHours > 0
            ? $" — إجمالي الحصص: {snapshot.TotalHours} ساعة"
            : string.Empty;
        string line2 = $"سنة الوثيقة: {snapshot.DocumentSchoolYear} — السلك: {snapshot.CycleCode} — {savedStatus}{hoursText}";

        var p = new Paragraph
        {
            BreakPageBefore = pageBreak,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
        };
        p.Inlines.Add(new Run(snapshot.Title) { FontWeight = FontWeights.Bold, FontSize = 15 });
        p.Inlines.Add(new LineBreak());
        p.Inlines.Add(new Run(line2) { FontSize = 11, Foreground = Brushes.DarkSlateGray });
        if (!string.IsNullOrWhiteSpace(snapshot.Context))
        {
            p.Inlines.Add(new LineBreak());
            p.Inlines.Add(new Run(snapshot.Context) { FontSize = 10, Foreground = Brushes.DimGray });
        }

        document.Blocks.Add(p);
    }

    private static void AddWeeklySchedule(FlowDocument document, TimetablePdfSnapshot snapshot)
    {
        AddHeading(document, snapshot, false);

        // Main Weekly Timetable Grid: 10 columns (Day, H1..H4 Morning, Midday, H1..H4 Afternoon)
        // 6 Day rows (Monday to Saturday)
        Table table = new() { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 14) };
        table.Columns.Add(new TableColumn { Width = new GridLength(90) }); // Col 0: Day
        for (int i = 0; i < 4; i++)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(108) }); // Morning H1..H4
        }
        table.Columns.Add(new TableColumn { Width = new GridLength(32) }); // Midday
        for (int i = 0; i < 4; i++)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(108) }); // Afternoon H1..H4
        }

        var rowGroup = new TableRowGroup();
        table.RowGroups.Add(rowGroup);

        // Header Row (Row 0): Period numbers and times
        var headerRow = new TableRow { Background = new SolidColorBrush(Color.FromRgb(240, 242, 245)), FontWeight = FontWeights.Bold };
        headerRow.Cells.Add(CreateHeaderCell("اليوم / الفترة"));
        headerRow.Cells.Add(CreateHeaderCell("08:30 - 09:30\n(H1 صباح)"));
        headerRow.Cells.Add(CreateHeaderCell("09:30 - 10:30\n(H2 صباح)"));
        headerRow.Cells.Add(CreateHeaderCell("10:30 - 11:30\n(H3 صباح)"));
        headerRow.Cells.Add(CreateHeaderCell("11:30 - 12:30\n(H4 صباح)"));
        headerRow.Cells.Add(CreateHeaderCell("الزوال"));
        headerRow.Cells.Add(CreateHeaderCell("14:30 - 15:30\n(H1 مساء)"));
        headerRow.Cells.Add(CreateHeaderCell("15:30 - 16:30\n(H2 مساء)"));
        headerRow.Cells.Add(CreateHeaderCell("16:30 - 17:30\n(H3 مساء)"));
        headerRow.Cells.Add(CreateHeaderCell("17:30 - 18:30\n(H4 مساء)"));
        rowGroup.Rows.Add(headerRow);

        // Day Rows: Monday through Saturday
        foreach (string day in StandardDays)
        {
            var morningActivities = snapshot.Activities
                .Where(activity => string.Equals(activity.Day, day, StringComparison.Ordinal)
                    && activity.DayPeriod == DayPeriod.Morning);
            var afternoonActivities = snapshot.Activities
                .Where(activity => string.Equals(activity.Day, day, StringComparison.Ordinal)
                    && activity.DayPeriod == DayPeriod.Afternoon);

            var morningTracks = TimetablePdfDocument.AssignTracks(morningActivities);
            var afternoonTracks = TimetablePdfDocument.AssignTracks(afternoonActivities);
            int dayTrackCount = Math.Max(1, Math.Max(morningTracks.Count, afternoonTracks.Count));

            for (int t = 0; t < dayTrackCount; t++)
            {
                var dayRow = new TableRow();

                // Col 0: Arabic Day Label (added only on row 0 with RowSpan = dayTrackCount)
                if (t == 0)
                {
                    dayRow.Cells.Add(new TableCell(new Paragraph(new Run(day)) { Margin = new Thickness(4), TextAlignment = TextAlignment.Center })
                    {
                        RowSpan = dayTrackCount,
                        BorderBrush = Brushes.Gray,
                        BorderThickness = new Thickness(0.5),
                        Background = new SolidColorBrush(Color.FromRgb(248, 249, 250)),
                        FontWeight = FontWeights.Bold,
                    });
                }

                // Morning slots H1..H4 for track t
                AddTrackHalfDayCells(dayRow, morningTracks, t, snapshot);

                // Midday separator cell (added only on row 0 with RowSpan = dayTrackCount)
                if (t == 0)
                {
                    dayRow.Cells.Add(new TableCell(new Paragraph(new Run("—")) { Margin = new Thickness(1), TextAlignment = TextAlignment.Center })
                    {
                        RowSpan = dayTrackCount,
                        BorderBrush = Brushes.Gray,
                        BorderThickness = new Thickness(0.5),
                        Background = new SolidColorBrush(Color.FromRgb(245, 245, 245)),
                    });
                }

                // Afternoon slots H1..H4 for track t
                AddTrackHalfDayCells(dayRow, afternoonTracks, t, snapshot);

                rowGroup.Rows.Add(dayRow);
            }
        }

        document.Blocks.Add(table);

        // Contextual Summary Tables below the weekly grid (Phase E.3)
        AddContextualSummary(document, snapshot);
    }

    private static void AddTrackHalfDayCells(
        TableRow dayRow,
        IReadOnlyList<IReadOnlyList<TimetablePdfActivity>> tracks,
        int trackIndex,
        TimetablePdfSnapshot snapshot)
    {
        IReadOnlyList<TimetablePdfActivity> trackActs = trackIndex < tracks.Count
            ? tracks[trackIndex]
            : Array.Empty<TimetablePdfActivity>();

        int slot = 1;
        while (slot <= 4)
        {
            TimetablePdfActivity? act = trackActs.FirstOrDefault(activity => activity.StartPeriodIndex == slot);
            if (act is not null)
            {
                int duration = Math.Clamp(act.Duration, 1, 4 - slot + 1);
                string text = snapshot.FormatLessonText(act);
                if (act.HasClash)
                {
                    text += "\n⚠ تعارض";
                }

                var cell = new TableCell(new Paragraph(new Run(text))
                {
                    Margin = new Thickness(3),
                    TextAlignment = TextAlignment.Center,
                })
                {
                    ColumnSpan = duration,
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(0.5),
                    Padding = new Thickness(2),
                    Background = new SolidColorBrush(act.HasClash ? Color.FromRgb(248, 215, 218) : Color.FromRgb(250, 252, 255)),
                };

                dayRow.Cells.Add(cell);
                slot += duration;
            }
            else
            {
                // Empty slot with ColumnSpan = 1
                var cell = new TableCell(new Paragraph(new Run(string.Empty)) { Margin = new Thickness(2) })
                {
                    ColumnSpan = 1,
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(0.5),
                };
                dayRow.Cells.Add(cell);
                slot += 1;
            }
        }
    }

    private static void AddContextualSummary(FlowDocument document, TimetablePdfSnapshot snapshot)
    {
        switch (snapshot.Kind)
        {
            case TimetableOutputKind.Teacher:
                AddTeacherSummary(document, snapshot);
                break;
            case TimetableOutputKind.Class:
                AddClassSummary(document, snapshot);
                break;
            case TimetableOutputKind.Room:
                AddRoomSummary(document, snapshot);
                break;
        }
    }

    private static void AddTeacherSummary(FlowDocument document, TimetablePdfSnapshot snapshot)
    {
        Table table = CreateTable([TimetableAssignmentRoster.TeacherHeading]);
        table.TextAlignment = TextAlignment.Center;
        AddRow(table, [string.Join(" + ", snapshot.TeacherAssignedClasses)]);
        table.RowGroups[0].Rows[1].Cells[0].FlowDirection = FlowDirection.LeftToRight;
        document.Blocks.Add(table);
    }

    private static void AddClassSummary(FlowDocument document, TimetablePdfSnapshot snapshot)
    {
        document.Blocks.Add(new Paragraph(new Run(TimetableAssignmentRoster.ClassHeading))
        {
            FontWeight = FontWeights.Bold,
            FontSize = 12,
            TextAlignment = TextAlignment.Center,
            KeepWithNext = true,
            Margin = new Thickness(0, 8, 0, 4),
        });

        Table table = CreateTable(["المادة", "الأستاذ", "المادة", "الأستاذ", "المادة", "الأستاذ"]);
        table.TextAlignment = TextAlignment.Center;
        for (int column = 0; column < table.Columns.Count; column++)
        {
            table.Columns[column].Width = new GridLength(column % 2 == 0 ? 1 : 2, GridUnitType.Star);
        }
        foreach (var row in TimetableAssignmentRoster.ArrangeColumns(snapshot.ClassAssignments))
        {
            AddRow(table, row.SelectMany(assignment => new[] { assignment.Subject, assignment.Teacher }).ToArray());
        }
        document.Blocks.Add(table);
    }

    private static void AddRoomSummary(FlowDocument document, TimetablePdfSnapshot snapshot)
    {
        document.Blocks.Add(new Paragraph(new Run(snapshot.RoomUtilizationSummary))
        {
            FontWeight = FontWeights.Bold,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 4),
        });

        Table table = CreateTable(["القسم والفوج", "المادة", "الأستاذ", "الحصص الأسبوعية"]);
        foreach (RoomBookingSummaryItem booking in snapshot.RoomBookings)
        {
            AddRow(table,
            [
                booking.ClassGroup,
                booking.Subject,
                booking.Teacher,
                $"{booking.WeeklyHours} ساعة",
            ]);
        }

        document.Blocks.Add(table);
    }

    private static void AddRedistribution(FlowDocument document, TimetablePdfSnapshot snapshot)
    {
        var chunks = snapshot.RedistributionRows.Chunk(10).ToList();
        if (chunks.Count == 0)
        {
            chunks.Add([]);
        }
        for (int index = 0; index < chunks.Count; index++)
        {
            AddHeading(document, snapshot, index > 0);
            Table table = CreateTable(["القسم والمجموعة", "المادة", "الأستاذ الحالي", "الأستاذ المقترح", "الحصص والتوقيت"]);
            foreach (var row in chunks[index])
            {
                AddRow(table,
                [
                    row.FormattedGroup,
                    row.SubjectName,
                    row.OriginalTeacherLabel,
                    row.TargetTeacher,
                    $"{row.WeeklyPeriodsCount} — {string.Join("، ", row.TimeChips)}",
                ]);
            }
            document.Blocks.Add(table);
        }
    }

    private static Table CreateTable(string[] headings)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 6) };
        foreach (string _ in headings)
        {
            table.Columns.Add(new TableColumn());
        }
        table.RowGroups.Add(new TableRowGroup());
        AddRow(table, headings, isHeader: true);
        return table;
    }

    private static TableCell CreateHeaderCell(string text) =>
        new(new Paragraph(new Run(text) { FlowDirection = FlowDirection.LeftToRight }) { Margin = new Thickness(3), TextAlignment = TextAlignment.Center })
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(2),
        };

    private static void AddRow(Table table, string[] values, bool isHeader = false)
    {
        var row = new TableRow();
        if (isHeader)
        {
            row.FontWeight = FontWeights.Bold;
            row.Background = new SolidColorBrush(Color.FromRgb(245, 245, 245));
        }

        foreach (string value in values)
        {
            row.Cells.Add(new TableCell(new Paragraph(new Run(value)) { Margin = new Thickness(3) })
            {
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(0.5),
                Padding = new Thickness(3),
            });
        }
        table.RowGroups[0].Rows.Add(row);
    }
}
