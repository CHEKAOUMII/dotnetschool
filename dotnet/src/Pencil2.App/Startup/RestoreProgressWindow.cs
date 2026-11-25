using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Services;

namespace Pencil2.App.Startup;

internal sealed class RestoreProgressWindow : Window
{
    private bool _finished;

    private RestoreProgressWindow(ILocalizer localizer, Action cancel)
    {
        Title = localizer.GetString("Backup.RestoreTitle");
        Width = 440;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;

        var panel = new StackPanel { Margin = new Thickness(24) };
        var status = new TextBlock { Text = localizer.GetString("Backup.RestoreProgress"), TextWrapping = TextWrapping.Wrap };
        var button = new Button
        {
            Content = localizer.GetString("DialogCancel"),
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(18, 4, 18, 4),
        };
        panel.Children.Add(status);
        panel.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 8, Margin = new Thickness(0, 12, 0, 12) });
        panel.Children.Add(button);
        Content = panel;

        button.Click += (_, _) => RequestCancel();
        Closing += (_, e) =>
        {
            e.Cancel = !_finished;
            if (e.Cancel)
            {
                RequestCancel();
            }
        };

        void RequestCancel()
        {
            button.IsEnabled = false;
            status.Text = localizer.GetString("Backup.RestoreCancelling");
            cancel();
        }
    }

    internal static async Task RunAsync(ILocalizer localizer, Func<CancellationToken, Task> restore)
    {
        using var cancellation = new CancellationTokenSource();
        var window = new RestoreProgressWindow(localizer, () =>
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        });
        window.Show();
        try
        {
            await Task.Run(() => restore(cancellation.Token), cancellation.Token).ConfigureAwait(true);
        }
        finally
        {
            window._finished = true;
            window.Close();
        }
    }
}
