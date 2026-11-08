using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable.Output;

public static class TimetablePrintDocumentBuilder
{
    public static FlowDocument BuildDocument(TimetablePrintRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var document = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = (FontFamily?)System.Windows.Application.Current?.TryFindResource("Pencil.FontMain")
                ?? new FontFamily(new Uri("pack://application:,,,/Pencil2.UI;component/Fonts/"), "./#IBM Plex Sans Arabic"),
            FontSize = 12,
            Foreground = Brushes.Black,
            Background = Brushes.White,
            PageWidth = 1122.52,
            PageHeight = 793.70,
            PagePadding = new Thickness(36, 60, 36, 36),
            ColumnWidth = 1050,
        };
        if (request.Kind == TimetableOutputKind.Redistribution)
        {
            AddRedistribution(document, request);
        }
        else
        {
            AddWeek(document, request);
        }
        return document;
    }

    private static void AddHeading(FlowDocument document, TimetablePrintRequest request, bool pageBreak)
    {
        string resource = request.Kind == TimetableOutputKind.Teacher
            ? request.Document.ResolveTeacher(request.ResourceLabel).GetSafeDisplayName() : request.ResourceLabel;
        document.Blocks.Add(new Paragraph(new Run($"السنة الدراسية: {request.SchoolYear} — السلك: {request.CycleCode} — {resource}\n{(request.HasUnsavedChanges ? "مسودة غير محفوظة" : "نسخة محفوظة")}"))
        {
            BreakPageBefore = pageBreak,
            FontWeight = FontWeights.Bold,
            FontSize = 15,
            TextAlignment = TextAlignment.Center,
        });
    }

    private static void AddWeek(FlowDocument document, TimetablePrintRequest request)
    {
        string[] days = ["الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];
        List<TimetableActivity> activities = request.Document.Activities.Where(a => Matches(a, request)).ToList();
        AddHeading(document, request, false);
        Table table = CreateTable(["التوقيت", .. days]);
        foreach (DayPeriod period in new[] { DayPeriod.Morning, DayPeriod.Afternoon })
        {
            for (int slot = 1; slot <= 4; slot++)
            {
                string key = $"H{slot}";
                List<string> cells = [$"{(period == DayPeriod.Morning ? "صباح" : "مساء")}\n{TimetableSlots.SlotLabel(key, period)}"];
                foreach (string day in days)
                {
                    cells.Add(string.Join("\n", activities.Where(a => a.Span.Day == day && a.Span.ContainsSlot(period, key))
                        .Select(a => LessonText(a, request.Document))));
                }
                AddRow(table, cells.ToArray());
            }
        }
        document.Blocks.Add(table);
    }

    private static bool Matches(TimetableActivity activity, TimetablePrintRequest request) => request.Kind switch
    {
        TimetableOutputKind.Teacher => string.Equals(activity.TeacherKey, request.ResourceLabel, StringComparison.OrdinalIgnoreCase),
        TimetableOutputKind.Class => activity.StudentGroups.Any(g => g.Overlaps(StudentGroupReference.Parse(request.ResourceLabel))),
        TimetableOutputKind.Room => activity.Room.NormalizedKey == RoomIdentity.NormalizeRoomKey(request.ResourceLabel),
        _ => false,
    };

    private static string LessonText(TimetableActivity activity, TimetableDocument document) =>
        $"{activity.Subject.SubjectName} | {activity.StudentsLabel} | {(activity.Teacher ?? document.ResolveTeacher(activity.TeacherKey)).GetSafeDisplayName()} | {activity.Room.OriginalLabel}";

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
                AddRow(table, [row.FormattedGroup, row.SubjectName, row.OriginalTeacherLabel,
                    row.TargetTeacher?.DisplayName ?? row.AssignedTeacherName ?? "—",
                    $"{row.WeeklyPeriodsCount} — {string.Join("، ", row.TimeChips)}"]);
            }
            document.Blocks.Add(table);
        }
    }

    private static Table CreateTable(string[] headings)
    {
        var table = new Table { CellSpacing = 0 };
        foreach (string heading in headings)
        {
            table.Columns.Add(new TableColumn());
        }
        table.RowGroups.Add(new TableRowGroup());
        AddRow(table, headings);
        table.RowGroups[0].Rows[0].FontWeight = FontWeights.Bold;
        return table;
    }

    private static void AddRow(Table table, string[] values)
    {
        var row = new TableRow();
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

