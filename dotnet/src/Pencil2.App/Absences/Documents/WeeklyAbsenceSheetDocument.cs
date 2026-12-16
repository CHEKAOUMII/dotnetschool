using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.UI.Theming;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using PdfColors = QuestPDF.Helpers.Colors;
using WpfColors = System.Windows.Media.Colors;
using WpfImage = System.Windows.Controls.Image;

namespace Pencil2.App.Absences.Documents;

internal sealed record ProjectedWeeklySlot(
    int OriginalIndex,
    WeeklySlot Slot,
    DayPeriod Period,
    int SlotNumber);

internal sealed record ProjectedPeriodGroup(
    DayPeriod Period,
    string Label,
    IReadOnlyList<ProjectedWeeklySlot> Slots);

internal sealed record ProjectedWeeklyDay(
    int DayPosition,
    string HeaderText,
    IReadOnlyList<ProjectedWeeklySlot> Slots,
    IReadOnlyList<ProjectedPeriodGroup> Periods);

internal sealed class WeeklySheetProjection
{
    private static readonly string[] MoroccanMonths =
    [
        "يناير", "فبراير", "مارس", "أبريل", "ماي", "يونيو",
        "يوليوز", "غشت", "شتنبر", "أكتوبر", "نونبر", "دجنبر"
    ];

    public bool HasSubjects { get; }
    public IReadOnlyList<ProjectedWeeklyDay> Days { get; }
    public IReadOnlyList<ProjectedWeeklySlot> AllSlots { get; }

    private WeeklySheetProjection(
        bool hasSubjects,
        IReadOnlyList<ProjectedWeeklyDay> days,
        IReadOnlyList<ProjectedWeeklySlot> allSlots)
    {
        HasSubjects = hasSubjects;
        Days = days;
        AllSlots = allSlots;
    }

    public static WeeklySheetProjection Build(WeeklyAbsenceSheetData sheet)
    {
        bool hasSubjects = sheet.Slots.Any(slot => !string.IsNullOrWhiteSpace(slot.Subject));

        var indexedByDay = sheet.Slots
            .Select((slot, index) => (Slot: slot, OriginalIndex: index))
            .GroupBy(entry => entry.Slot.DayIndex)
            .OrderBy(group => group.Key)
            .ToList();

        List<ProjectedWeeklyDay> days = [];
        List<ProjectedWeeklySlot> allSlots = [];

        foreach (var dayGroup in indexedByDay)
        {
            var rawDay = dayGroup.ToList();
            List<ProjectedWeeklySlot> daySlots = [];

            for (int posInDay = 0; posInDay < rawDay.Count; posInDay++)
            {
                (WeeklySlot slot, int originalIndex) = rawDay[posInDay];
                if (hasSubjects && string.IsNullOrWhiteSpace(slot.Subject))
                {
                    continue;
                }

                DayPeriod period = slot.SlotNumber > 0
                    ? slot.Period
                    : (posInDay >= 4 ? DayPeriod.Afternoon : DayPeriod.Morning);
                int slotNumber = slot.SlotNumber > 0
                    ? slot.SlotNumber
                    : (sheet.ScheduleMode == WeeklyScheduleMode.Continuous
                        ? posInDay + 1
                        : (posInDay % 4) + 1);

                daySlots.Add(new ProjectedWeeklySlot(originalIndex, slot, period, slotNumber));
            }

            if (daySlots.Count == 0)
            {
                continue;
            }

            List<ProjectedPeriodGroup> periods = BuildPeriodGroups(daySlots, sheet.ScheduleMode);
            string headerText = FormatMoroccanDayDate(daySlots[0].Slot);
            days.Add(new ProjectedWeeklyDay(days.Count, headerText, daySlots, periods));
            allSlots.AddRange(daySlots);
        }

        return new WeeklySheetProjection(hasSubjects, days, allSlots);
    }

    private static List<ProjectedPeriodGroup> BuildPeriodGroups(
        List<ProjectedWeeklySlot> daySlots,
        WeeklyScheduleMode mode)
    {
        if (mode == WeeklyScheduleMode.Continuous)
        {
            string label = daySlots.Count == 1 ? "مستمر" : "التوقيت المستمر";
            return [new ProjectedPeriodGroup(DayPeriod.Morning, label, daySlots)];
        }

        List<ProjectedPeriodGroup> groups = [];
        List<ProjectedWeeklySlot> morning = daySlots.Where(s => s.Period == DayPeriod.Morning).ToList();
        if (morning.Count > 0)
        {
            groups.Add(new ProjectedPeriodGroup(
                DayPeriod.Morning,
                morning.Count == 1 ? "ص" : "الصباح",
                morning));
        }

        List<ProjectedWeeklySlot> afternoon = daySlots.Where(s => s.Period == DayPeriod.Afternoon).ToList();
        if (afternoon.Count > 0)
        {
            groups.Add(new ProjectedPeriodGroup(
                DayPeriod.Afternoon,
                afternoon.Count == 1 ? "م" : "المساء",
                afternoon));
        }

        return groups;
    }

    public static string FormatMoroccanDayDate(WeeklySlot slot)
    {
        string dayName = string.Equals(slot.Day, "الاثنين", StringComparison.Ordinal)
            ? "الإثنين"
            : slot.Day;
        string monthName = MoroccanMonths[slot.Date.Month - 1];
        return $"{dayName} {slot.Date.Day} {monthName}";
    }

    public int CountStudentAbsences(WeeklySheetRow student, WeeklyRecordedAbsenceMode mode)
    {
        if (mode == WeeklyRecordedAbsenceMode.Hide)
        {
            return 0;
        }

        int count = 0;
        foreach (ProjectedWeeklySlot projected in AllSlots)
        {
            if (projected.OriginalIndex < student.SlotCells.Count
                && student.SlotCells[projected.OriginalIndex].IsAbsent)
            {
                count++;
            }
        }
        return count;
    }

    public static int CountSlotAbsences(
        IReadOnlyList<WeeklySheetRow> rows,
        ProjectedWeeklySlot projected,
        WeeklyRecordedAbsenceMode mode)
    {
        if (mode == WeeklyRecordedAbsenceMode.Hide)
        {
            return 0;
        }

        int count = 0;
        foreach (WeeklySheetRow student in rows)
        {
            if (projected.OriginalIndex < student.SlotCells.Count
                && student.SlotCells[projected.OriginalIndex].IsAbsent)
            {
                count++;
            }
        }
        return count;
    }
}

public sealed class WeeklyAbsenceSheetPdfDocument : ISealToggleablePdfDocument
{
    private const string DayStripeHex = "#F1F3F5";
    private const string HeaderGrayHex = "#EDEFF2";
    private const string SummaryGrayHex = "#EAEDF0";
    private const string ShadedAbsenceHex = "#CBD5E1";

    public WeeklyAbsenceSheetPdfDocument(PdfDocumentMetadata metadata, WeeklyAbsenceSheetData sheet)
        : this(metadata, [sheet ?? throw new ArgumentNullException(nameof(sheet))])
    {
    }

    public WeeklyAbsenceSheetPdfDocument(
        PdfDocumentMetadata metadata,
        IReadOnlyList<WeeklyAbsenceSheetData> sheets)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(sheets);
        if (sheets.Count == 0 || sheets.Any(sheet => sheet is null || sheet.IsEmpty))
        {
            throw new ArgumentException("Every weekly sheet must contain at least one student.", nameof(sheets));
        }

