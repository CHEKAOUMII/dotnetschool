using System.Reflection;
using System.IO;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Teachers;
using Pencil2.App.Teachers.Views;
using Pencil2.App.Teachers.Documents;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var tests = typeof(Pencil2.App.Tests.Teachers.TeacherDocumentPdfTests).Assembly;
        var harness = tests.GetType("Pencil2.App.Tests.TestSupport.WpfTestApp", throwOnError: true)!;
        var run = harness.GetMethod("Run", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
            [typeof(Action)])!;
        run.Invoke(null, [(Action)Probe]);
    }

    private static void Probe()
    {
        var fixture = typeof(Pencil2.App.Tests.Teachers.TeacherDocumentPdfTests)
            .GetMethod("BuildSnapshot", BindingFlags.NonPublic | BindingFlags.Static)!;
        var snapshot = (TeacherDocumentSnapshot)fixture.Invoke(null, [true])!;
        var build = typeof(FlowDocumentTeacherDocumentPrintService)
            .GetMethod("BuildPersonalForm", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var size in new[] { (793.7, 1122.5), (740.0, 1060.0) })
        {
            var document = (FlowDocument)build.Invoke(null, [snapshot])!;
            document.PageWidth = size.Item1;
            document.PageHeight = size.Item2;
            var paginator = ((IDocumentPaginatorSource)document).DocumentPaginator;
            paginator.ComputePageCount();
            Console.WriteLine($"Printable area {size.Item1} x {size.Item2}: {paginator.PageCount} pages; column width {document.ColumnWidth}");
            if (size.Item1 == 740)
            {
                for (int index = 0; index < paginator.PageCount; index++)
                {
                    var page = paginator.GetPage(index);
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(page.Size.Width),
                        (int)Math.Ceiling(page.Size.Height), 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(page.Visual);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create($".scratch/teacher-personal-form/execution/qa-direct-print-{index + 1}.png");
                    encoder.Save(stream);
                }
            }
        }
        RenderWorkspace();
        new Pencil2.App.Tests.Teachers.TeacherWorkspaceOutputGatingTests()
            .PopulatedWorkspaceBindsEveryTabWithoutWritingReadOnlyState();
        Console.WriteLine("Populated workspace: all five tabs passed binding/layout check.");
    }

    private static void RenderWorkspace()
    {
        Type harnessType = typeof(Pencil2.App.Tests.Teachers.TeacherWorkspaceOutputGatingTests)
            .GetNestedType("Harness", BindingFlags.NonPublic)!;
        object harness = Activator.CreateInstance(harnessType, nonPublic: true)!;
        using var vm = (TeacherWorkspaceViewModel)harnessType.GetMethod("CreateViewModel")!.Invoke(harness, null)!;
        vm.LoadAsync(7, "2025/2026", "secondary_collegial").GetAwaiter().GetResult();
        foreach (string theme in new[] { "Light", "Dark" })
        {
            System.Windows.Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/Pencil2.UI;component/Themes/Colors.{theme}.xaml"),
            };
            var view = new TeacherWorkspaceView { DataContext = vm };
            var root = new Border
            {
                Background = (Brush)System.Windows.Application.Current.FindResource("Pencil.Background"),
                Child = view,
            };
            root.Measure(new Size(1240, 800));
            root.Arrange(new Rect(0, 0, 1240, 800));
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap(1240, 800, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create($".scratch/teacher-personal-form/execution/qa-workspace-{theme.ToLowerInvariant()}.png");
            encoder.Save(stream);
            view.DataContext = null;
        }
    }
}
