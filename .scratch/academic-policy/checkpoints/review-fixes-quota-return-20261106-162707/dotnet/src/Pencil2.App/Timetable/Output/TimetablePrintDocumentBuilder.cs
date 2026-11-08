using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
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

    public static FlowDocument BuildDocument(TimetablePrintRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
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
            PagePadding = new Thickness(36, 40, 36, 36),
            ColumnWidth = 1050,
        };

        if (request.Kind == TimetableOutputKind.Redistribution)
        {
            AddRedistribution(document, request);
        }
        else
        {
            AddWeeklySchedule(document, request);
        }

        return document;
    }

    private static void AddHeading(FlowDocument document, TimetablePrintRequest request, bool pageBreak, int totalHours = 0)
    {
        string resourcePrefix = request.Kind switch
        {
            TimetableOutputKind.Teacher => "الأستاذ(ة): ",
            TimetableOutputKind.Class => "القسم: ",
            TimetableOutputKind.Room => "القاعة: ",
            _ => string.Empty,
        };

        string resourceName = request.Kind == TimetableOutputKind.Teacher
            ? request.Document.ResolveTeacher(request.ResourceLabel).GetSafeDisplayName()
            : request.ResourceLabel;

        string savedStatus = request.HasUnsavedChanges ? "مسودة غير محفوظة" : "نسخة محفوظة";
        string hoursText = totalHours > 0 ? $" — إجمالي الحصص: {totalHours} ساعة" : string.Empty;

        string line1 = $"{resourcePrefix}{resourceName} — استعمال الزمن الأسبوعي";
        string line2 = $"السنة الدراسية: {request.SchoolYear} — السلك: {request.CycleCode} — {savedStatus}{hoursText}";

        var p = new Paragraph
        {
            BreakPageBefore = pageBreak,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
        };
        p.Inlines.Add(new Run(line1) { FontWeight = FontWeights.Bold, FontSize = 15 });
        p.Inlines.Add(new LineBreak());
        p.Inlines.Add(new Run(line2) { FontSize = 11, Foreground = Brushes.DarkSlateGray });

        document.Blocks.Add(p);
    }

    private static void AddWeeklySchedule(FlowDocument document, TimetablePrintRequest request)
    {
        List<TimetableActivity> activities = request.Document.Activities.Where(a => Matches(a, request)).ToList();
        int totalHours = request.Kind == TimetableOutputKind.Teacher
            ? activities.Sum(a => a.Span.Duration)
            : TimetableGridModel.CalculateRoomUtilization(activities).UniqueOccupiedPeriods;

        AddHeading(document, request, false, totalHours);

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
            var dayActs = activities.Where(a => string.Equals(a.Span.Day, day, StringComparison.Ordinal)).ToList();
            var morningActs = dayActs.Where(a => a.Span.Period == DayPeriod.Morning).ToList();
            var afternoonActs = dayActs.Where(a => a.Span.Period == DayPeriod.Afternoon).ToList();

            var morningTracks = AssignActivitiesToTracks(morningActs);
            var afternoonTracks = AssignActivitiesToTracks(afternoonActs);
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
                AddTrackHalfDayCells(dayRow, morningTracks, t, request);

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
                AddTrackHalfDayCells(dayRow, afternoonTracks, t, request);

                rowGroup.Rows.Add(dayRow);
            }
        }

        document.Blocks.Add(table);

        // Contextual Summary Tables below the weekly grid (Phase E.3)
        AddContextualSummary(document, request, activities, totalHours);
    }

    private static void AddTrackHalfDayCells(
        TableRow dayRow,
        List<List<TimetableActivity>> tracks,
        int trackIndex,
        TimetablePrintRequest request)
    {
        var trackActs = (trackIndex < tracks.Count) ? tracks[trackIndex] : [];

        int slot = 1;
        while (slot <= 4)
        {
            var act = trackActs.FirstOrDefault(a => a.Span.StartPeriodIndex == slot);
            if (act is not null)
            {
                int duration = Math.Clamp(act.Span.Duration, 1, 4 - slot + 1);
                string text = LessonText(act, request.Document, request.Kind);
                bool hasClash = request.Validation?.Violations.Any(violation =>
                    violation.Kind is TimetableViolationKind.TeacherOverlap or TimetableViolationKind.StudentGroupOverlap or TimetableViolationKind.RoomOverlap
                    && (violation.ActivityId == act.Id || violation.ConflictingActivityId == act.Id)) == true;
                if (hasClash)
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
                    Background = new SolidColorBrush(hasClash ? Color.FromRgb(248, 215, 218) : Color.FromRgb(250, 252, 255)),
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

    private static List<List<TimetableActivity>> AssignActivitiesToTracks(List<TimetableActivity> list)
    {
        var sorted = list.OrderBy(a => a.Span.StartPeriodIndex).ThenByDescending(a => a.Span.Duration).ToList();
        var tracks = new List<List<TimetableActivity>>();

        foreach (var act in sorted)
        {
            bool placed = false;
            foreach (var track in tracks)
            {
                if (!track.Any(existing => existing.Span.Overlaps(act.Span)))
                {
                    track.Add(act);
                    placed = true;
                    break;
                }
            }
            if (!placed)
            {
                tracks.Add([act]);
            }
        }

        return tracks;
    }

    private static void AddContextualSummary(
        FlowDocument document,
        TimetablePrintRequest request,
        List<TimetableActivity> activities,
        int totalHours)
    {
        switch (request.Kind)
        {
            case TimetableOutputKind.Teacher:
                AddTeacherSummary(document, activities, totalHours);
                break;
            case TimetableOutputKind.Class:
                AddClassSummary(document, activities, request.Document, totalHours);
                break;
            case TimetableOutputKind.Room:
                AddRoomSummary(document, activities, request.Document, totalHours);
                break;
        }
    }

    private static void AddTeacherSummary(FlowDocument document, List<TimetableActivity> activities, int totalHours)
    {
        document.Blocks.Add(new Paragraph(new Run("الأقسام والمجموعات المسندة للأستاذ"))
        {
            FontWeight = FontWeights.Bold,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 4),
        });

        Table table = CreateTable(["القسم والفوج", "المادة", "القاعة", "الحصص الأسبوعية"]);
        var groups = activities
            .GroupBy(a => (Class: FormatPrintSections(a), Subject: a.Subject.SubjectName, Room: a.Room.OriginalLabel))
            .OrderBy(g => g.Key.Class, StringComparer.OrdinalIgnoreCase);

        foreach (var g in groups)
        {
            AddRow(table,
            [
                g.Key.Class,
                g.Key.Subject,
                string.IsNullOrWhiteSpace(g.Key.Room) ? "—" : g.Key.Room,
                $"{g.Sum(a => a.Span.Duration)} ساعة",
            ]);
        }

        AddRow(table, ["المجموع الكلي", string.Empty, string.Empty, $"{totalHours} ساعة"]);
        document.Blocks.Add(table);
    }

    private static void AddClassSummary(FlowDocument document, List<TimetableActivity> activities, TimetableDocument doc, int totalHours)
    {
        document.Blocks.Add(new Paragraph(new Run("توزيع المواد والأساتذة والقاعات للقسم"))
        {
            FontWeight = FontWeights.Bold,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 4),
        });

        Table table = CreateTable(["المادة", "الأستاذ", "القاعة", "الفوج", "الحصص الأسبوعية"]);
        var groups = activities
            .GroupBy(a => (
                Subject: a.Subject.SubjectName,
                TeacherKey: a.TeacherKey,
                Room: a.Room.OriginalLabel,
                Group: a.StudentGroups.FirstOrDefault(g => !g.IsWholeClass)?.Subgroup ?? "كامل القسم"))
            .OrderBy(g => g.Key.Subject, StringComparer.OrdinalIgnoreCase);

        foreach (var g in groups)
        {
            string teacher = doc.ResolveTeacher(g.Key.TeacherKey).GetSafeDisplayName();
            AddRow(table,
            [
                g.Key.Subject,
                teacher,
                string.IsNullOrWhiteSpace(g.Key.Room) ? "—" : g.Key.Room,
                g.Key.Group,
                $"{g.Sum(a => a.Span.Duration)} ساعة",
            ]);
        }

        AddRow(table, ["المجموع الكلي", string.Empty, string.Empty, string.Empty, $"{totalHours} ساعة"]);
        document.Blocks.Add(table);
    }

    private static void AddRoomSummary(FlowDocument document, List<TimetableActivity> activities, TimetableDocument doc, int totalHours)
    {
        var (occupied, bookings, percentage) = TimetableGridModel.CalculateRoomUtilization(activities);

        document.Blocks.Add(new Paragraph(new Run($"بيانات استغلال القاعة: نسبة الاستغلال {occupied} / 48 ({percentage:F1}%) — الساعات المشغولة: {occupied} ساعة — الحجوزات: {bookings} حجز"))
        {
            FontWeight = FontWeights.Bold,
            FontSize = 12,
            Margin = new Thickness(0, 8, 0, 4),
        });

        Table table = CreateTable(["القسم والفوج", "المادة", "الأستاذ", "الحصص الأسبوعية"]);
        var groups = activities
            .GroupBy(a => (Class: FormatPrintSections(a), Subject: a.Subject.SubjectName, TeacherKey: a.TeacherKey))
            .OrderBy(g => g.Key.Class, StringComparer.OrdinalIgnoreCase);

        foreach (var g in groups)
        {
            string teacher = doc.ResolveTeacher(g.Key.TeacherKey).GetSafeDisplayName();
            AddRow(table,
            [
                g.Key.Class,
                g.Key.Subject,
                teacher,
                $"{g.Sum(a => a.Span.Duration)} ساعة",
            ]);
        }

        document.Blocks.Add(table);
    }

    private static string FormatPrintSections(TimetableActivity activity) =>
        activity.StudentGroups.Count > 0
            ? string.Join(" + ", activity.StudentGroups.Select(g => g.FormattedLabel))
            : activity.StudentsLabel;

    private static bool Matches(TimetableActivity activity, TimetablePrintRequest request) => request.Kind switch
    {
        TimetableOutputKind.Teacher => string.Equals(activity.TeacherKey, request.ResourceLabel, StringComparison.OrdinalIgnoreCase),
        TimetableOutputKind.Class => activity.StudentGroups.Any(g => g.Overlaps(StudentGroupReference.Parse(request.ResourceLabel))),
        TimetableOutputKind.Room => activity.Room.NormalizedKey == RoomIdentity.NormalizeRoomKey(request.ResourceLabel),
        _ => false,
    };

    private static string LessonText(TimetableActivity activity, TimetableDocument document, TimetableOutputKind kind)
    {
        var parts = new List<string> { activity.Subject.SubjectName };

        if (kind != TimetableOutputKind.Class)
        {
            parts.Add(FormatPrintSections(activity));
        }
        else
        {
            parts.AddRange(activity.StudentGroups.Where(group => !group.IsWholeClass)
                .Select(group => group.Subgroup!).Distinct(StringComparer.OrdinalIgnoreCase));
        }

        if (kind != TimetableOutputKind.Teacher)
        {
            string teacher = (activity.Teacher ?? document.ResolveTeacher(activity.TeacherKey)).GetSafeDisplayName();
            if (!string.IsNullOrWhiteSpace(teacher))
            {
                parts.Add(teacher);
            }
        }

        if (kind != TimetableOutputKind.Room && !activity.Room.IsEmpty)
        {
            parts.Add(activity.Room.OriginalLabel);
        }

        if (activity.Span.Duration > 1)
        {
            parts.Add($"{activity.Span.Duration} س");
        }

        return string.Join(" | ", parts);
    }

    private static void AddRedistribution(FlowDocument document, TimetablePrintRequest request)
    {
        var chunks = request.RedistributionRows.Chunk(10).ToList();
        if (chunks.Count == 0)
        {
            chunks.Add([]);
        }
        for (int index = 0; index < chunks.Count; index++)
        {
            AddHeading(document, request, index > 0);
            document.Blocks.Add(new Paragraph(new Run("إعادة توزيع أقسام المادة")) { FontWeight = FontWeights.Bold });
            Table table = CreateTable(["القسم والمجموعة", "المادة", "الأستاذ الحالي", "الأستاذ المقترح", "الحصص والتوقيت"]);
            foreach (var row in chunks[index])
            {
                AddRow(table,
                [
                    row.FormattedGroup,
                    row.SubjectName,
                    row.OriginalTeacherLabel,
                    row.TargetTeacher?.DisplayName ?? row.AssignedTeacherName ?? "—",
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
