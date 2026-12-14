namespace Pencil2.App.Common;

internal static class BackgroundTaskExtensions
{
    internal static void LogFault(this Task task, string operation)
    {
        if (!task.IsCompletedSuccessfully)
        {
            _ = task.ContinueWith(
                static (failed, name) => Serilog.Log.Error(failed.Exception, "Background operation {Operation} failed", name),
                operation, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
    }
}
