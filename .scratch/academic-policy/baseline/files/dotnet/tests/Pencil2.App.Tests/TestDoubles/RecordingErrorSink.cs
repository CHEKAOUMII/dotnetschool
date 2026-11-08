using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;

namespace Pencil2.App.Tests.TestDoubles;

public sealed class RecordingErrorSink : ICommandErrorSink
{
    public List<Exception> Reported { get; } = new();
    public List<Exception> Described { get; } = new();

    public void Report(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Reported.Add(exception);
    }

    public UserError Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Described.Add(exception);
        return new UserError(ErrorKind.Unexpected, exception.Message, MessageSeverity.Error, null, string.Empty);
    }
}
