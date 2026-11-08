using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Tests.Timetable;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Output;
using Pencil2.App.Timetable.Views;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new System.Windows.Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Light.xaml") });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Pencil.xaml") });
        var fixtureType = typeof(TimetableRedistributionInteractionTests).GetNestedType("Fixture", BindingFlags.NonPublic)!;
        using var fixture = (IDisposable)Activator.CreateInstance(fixtureType, 21)!;
        var redistribution = (TimetableRedistributionViewModel)fixtureType.GetProperty("ViewModel")!.GetValue(fixture)!;
        redistribution.ActivateAsync().GetAwaiter().GetResult();
        object Field(string name) => typeof(TimetableRedistributionViewModel).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(redistribution)!;
        using var main = new TimetableViewModel((ITimetableWorkspaceSession)Field("_session"),
            (ISchoolYearProvider)Field("_schoolYearProvider"), (ICycleProvider)Field("_cycleProvider"),
            (ICommandErrorSink)fixtureType.GetProperty("Errors")!.GetValue(fixture)!,
            (ITimetableSaveService)Field("_saveService"), (IActorProvider)Field("_actorProvider"), (ITimetableOutputService)Field("_output"));
        main.ActivateAsync().GetAwaiter().GetResult();
        string output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../rendered"));
        Directory.CreateDirectory(output);
        var view = new TimetableView { DataContext = main };
        foreach (var tab in Enum.GetValues<TimetableTab>())
        {
            main.ActiveTab = tab;
            Save(view, 1280, 1000, Path.Combine(output, $"{tab}.png"));
        }
        main.ActiveTab = TimetableTab.Teachers;
        main.IsEditMode = true;
        var tabEditor = main.TeacherTab!;
        tabEditor.SelectCell(tabEditor.GetCell(TimetableDays.Monday, DayPeriod.Morning, "H1")!);
        tabEditor.StartMoveCommand.Execute(null);
        tabEditor.HoverMoveTarget(TimetableDays.Tuesday, DayPeriod.Morning, "H1");
        Save(view, 1280, 1000, Path.Combine(output, "Move-preview.png"));
        tabEditor.CancelMove();
        Save(new TimetableRedistributionView { DataContext = redistribution }, 1280, 1000, Path.Combine(output, "Redistribution.png"));
        app.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri("pack://application:,,,/Pencil2.UI;component/Themes/Colors.Dark.xaml") };
        Save(new TimetableView { DataContext = main }, 1280, 1000, Path.Combine(output, "Teachers-dark.png"));
        var workspace = main.Workspace!;
        var request = new TimetablePrintRequest(workspace.SchoolYear, workspace.CycleCode, true,
            TimetableOutputKind.Redistribution, "", workspace.DraftDocument, TimetableRedistributionRow.BuildRows(workspace.DraftDocument));
        var paginator = new TimetablePrintPaginator(TimetablePrintDocumentBuilder.BuildDocument(request), request);
        paginator.ComputePageCount();
        for (int i = 0; i < paginator.PageCount; i++)
        {
            var page = paginator.GetPage(i);
            SaveVisual(page.Visual, (int)Math.Ceiling(page.Size.Width), (int)Math.Ceiling(page.Size.Height), Path.Combine(output, $"Print-{i + 1}.png"));
        }
        Console.WriteLine($"Rendered three tabs, redistribution, {paginator.PageCount} print pages to {output}");
        app.Shutdown();
    }

    private static void Save(FrameworkElement element, int width, int height, string path)
    {
        element.Width = width;
        element.Height = height;
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        SaveVisual(element, width, height, path);
    }

    private static void SaveVisual(Visual visual, int width, int height, string path)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
