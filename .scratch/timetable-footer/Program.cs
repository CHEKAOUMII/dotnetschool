using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Views;
using Xunit.Abstractions;
using Xunit.Sdk;

internal static class Program
{
    private static readonly string Root = @"D:\Projects\dotnetschool\.scratch\timetable-footer";
    private static readonly string TestBin = Path.Combine(Root, "artifacts/bin/Pencil2.App.Tests/debug");

    [STAThread]
    private static int Main(string[] args)
    {
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            string path = Path.Combine(TestBin, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        return args.Contains("render-grid") ? GridEvidence.Render(Root)
            : args.Contains("render") ? RenderFooters() : RunTests();
    }

    private static int RunTests()
    {
        System.Runtime.InteropServices.NativeLibrary.Load(Path.Combine(TestBin, "runtimes/win-x64/native/e_sqlite3.dll"));
        System.Runtime.InteropServices.NativeLibrary.Load(Path.Combine(TestBin, "runtimes/win-x64/native/e_sqlcipher.dll"));
        var assembly = Assembly.LoadFrom(Path.Combine(TestBin, "Pencil2.App.Tests.dll"));
        var diagnostics = new TestSink();
        using var framework = new XunitTestFramework(diagnostics);
        using var discovery = framework.GetDiscoverer(new ReflectionAssemblyInfo(assembly));
        var options = new TestOptions();
        options.SetValue("xunit.discovery.PreEnumerateTheories", true);
        options.SetValue("xunit.execution.DisableParallelization", true);
        var discovered = new TestSink();
        discovery.Find(false, discovered, options);
        if (!discovered.Complete.Wait(TimeSpan.FromSeconds(45))) throw new TimeoutException("Discovery");
        var cases = discovered.Cases.Where(c => c.TestMethod.TestClass.Class.Name.Contains(".Timetable.")).ToList();
        string? filter = Environment.GetEnvironmentVariable("TIMETABLE_TEST_FILTER");
        if (!string.IsNullOrWhiteSpace(filter)) cases = cases.Where(c => c.DisplayName.Contains(filter)).ToList();
        Console.WriteLine($"Discovered {cases.Count} timetable cases.");
        var executed = new TestSink();
        using var executor = framework.GetExecutor(assembly.GetName());
        executor.RunTests(cases, executed, options);
        if (!executed.Complete.Wait(TimeSpan.FromSeconds(60))) throw new TimeoutException("Execution");
        Console.WriteLine($"Passed {executed.Passed}; Failed {executed.Failed}; Skipped {executed.Skipped}");
        return executed.Failed == 0 && executed.Passed > 0 ? 0 : 1;
    }

    private static int RenderFooters()
    {
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (string theme in new[] { "Colors.Light.xaml", "Pencil.xaml" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/" + theme) });
        var assignments = new[]
        {
            new SubjectTeacherAssignment("عربية", "ليلى المهيلي"),
            new SubjectTeacherAssignment("إنجليزية", "أمل بيدان"),
            new SubjectTeacherAssignment("تربية بدنية", "محمد أمين الشيخ"),
            new SubjectTeacherAssignment("فلسفة", "يوسف الزهري"),
            new SubjectTeacherAssignment("فرنسية", "شيماء الكلوش"),
            new SubjectTeacherAssignment("اجتماعيات", "عبد الرحيم الميلودي"),
            new SubjectTeacherAssignment("فيزياء", "حياة جابر"),
            new SubjectTeacherAssignment("رياضيات", "كوثر أشريكة"),
            new SubjectTeacherAssignment("تربية إسلامية", "محمد وردي"),
            new SubjectTeacherAssignment("علوم", "حنان الكريمي"),
        };
        var context = new FooterContext();
        for (int row = 0; row < 4; row++)
            context.ClassTeacherRosterRows.Add(Enumerable.Range(0, 3)
                .Select(column => column * 4 + row)
                .Select(index => index < assignments.Length ? assignments[index] : new SubjectTeacherAssignment("", "")).ToList());
        var page = new TimetableView { DataContext = context };
        page.Measure(new Size(1400, 1600));
        page.Arrange(new Rect(0, 0, 1400, 1600));
        page.UpdateLayout();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var tabs = Descendants(page).OfType<TabControl>().Single();
        foreach (int index in new[] { 1, 0 })
        {
            tabs.SelectedIndex = index;
            page.UpdateLayout();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var footer = Descendants(page).OfType<Border>()
                .Single(b => AutomationProperties.GetName(b).StartsWith("لائحة"));
            ((Grid)footer.Parent).Children.Remove(footer);
            footer.DataContext = context;
            footer.FlowDirection = FlowDirection.RightToLeft;
            System.Windows.Documents.TextElement.SetFontFamily(footer, (FontFamily)app.FindResource("Pencil.FontMain"));
            Render(footer, index == 1 ? "class-footer.png" : "teacher-footer.png", 1100);
            if (index == 1)
            {
                string[] labels = Descendants(footer).OfType<TextBlock>().Select(t => t.Text).ToArray();
                if (labels.Count(s => s == "المادة") != 3 || labels.Count(s => s == "الأستاذ") != 3 || !labels.Contains("حنان الكريمي"))
                    throw new InvalidOperationException("Missing headings or final assignment");
                Render(footer, "class-footer-narrow.png", 650);
            }
        }
        Console.WriteLine("Both WPF footers rendered with all headings and assignments.");
        return 0;
    }

    private static void Render(FrameworkElement footer, string name, int width)
    {
        var canvas = new Border { Child = footer, Background = Brushes.White };
        canvas.Measure(new Size(width, 1000));
        int height = (int)Math.Ceiling(canvas.DesiredSize.Height);
        canvas.Arrange(new Rect(0, 0, width, height));
        canvas.UpdateLayout();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(Root, name));
        encoder.Save(stream);
        canvas.Child = null;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}

public sealed class FooterContext
{
    public bool IsBusy => false;
    public bool IsEmpty => false;
    public int ActiveTabIndex { get; set; } = 1;
    public List<List<SubjectTeacherAssignment>> ClassTeacherRosterRows { get; } = new();
    public string TeacherAssignedClassesText => "2BACSH-1 + 2BACSH-2 + 2BACSH-3 + TCLSH-4 + TCSF-4 + TCSF-5";
}

internal sealed class TestOptions : ITestFrameworkDiscoveryOptions, ITestFrameworkExecutionOptions
{
    private readonly Dictionary<string, object?> options = new();
    public TValue GetValue<TValue>(string name) => options.TryGetValue(name, out object? option) ? (TValue)option! : default!;
    public void SetValue<TValue>(string name, TValue option) => options[name] = option;
}

internal sealed class TestSink : IMessageSink
{
    public ManualResetEventSlim Complete { get; } = new();
    public List<ITestCase> Cases { get; } = new();
    public int Passed, Failed, Skipped;
    public bool OnMessage(IMessageSinkMessage message)
    {
        if (message is ITestCaseDiscoveryMessage found) Cases.Add(found.TestCase);
        if (message is IDiscoveryCompleteMessage) Complete.Set();
        if (message is ITestPassed passed) { Passed++; Console.WriteLine("PASS " + passed.Test.DisplayName); }
        if (message is ITestFailed failed) { Failed++; Console.WriteLine("FAIL " + failed.Test.DisplayName + "\n" + string.Join("\n", failed.Messages) + "\n" + string.Join("\n", failed.StackTraces)); }
        if (message is ITestSkipped) Skipped++;
        if (message is ITestAssemblyFinished) Complete.Set();
        if (message is IErrorMessage error) { Failed++; Console.WriteLine("ERROR " + string.Join("\n", error.Messages)); }
        return true;
    }
}
