using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Pencil2.App.Absences;
using Pencil2.App.Absences.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Correspondence;
using Pencil2.App.Correspondence.Documents;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Absences;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Absences;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class AbsenceDocumentTests
{
    [Fact]
    public void WeeklySheetSealToggleControlsBothPrintFormats()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            var branding = new DocumentBrandingSnapshot
            {
                SealBytes = [.. Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")],
                ShowSeal = true,
            };
            var data = BuildWeeklySheet() with { Branding = branding };
            int ImageCount(bool enabled)
            {
                var flow = WeeklyAbsenceSheetFlowDocumentBuilder.Build(data, branding, enabled);
                var page = Assert.IsType<Section>(flow.Blocks.FirstBlock);
                var header = Assert.IsType<BlockUIContainer>(page.Blocks.FirstBlock);
                var panel = Assert.IsType<StackPanel>(header.Child);
                return Assert.IsType<Grid>(panel.Children[0]).Children.OfType<System.Windows.Controls.Image>().Count();
            }

            Assert.Equal(ImageCount(false) + 1, ImageCount(true));
            var pdf = new WeeklyAbsenceSheetPdfDocument(WeeklyAbsenceSheetPdfDocument.CreateMetadata(data), data);
            Assert.True(pdf.CanToggleSeal);
            var visible = Assert.IsType<WeeklyAbsenceSheetPdfDocument>(pdf.WithSeal(true));
            var hidden = Assert.IsType<WeeklyAbsenceSheetPdfDocument>(pdf.WithSeal(false));
            Assert.False(visible.GenerateImages().Single().SequenceEqual(hidden.GenerateImages().Single()));
        });
    }

    [Fact]
    public void WeeklySheetPdfAndFlowDocumentsRenderAllColumns()
    {
        WeeklyAbsenceSheetData data = BuildWeeklySheet();
        byte[] pdf = WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            PdfDocumentMetadata metadata = WeeklyAbsenceSheetPdfDocument.CreateMetadata(data);
            return new WeeklyAbsenceSheetPdfDocument(metadata, data).GeneratePdf();
        });

        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5), StringComparison.Ordinal);

        IReadOnlyList<byte[]> previewPages = WpfTestApp.Run(() =>
            WeeklyAbsenceSheetPdfDocument.RenderPreviewPages(data, dpi: 100));
        byte[] firstPng = Assert.Single(previewPages);
        Assert.True(firstPng.Length > 8);
        Assert.Equal(0x89, firstPng[0]);
        Assert.Equal(0x50, firstPng[1]);
        Assert.Equal(0x4E, firstPng[2]);
        Assert.Equal(0x47, firstPng[3]);

        WpfTestApp.Run(() =>
        {
            (var logoSource, byte[]? logoPdfBytes) = MinistryLogoImage.GetHorizontalArabicLogo();
            Assert.NotNull(logoSource);
            Assert.NotNull(logoPdfBytes);
            Assert.NotEmpty(logoPdfBytes);

            FlowDocument document =
                WeeklyAbsenceSheetFlowDocumentBuilder.Build(data, branding: null, showSeal: false);
            string text = ExtractAllFlowDocumentText(document);
            Assert.Contains("ورقة الغياب الأسبوعية", text, StringComparison.Ordinal);
            Assert.Contains("الرقم", text, StringComparison.Ordinal);
            Assert.Contains("الاسم الكامل", text, StringComparison.Ordinal);
            Assert.Contains("الصباح", text, StringComparison.Ordinal);
            Assert.Contains("المساء", text, StringComparison.Ordinal);
            Assert.Contains("م", text, StringComparison.Ordinal);
            Assert.Contains("نونبر", text, StringComparison.Ordinal);
            Assert.Contains("الرياضيات", text, StringComparison.Ordinal);
            Assert.Contains("أحمد", text, StringComparison.Ordinal);
            Assert.Contains("مجموع", text, StringComparison.Ordinal);
            Assert.Contains("ملاحظات", text, StringComparison.Ordinal);
            Assert.Contains("عدد الغائبين", text, StringComparison.Ordinal);
            Assert.Contains("الموجهون جراء غيابات سابقة", text, StringComparison.Ordinal);
            Assert.Contains("توقيع الأستاذ(ة)", text, StringComparison.Ordinal);
            Assert.Contains("ملاحظات اليوم", text, StringComparison.Ordinal);
            Assert.Contains("المؤسسة", text, StringComparison.Ordinal);
            Assert.Contains("المستوى", text, StringComparison.Ordinal);
            Assert.Contains("القسم", text, StringComparison.Ordinal);
            Assert.Contains("30/11/2026", text, StringComparison.Ordinal);
            Assert.Contains(data.SchoolYear, text, StringComparison.Ordinal);
            Assert.Equal(48, data.Slots.Count);
        });
    }

    [Fact]
    public void WeeklySheetWith40StudentsFitsOnSingleA4Page()
    {
        WeeklyAbsenceSheetData single = BuildWeeklySheet();
        List<WeeklySheetRow> fortyRows = Enumerable.Range(1, 40)
            .Select(index => new WeeklySheetRow(
                $"M{index:000}",
                $"التلميذ رقم {index} بنفلان",
                single.Rows[0].DayMarks,
                index,
                single.Rows[0].SlotCells))
            .ToList();
        var branding = new DocumentBrandingSnapshot
        {
            SchoolName = "ثانوية تالمست التأهيلية",
            DocumentSchoolYear = "2026/2027",
        };
        WeeklyAbsenceSheetData sheet = single with
        {
            Rows = fortyRows,
            Branding = branding,
        };

        int pageCount = WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            PdfDocumentMetadata metadata = WeeklyAbsenceSheetPdfDocument.CreateMetadata(sheet, branding);
            var doc = new WeeklyAbsenceSheetPdfDocument(metadata, sheet);
            byte[] pdf = doc.GeneratePdf();
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5), StringComparison.Ordinal);
            return doc.GenerateImages().Count();
        });

        Assert.Equal(1, pageCount);
    }

    [Fact]
    public void WeeklySheetWithoutSubjectsFallsBackToAll48SlotsOnSinglePage()
    {
        WeeklyAbsenceSheetData single = BuildWeeklySheet(includeSubjects: false);
        List<WeeklySheetRow> fortyRows = Enumerable.Range(1, 40)
            .Select(index => new WeeklySheetRow(
                $"M{index:000}",
                $"التلميذ رقم {index} بنفلان",
                single.Rows[0].DayMarks,
                index,
                single.Rows[0].SlotCells))
            .ToList();
        var branding = new DocumentBrandingSnapshot
        {
            SchoolName = "ثانوية تالمست التأهيلية",
            DocumentSchoolYear = "2026/2027",
        };
        WeeklyAbsenceSheetData sheet = single with
        {
            Rows = fortyRows,
            Branding = branding,
        };

        int pageCount = WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            PdfDocumentMetadata metadata = WeeklyAbsenceSheetPdfDocument.CreateMetadata(sheet, branding);
            var doc = new WeeklyAbsenceSheetPdfDocument(metadata, sheet);
            byte[] pdf = doc.GeneratePdf();
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5), StringComparison.Ordinal);
            return doc.GenerateImages().Count();
        });

        Assert.Equal(1, pageCount);
    }

    [Fact]
    public void WeeklySheetBatchRendersOneA4PagePerSection()
    {
        WeeklyAbsenceSheetData first = BuildWeeklySheet();
        WeeklyAbsenceSheetData second = first with
        {
            Section = "1BACSH-2",
        };
        var branding = new DocumentBrandingSnapshot
        {
            SchoolName = "ثانوية تالمست التأهيلية",
            DocumentSchoolYear = "2026/2027",
        };
        IReadOnlyList<WeeklyAbsenceSheetData> batch =
        [
            first with { Branding = branding },
            second with { Branding = branding },
        ];

        int pageCount = WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            PdfDocumentMetadata metadata = WeeklyAbsenceSheetPdfDocument.CreateBatchMetadata(batch, branding);
            var doc = new WeeklyAbsenceSheetPdfDocument(metadata, batch);
            byte[] pdf = doc.GeneratePdf();
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5), StringComparison.Ordinal);

            FlowDocument flow = WeeklyAbsenceSheetFlowDocumentBuilder.BuildBatch(batch, branding, showSeal: false);
            string text = ExtractAllFlowDocumentText(flow);
            Assert.Contains("1BACSH-1", text, StringComparison.Ordinal);
            Assert.Contains("1BACSH-2", text, StringComparison.Ordinal);

            return doc.GenerateImages().Count();
        });

        Assert.Equal(2, pageCount);
    }

    [Fact]
    public void CorrespondenceBatchRendersOneOfficialLetterPerStudent()
    {
        AbsenceCorrespondenceDocumentData data = new(
            "2024/2025",
            "الثانوي الإعدادي",
            "الغياب غير المبرر — عتبة 4 ساعات",
            new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero),
            [
                Letter("M1", "أحمد", AbsenceCorrespondenceTypes.Convocation, "2024/2025", "العلمي"),
                Letter("M2", "سارة", AbsenceCorrespondenceTypes.Reminder, "2024/2025", "الإدريسي"),
            ]);

        byte[] pdf = WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            PdfDocumentMetadata metadata = AbsenceCorrespondencePdfDocument.CreateMetadata(data);
            return new AbsenceCorrespondencePdfDocument(metadata, data).GeneratePdf();
        });
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5), StringComparison.Ordinal);

        IReadOnlyList<string> paragraphs = AbsenceCorrespondencePdfDocument.LetterParagraphs(data.Letters[0]);
        Assert.Contains(paragraphs, p => p.Contains("2024/2025", StringComparison.Ordinal));
        Assert.DoesNotContain(paragraphs, p => p.Contains("السنة الدراسية الحالية", StringComparison.Ordinal));

        var branding = new DocumentBrandingSnapshot
        {
            Academy = "أكاديمية الرباط",
            Directorate = "مديرية الصخيرات تمارة",
            SchoolName = "ثانوية النور",
            DocumentSchoolYear = "2024/2025",
        };

        WpfTestApp.Run(() =>
        {
            FlowDocument document = AbsenceCorrespondenceFlowDocumentBuilder.Build(
                data, branding: branding, showSeal: false);
            string text = ExtractAllFlowDocumentText(document);
            Assert.Contains("استدعاء ولي الأمر", text, StringComparison.Ordinal);
            Assert.Contains("تنبيه بشأن الغياب", text, StringComparison.Ordinal);
            Assert.Contains("أحمد", text, StringComparison.Ordinal);
            Assert.Contains("سارة", text, StringComparison.Ordinal);
            Assert.Contains("العلمي", text, StringComparison.Ordinal);
            Assert.Contains("الإدريسي", text, StringComparison.Ordinal);
            int letterheadOccurrences = text.Split("ثانوية النور", StringSplitOptions.None).Length - 1;
            Assert.True(letterheadOccurrences >= 2, $"Expected official letterhead on every letter, found {letterheadOccurrences}.");
        });
    }

    private static string ExtractAllFlowDocumentText(FlowDocument document)
    {
        StringBuilder sb = new();
        sb.AppendLine(new TextRange(document.ContentStart, document.ContentEnd).Text);
        foreach (Block block in document.Blocks)
        {
            AppendBlockText(block, sb);
        }
        return sb.ToString();
    }

    private static void AppendBlockText(Block block, StringBuilder sb)
    {
        switch (block)
        {
            case BlockUIContainer container when container.Child is not null:
                AppendUiElementText(container.Child, sb);
                break;
            case Section section:
                foreach (Block child in section.Blocks)
                {
                    AppendBlockText(child, sb);
                }
                break;
            case Table table:
                foreach (TableRowGroup group in table.RowGroups)
                {
                    foreach (TableRow row in group.Rows)
                    {
                        foreach (TableCell cell in row.Cells)
                        {
                            foreach (Block cellBlock in cell.Blocks)
                            {
                                AppendBlockText(cellBlock, sb);
                            }
                        }
                    }
                }
                break;
        }
    }

    private static void AppendUiElementText(UIElement element, StringBuilder sb)
    {
        switch (element)
        {
            case TextBlock textBlock:
                if (!string.IsNullOrEmpty(textBlock.Text))
                {
                    sb.AppendLine(textBlock.Text);
                }
                foreach (Inline inline in textBlock.Inlines)
                {
                    if (inline is Run run && !string.IsNullOrEmpty(run.Text))
                    {
                        sb.AppendLine(run.Text);
                    }
                }
                break;
            case Decorator decorator when decorator.Child is not null:
                AppendUiElementText(decorator.Child, sb);
                break;
            case Panel panel:
                foreach (UIElement child in panel.Children)
                {
                    AppendUiElementText(child, sb);
                }
                break;
            case ContentControl contentControl when contentControl.Content is UIElement contentElement:
                AppendUiElementText(contentElement, sb);
                break;
        }
    }

    private static WeeklyAbsenceSheetData BuildWeeklySheet(bool includeSubjects = true)
    {
        DateOnly monday = new(2026, 11, 30);
        string[] dayNames = ["الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];
        List<WeeklySlot> slots = [];
        for (int day = 0; day < dayNames.Length; day++)
        {
            for (int half = 0; half < 2; half++)
            {
                DayPeriod period = half == 0 ? DayPeriod.Morning : DayPeriod.Afternoon;
                for (int hour = 1; hour <= 4; hour++)
                {
                    string key = $"H{hour}";
                    string subject = string.Empty;
                    if (includeSubjects)
                    {
                        subject = (day, half, hour) switch
                        {
                            (0, 0, 1) => "الفرنسية",
                            (0, 0, 2) => "الإنجليزية",
                            (0, 0, 3) => "الرياضيات",
                            (0, 0, 4) => "العربية",
                            (0, 1, 1) => "الاجتماعيات",
                            (0, 1, 2) => "الفلسفة",
                            (1, 0, 1) => "العربية",
                            (1, 0, 2) => "الفلسفة",
                            (1, 0, 3) => "الاجتماعيات",
                            (1, 1, 1) => "الفرنسية",
                            (1, 1, 2) => "الإنجليزية",
                            (2, 0, 1) => "الرياضيات",
                            (2, 0, 2) => "العربية",
                            (2, 0, 3) => "التربية الإسلامية",
                            (2, 1, 1) => "التربية البدنية",
                            (2, 1, 2) => "الاجتماعيات",
                            (3, 0, 1) => "الإنجليزية",
                            (3, 0, 2) => "الفرنسية",
                            (3, 0, 3) => "العربية",
                            (3, 0, 4) => "الفلسفة",
                            (3, 1, 1) => "الرياضيات",
                            (4, 0, 1) => "الاجتماعيات",
                            (4, 0, 2) => "التربية الإسلامية",
                            (4, 0, 3) => "العربية",
                            (4, 0, 4) => "الفرنسية",
                            (4, 1, 1) => "الإنجليزية",
                            (4, 1, 2) => "الفلسفة",
                            (5, 0, 1) => "العربية",
                            (5, 0, 2) => "الرياضيات",
                            _ => string.Empty,
                        };
                    }

                    slots.Add(new WeeklySlot(
                        dayNames[day],
                        monday.AddDays(day),
                        day,
                        $"{(half == 0 ? "ص" : "م")}{hour}",
                        TimetableSlots.SlotLabel(key, period),
                        subject,
                        ["8-9"],
                        period,
                        hour));
                }
            }
        }

        List<WeeklySheetCell> cells = slots
            .Select((slot, index) => new WeeklySheetCell(
                slot,
                index == 0 ? AbsenceType.Unjustified : null,
                index == 0,
                WeeklyRecordedAbsenceMode.Show))
            .ToList();
        var row = new WeeklySheetRow(
            "M1",
            "أحمد التلميذ",
            ["غ", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty],
            1,
            cells);
        return new WeeklyAbsenceSheetData(
            "2026/2027",
            "الثانوي الإعدادي",
            "1BACSH-1",
            "الأولى باكالوريا",
            monday,
            monday.AddDays(5),
            slots,
            [row],
            WeeklyScheduleMode.SplitMorningAfternoon,
            WeeklyRecordedAbsenceMode.Show,
            new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));
    }

    private static AbsenceCorrespondenceLetterData Letter(
        string code,
        string name,
        string type,
        string schoolYear = "2026/2027",
        string familyName = "بنفلان") =>
        new(
            1,
            code,
            name,
            familyName,
            "1BACSH-1",
            8,
            2,
            6,
            new DateOnly(2026, 12, 2),
            type,
            4,
            schoolYear);
}