        Metadata = metadata;
        Sheets = sheets;
        int totalRows = sheets.Sum(sheet => sheet.Rows.Count);
        int textCharacters = metadata.Title.Length
            + metadata.Context.Length
            + sheets.Sum(sheet => sheet.Section.Length
                + sheet.Slots.Sum(slot =>
                    slot.DayHeader.Length + slot.SlotHeader.Length + slot.Subject.Length)
                + sheet.Rows.Sum(row => row.StudentCode.Length + row.FullName.Length));
        InputSize = new PdfInputSize(totalRows, textCharacters);
    }

    public PdfDocumentMetadata Metadata { get; }
    public IReadOnlyList<WeeklyAbsenceSheetData> Sheets { get; }
    public WeeklyAbsenceSheetData Data => Sheets[0];
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Sheets.Any(sheet => (sheet.Branding ?? Metadata.Branding)?.HasSeal == true);

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new WeeklyAbsenceSheetPdfDocument(
            Metadata with
            {
                ShowSeal = showSeal,
                Branding = Metadata.Branding?.WithSeal(showSeal),
            },
            Sheets.Select(sheet => sheet with
            {
                ShowSeal = showSeal,
                Branding = (sheet.Branding ?? Metadata.Branding)?.WithSeal(showSeal),
            }).ToArray());

    public static IReadOnlyList<byte[]> RenderPreviewPages(
        WeeklyAbsenceSheetData sheet,
        DocumentBrandingSnapshot? branding = null,
        int dpi = 150)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        PdfFontRegistry.EnsureRegistered();
        PdfDocumentMetadata metadata = CreateMetadata(sheet, branding);
        var document = new WeeklyAbsenceSheetPdfDocument(metadata, sheet);
        return document
            .GenerateImages(new QuestPDF.Infrastructure.ImageGenerationSettings { RasterDpi = dpi })
            .ToArray();
    }

    public static PdfDocumentMetadata CreateMetadata(
        WeeklyAbsenceSheetData sheet,
        DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        string section = DocumentFileName.SanitizeSegment(sheet.Section, "sheet");
        string year = DocumentFileName.SanitizeSegment(sheet.SchoolYear, "sheet");
        string level = string.IsNullOrWhiteSpace(sheet.Level)
            ? string.Empty
            : $" — {sheet.Level.Trim()}";
        return new PdfDocumentMetadata
        {
            Kind = "weekly-absence-sheet",
            Title = "ورقة الغياب الأسبوعية",
            SchoolYear = sheet.SchoolYear,
            Cycle = sheet.CycleLabel,
            Context = string.Create(
                CultureInfo.InvariantCulture,
                $"{sheet.Section}{level} — {sheet.WeekStart:dd/MM/yyyy} إلى {sheet.WeekEnd:dd/MM/yyyy}"),
            CapturedAt = sheet.CapturedAt,
            SuggestedFileName = $"ورقة_الغياب_{section}_{sheet.WeekStart:yyyyMMdd}_{year}.pdf",
            RowCount = sheet.Rows.Count,
            Branding = branding,
            ShowSeal = sheet.ShowSeal,
        };
    }

    public static PdfDocumentMetadata CreateBatchMetadata(
        IReadOnlyList<WeeklyAbsenceSheetData> sheets,
        DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        if (sheets.Count == 0)
        {
            throw new ArgumentException("At least one weekly sheet is required.", nameof(sheets));
        }

        if (sheets.Count == 1)
        {
            return CreateMetadata(sheets[0], branding);
        }

        WeeklyAbsenceSheetData first = sheets[0];
        string year = DocumentFileName.SanitizeSegment(first.SchoolYear, "sheet");
        string? singleLevel = sheets
            .Select(s => s.Level?.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() is [var only]
            ? only
            : null;
        string scope = singleLevel is not null
            ? $"جميع أقسام {singleLevel} ({sheets.Count} أقسام)"
            : $"جميع الأقسام ({sheets.Count} أقسام)";
        return new PdfDocumentMetadata
        {
            Kind = "weekly-absence-sheet-batch",
            Title = "ورقة الغياب الأسبوعية",
            SchoolYear = first.SchoolYear,
            Cycle = first.CycleLabel,
            Context = string.Create(
                CultureInfo.InvariantCulture,
                $"{scope} — {first.WeekStart:dd/MM/yyyy} إلى {first.WeekEnd:dd/MM/yyyy}"),
            CapturedAt = first.CapturedAt,
            SuggestedFileName = $"ورقة_الغياب_الأقسام_{first.WeekStart:yyyyMMdd}_{year}.pdf",
            RowCount = sheets.Sum(sheet => sheet.Rows.Count),
            Branding = branding,
            ShowSeal = first.ShowSeal,
        };
    }

    public void Compose(IDocumentContainer container)
    {
        foreach (WeeklyAbsenceSheetData sheet in Sheets)
        {
            ComposeSheetPage(container, sheet);
        }
    }

    private void ComposeSheetPage(IDocumentContainer container, WeeklyAbsenceSheetData sheet)
    {
        WeeklySheetProjection projection = WeeklySheetProjection.Build(sheet);
        int slotCount = projection.AllSlots.Count;
        float rowHeight = sheet.Rows.Count <= 30 ? 15.0f
            : sheet.Rows.Count <= 36 ? 13.6f
            : 12.2f;
        float nameWidth = projection.HasSubjects ? 106f : 96f;
        float notesWidth = projection.HasSubjects ? 46f : 36f;

        container.Page(page =>
        {
            page.Size(QuestPDF.Helpers.PageSizes.A4);
            page.MarginHorizontal(4.5f, Unit.Millimetre);
            page.MarginVertical(4f, Unit.Millimetre);
            page.PageColor(PdfColors.White);
            page.ContentFromRightToLeft();
            page.DefaultTextStyle(style => style
                .FontFamily(PdfDocumentTheme.ArabicFontFamily)
                .FontSize(7.5f)
                .FontColor(PdfColors.Black));

            page.Header().ShowOnce().PaddingBottom(2).Element(c => ComposeCompactHeader(c, sheet));

            page.Content().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    columns.ConstantColumn(18);
                    columns.ConstantColumn(nameWidth);
                    foreach (ProjectedWeeklySlot _ in projection.AllSlots)
                    {
                        columns.RelativeColumn(1);
                    }
                    columns.ConstantColumn(24);
                    columns.ConstantColumn(notesWidth);
                });

                uint headerRows = projection.HasSubjects ? 4u : 3u;
                uint totalColumns = (uint)(slotCount + 4);

                table.Header(header =>
                {
                    header.Cell().Row(1).Column(1).RowSpan(headerRows)
                        .Element(c => OuterHeaderCell(c, isRightEdge: true, isLeftEdge: false))
                        .AlignCenter().AlignMiddle().Text("الرقم").FontSize(6.8f).Bold();

                    header.Cell().Row(1).Column(2).RowSpan(headerRows)
                        .Element(c => OuterHeaderCell(c, isRightEdge: false, isLeftEdge: false, leftBorder: 1.1f))
                        .AlignCenter().AlignMiddle().Text("الاسم الكامل").FontSize(7.2f).Bold();

                    uint currentCol = 3;
                    foreach (ProjectedWeeklyDay day in projection.Days)
                    {
                        uint daySpan = (uint)day.Slots.Count;
                        bool isStripedDay = day.DayPosition % 2 == 1;

                        // Row 1: Day header
                        header.Cell().Row(1).Column(currentCol).ColumnSpan(daySpan)
                            .Element(c => DayGroupHeaderCell(c, isStripedDay))
                            .AlignCenter().AlignMiddle()
                            .Text(day.HeaderText).FontSize(6.4f).Bold().ClampLines(1);

                        // Row 2: Period headers
                        uint periodCol = currentCol;
                        for (int p = 0; p < day.Periods.Count; p++)
                        {
                            ProjectedPeriodGroup periodGroup = day.Periods[p];
                            bool isPeriodEnd = p < day.Periods.Count - 1;
                            bool isDayEnd = p == day.Periods.Count - 1;
                            uint periodSpan = (uint)periodGroup.Slots.Count;

                            header.Cell().Row(2).Column(periodCol).ColumnSpan(periodSpan)
                                .Element(c => SubHeaderCell(c, isStripedDay, isPeriodEnd, isDayEnd, bottomBorder: 0.6f))
                                .AlignCenter().AlignMiddle()
                                .Text(periodGroup.Label)
                                .FontSize(periodSpan == 1 ? 5.8f : 6.1f).Bold().ClampLines(1);

                            periodCol += periodSpan;
                        }

                        // Row 3 & Optional Row 4: Slot numbers & vertical subjects
                        uint slotCol = currentCol;
                        for (int p = 0; p < day.Periods.Count; p++)
                        {
                            ProjectedPeriodGroup periodGroup = day.Periods[p];
                            bool isLastPeriod = p == day.Periods.Count - 1;
                            for (int s = 0; s < periodGroup.Slots.Count; s++)
                            {
                                bool isPeriodEnd = !isLastPeriod && s == periodGroup.Slots.Count - 1;
                                bool isDayEnd = isLastPeriod && s == periodGroup.Slots.Count - 1;
                                ProjectedWeeklySlot slotItem = periodGroup.Slots[s];

                        if (projection.HasSubjects)
                        {
                            header.Cell().Row(3).Column(slotCol)
                                .Element(c => SubHeaderCell(
                                    c,
                                    isStripedDay,
                                    isPeriodEnd,
                                    isDayEnd,
                                    bottomBorder: 0.6f))
                                .AlignCenter().AlignMiddle()
                                .Text(slotItem.SlotNumber.ToString(CultureInfo.InvariantCulture))
                                .FontSize(6.2f).Bold();

                            header.Cell().Row(4).Column(slotCol)
                                .Element(c => SubjectHeaderCell(c, isStripedDay, isPeriodEnd, isDayEnd))
                                .Height(48)
                                .AlignCenter().AlignMiddle()
                                .RotateLayoutCounterclockwise()
                                .Text(slotItem.Slot.Subject.Trim())
                                .FontSize(5.9f).Bold().ClampLines(1);
                        }
                        else
                        {
                            header.Cell().Row(3).Column(slotCol)
                                .Element(c => SubHeaderCell(
                                    c,
                                    isStripedDay,
                                    isPeriodEnd,
                                    isDayEnd,
                                    bottomBorder: 1.0f))
                                .AlignCenter().AlignMiddle()
                                .Text(slotItem.SlotNumber.ToString(CultureInfo.InvariantCulture))
                                .FontSize(6.2f).Bold();
                        }

                        slotCol++;
                    }
                }

                currentCol += daySpan;
            }

            header.Cell().Row(1).Column(totalColumns - 1).RowSpan(headerRows)
                .Element(c => OuterHeaderCell(c, isRightEdge: false, isLeftEdge: false))
                .AlignCenter().AlignMiddle().Text("مجموع\nالغياب").FontSize(6.0f).Bold();

            header.Cell().Row(1).Column(totalColumns).RowSpan(headerRows)
                .Element(c => OuterHeaderCell(c, isRightEdge: false, isLeftEdge: true))
                .AlignCenter().AlignMiddle().Text("ملاحظات").FontSize(6.8f).Bold();
        });

        // Student rows
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            WeeklySheetRow student = sheet.Rows[r];
            bool isFiveGroupEnd = (r + 1) % 5 == 0 || r == sheet.Rows.Count - 1;
            float bottomBorder = isFiveGroupEnd ? 1.0f : 0.35f;

            table.Cell()
                .Element(c => BodyIndexCell(c, rowHeight, bottomBorder))
                .AlignCenter().AlignMiddle()
                .Text(student.OrderNumber.ToString(CultureInfo.InvariantCulture))
                .FontSize(6.5f).Bold();

            table.Cell()
                .Element(c => BodyNameCell(c, rowHeight, bottomBorder))
                .AlignRight().AlignMiddle()
                .Text(student.FullName)
                .FontSize(6.9f).ClampLines(1);

            foreach (ProjectedWeeklyDay day in projection.Days)
            {
                bool isStripedDay = day.DayPosition % 2 == 1;
                for (int p = 0; p < day.Periods.Count; p++)
                {
                    ProjectedPeriodGroup periodGroup = day.Periods[p];
                    bool isLastPeriod = p == day.Periods.Count - 1;
                    for (int s = 0; s < periodGroup.Slots.Count; s++)
                    {
                        bool isPeriodEnd = !isLastPeriod && s == periodGroup.Slots.Count - 1;
                        bool isDayEnd = isLastPeriod && s == periodGroup.Slots.Count - 1;
                        ProjectedWeeklySlot projectedSlot = periodGroup.Slots[s];
                        WeeklySheetCell? cell = projectedSlot.OriginalIndex < student.SlotCells.Count
                            ? student.SlotCells[projectedSlot.OriginalIndex]
                            : null;

                        IContainer target = table.Cell()
                            .Element(c => BodySlotCell(
                                c,
                                rowHeight,
                                isStripedDay,
                                isPeriodEnd,
                                isDayEnd,
                                cell?.IsShaded == true,
                                bottomBorder))
                            .AlignCenter().AlignMiddle();

                        string mark = cell?.DisplayMark ?? string.Empty;
                        if (mark.Length > 0)
                        {
                            target.Text(mark).FontSize(6.2f).Bold();
                        }
                    }
                }
            }

            int weeklyTotal = projection.CountStudentAbsences(student, sheet.RecordedMode);
            table.Cell()
                .Element(c => BodyTrailingCell(c, rowHeight, isLeftEdge: false, bottomBorder))
                .AlignCenter().AlignMiddle()
                .Text(weeklyTotal > 0 ? weeklyTotal.ToString(CultureInfo.InvariantCulture) : string.Empty)
                .FontSize(6.3f).Bold();

            table.Cell()
                .Element(c => BodyTrailingCell(c, rowHeight, isLeftEdge: true, bottomBorder));
        }

        // Bottom summary & signature rows
        AddSlotFooterRow(
            table,
            projection,
            "عدد الغائبين",
            height: 12.5f,
            bottomBorder: 0.6f,
            labelFontSize: 6.6f,
            fillSlotBg: SummaryGrayHex,
            slotTextSelector: slot =>
            {
                int count = WeeklySheetProjection.CountSlotAbsences(sheet.Rows, slot, sheet.RecordedMode);
                return count > 0 ? count.ToString(CultureInfo.InvariantCulture) : string.Empty;
            },
            totalCellText: sheet.RecordedMode == WeeklyRecordedAbsenceMode.Hide
                ? string.Empty
                : FormatGrandTotal(sheet, projection));

        AddDayMergedFooterRow(
            table,
            projection,
            "الموجهون جراء غيابات سابقة",
            height: 36.0f,
            bottomBorder: 0.7f,
            labelFontSize: 6.2f);

        AddSlotFooterRow(
            table,
            projection,
            "توقيع الأستاذ(ة)",
            height: 34.0f,
            bottomBorder: 0.7f,
            labelFontSize: 6.6f,
            fillSlotBg: null,
            slotTextSelector: _ => string.Empty,
            totalCellText: string.Empty);

        AddDayMergedFooterRow(
            table,
            projection,
            "ملاحظات اليوم",
            height: 15.0f,
            bottomBorder: 1.0f,
            labelFontSize: 6.6f);
    });

    page.Footer().PaddingTop(2).Row(footer =>
    {
        string docYear = (!string.IsNullOrWhiteSpace(sheet.SchoolYear)
            ? sheet.SchoolYear
            : Metadata.Branding?.DocumentSchoolYear ?? string.Empty).Trim();
        footer.RelativeItem(1).AlignRight()
            .Text(string.IsNullOrWhiteSpace(docYear) ? string.Empty : $"الموسم الدراسي: {docYear}")
            .FontSize(6.5f).FontColor(PdfColors.Grey.Darken2);
        footer.RelativeItem(1).AlignCenter().Text(text =>
        {
            text.DefaultTextStyle(s => s.FontSize(6.5f).FontColor(PdfColors.Grey.Darken2));
            text.Span("صفحة ");
            text.CurrentPageNumber();
            text.Span(" من ");
            text.TotalPages();
        });
        footer.RelativeItem(1).AlignLeft()
            .Text($"عدد التلاميذ: {sheet.Rows.Count}")
            .FontSize(6.5f).FontColor(PdfColors.Grey.Darken2);
    });
});
}

