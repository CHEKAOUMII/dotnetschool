// Task 9 / D-RF8: restore ends with "restart required". The relaunch is a port
// so tests and non-WPF hosts can substitute it; the production implementation
// frees the single-instance mutex, starts a fresh process and shuts this one
// down.
using System.ComponentModel;
using System.Diagnostics;
using Serilog;

namespace Pencil2.App.Services;

public interface IAppRestart
{
    /// <summary>Relaunches the app and exits the current process.</summary>
    void Restart();
}

public sealed class ProcessAppRestart : IAppRestart
{
    /// <summary>
    /// Lets the WPF host release its single-instance guard before the new process
    /// starts; otherwise the relaunch would immediately exit as a second instance.
    /// </summary>
    internal Action? BeforeLaunch { get; set; }

    /// <summary>
    /// When enabled by <see cref="App"/>, defers mutex release and process spawn until
    /// <see cref="App.OnExit"/> finishes disposing the host and flushing the exclusive log file.
    /// </summary>
    internal bool DeferLaunchUntilExit { get; set; }

    internal bool LaunchRequested { get; private set; }

    internal void CompleteDeferredLaunch()
    {
        if (!LaunchRequested)
        {
            return;
        }

        LaunchRequested = false;
        BeforeLaunch?.Invoke();
        Launch();
    }

    public void Restart()
    {
        System.Windows.Application? application = System.Windows.Application.Current;
        if (DeferLaunchUntilExit && application is not null)
        {
            LaunchRequested = true;
            if (application.Dispatcher.CheckAccess())
            {
                if (!application.Dispatcher.HasShutdownStarted)
                {
                    application.Shutdown();
                }
            }
            else
            {
                application.Dispatcher.Invoke(() =>
                {
                    if (!application.Dispatcher.HasShutdownStarted)
                    {
                        application.Shutdown();
                    }
                });
            }

            return;
        }

        if (application is null || application.Dispatcher.CheckAccess() || application.Dispatcher.HasShutdownStarted)
        {
            BeforeLaunch?.Invoke();
            application?.Shutdown();
            Launch();
            return;
        }

        application.Dispatcher.Invoke(() =>
        {
            BeforeLaunch?.Invoke();
            application.Shutdown();
            Launch();
        });
    }

    private static void Launch()
    {
        try
        {
            string? processPath = Environment.ProcessPath;
            if (processPath is null)
            {
                Log.Error("Restore requires a relaunch but the process path is unavailable");
                return;
            }

            var startInfo = new ProcessStartInfo(processPath)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            foreach (string argument in Environment.GetCommandLineArgs().Skip(1))
            {
                startInfo.ArgumentList.Add(argument);
            }

            using Process? process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
            or IOException or UnauthorizedAccessException)
        {
            Log.Error(ex, "Restore relaunch failed; start the app again to reopen the restored database");
        }
    }
}
