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
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using QuestPDF.Fluent;
using Xunit;
using ImageGenerationSettings = QuestPDF.Infrastructure.ImageGenerationSettings;

namespace Pencil2.App.Tests.Common;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class DocumentBrandingTests
{
    [Theory]
    [InlineData(30, 30)]
    [InlineData(100, 100)]
    [InlineData(180, 180)]
    [InlineData(250, 250)]
    [InlineData(400, 180)]
    public void SettingsPreviewSizesAllThreeImagesAtTheRequestedScale(int ministryScale, int otherScale)
    {
        WpfTestApp.Run(() =>
        {
            var branding = DocumentBrandingSnapshot.FromIdentity(ScaledIdentity(otherScale) with { MinistryLogoScale = ministryScale });
            FlowDocument preview = FlowDocumentBrandingBuilder.BuildPreviewDocument(branding, DateTimeOffset.UnixEpoch, showSeal: true);
            foreach (BlockUIContainer block in preview.Blocks.OfType<BlockUIContainer>())
            {
                block.Child.Measure(new Size(684, double.PositiveInfinity));
            }

            Image[] images = FindImages(preview).ToArray();
            Assert.Equal(3, images.Length);
            Assert.Equal(80 * ministryScale / 100.0, ImageWidth(images[0]), 0);
            Assert.Equal(80 * otherScale / 100.0, ImageWidth(images[1]), 0);
            Assert.Equal(Math.Round(72 * otherScale / 100.0), ImageWidth(images[2]), 0);
        });
    }

    [Theory]
    [InlineData(30, 30, false)]
    [InlineData(100, 100, false)]
    [InlineData(180, 180, false)]
    [InlineData(250, 250, false)]
    [InlineData(400, 180, false)]
    [InlineData(400, 180, true)]
    public void PdfLetterheadAndFooterUseTheSavedDimensions(int ministryScale, int otherScale, bool squareMinistryLogo)
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            var metadata = new PdfDocumentMetadata
            {
                Kind = "branding", Title = "اختبار الترويسة", SchoolYear = "2026/2027", Context = string.Empty,
                CapturedAt = DateTimeOffset.UnixEpoch, SuggestedFileName = "branding.pdf",
                Branding = DocumentBrandingSnapshot.FromIdentity(
                    ScaledIdentity(otherScale, squareMinistryLogo) with { MinistryLogoScale = ministryScale }, showSeal: true),
            };
            byte[] page = Assert.Single(Document.Create(document => document.Page(page =>
            {
                PdfDocumentTheme.PortraitPage(page, metadata);
                page.Content().Column(column => PdfDocumentTheme.ComposeApprovalFooter(column, metadata));
            })).GenerateImages(new ImageGenerationSettings { RasterDpi = 72 }));