private static string FormatGrandTotal(WeeklyAbsenceSheetData sheet, WeeklySheetProjection projection)
{
    int sum = sheet.Rows.Sum(row => projection.CountStudentAbsences(row, sheet.RecordedMode));
    return sum > 0 ? sum.ToString(CultureInfo.InvariantCulture) : string.Empty;
}

    private static void AddSlotFooterRow(
        TableDescriptor table,
        WeeklySheetProjection projection,
        string label,
        float height,
        float bottomBorder,
        float labelFontSize,
        string? fillSlotBg,
        Func<ProjectedWeeklySlot, string> slotTextSelector,
        string totalCellText)
    {
        table.Cell().ColumnSpan(2)
            .Element(c => FooterLabelCell(c, height, bottomBorder))
            .AlignCenter().AlignMiddle()
            .Text(label).FontSize(labelFontSize).Bold();

        foreach (ProjectedWeeklyDay day in projection.Days)
        {
            bool isStripedDay = day.DayPosition % 2 == 1;
            for (int p = 0; p < day.Periods.Count; p++)
            {
                ProjectedPeriodGroup periodGroup = day.Periods[p];
                bool isLastPeriod = p == day.Periods.Count - 1;
                for (int s = 0; s < periodGroup.Slots.Count; s++)
                {
                    bool isPeriodEnd = !isLastPeriod && s == periodGroup.Slots.Count - 1;
                    bool isDayEnd = isLastPeriod && s == periodGroup.Slots.Count - 1;
                    ProjectedWeeklySlot slot = periodGroup.Slots[s];
                    string bg = fillSlotBg ?? (isStripedDay ? DayStripeHex : PdfColors.White);

                    IContainer cell = table.Cell()
                        .Element(c => FooterSlotCell(c, height, bg, isPeriodEnd, isDayEnd, bottomBorder))
                        .AlignCenter().AlignMiddle();

                    string value = slotTextSelector(slot);
                    if (value.Length > 0)
                    {
                        cell.Text(value).FontSize(6.2f).Bold();
                    }
                }
            }
        }

        IContainer totalCell = table.Cell()
            .Element(c => FooterTrailingCell(c, height, isLeftEdge: false, fillSlotBg, bottomBorder))
            .AlignCenter().AlignMiddle();
        if (totalCellText.Length > 0)
        {
            totalCell.Text(totalCellText).FontSize(6.2f).Bold();
        }

        table.Cell()
            .Element(c => FooterTrailingCell(c, height, isLeftEdge: true, fillSlotBg, bottomBorder));
    }

    private static void AddDayMergedFooterRow(
        TableDescriptor table,
        WeeklySheetProjection projection,
        string label,
        float height,
        float bottomBorder,
        float labelFontSize)
    {
        table.Cell().ColumnSpan(2)
            .Element(c => FooterLabelCell(c, height, bottomBorder))
            .AlignCenter().AlignMiddle()
            .Text(label).FontSize(labelFontSize).Bold();

        foreach (ProjectedWeeklyDay day in projection.Days)
        {
            string bg = day.DayPosition % 2 == 1 ? DayStripeHex : PdfColors.White;
            table.Cell().ColumnSpan((uint)day.Slots.Count)
                .Element(c => FooterSlotCell(c, height, bg, isPeriodEnd: false, isDayEnd: true, bottomBorder));
        }

        table.Cell()
            .Element(c => FooterTrailingCell(c, height, isLeftEdge: false, null, bottomBorder));
        table.Cell()
            .Element(c => FooterTrailingCell(c, height, isLeftEdge: true, null, bottomBorder));
    }

    private void ComposeCompactHeader(IContainer container, WeeklyAbsenceSheetData sheet)
    {
        DocumentBrandingSnapshot? activeBranding = sheet.Branding ?? Metadata.Branding;
        (_, byte[]? logoBytes) = MinistryLogoImage.GetHorizontalArabicLogo();
        string schoolName = !string.IsNullOrWhiteSpace(activeBranding?.SchoolName)
            ? activeBranding.SchoolName.Trim()
            : "—";
        string level = !string.IsNullOrWhiteSpace(sheet.Level) ? sheet.Level.Trim() : "—";
        string section = !string.IsNullOrWhiteSpace(sheet.Section) ? sheet.Section.Trim() : "—";
        string weekText = string.Create(
            CultureInfo.InvariantCulture,
            $"من {sheet.WeekStart:dd/MM/yyyy} إلى {sheet.WeekEnd:dd/MM/yyyy}");

        container.Column(col =>
        {
            col.Item().Row(row =>
            {
                if (logoBytes is not null)
                {
                    row.RelativeItem(0.36f).AlignRight().AlignMiddle().MaxHeight(26).Image(logoBytes).FitArea();
                }

                row.RelativeItem(logoBytes is not null ? 0.64f : 1f)
                    .PaddingRight(logoBytes is not null ? 8 : 0)
                    .AlignMiddle()
                    .Border(0.9f).BorderColor(PdfColors.Black)
                    .PaddingVertical(3).PaddingHorizontal(8)
                    .AlignCenter()
                    .Text("ورقة الغياب الأسبوعية")
                    .FontSize(13f).Bold();

                if (Metadata.ShowSeal && activeBranding is { HasSeal: true }
                    && FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(activeBranding.SealBytes) is not null)
                {
                    row.ConstantItem(32).AlignCenter().AlignMiddle().MaxHeight(26)
                        .Image(activeBranding.SealBytes.ToArray()).FitArea();
                }
            });

            col.Item().PaddingTop(2).Row(meta =>
            {
                meta.RelativeItem(1).Column(rightCol =>
                {
                    AddMetaPair(rightCol, "المؤسسة", schoolName, boldValue: false);
                    AddMetaPair(rightCol, "المستوى", level, boldValue: false);
                });
                meta.RelativeItem(1).Column(leftCol =>
                {
                    AddMetaPair(leftCol, "القسم", section, boldValue: true);
                    AddMetaPair(leftCol, "الأسبوع", weekText, boldValue: false);
                });
            });
        });

        static void AddMetaPair(ColumnDescriptor col, string label, string value, bool boldValue)
        {
            col.Item().PaddingTop(1).Row(row =>
            {
                row.ConstantItem(46).AlignRight().Text(label).FontSize(7.3f).Bold();
                TextSpanDescriptor span = row.RelativeItem().AlignRight().Text(value).FontSize(7.4f);
                if (boldValue)
                {
                    span.Bold();
                }
            });
        }
    }

    private static IContainer OuterHeaderCell(
        IContainer container,
        bool isRightEdge,
        bool isLeftEdge,
        float leftBorder = 0.5f) =>
        container
            .BorderTop(1.0f).BorderBottom(1.0f)
            .BorderRight(isRightEdge ? 1.1f : 0.4f)
            .BorderLeft(isLeftEdge ? 1.1f : leftBorder)
            .BorderColor(PdfColors.Black)
            .Background(HeaderGrayHex)
            .Padding(1f);

    private static IContainer DayGroupHeaderCell(IContainer container, bool isStripedDay) =>
        container
            .BorderTop(1.0f).BorderBottom(0.6f)
            .BorderRight(0.4f).BorderLeft(1.1f)
            .BorderColor(PdfColors.Black)
            .Background(isStripedDay ? DayStripeHex : HeaderGrayHex)
            .PaddingVertical(1.5f).PaddingHorizontal(1f);

    private static IContainer SubHeaderCell(
        IContainer container,
        bool isStripedDay,
        bool isPeriodEnd,
        bool isDayEnd,
        float bottomBorder) =>
        container
            .BorderTop(0.4f).BorderBottom(bottomBorder)
            .BorderRight(0.35f)
            .BorderLeft(isDayEnd ? 1.1f : isPeriodEnd ? 0.7f : 0.35f)
            .BorderColor(PdfColors.Black)
            .Background(isStripedDay ? DayStripeHex : HeaderGrayHex)
            .PaddingVertical(1f);

    private static IContainer SubjectHeaderCell(
        IContainer container,
        bool isStripedDay,
        bool isPeriodEnd,
        bool isDayEnd) =>
        container
            .BorderTop(0.4f).BorderBottom(1.0f)
            .BorderRight(0.35f)
            .BorderLeft(isDayEnd ? 1.1f : isPeriodEnd ? 0.7f : 0.35f)
            .BorderColor(PdfColors.Black)
            .Background(isStripedDay ? DayStripeHex : PdfColors.White)
            .PaddingVertical(2f).PaddingHorizontal(0.5f);

    private static IContainer BodyIndexCell(IContainer container, float height, float bottomBorder) =>
        container
            .BorderTop(0.35f).BorderRight(1.1f).BorderLeft(0.35f).BorderBottom(bottomBorder)
            .BorderColor(PdfColors.Black)
            .Background(HeaderGrayHex)
            .MinHeight(height)
            .PaddingVertical(0.3f).PaddingHorizontal(1f);

    private static IContainer BodyNameCell(IContainer container, float height, float bottomBorder) =>
        container
            .BorderTop(0.35f).BorderRight(0.35f).BorderLeft(1.1f).BorderBottom(bottomBorder)
            .BorderColor(PdfColors.Black)
            .Background(PdfColors.White)
            .MinHeight(height)
            .PaddingVertical(0.3f).PaddingHorizontal(3f);

    private static IContainer BodySlotCell(
        IContainer container,
        float height,
        bool isStripedDay,
        bool isPeriodEnd,
        bool isDayEnd,
        bool isShadedAbsence,
        float bottomBorder)
    {
        string bg = isShadedAbsence
            ? ShadedAbsenceHex
            : isStripedDay ? DayStripeHex : PdfColors.White;

        return container
            .BorderTop(0.35f).BorderRight(0.35f)
            .BorderLeft(isDayEnd ? 1.1f : isPeriodEnd ? 0.7f : 0.35f)
            .BorderBottom(bottomBorder)
            .BorderColor(PdfColors.Black)
            .Background(bg)
            .MinHeight(height)
            .Padding(0.2f);
    }

    private static IContainer BodyTrailingCell(
        IContainer container,
        float height,
        bool isLeftEdge,
        float bottomBorder) =>
        container
            .BorderTop(0.35f).BorderRight(0.35f)
            .BorderLeft(isLeftEdge ? 1.1f : 0.4f)
            .BorderBottom(bottomBorder)
            .BorderColor(PdfColors.Black)
            .Background(PdfColors.White)
            .MinHeight(height)
            .Padding(0.3f);

    private static IContainer FooterLabelCell(IContainer container, float height, float bottomBorder) =>
        container
            .BorderTop(0.4f).BorderRight(1.1f).BorderLeft(1.1f).BorderBottom(bottomBorder)
            .BorderColor(PdfColors.Black)
            .Background(SummaryGrayHex)
            .MinHeight(height)
            .PaddingVertical(1f).PaddingHorizontal(3f);

    private static IContainer FooterSlotCell(
        IContainer container,
        float height,
        string bg,
        bool isPeriodEnd,
        bool isDayEnd,
        float bottomBorder) =>
        container
            .BorderTop(0.4f).BorderRight(0.35f)
            .BorderLeft(isDayEnd ? 1.1f : isPeriodEnd ? 0.7f : 0.35f)
            .BorderBottom(bottomBorder)
            .BorderColor(PdfColors.Black)
            .Background(bg)
            .MinHeight(height)
            .Padding(0.3f);

    private static IContainer FooterTrailingCell(
        IContainer container,
        float height,
        bool isLeftEdge,
        string? bg,
        float bottomBorder) =>
        container
            .BorderTop(0.4f).BorderRight(0.35f)
            .BorderLeft(isLeftEdge ? 1.1f : 0.4f)
            .BorderBottom(bottomBorder)
            .BorderColor(PdfColors.Black)
            .Background(bg ?? PdfColors.White)
            .MinHeight(height)
            .Padding(0.3f);
}

