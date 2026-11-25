using System.Collections.Immutable;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.App.Common.Documents;
using Pencil2.App.Staff;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.App.Students;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestSupport;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Common;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class DocumentBrandingTests
{
    private static SchoolIdentity FullIdentity(string pngBase64) => new(
        Country: "المملكة المغربية",
        Ministry: "وزارة التربية الوطنية",
        Academy: "الأكاديمية الجهوية للرباط",
        Directorate: "المديرية الإقليمية للصخيرات",
        SchoolName: "ثانوية الفارابي التأهيلية",
        SchoolCode: "SCH-991",
        DirectorName: "ذ. رشيد العلمي",
        DirectorTitle: "مدير المؤسسة",
        City: "تمارة",
        Commune: "تمارة",
        SchoolYear: "2026/2027",
        LogoScale: 120,
        SealScale: 115,
        SignatureScale: 90,
        FooterText: "العنوان: حي النصر - تمارة")
    {
        MinistryLogoScale = 105,
        MinistryLogoBase64 = pngBase64,
        LogoBase64 = pngBase64,
        SealBase64 = pngBase64,
        SignatureBase64 = pngBase64,
    };

    [Fact]
    public void FlowDocumentBrandingBuilderRendersHierarchyOmitsMissingSlotsAndHonorsYearAndSealToggle()
    {
        WpfTestApp.Run(() =>
        {
            string png = Convert.ToBase64String(CreatePngBytes(36, 36, Color.FromArgb(200, 10, 60, 120)));
            SchoolIdentity identity = FullIdentity(png);
            DocumentBrandingSnapshot snapshotOff = DocumentBrandingSnapshot.FromIdentity(
                identity,
                documentSchoolYear: "2022/2023",
                showSeal: false,
                documentRef: "DOC-42");

            FlowDocument docOff = CreateBaseDoc();
            FlowDocumentBrandingBuilder.AddLetterhead(docOff, snapshotOff, documentSchoolYear: "2022/2023", documentRef: "DOC-42");
            FlowDocumentBrandingBuilder.AddApprovalFooter(docOff, snapshotOff, new DateTimeOffset(2025, 11, 5, 9, 0, 0, TimeSpan.Zero), showSealOverride: false);

            // Uses BlockUIContainer (zero <Section> elements)
            Assert.Empty(docOff.Blocks.OfType<Section>());
            BlockUIContainer letterheadBlock = Assert.Single(docOff.Blocks.OfType<BlockUIContainer>(), b => Equals(b.Tag, FlowDocumentBrandingBuilder.LetterheadBlockTag));
            BlockUIContainer footerBlockOff = Assert.Single(docOff.Blocks.OfType<BlockUIContainer>(), b => Equals(b.Tag, FlowDocumentBrandingBuilder.ApprovalFooterBlockTag));

            string letterheadText = CollectText(letterheadBlock);
            Assert.Contains("المملكة المغربية", letterheadText, StringComparison.Ordinal);
            Assert.Contains("الأكاديمية الجهوية للرباط", letterheadText, StringComparison.Ordinal);
            Assert.Contains("ثانوية الفارابي التأهيلية", letterheadText, StringComparison.Ordinal);
            Assert.Contains("SCH-991", letterheadText, StringComparison.Ordinal);
            Assert.Contains("2022/2023", letterheadText, StringComparison.Ordinal);
            Assert.DoesNotContain("2026/2027", letterheadText, StringComparison.Ordinal);
            Assert.Contains("DOC-42", letterheadText, StringComparison.Ordinal);

            string footerText = CollectText(footerBlockOff);
            Assert.Contains("تمارة", footerText, StringComparison.Ordinal);
            Assert.Contains("05/11/2025", footerText, StringComparison.Ordinal);
            Assert.Contains("ذ. رشيد العلمي", footerText, StringComparison.Ordinal);
            Assert.Contains("العنوان: حي النصر - تمارة", footerText, StringComparison.Ordinal);

            // Letterhead has 2 logos (ministry + school); footer with seal OFF has only 1 image (preserved signature)
            Assert.Equal(2, CountImages(letterheadBlock));
            Assert.Equal(1, CountImages(footerBlockOff));

            // With seal ON -> footer gains the seal image ONCE (signature + seal = 2)
            FlowDocument docOn = CreateBaseDoc();
            FlowDocumentBrandingBuilder.AddLetterhead(docOn, snapshotOff, documentSchoolYear: "2022/2023");
            FlowDocumentBrandingBuilder.AddApprovalFooter(docOn, snapshotOff, new DateTimeOffset(2025, 11, 5, 9, 0, 0, TimeSpan.Zero), showSealOverride: true);
            BlockUIContainer footerBlockOn = Assert.Single(docOn.Blocks.OfType<BlockUIContainer>(), b => Equals(b.Tag, FlowDocumentBrandingBuilder.ApprovalFooterBlockTag));
            Assert.Equal(2, CountImages(footerBlockOn));

            // Missing images are cleanly omitted with 0 placeholders
            SchoolIdentity emptyAssets = identity with
            {
                MinistryLogoBase64 = string.Empty,
                LogoBase64 = string.Empty,
                SealBase64 = string.Empty,
                SignatureBase64 = string.Empty,
            };
            DocumentBrandingSnapshot noAssetsSnapshot = DocumentBrandingSnapshot.FromIdentity(emptyAssets, "2022/2023", showSeal: true);
            FlowDocument noAssetsDoc = CreateBaseDoc();
            FlowDocumentBrandingBuilder.AddLetterhead(noAssetsDoc, noAssetsSnapshot);
            FlowDocumentBrandingBuilder.AddApprovalFooter(noAssetsDoc, noAssetsSnapshot, DateTimeOffset.UtcNow, showSealOverride: true);
            Assert.Equal(0, CountImages(noAssetsDoc));
        });
    }

    [Fact]
    public void MultiPageStudentAndTeacherListPdfDocumentsGenerateValidPdfsAndToggleSealImmutably()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            string png = Convert.ToBase64String(CreatePngBytes(32, 32, Color.FromArgb(255, 25, 90, 50)));
            SchoolIdentity identity = FullIdentity(png);

            // Capture snapshot with historical year (2021/2022) distinct from identity.SchoolYear (2026/2027)
            DocumentBrandingSnapshot snapshot = DocumentBrandingSnapshot.FromIdentity(
                identity,
                documentSchoolYear: "2021/2022",
                showSeal: false);

            // Mutating source identity after capture does not change snapshot
            SchoolIdentity mutatedAfter = identity with { SchoolName = "اسم متغير بعد المعاينة", SealBase64 = string.Empty };
            Assert.Equal("ثانوية الفارابي التأهيلية", snapshot.SchoolName);
            Assert.True(snapshot.HasSeal);
            Assert.NotEqual(mutatedAfter.SchoolName, snapshot.SchoolName);

            ImmutableArray<StudentPdfRow> studentRows = Enumerable.Range(1, 60)
                .Select(i => new StudentPdfRow($"M{i:000}", $"التلميذ التجريبي {i}", "1AS-1", "M", "2010-03-15"))
                .ToImmutableArray();

            PdfDocumentMetadata studentMeta = new()
            {
                Kind = "student-list",
                Title = "لائحة التلاميذ",
                SchoolYear = "2021/2022",
                Context = "1AS-1",
                CapturedAt = new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero),
                SuggestedFileName = "students.pdf",
                RowCount = studentRows.Length,
                Branding = snapshot,
                ShowSeal = false,
            };

            var studentDocOff = new StudentListPdfDocument(studentMeta, studentRows);
            Assert.True(studentDocOff.CanToggleSeal);
            Assert.False(studentDocOff.Metadata.ShowSeal);

            ISealToggleablePdfDocument studentDocOn = studentDocOff.WithSeal(true);
            Assert.False(studentDocOff.Metadata.ShowSeal);
            Assert.True(studentDocOn.Metadata.ShowSeal);
            Assert.True(studentDocOn.Metadata.Branding?.ShowSeal);

            byte[] studentPdfOff = studentDocOff.GeneratePdf();
            byte[] studentPdfOn = studentDocOn.GeneratePdf();
            AssertValidPdfHeader(studentPdfOff);
            AssertValidPdfHeader(studentPdfOn);
            Assert.NotEqual(studentPdfOff.Length, studentPdfOn.Length);

            ImmutableArray<TeacherPdfRow> teacherRows = Enumerable.Range(1, 55)
                .Select(i => new TeacherPdfRow($"الأستاذ {i}", $"P{i:000}", i % 2 == 0 ? "الرياضيات" : "الفيزياء", "أستاذ", "1", "0600000000", false))
                .ToImmutableArray();

            PdfDocumentMetadata teacherMeta = new()
            {
                Kind = "teacher-list",
                Title = "قائمة الأساتذة",
                SchoolYear = "2021/2022",
                Context = "الكل",
                CapturedAt = new DateTimeOffset(2026, 2, 1, 12, 0, 0, TimeSpan.Zero),
                SuggestedFileName = "teachers.pdf",
                RowCount = teacherRows.Length,
                Branding = snapshot,
                ShowSeal = false,
            };

            var teacherDocOff = new TeacherListPdfDocument(teacherMeta, teacherRows);
            Assert.True(teacherDocOff.CanToggleSeal);
            ISealToggleablePdfDocument teacherDocOn = teacherDocOff.WithSeal(true);
            Assert.False(teacherDocOff.Metadata.ShowSeal);
            Assert.True(teacherDocOn.Metadata.ShowSeal);

            byte[] teacherPdfOff = teacherDocOff.GeneratePdf();
            byte[] teacherPdfOn = teacherDocOn.GeneratePdf();
            AssertValidPdfHeader(teacherPdfOff);
            AssertValidPdfHeader(teacherPdfOn);
        });
    }

    [Fact]
    public void StudentProfilePrintServicePreservesSectionsAndBrandingWithHistoricalYearAndSealChoice()
    {
        WpfTestApp.Run(() =>
        {
            string png = Convert.ToBase64String(CreatePngBytes(30, 30, Color.FromArgb(255, 80, 40, 20)));
            SchoolIdentity identity = FullIdentity(png);
            StudentDto student = new(1, "M77", "سلمى المرابط", null, null, "", null, "2BAC-1", "2BAC", "مدرسة", "2022/2023", "active", "new", "secondary_qualifiant");
            var profile = new StudentProfileDto(student, true, null, [], new Dictionary<string, double> { ["الرياضيات"] = 14 }, true, true, false, 2, 3, [], true, [], true);
            var tabs = new Dictionary<string, string>
            {
                ["guidance"] = "{\"notes\":\"توجيه\"}",
                ["economic"] = "{\"notes\":\"اقتصاد\"}",
                ["social"] = "{\"notes\":\"اجتماعي\"}",
                ["health"] = "{\"health_notes\":\"صحي\",\"mood\":5}",
                ["followup"] = "{\"plan_notes\":\"متابعة\"}",
            };
            var request = new StudentProfilePrintRequest(
                profile,
                SchoolYear: "2022/2023",
                Tabs: tabs,
                Risk: new RiskTabViewModel(),
                Guidance: null,
                Blank: false,
                IssuanceKey: "ISS-2022-TEST99");

            FlowDocument docNoSeal = StudentProfilePrintService.BuildDocument(request, identity, showSeal: false);
            Assert.Equal(11, docNoSeal.Blocks.OfType<Section>().Count());
            BlockUIContainer letterhead = Assert.Single(docNoSeal.Blocks.OfType<BlockUIContainer>(), b => Equals(b.Tag, FlowDocumentBrandingBuilder.LetterheadBlockTag));
            BlockUIContainer footerNoSeal = Assert.Single(docNoSeal.Blocks.OfType<BlockUIContainer>(), b => Equals(b.Tag, FlowDocumentBrandingBuilder.ApprovalFooterBlockTag));
            Assert.Contains("2022/2023", CollectText(letterhead), StringComparison.Ordinal);
            Assert.DoesNotContain("2026/2027", CollectText(letterhead), StringComparison.Ordinal);
            Assert.Contains("ISS-2022-TEST99", CollectText(letterhead), StringComparison.Ordinal);
            Assert.Equal(1, CountImages(footerNoSeal)); // signature only

            FlowDocument docWithSeal = StudentProfilePrintService.BuildDocument(request, identity, showSeal: true);
            Assert.Equal(11, docWithSeal.Blocks.OfType<Section>().Count());
            BlockUIContainer footerWithSeal = Assert.Single(docWithSeal.Blocks.OfType<BlockUIContainer>(), b => Equals(b.Tag, FlowDocumentBrandingBuilder.ApprovalFooterBlockTag));
            Assert.Equal(2, CountImages(footerWithSeal)); // signature + seal once at end
        });
    }

    [Fact]
    public void Batch1AndBatch2FlowDocumentServicesApplyLetterheadSingleEndApprovalAndHistoricalSchoolYear()
    {
        WpfTestApp.Run(() =>
        {
            string png = Convert.ToBase64String(CreatePngBytes(28, 28, Color.FromArgb(255, 10, 100, 140)));
            SchoolIdentity identity = FullIdentity(png);
            const string historicalYear = "2021/2022";
            DateTime printedAt = new(2025, 10, 15, 9, 30, 0);

            // 1. StudentList FlowDocument
            DocumentBrandingSnapshot studentSnapOff = DocumentBrandingSnapshot.FromIdentity(identity, historicalYear, showSeal: false);
            DocumentBrandingSnapshot studentSnapOn = studentSnapOff.WithSeal(true);
            var studentReq = new StudentListPrintRequest(
                [new StudentDto(1, "C1", "تلميذ", null, null, "", "M", "1AS", "1", "مدرسة", historicalYear, "active", "new", "C")],
                "1AS", historicalYear, printedAt);
            VerifyFlowDocBranding(
                FlowDocumentStudentListPrintService.BuildDocument(studentReq, studentSnapOff),
                FlowDocumentStudentListPrintService.BuildDocument(studentReq, studentSnapOn),
                historicalYear);

            // 2. TeacherList FlowDocument
            var teacherReq = new TeacherPrintRequest(
                [new TeacherPrintRow("أستاذ أول", "P1", "الرياضيات", "أستاذ", "1", "060000", false)],
                historicalYear, "الرياضيات", printedAt);
            VerifyFlowDocBranding(
                FlowDocumentTeacherListPrintService.BuildDocument(teacherReq, studentSnapOff),
                FlowDocumentTeacherListPrintService.BuildDocument(teacherReq, studentSnapOn),
                historicalYear);

            // 3. DailyReport FlowDocument
            var dailyDto = new DailyReportDto(
                new DateOnly(2025, 10, 15), historicalYear, CycleCodes.Collegial, true,
                0, 0, 0, 0, 0, 0, [], [], [], [], []);
            var dailyReq = new DailyReportPrintRequest(dailyDto, CycleCodes.Collegial, printedAt);
            VerifyFlowDocBranding(
                FlowDocumentDailyReportPrintService.BuildDocument(dailyReq, studentSnapOff),
                FlowDocumentDailyReportPrintService.BuildDocument(dailyReq, studentSnapOn),
                historicalYear);

            // 4. Compensation FlowDocument
            var compReq = new CompensationPrintRequest(
                [new CompensationPrintRow("2025-10-15", "1AS", "أستاذ", "رياضيات", "08:30", true)],
                "الكل", historicalYear, printedAt);
            VerifyFlowDocBranding(
                FlowDocumentCompensationPrintService.BuildDocument(compReq, studentSnapOff),
                FlowDocumentCompensationPrintService.BuildDocument(compReq, studentSnapOn),
                historicalYear);

            // 5. Performance FlowDocument
            var perfAnalysis = new PerformanceAnalysis(
                Rows: [new TeacherPerformanceRow("t1", "أستاذ", "رياضيات", ["1AS"], 20, 13, 80, 12, 14, 2, "جيد", 1, 1, 70, "مستقر", 0.5)],
                SectionBars: [],
                Distribution: new PerformanceDistribution(1, 0, 0, 0, 0),
                SemesterCompare: [],
                Radar: new PerformanceRadar(70, 70, 70, 20, 70),
                CompSupport: new PerformanceCompSupport(1, 0, 100, "مكتمل", 0, 0, [], []),
                Activities: [],
                Warnings: []);
            var perfReq = new PerformancePrintRequest(perfAnalysis, historicalYear, "الرياضيات", printedAt);
            VerifyFlowDocBranding(
                FlowDocumentPerformancePrintService.BuildDocument(perfReq, studentSnapOff),
                FlowDocumentPerformancePrintService.BuildDocument(perfReq, studentSnapOn),
                historicalYear);

            // 6. Timetable Weekly + Multi-Chunk Redistribution FlowDocument
            var ttDoc = new TimetableDocument
            {
                Activities =
                [
                    new TimetableActivity("a1", "T1", new SubjectIdentity(null, "رياضيات"), "1AS", new RoomIdentity("S1"), new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1))
                ]
            };
            var weeklyReq = new TimetablePrintRequest(historicalYear, "ثانوي", false, TimetableOutputKind.Teacher, "T1", ttDoc, [])
            {
                Branding = studentSnapOff,
                ShowSeal = false,
                CapturedAt = new DateTimeOffset(printedAt, TimeSpan.Zero),
            };
            VerifyFlowDocBranding(
                TimetablePrintDocumentBuilder.BuildDocument(weeklyReq),
                TimetablePrintDocumentBuilder.BuildDocument(weeklyReq with { ShowSeal = true, Branding = studentSnapOn }),
                historicalYear);

            List<TimetableRedistributionRow> redRows = Enumerable.Range(1, 25)
                .Select(i => new TimetableRedistributionRow
                {
                    ClassName = $"قسم-{i}",
                    Subgroup = "G1",
                    SubjectName = "علوم",
                    OriginalTeacherLabel = "الأستاذ أ",
                    WeeklyPeriodsCount = 2,
                    TimeChips = ["الاثنين 08:30"],
                }).ToList();
            var redReq = new TimetablePrintRequest(historicalYear, "ثانوي", false, TimetableOutputKind.Redistribution, "كل المواد", ttDoc, redRows)
            {
                Branding = studentSnapOff,
                ShowSeal = false,
                CapturedAt = new DateTimeOffset(printedAt, TimeSpan.Zero),
            };
            VerifyFlowDocBranding(
                TimetablePrintDocumentBuilder.BuildDocument(redReq),
                TimetablePrintDocumentBuilder.BuildDocument(redReq with { ShowSeal = true, Branding = studentSnapOn }),
                historicalYear);
        });
    }

    [Fact]
    public void TimetablePdfDocumentsForWeeklyAndRedistributionIncludeBrandingAndToggleSeal()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            string png = Convert.ToBase64String(CreatePngBytes(32, 32, Color.FromArgb(255, 60, 30, 120)));
            SchoolIdentity identity = FullIdentity(png);
            DocumentBrandingSnapshot snapshot = DocumentBrandingSnapshot.FromIdentity(identity, "2023/2024", showSeal: false);

            var ttDoc = new TimetableDocument
            {
                Activities =
                [
                    new TimetableActivity("a1", "T1", new SubjectIdentity(null, "رياضيات"), "1AS", new RoomIdentity("S1"), new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1))
                ]
            };
            var capturedAt = new DateTimeOffset(2026, 2, 10, 8, 30, 0, TimeSpan.Zero);
            var weeklyReq = new TimetablePrintRequest("2023/2024", "ثانوي", false, TimetableOutputKind.Teacher, "T1", ttDoc, [])
            {
                Branding = snapshot,
                ShowSeal = false,
                CapturedAt = capturedAt,
            };

            TimetablePdfSnapshot weeklySnap = TimetablePdfSnapshot.Capture(weeklyReq, capturedAt);
            var weeklyPdf = new TimetablePdfDocument(weeklySnap, "الأستاذ T1");
            Assert.True(weeklyPdf.CanToggleSeal);
            Assert.False(weeklyPdf.Metadata.ShowSeal);
            Assert.Equal("2023/2024", weeklyPdf.Metadata.SchoolYear);
            AssertValidPdfHeader(weeklyPdf.GeneratePdf());
            AssertValidPdfHeader(weeklyPdf.WithSeal(true).GeneratePdf());

            var redRows = Enumerable.Range(1, 15).Select(i => new TimetableRedistributionRow
            {
                ClassName = $"قسم-{i}",
                Subgroup = "G1",
                SubjectName = "علوم",
                OriginalTeacherLabel = "الأستاذ 1",
                WeeklyPeriodsCount = 2,
                TimeChips = ["الثلاثاء 10:30"],
            }).ToList();
            var redReq = new TimetablePrintRequest("2023/2024", "ثانوي", false, TimetableOutputKind.Redistribution, "العلوم", ttDoc, redRows)
            {
                Branding = snapshot,
                ShowSeal = false,
                CapturedAt = capturedAt,
            };
            TimetablePdfSnapshot redSnap = TimetablePdfSnapshot.Capture(redReq, capturedAt);
            var redPdf = new TimetablePdfDocument(redSnap, "العلوم");
            Assert.True(redPdf.CanToggleSeal);
            AssertValidPdfHeader(redPdf.GeneratePdf());
            AssertValidPdfHeader(redPdf.WithSeal(true).GeneratePdf());
        });
    }

    [Fact]
    public void CorruptLegacyImageContentDoesNotPreventPdfOutput()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            const string corruptPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAAAAAAAAAAAABJRU5ErkJggg==";
            var metadata = new PdfDocumentMetadata
            {
                Kind = "students", Title = "لائحة التلاميذ", SchoolYear = "2023/2024",
                Context = "", CapturedAt = DateTimeOffset.UtcNow, SuggestedFileName = "students.pdf",
                Branding = DocumentBrandingSnapshot.FromIdentity(FullIdentity(corruptPng), "2023/2024", showSeal: true),
                ShowSeal = true,
            };
            var document = new StudentListPdfDocument(metadata, [new("M1", "تلميذ", "1AS", "M", "2010-01-01")]);
            AssertValidPdfHeader(document.GeneratePdf());
        });
    }

    private static void VerifyFlowDocBranding(FlowDocument docOff, FlowDocument docOn, string expectedYear)
    {
        BlockUIContainer lhOff = Assert.Single(docOff.Blocks.OfType<BlockUIContainer>(), b => Equals(b.Tag, FlowDocumentBrandingBuilder.LetterheadBlockTag));
        BlockUIContainer ftOff = Assert.Single(docOff.Blocks.OfType<BlockUIContainer>(), b => Equals(b.Tag, FlowDocumentBrandingBuilder.ApprovalFooterBlockTag));
        BlockUIContainer ftOn = Assert.Single(docOn.Blocks.OfType<BlockUIContainer>(), b => Equals(b.Tag, FlowDocumentBrandingBuilder.ApprovalFooterBlockTag));

        string lhText = CollectText(lhOff);
        Assert.Contains(expectedYear, lhText, StringComparison.Ordinal);
        Assert.DoesNotContain("2026/2027", lhText, StringComparison.Ordinal);

        Assert.Equal(1, CountImages(ftOff)); // legacy signature only
        Assert.Equal(2, CountImages(ftOn));  // legacy signature + seal once at end
    }

    private static FlowDocument CreateBaseDoc() => new()
    {
        FlowDirection = FlowDirection.RightToLeft,
        PageWidth = 793.7,
        PageHeight = 1122.5,
        PagePadding = new Thickness(40),
    };

    private static void AssertValidPdfHeader(byte[] bytes)
    {
        Assert.NotNull(bytes);
        Assert.True(bytes.Length > 200);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
    }

    private static byte[] CreatePngBytes(int width, int height, Color color)
    {
        var visual = new DrawingVisual();
        using (DrawingContext ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, width, height));
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static int CountImages(DependencyObject root)
    {
        int count = root is Image ? 1 : 0;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dep)
            {
                count += CountImages(dep);
            }
        }

        return count;
    }

    private static string CollectText(DependencyObject root)
    {
        var sb = new StringBuilder();
        CollectTextCore(root, sb);
        return sb.ToString();
    }

    private static void CollectTextCore(DependencyObject node, StringBuilder sb)
    {
        if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text))
        {
            sb.AppendLine(tb.Text);
        }

        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dep)
            {
                CollectTextCore(dep, sb);
            }
        }
    }
}
