using Pencil2.App.Common.Errors;
using Pencil2.App.Services;

namespace Pencil2.App.Common.Mvvm;

public sealed class CommandErrorSink : ICommandErrorSink
{
    private readonly IMessageService _messages;
    private readonly ILocalizer _localizer;
    private readonly Func<string>? _newErrorId;
    private readonly Serilog.ILogger? _logger;

    public CommandErrorSink(IMessageService messages, ILocalizer localizer)
        : this(messages, localizer, null, null)
    {
    }

    internal CommandErrorSink(
        IMessageService messages,
        ILocalizer localizer,
        Func<string>? newErrorId = null,
        Serilog.ILogger? logger = null)
    {
        _messages = messages ?? throw new ArgumentNullException(nameof(messages));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _newErrorId = newErrorId;
        _logger = logger;
    }

    internal static string NewErrorId() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    public UserError Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return ErrorPresenter.Present(exception, _localizer, _logger ?? Serilog.Log.Logger, _newErrorId ?? NewErrorId);
    }

    public void Report(Exception exception)
    {
        var error = Describe(exception);
        if (error.Kind != ErrorKind.Cancelled)
        {
            _messages.Toast(error.Message, error.Severity);
        }
    }
}