            Assert.InRange(ColorWidth(page, Colors.Red), 0.6 * ministryScale - 2, 0.6 * ministryScale + 2);
            Assert.InRange(ColorWidth(page, Colors.Green), 0.6 * otherScale - 2, 0.6 * otherScale + 2);
            Assert.InRange(ColorWidth(page, Colors.Blue), 0.54 * otherScale - 2, 0.54 * otherScale + 2);
        });
    }

    [Theory]
    [InlineData(WorkCertificateLanguage.Arabic)]
    [InlineData(WorkCertificateLanguage.French)]
    public void WorkCertificateIncludesTheSavedLogosOnOnePage(WorkCertificateLanguage language)
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            var certificate = new WorkCertificate
            {
                SchoolYear = "2026/2027", Number = 3, TeacherId = 1,
                IssueDate = new DateOnly(2026, 11, 29), Language = language, Gender = "2",
                EmployeeName = language == WorkCertificateLanguage.Arabic ? "سلمى أمين" : "Salma Amine",
                Cin = "AB123456", Ppr = "1234567", HireDate = "2008-09-05",
                Cadre = language == WorkCertificateLanguage.Arabic ? "أستاذة التعليم الثانوي الإعدادي"
                    : "Professeure de l’enseignement secondaire collégial",
                Function = language == WorkCertificateLanguage.Arabic ? "التدريس" : "Enseignement",
            };
            var branding = DocumentBrandingSnapshot.FromIdentity(
                ScaledIdentity(250) with { MinistryLogoScale = 400 }, certificate.SchoolYear);
            StaffDocumentContent content = StaffDocumentContent.Certificate(certificate);
            var document = new WorkCertificateDocument(certificate, branding, content.Title);
            byte[] page = Assert.Single(document.GenerateImages(new ImageGenerationSettings { RasterDpi = 72 }));
            Assert.InRange(ColorWidth(page, Colors.Red), 238, 242);
            Assert.InRange(ColorWidth(page, Colors.Green), 137, 152);

            FlowDocument print = document.BuildPrintDocument();
            print.PageWidth = 740;
            print.PageHeight = 1060;
            DocumentPaginator paginator = ((IDocumentPaginatorSource)print).DocumentPaginator;
            paginator.ComputePageCount();
            Assert.Equal(1, paginator.PageCount);
            Assert.Equal(2, CountImages(print));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedLetterheadStartsTheVisibleMinistryLogoAtTheTop(bool transparentPadding)
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            var identity = ScaledIdentity(250) with
            {
                LogoBase64 = string.Empty,
                MinistryLogoBase64 = Convert.ToBase64String(CreatePngBytes(192, 84,
                    transparentPadding ? Colors.Transparent : Color.FromRgb(252, 252, 252),
                    new Rect(0, 30, 192, 24))),
            };
            var branding = DocumentBrandingSnapshot.FromIdentity(identity, "2026/2027");
            var metadata = new PdfDocumentMetadata
            {
                Kind = "branding", Title = "اختبار الترويسة", SchoolYear = "2026/2027", Context = string.Empty,
                CapturedAt = DateTimeOffset.UnixEpoch, SuggestedFileName = "branding.pdf", Branding = branding,
            };
            byte[] page = Assert.Single(Document.Create(document => document.Page(page =>
            {
                PdfDocumentTheme.LandscapePage(page, metadata);
                page.Content().Text("محتوى الوثيقة");
            })).GenerateImages(new ImageGenerationSettings { RasterDpi = 72 }));
            Int32Rect logoBounds = ColorBounds(page, Colors.Red);
            Assert.InRange(logoBounds.Y, 28, 30);
            Assert.InRange(logoBounds.Width, 148, 152);

            FlowDocument preview = FlowDocumentBrandingBuilder.BuildPreviewDocument(branding, DateTimeOffset.UnixEpoch, showSeal: false);
            var letterhead = (FrameworkElement)Assert.Single(preview.Blocks.OfType<BlockUIContainer>(),
                block => Equals(block.Tag, FlowDocumentBrandingBuilder.LetterheadBlockTag)).Child;
            var logo = (Image)Assert.Single(FindImages(letterhead));
            letterhead.Measure(new Size(684, double.PositiveInfinity));
            letterhead.Arrange(new Rect(0, 0, 684, letterhead.DesiredSize.Height));

            Assert.Equal(24, ((BitmapSource)logo.Source).PixelHeight);
            Assert.Equal(0, logo.TranslatePoint(new Point(), letterhead).Y, 1);
            Assert.Equal(200, ImageWidth(logo), 0);
        });
    }

    private static SchoolIdentity ScaledIdentity(int scale, bool squareMinistryLogo = false) =>
        FullIdentity(Convert.ToBase64String(CreatePngBytes(36, 36, Colors.Green))) with
        {
            MinistryLogoBase64 = Convert.ToBase64String(CreatePngBytes(squareMinistryLogo ? 30 : 120, 30, Colors.Red)),
            SealBase64 = Convert.ToBase64String(CreatePngBytes(36, 36, Colors.Blue)),
            SignatureBase64 = string.Empty,
            MinistryLogoScale = scale,
            LogoScale = scale,
            SealScale = scale,
        };

    [Fact]
    public void StaffMinutesUseTheSavedLogosInPdfAndPrinting()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            const string year = "2026/2027";
            var entry = new Teacher { FullName = "أستاذ تجريبي", Subject = "الرياضيات", SchoolYear = year };
            var branding = DocumentBrandingSnapshot.FromIdentity(ScaledIdentity(250) with { MinistryLogoScale = 400 }, year);
            var content = (StaffMinutesStaffDocument)StaffDocumentContent.Minutes(
                new(StaffMinutesKind.TeachingEntry, "دخول"), year, new DateOnly(2026, 11, 29),
                StaffMinutesLayout.DefaultFor(StaffMinutesKind.TeachingEntry), [new(1, entry, "الرياضيات")], "الرياضيات");
            var document = new StaffMinutesDocument(content, branding);
            byte[] page = Assert.Single(document.GenerateImages(new ImageGenerationSettings { RasterDpi = 72 }));
            Assert.InRange(ColorWidth(page, Colors.Red), 238, 242);
            Assert.InRange(ColorWidth(page, Colors.Green), 148, 152);
            Assert.Equal(2, CountImages(document.BuildPrintDocument()));
        });
    }

    private static double ImageWidth(Image image) => image.DesiredSize.Width - image.Margin.Left - image.Margin.Right;

    private static IEnumerable<Image> FindImages(DependencyObject element) => element is Image image ? [image]
        : LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().SelectMany(FindImages);

    private static int ColorWidth(byte[] png, Color color) => ColorBounds(png, color).Width;

    private static Int32Rect ColorBounds(byte[] png, Color color)
    {
        using var stream = new MemoryStream(png);
        BitmapFrame frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int stride = bitmap.PixelWidth * 4;
        byte[] pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        int left = bitmap.PixelWidth;
        int right = -1;
        int top = bitmap.PixelHeight;
        int bottom = -1;
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            if (pixels[offset] == color.B && pixels[offset + 1] == color.G && pixels[offset + 2] == color.R)
            {
                int x = offset % stride / 4;
                int y = offset / stride;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }
        return right < left ? Int32Rect.Empty : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
    }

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
    public void UnbrandedTeacherListKeepsCompactCellsAndDocumentYearInFooter()
    {
        WpfTestApp.Run(() =>
        {
            var request = new TeacherPrintRequest(
                [new TeacherPrintRow("أستاذ أول", null, "الرياضيات", null, null, null, false)],
                "2021/2022", "الرياضيات", new DateTime(2025, 10, 15, 9, 30, 0));

            FlowDocument document = FlowDocumentTeacherListPrintService.BuildDocument(request);

            Assert.Equal(FlowDirection.RightToLeft, document.FlowDirection);
            Assert.Equal(new Thickness(42), document.PagePadding);
            Table table = Assert.Single(document.Blocks.OfType<Table>());
            Assert.Equal(new GridLength(1.6, GridUnitType.Star), table.Columns[2].Width);
            TableCell heading = table.RowGroups[0].Rows[0].Cells[2];
            TableCell name = table.RowGroups[1].Rows[0].Cells[2];
            Assert.Equal(FontWeights.Bold, Assert.IsType<Paragraph>(heading.Blocks.FirstBlock).FontWeight);
            Assert.Equal(new Thickness(3, 2, 3, 2), name.Padding);
            Paragraph paragraph = Assert.IsType<Paragraph>(name.Blocks.FirstBlock);
            Assert.Equal(9.5, paragraph.FontSize);
            Assert.Equal(TextAlignment.Right, paragraph.TextAlignment);
            Paragraph footer = Assert.IsType<Paragraph>(document.Blocks.LastBlock);
            Assert.EndsWith(request.SchoolYear, new TextRange(footer.ContentStart, footer.ContentEnd).Text.Trim());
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

    [Fact]
    public void ExplicitShowSealFalseSuppressesSealEvenWhenBrandingEnablesIt()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            var metadata = new PdfDocumentMetadata
            {
                Kind = "branding",
                Title = "اختبار الختم",
                SchoolYear = "2026/2027",
                Context = string.Empty,
                CapturedAt = DateTimeOffset.UnixEpoch,
                SuggestedFileName = "seal.pdf",
                Branding = DocumentBrandingSnapshot.FromIdentity(ScaledIdentity(100), showSeal: true),
                ShowSeal = false,
            };

            Assert.False(metadata.ShowSeal);
            byte[] page = Assert.Single(Document.Create(document => document.Page(page =>
            {
                PdfDocumentTheme.PortraitPage(page, metadata);
                page.Content().Column(column => PdfDocumentTheme.ComposeApprovalFooter(column, metadata));
            })).GenerateImages(new ImageGenerationSettings { RasterDpi = 72 }));

            Assert.Equal(0, ColorWidth(page, Colors.Blue));
        });
    }

    [Fact]
    public void LetterheadTrimsSchoolYearWhitespace()
    {
        WpfTestApp.Run(() =>
        {
            PdfFontRegistry.EnsureRegistered();
            DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.Empty with { SchoolName = "المؤسسة" };

            byte[] Render(string year) => Assert.Single(Document.Create(document => document.Page(page =>
            {
                page.Size(QuestPDF.Helpers.PageSizes.A4);
                page.Margin(12, QuestPDF.Infrastructure.Unit.Millimetre);
                page.ContentFromRightToLeft();
                page.DefaultTextStyle(style => style.FontFamily(PdfDocumentTheme.ArabicFontFamily).FontSize(10));
                page.Content().Element(c => PdfDocumentTheme.ComposeLetterhead(c, branding, year));
            })).GenerateImages(new ImageGenerationSettings { RasterDpi = 72 }));

            Assert.Equal(Render("2026/2027"), Render("  2026/2027  "));
        });
    }

    [Fact]
    public void FlowDocumentApprovalFooterEnforcesSignatureMaxHeight()
    {
        WpfTestApp.Run(() =>
        {
            SchoolIdentity identity = SchoolIdentity.Defaults with
            {
                SignatureBase64 = Convert.ToBase64String(CreatePngBytes(100, 100, Colors.Green)),
                SignatureScale = 100,
            };
            DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(identity, showSeal: false);
            FlowDocument doc = CreateBaseDoc();

            FlowDocumentBrandingBuilder.AddApprovalFooter(doc, branding, DateTimeOffset.UnixEpoch, showSealOverride: false);

            Image sigImage = Assert.Single(FindImages(doc));
            Assert.Equal(DocumentBrandingSnapshot.DefaultSignatureMaxHeightPx, sigImage.MaxHeight);
        });
    }

    [Fact]
    public void FitImageGuardsZeroOrNonPositiveDimensions()
    {
        WpfTestApp.Run(() =>
        {
            BitmapSource source = BitmapFrame.Create(new MemoryStream(CreatePngBytes(20, 20, Colors.Red)));
            Assert.Equal(new Size(0, 0), FlowDocumentBrandingBuilder.FitImage(source, 0, 100));
            Assert.Equal(new Size(0, 0), FlowDocumentBrandingBuilder.FitImage(source, 100, -5));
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

    private static byte[] CreatePngBytes(int width, int height, Color color, Rect? artwork = null)
    {
        var visual = new DrawingVisual();
        using (DrawingContext ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, width, height));
            if (artwork is Rect bounds)
            {
                ctx.DrawRectangle(Brushes.Red, null, bounds);
            }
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
