using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.App.Common.Documents;
using Pencil2.App.Students;
using Pencil2.Application.SettingsMin;
using QuestPDF.Fluent;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        _ = new System.Windows.Application();
        typeof(PdfDocumentTheme).Assembly.GetType("Pencil2.App.Common.Documents.PdfFontRegistry")!
            .GetMethod("EnsureRegistered", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
        string scratchTemp = Path.GetFullPath(".scratch/school-document-branding/visual-review/temp");
        Directory.CreateDirectory(scratchTemp);
        QuestPDF.Settings.TemporaryStoragePath = scratchTemp;
        RunReview();
    }

    private static void RunReview()
    {
        string output = Path.GetFullPath(".scratch/school-document-branding/visual-review/output");
        Directory.CreateDirectory(output);
        foreach (int scale in new[] { 30, 250 })
        {
            SchoolIdentity identity = SchoolIdentity.Defaults with
            {
                SchoolName = "الثانوية التأهيلية النموذجية للتربية والتكوين والبحث العلمي",
                Academy = "الأكاديمية الجهوية للتربية والتكوين لجهة الدار البيضاء سطات",
                Directorate = "المديرية الإقليمية للتربية الوطنية والتعليم الأولي",
                DirectorName = "محمد الإدريسي", City = "الدار البيضاء", SchoolCode = "123456",
                MinistryLogoBase64 = Shape(Colors.SteelBlue), LogoBase64 = Shape(Colors.ForestGreen),
                SealBase64 = Shape(Colors.DarkRed), MinistryLogoScale = scale, LogoScale = scale, SealScale = scale,
            };
            var snapshot = DocumentBrandingSnapshot.FromIdentity(identity, "2023/2024", showSeal: true);
            var metadata = new PdfDocumentMetadata
            {
                Kind = "students", Title = "لائحة التلاميذ", SchoolYear = "2023/2024", Context = "القسم التجريبي",
                CapturedAt = new DateTimeOffset(2026, 11, 14, 10, 0, 0, TimeSpan.Zero),
                SuggestedFileName = "students.pdf", Branding = snapshot, ShowSeal = true,
            };
            var rows = Enumerable.Range(1, 80).Select(i => new StudentPdfRow($"M{i:000}", $"التلميذ التجريبي {i}", "1AS-1", "ذكر", "2010-01-01")).ToImmutableArray();
            var pdf = new StudentListPdfDocument(metadata, rows);
            int page = 0;
            foreach (byte[] png in pdf.GenerateImages())
                File.WriteAllBytes(Path.Combine(output, $"pdf-{scale}-{++page}.png"), png);

            FlowDocument flow = FlowDocumentBrandingBuilder.BuildPreviewDocument(snapshot, metadata.CapturedAt, true);
            flow.PageWidth = 793.7;
            flow.PageHeight = 1122.5;
            flow.ColumnWidth = 800;
            var paginator = ((IDocumentPaginatorSource)flow).DocumentPaginator;
            paginator.ComputePageCount();
            var visual = paginator.GetPage(0).Visual;
            var bitmap = new RenderTargetBitmap(794, 1123, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(output, $"flow-{scale}.png"));
            encoder.Save(file);
            Console.WriteLine($"scale={scale}, PDF pages={page}, Flow pages={paginator.PageCount}");
        }
    }

    private static string Shape(Color color)
    {
        var visual = new DrawingVisual();
        using (DrawingContext drawing = visual.RenderOpen())
            drawing.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.Black, 2), new Point(60, 60), 55, 55);
        var bitmap = new RenderTargetBitmap(120, 120, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return Convert.ToBase64String(stream.ToArray());
    }
}
