using System.Windows;
using System.Windows.Threading;

namespace Pencil2.App.Tests.TestSupport;

/// <summary>
/// One long-lived STA thread that owns the process-wide <see cref="Application"/>
/// (Pencil2.UI resources merged, like App.xaml). WPF allows a single Application
/// per process, so UI tests run their bodies on this dispatcher.
/// </summary>
internal static class WpfTestApp
{
    private const string PackBase = "pack://application:,,,/Pencil2.UI;component/Themes/";
    private static readonly Lazy<Dispatcher> UiDispatcher = new(Start);

    public static void Run(Action action) => UiDispatcher.Value.Invoke(action);

    public static T Run<T>(Func<T> func) => UiDispatcher.Value.Invoke(func);

    private static Dispatcher Start()
    {
        Dispatcher? dispatcher = null;
        using ManualResetEventSlim ready = new();
        Thread thread = new(() =>
        {
            System.Windows.Application app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(PackBase + "Colors.Light.xaml") });
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(PackBase + "Pencil.xaml") });
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "WpfTestApp",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }
}