internal static class WeeklyAbsenceSheetFlowDocumentBuilder
{
    private static readonly SolidColorBrush DayStripeBrush = CreateFrozenBrush(0xF1, 0xF3, 0xF5);
    private static readonly SolidColorBrush HeaderGrayBrush = CreateFrozenBrush(0xED, 0xEF, 0xF2);
    private static readonly SolidColorBrush SummaryGrayBrush = CreateFrozenBrush(0xEA, 0xED, 0xF0);

    public static FlowDocument Build(
        WeeklyAbsenceSheetData sheet,
        DocumentBrandingSnapshot? branding,
        bool showSeal)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        return BuildBatch([sheet], branding, showSeal);
    }

    public static FlowDocument BuildBatch(
        IReadOnlyList<WeeklyAbsenceSheetData> sheets,
        DocumentBrandingSnapshot? branding,
        bool showSeal)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        if (sheets.Count == 0)
        {
            throw new ArgumentException("At least one weekly sheet is required.", nameof(sheets));
        }

        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();
        FlowDocument document = new()
        {
            FlowDirection = FlowDirection.RightToLeft,
            FontFamily = font,
            FontSize = 7,
            PageWidth = 793.7,
            PageHeight = 1122.5,
            PagePadding = new Thickness(16),
            ColumnWidth = double.PositiveInfinity,
            Foreground = ThemeBrushes.Get("Pencil.Print.Text", SystemColors.WindowTextColor),
            Background = Brushes.White,
        };

        for (int index = 0; index < sheets.Count; index++)
        {
            WeeklyAbsenceSheetData sheet = sheets[index];
            Section pageSection = new();
            if (index > 0)
            {
                pageSection.BreakPageBefore = true;
            }

            AppendSheetBlocks(pageSection.Blocks, sheet, (sheet.Branding ?? branding)?.WithSeal(showSeal), font);
            document.Blocks.Add(pageSection);
        }

        return document;
    }

    private static void AppendSheetBlocks(
        BlockCollection blocks,
        WeeklyAbsenceSheetData sheet,
        DocumentBrandingSnapshot? branding,
        FontFamily font)
    {
        WeeklySheetProjection projection = WeeklySheetProjection.Build(sheet);
        blocks.Add(BuildCompactHeader(sheet, branding, font));

        Table table = new() { CellSpacing = 0, FontSize = 6, Margin = new Thickness(0, 3, 0, 2) };
        table.Columns.Add(new TableColumn { Width = new GridLength(22) });
        table.Columns.Add(new TableColumn { Width = new GridLength(projection.HasSubjects ? 124 : 112) });
        foreach (ProjectedWeeklySlot _ in projection.AllSlots)
        {
            table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
        }
        table.Columns.Add(new TableColumn { Width = new GridLength(28) });
        table.Columns.Add(new TableColumn { Width = new GridLength(projection.HasSubjects ? 54 : 42) });

        TableRowGroup rows = new();
        int headerRows = projection.HasSubjects ? 4 : 3;

        // Row 1: Outer spanned columns + Day headers
        TableRow dayRow = new();
        dayRow.Cells.Add(BuildCell("الرقم", header: true, font, center: true,
            borderThickness: new Thickness(0.4, 1.0, 1.1, 1.0), background: HeaderGrayBrush,
            fontSize: 6.5, rowSpan: headerRows));
        dayRow.Cells.Add(BuildCell("الاسم الكامل", header: true, font, center: true,
            borderThickness: new Thickness(1.1, 1.0, 0.4, 1.0), background: HeaderGrayBrush,
            fontSize: 7.0, rowSpan: headerRows));
        foreach (ProjectedWeeklyDay day in projection.Days)
        {
            Brush dayBg = day.DayPosition % 2 == 1 ? DayStripeBrush : HeaderGrayBrush;
            dayRow.Cells.Add(BuildCell(day.HeaderText, header: true, font, center: true,
                borderThickness: new Thickness(1.1, 1.0, 0.4, 0.6), background: dayBg,
                fontSize: 6.0, columnSpan: day.Slots.Count));
        }
        dayRow.Cells.Add(BuildCell("مجموع\nالغياب", header: true, font, center: true,
            borderThickness: new Thickness(0.4, 1.0, 0.4, 1.0), background: HeaderGrayBrush,
            fontSize: 5.8, rowSpan: headerRows));
        dayRow.Cells.Add(BuildCell("ملاحظات", header: true, font, center: true,
            borderThickness: new Thickness(1.1, 1.0, 0.4, 1.0), background: HeaderGrayBrush,
            fontSize: 6.5, rowSpan: headerRows));
        rows.Rows.Add(dayRow);

        // Row 2: Period headers
        TableRow periodRow = new();
        foreach (ProjectedWeeklyDay day in projection.Days)
        {
            Brush dayBg = day.DayPosition % 2 == 1 ? DayStripeBrush : HeaderGrayBrush;
            for (int p = 0; p < day.Periods.Count; p++)
            {
                ProjectedPeriodGroup periodGroup = day.Periods[p];
                bool isPeriodEnd = p < day.Periods.Count - 1;
                bool isDayEnd = p == day.Periods.Count - 1;
                periodRow.Cells.Add(BuildCell(periodGroup.Label, header: true, font, center: true,
                    borderThickness: new Thickness(isDayEnd ? 1.1 : isPeriodEnd ? 0.7 : 0.35, 0.4, 0.35, 0.6),
                    background: dayBg,
                    fontSize: periodGroup.Slots.Count == 1 ? 5.5 : 5.8,
                    columnSpan: periodGroup.Slots.Count));
            }
        }
        rows.Rows.Add(periodRow);

        // Row 3: Slot numbers
        double slotBottom = projection.HasSubjects ? 0.6 : 1.0;
        TableRow slotNumRow = new();
        foreach (ProjectedWeeklyDay day in projection.Days)
        {
            Brush dayBg = day.DayPosition % 2 == 1 ? DayStripeBrush : HeaderGrayBrush;
            for (int p = 0; p < day.Periods.Count; p++)
            {
                ProjectedPeriodGroup periodGroup = day.Periods[p];
                bool isLastPeriod = p == day.Periods.Count - 1;
                for (int s = 0; s < periodGroup.Slots.Count; s++)
                {
                    bool isPeriodEnd = !isLastPeriod && s == periodGroup.Slots.Count - 1;
                    bool isDayEnd = isLastPeriod && s == periodGroup.Slots.Count - 1;
                    slotNumRow.Cells.Add(BuildCell(
                        periodGroup.Slots[s].SlotNumber.ToString(CultureInfo.InvariantCulture),
                        header: true, font, center: true,
                        borderThickness: new Thickness(isDayEnd ? 1.1 : isPeriodEnd ? 0.7 : 0.35, 0.4, 0.35, slotBottom),
                        background: dayBg,
                        fontSize: 6.0));
                }
            }
        }
        rows.Rows.Add(slotNumRow);

        // Optional Row 4: Vertical subjects
        if (projection.HasSubjects)
        {
            TableRow subjectRow = new();
            foreach (ProjectedWeeklyDay day in projection.Days)
            {
                Brush dayBg = day.DayPosition % 2 == 1 ? DayStripeBrush : Brushes.White;
                for (int p = 0; p < day.Periods.Count; p++)
                {
                    ProjectedPeriodGroup periodGroup = day.Periods[p];
                    bool isLastPeriod = p == day.Periods.Count - 1;
                    for (int s = 0; s < periodGroup.Slots.Count; s++)
                    {
                        bool isPeriodEnd = !isLastPeriod && s == periodGroup.Slots.Count - 1;
                        bool isDayEnd = isLastPeriod && s == periodGroup.Slots.Count - 1;
                        string subject = periodGroup.Slots[s].Slot.Subject.Trim();
                        var rotated = new TextBlock(new Run(subject))
                        {
                            FontFamily = font,
                            FontSize = 6.0,
                            FontWeight = FontWeights.Bold,
                            LayoutTransform = new RotateTransform(-90),
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                            VerticalAlignment = System.Windows.VerticalAlignment.Center,
                        };
                        var container = new BlockUIContainer(rotated)
                        {
                            Margin = new Thickness(0),
                        };
                        subjectRow.Cells.Add(new TableCell(container)
                        {
                            BorderBrush = Brushes.Black,
                            BorderThickness = new Thickness(isDayEnd ? 1.1 : isPeriodEnd ? 0.7 : 0.35, 0.4, 0.35, 1.0),
                            Padding = new Thickness(1, 3, 1, 3),
                            Background = dayBg,
                        });
                    }
                }
            }
            rows.Rows.Add(subjectRow);
        }

        // Student rows
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            WeeklySheetRow student = sheet.Rows[r];
            bool isFiveGroupEnd = (r + 1) % 5 == 0 || r == sheet.Rows.Count - 1;
            double bottom = isFiveGroupEnd ? 1.0 : 0.35;

            TableRow row = new();
            row.Cells.Add(BuildCell(
                student.OrderNumber.ToString(CultureInfo.InvariantCulture),
                header: true, font, center: true,
                borderThickness: new Thickness(0.35, 0.35, 1.1, bottom),
                background: HeaderGrayBrush,
                fontSize: 6.2));
            row.Cells.Add(BuildCell(
                student.FullName,
                header: false, font, center: false,
                borderThickness: new Thickness(1.1, 0.35, 0.35, bottom),
                background: Brushes.White,
                fontSize: 6.5));

            foreach (ProjectedWeeklyDay day in projection.Days)
            {
                bool isStripedDay = day.DayPosition % 2 == 1;
                for (int p = 0; p < day.Periods.Count; p++)
                {
                    ProjectedPeriodGroup periodGroup = day.Periods[p];
                    bool isLastPeriod = p == day.Periods.Count - 1;
                    for (int s = 0; s < periodGroup.Slots.Count; s++)
                    {
                        bool isPeriodEnd = !isLastPeriod && s == periodGroup.Slots.Count - 1;
                        bool isDayEnd = isLastPeriod && s == periodGroup.Slots.Count - 1;
                        ProjectedWeeklySlot projectedSlot = periodGroup.Slots[s];
                        WeeklySheetCell? cell = projectedSlot.OriginalIndex < student.SlotCells.Count
                            ? student.SlotCells[projectedSlot.OriginalIndex]
                            : null;
                        Brush bg = cell?.IsShaded == true
                            ? ThemeBrushes.Get("Pencil.Print.Shade", WpfColors.Silver)
                            : isStripedDay ? DayStripeBrush : Brushes.White;

                        row.Cells.Add(BuildCell(
                            cell?.DisplayMark ?? string.Empty,
                            header: !string.IsNullOrEmpty(cell?.DisplayMark),
                            font, center: true,
                            borderThickness: new Thickness(isDayEnd ? 1.1 : isPeriodEnd ? 0.7 : 0.35, 0.35, 0.35, bottom),
                            background: bg,
                            fontSize: 6.0));
                    }
                }
            }

            int weeklyTotal = projection.CountStudentAbsences(student, sheet.RecordedMode);
            row.Cells.Add(BuildCell(
                weeklyTotal > 0 ? weeklyTotal.ToString(CultureInfo.InvariantCulture) : string.Empty,
                header: true, font, center: true,
                borderThickness: new Thickness(0.4, 0.35, 0.35, bottom),
                background: Brushes.White,
                fontSize: 6.0));
            row.Cells.Add(BuildCell(
                string.Empty,
                header: false, font, center: true,
                borderThickness: new Thickness(1.1, 0.35, 0.35, bottom),
                background: Brushes.White,
                fontSize: 6.0));

            rows.Rows.Add(row);
        }

        // Bottom 4 summary/signature rows
        rows.Rows.Add(BuildSlotFooterRow(
            sheet, projection, "عدد الغائبين", font, bottomBorder: 0.6,
            slotBgOverride: SummaryGrayBrush,
            slotTextSelector: slot =>
            {
                int count = WeeklySheetProjection.CountSlotAbsences(sheet.Rows, slot, sheet.RecordedMode);
                return count > 0 ? count.ToString(CultureInfo.InvariantCulture) : string.Empty;
            },
            totalText: sheet.RecordedMode == WeeklyRecordedAbsenceMode.Hide
                ? string.Empty
                : FormatGrandTotal(sheet, projection)));

        rows.Rows.Add(BuildDayMergedFooterRow(
            projection, "الموجهون جراء غيابات سابقة", font, bottomBorder: 0.7, fontSize: 6.0, verticalPadding: 12));

        rows.Rows.Add(BuildSlotFooterRow(
            sheet, projection, "توقيع الأستاذ(ة)", font, bottomBorder: 0.7,
            slotBgOverride: null,
            slotTextSelector: _ => string.Empty,
            totalText: string.Empty,
            verticalPadding: 12));

        rows.Rows.Add(BuildDayMergedFooterRow(
            projection, "ملاحظات اليوم", font, bottomBorder: 1.0, fontSize: 6.2));

        table.RowGroups.Add(rows);
        blocks.Add(table);

        string docYear = (!string.IsNullOrWhiteSpace(sheet.SchoolYear)
            ? sheet.SchoolYear
            : branding?.DocumentSchoolYear ?? string.Empty).Trim();
        blocks.Add(new Paragraph(new Run(
            string.IsNullOrWhiteSpace(docYear)
                ? $"عدد التلاميذ: {sheet.Rows.Count}"
                : $"الموسم الدراسي: {docYear}   |   عدد التلاميذ: {sheet.Rows.Count}"))
        {
            FontSize = 6.5,
            TextAlignment = TextAlignment.Center,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 2, 0, 0),
        });
    }

    private static string FormatGrandTotal(WeeklyAbsenceSheetData sheet, WeeklySheetProjection projection)
    {
        int sum = sheet.Rows.Sum(row => projection.CountStudentAbsences(row, sheet.RecordedMode));
        return sum > 0 ? sum.ToString(CultureInfo.InvariantCulture) : string.Empty;
    }

    private static TableRow BuildSlotFooterRow(
        WeeklyAbsenceSheetData sheet,
        WeeklySheetProjection projection,
        string label,
        FontFamily font,
        double bottomBorder,
        Brush? slotBgOverride,
        Func<ProjectedWeeklySlot, string> slotTextSelector,
        string totalText,
        double verticalPadding = 1.5)
    {
        _ = sheet;
        TableRow row = new();
        row.Cells.Add(BuildCell(label, header: true, font, center: true,
            borderThickness: new Thickness(1.1, 0.4, 1.1, bottomBorder),
            background: SummaryGrayBrush,
            fontSize: 6.2,
            columnSpan: 2,
            verticalPadding: verticalPadding));

        foreach (ProjectedWeeklyDay day in projection.Days)
        {
            Brush dayBg = slotBgOverride ?? (day.DayPosition % 2 == 1 ? DayStripeBrush : Brushes.White);
            for (int p = 0; p < day.Periods.Count; p++)
            {
                ProjectedPeriodGroup periodGroup = day.Periods[p];
                bool isLastPeriod = p == day.Periods.Count - 1;
                for (int s = 0; s < periodGroup.Slots.Count; s++)
                {
                    bool isPeriodEnd = !isLastPeriod && s == periodGroup.Slots.Count - 1;
                    bool isDayEnd = isLastPeriod && s == periodGroup.Slots.Count - 1;
                    row.Cells.Add(BuildCell(
                        slotTextSelector(periodGroup.Slots[s]),
                        header: true, font, center: true,
                        borderThickness: new Thickness(isDayEnd ? 1.1 : isPeriodEnd ? 0.7 : 0.35, 0.4, 0.35, bottomBorder),
                        background: dayBg,
                        fontSize: 6.0,
                        verticalPadding: verticalPadding));
                }
            }
        }

        row.Cells.Add(BuildCell(totalText, header: true, font, center: true,
            borderThickness: new Thickness(0.4, 0.4, 0.35, bottomBorder),
            background: slotBgOverride ?? Brushes.White,
            fontSize: 6.0,
            verticalPadding: verticalPadding));
        row.Cells.Add(BuildCell(string.Empty, header: false, font, center: true,
            borderThickness: new Thickness(1.1, 0.4, 0.35, bottomBorder),
            background: slotBgOverride ?? Brushes.White,
            fontSize: 6.0,
            verticalPadding: verticalPadding));

        return row;
    }

    private static TableRow BuildDayMergedFooterRow(
        WeeklySheetProjection projection,
        string label,
        FontFamily font,
        double bottomBorder,
        double fontSize,
        double verticalPadding = 2.5)
    {
        TableRow row = new();
        row.Cells.Add(BuildCell(label, header: true, font, center: true,
            borderThickness: new Thickness(1.1, 0.4, 1.1, bottomBorder),
            background: SummaryGrayBrush,
            fontSize: fontSize,
            columnSpan: 2,
            verticalPadding: verticalPadding));

        foreach (ProjectedWeeklyDay day in projection.Days)
        {
            Brush dayBg = day.DayPosition % 2 == 1 ? DayStripeBrush : Brushes.White;
            row.Cells.Add(BuildCell(string.Empty, header: false, font, center: true,
                borderThickness: new Thickness(1.1, 0.4, 0.35, bottomBorder),
                background: dayBg,
                fontSize: 6.0,
                columnSpan: day.Slots.Count,
                verticalPadding: verticalPadding));
        }

        row.Cells.Add(BuildCell(string.Empty, header: false, font, center: true,
            borderThickness: new Thickness(0.4, 0.4, 0.35, bottomBorder),
            background: Brushes.White,
            fontSize: 6.0,
            verticalPadding: verticalPadding));
        row.Cells.Add(BuildCell(string.Empty, header: false, font, center: true,
            borderThickness: new Thickness(1.1, 0.4, 0.35, bottomBorder),
            background: Brushes.White,
            fontSize: 6.0,
            verticalPadding: verticalPadding));

        return row;
    }

    private static BlockUIContainer BuildCompactHeader(
        WeeklyAbsenceSheetData sheet,
        DocumentBrandingSnapshot? branding,
        FontFamily font)
    {
        (System.Windows.Media.Imaging.BitmapSource? logoSource, _) = MinistryLogoImage.GetHorizontalArabicLogo();
        string schoolName = !string.IsNullOrWhiteSpace(branding?.SchoolName)
            ? branding.SchoolName.Trim()
            : "—";
        string level = !string.IsNullOrWhiteSpace(sheet.Level) ? sheet.Level.Trim() : "—";
        string section = !string.IsNullOrWhiteSpace(sheet.Section) ? sheet.Section.Trim() : "—";
        string weekText = string.Create(
            CultureInfo.InvariantCulture,
            $"من {sheet.WeekStart:dd/MM/yyyy} إلى {sheet.WeekEnd:dd/MM/yyyy}");

        Grid topRow = new() { MinHeight = 34 };
        if (logoSource is not null)
        {
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.38, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.62, GridUnitType.Star) });

            var logo = new WpfImage
            {
                Source = logoSource,
                MaxHeight = 28,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
            };
            Grid.SetColumn(logo, 0);
            topRow.Children.Add(logo);
        }
        else
        {
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var titleBox = new Border
        {
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = logoSource is not null ? new Thickness(8, 0, 0, 0) : new Thickness(0),
            Child = new TextBlock(new Run("ورقة الغياب الأسبوعية"))
            {
                FontFamily = font,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
            },
        };
        Grid.SetColumn(titleBox, logoSource is not null ? 1 : 0);
        topRow.Children.Add(titleBox);

        if (branding is { ShowSeal: true, HasSeal: true }
            && FlowDocumentBrandingBuilder.TryDecodeFrozenBitmap(branding.SealBytes) is { } seal)
        {
            var stamp = new WpfImage { Source = seal, MaxHeight = 34, MaxWidth = 42, Stretch = Stretch.Uniform };
            System.Windows.Automation.AutomationProperties.SetName(stamp, "طابع المؤسسة");
            Grid.SetColumn(stamp, topRow.ColumnDefinitions.Count);
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topRow.Children.Add(stamp);
        }

        Grid metaGrid = new() { Margin = new Thickness(0, 6, 0, 4) };
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        metaGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddMetaCell(metaGrid, 0, 0, "المؤسسة", schoolName, font, boldValue: false);
        AddMetaCell(metaGrid, 1, 0, "المستوى", level, font, boldValue: false);
        AddMetaCell(metaGrid, 0, 1, "القسم", section, font, boldValue: true);
        AddMetaCell(metaGrid, 1, 1, "الأسبوع", weekText, font, boldValue: false);

        StackPanel container = new();
        container.Children.Add(topRow);
        container.Children.Add(metaGrid);
        return new BlockUIContainer(container);

        static void AddMetaCell(
            Grid grid,
            int rowIndex,
            int colIndex,
            string label,
            string value,
            FontFamily font,
            bool boldValue)
        {
            StackPanel pair = new()
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Margin = new Thickness(0, 1, 8, 1),
            };
            pair.Children.Add(new TextBlock(new Run(label))
            {
                FontFamily = font,
                FontSize = 7.5,
                FontWeight = FontWeights.Bold,
                Width = 48,
            });
            pair.Children.Add(new TextBlock(new Run(value))
            {
                FontFamily = font,
                FontSize = 7.5,
                FontWeight = boldValue ? FontWeights.Bold : FontWeights.Normal,
            });
            Grid.SetRow(pair, rowIndex);
            Grid.SetColumn(pair, colIndex);
            grid.Children.Add(pair);
        }
    }

    private static TableCell BuildCell(
        string text,
        bool header,
        FontFamily font,
        bool center,
        Brush background,
        Thickness borderThickness,
        double fontSize = 6,
        int columnSpan = 1,
        int rowSpan = 1,
        double verticalPadding = 0.5)
    {
        TableCell cell = new(new Paragraph(new Run(text))
        {
            FontFamily = font,
            FontWeight = header ? FontWeights.Bold : FontWeights.Normal,
            FontSize = fontSize,
            TextAlignment = center ? TextAlignment.Center : TextAlignment.Right,
            Margin = new Thickness(0),
        })
        {
            BorderBrush = Brushes.Black,
            BorderThickness = borderThickness,
            Padding = new Thickness(1.5, verticalPadding, 1.5, verticalPadding),
            Background = background,
        };
        if (columnSpan > 1)
        {
            cell.ColumnSpan = columnSpan;
        }
        if (rowSpan > 1)
        {
            cell.RowSpan = rowSpan;
        }
        return cell;
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
