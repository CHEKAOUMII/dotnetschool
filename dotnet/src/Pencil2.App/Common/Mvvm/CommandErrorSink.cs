// Production sink: structured log plus an error toast through the shell.

using Pencil2.App.Services;
using Serilog;

namespace Pencil2.App.Common.Mvvm;

public sealed class CommandErrorSink(IMessageService messages) : ICommandErrorSink
{
    public void Report(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Log.Error(exception, "Command failed");
        string message = string.IsNullOrWhiteSpace(exception.Message)
            ? exception.GetType().Name
            : exception.Message;
        messages.Toast(message, MessageSeverity.Error);
    }
}
