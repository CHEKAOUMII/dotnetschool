using Pencil2.App.Shell;
using Xunit;

namespace Pencil2.App.Tests.Shell;

/// <summary>M10: async commands must not re-enter and must not let exceptions escape.</summary>
public sealed class AsyncCommandTests
{
    [Fact]
    public async Task ExecuteIgnoresReentrantCalls()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var command = new AsyncCommand(
            async _ =>
            {
                calls++;
                try
                {
                    await gate.Task;
                }
                finally
                {
                    completed.TrySetResult();
                }
            },
            _ => { });

        command.Execute(null);
        command.Execute(null);
        gate.SetResult();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, calls);
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public async Task ExecuteReportsExceptionsInsteadOfEscaping()
    {
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new AsyncCommand(
            _ => throw new InvalidOperationException("boom"),
            ex => reported.TrySetResult(ex));

        command.Execute(null);

        Exception error = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsType<InvalidOperationException>(error);
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public void CanExecuteFalseBlocksExecution()
    {
        int calls = 0;
        var command = new AsyncCommand(_ =>
        {
            calls++;
            return Task.CompletedTask;
        }, _ => { }, _ => false);

        command.Execute(null);

        Assert.Equal(0, calls);
    }
}
