using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Xunit;

namespace Pencil2.App.Tests.InputProtection;

internal static class AbruptEditorExit
{
    internal static async Task VerifyAsync<T>(string testName, Func<string, Func<Task>, Task> write,
        Func<string, Task> reopen)
    {
        const string workerVariable = "PENCIL2_SYNTHETIC_DRAFT_WORKER";
        if (Environment.GetEnvironmentVariable(workerVariable) is { } directory)
        {
            // The parent terminates this isolated testhost while its editor is still bound.
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        await write(directory, async () =>
                        {
                            // Publish readiness only after closing the file. The parent can kill us immediately.
                            string pending = Path.Combine(directory, "ready.tmp");
                            await File.WriteAllTextAsync(pending, "ok");
                            File.Move(pending, Path.Combine(directory, "ready"));
                            await finished.Task.WaitAsync(TimeSpan.FromSeconds(45));
                        });
                    }
                    catch (Exception ex) { finished.TrySetException(ex); }
                    finally { dispatcher.InvokeShutdown(); }
                });
                Dispatcher.Run();
                finished.TrySetResult();
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await finished.Task;
            return;
        }

        var root = Directory.CreateTempSubdirectory();
        try
        {
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                ArgumentList = { "vstest", typeof(T).Assembly.Location,
                    "--TestCaseFilter:FullyQualifiedName=" + typeof(T).FullName + "." +
                        testName },
            };
            start.Environment[workerVariable] = root.FullName;
            using var worker = Process.Start(start)!;
            Task<string> output = worker.StandardOutput.ReadToEndAsync();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
                while (!File.Exists(Path.Combine(root.FullName, "ready")))
                {
                    if (worker.HasExited) { Assert.Fail(await output); }
                    await poll.WaitForNextTickAsync(timeout.Token);
                }
            }
            finally
            {
                if (!worker.HasExited) { worker.Kill(entireProcessTree: true); }
                await worker.WaitForExitAsync();
                await output.WaitAsync(TimeSpan.FromSeconds(30));
            }
            await reopen(root.FullName);
        }
        finally { root.Delete(true); }
    }
}
