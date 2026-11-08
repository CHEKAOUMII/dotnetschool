namespace Pencil2.App.Timetable;

internal sealed class TimetableUiDispatcher
{
    private readonly System.Windows.Threading.Dispatcher? _dispatcher =
        System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);

    public void Refresh(Action refresh)
    {
        System.Windows.Threading.Dispatcher? dispatcher = _dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(refresh);
        }
        else
        {
            refresh();
        }
    }
}
