using System.IO;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.Domain.Common;
using Serilog;
using Xunit;

namespace Pencil2.App.Tests.Shell;

public sealed class ShutdownFailurePresenterTests
{
    private const string FixedId = "TESTID01";

    [Fact]
    public async Task UnexpectedFailureShowsWarningWithReferenceAndNoRawExceptionText()
    {
        ResxLocalizer localizer = new();
        var messages = new CapturingMessages();
        var sink = new CommandErrorSink(
            messages, localizer, () => FixedId, new LoggerConfiguration().CreateLogger());

        await ShutdownFailurePresenter.PresentAsync(
            new InvalidOperationException("secret database path"), sink, messages, localizer);

        ActionRequest request = Assert.Single(messages.Actions);
        Assert.Empty(messages.Confirms);
        Assert.Equal(localizer.GetString("Shutdown.BackupWarningTitle"), request.Title);
        Assert.Equal(ConfirmType.Warning, request.Type);
        Assert.Equal(localizer.GetString("DialogConfirmInfo"), Assert.Single(request.Buttons));
        Assert.Contains(localizer.GetString("Shutdown.BackupFailed"), request.Message);
        Assert.Contains(FixedId, request.Message);
        Assert.DoesNotContain("secret database path", request.Message);
    }

    [Fact]
    public async Task TimeoutShowsTimedOutWarningWithReference()
    {
        ResxLocalizer localizer = new();
        var messages = new CapturingMessages();
        var sink = new CommandErrorSink(
            messages, localizer, () => FixedId, new LoggerConfiguration().CreateLogger());

        await ShutdownFailurePresenter.PresentAsync(
            new TimeoutException("internal timeout detail"), sink, messages, localizer);

        ActionRequest request = Assert.Single(messages.Actions);
        Assert.Contains(localizer.GetString("Shutdown.BackupTimedOut"), request.Message);
        Assert.DoesNotContain(localizer.GetString("Shutdown.BackupFailed"), request.Message);
        Assert.Contains(FixedId, request.Message);
        Assert.DoesNotContain("internal timeout detail", request.Message);
    }

    [Fact]
    public async Task CancelledFailureShowsNoWarningDialog()
    {
        ResxLocalizer localizer = new();
        var messages = new CapturingMessages();
        var sink = new CommandErrorSink(
            messages, localizer, () => FixedId, new LoggerConfiguration().CreateLogger());

        await ShutdownFailurePresenter.PresentAsync(
            new OperationCanceledException(), sink, messages, localizer);

        Assert.Empty(messages.Actions);
        Assert.Empty(messages.Confirms);
    }

    [Fact]
    public async Task KnownAndExpectedFailuresIncludeSpecificLocalizedMessageOnSecondLine()
    {
        ResxLocalizer localizer = new();
        var messages = new CapturingMessages();
        var sink = new CommandErrorSink(
            messages, localizer, () => FixedId, new LoggerConfiguration().CreateLogger());

        await ShutdownFailurePresenter.PresentAsync(
            new IOException("raw path", unchecked((int)0x80070070)), sink, messages, localizer);
        await ShutdownFailurePresenter.PresentAsync(
            new BusinessRuleException("فشل النسخ الاحتياطي المخصص"), sink, messages, localizer);

        Assert.Equal(2, messages.Actions.Count);

        string knownMessage = messages.Actions[0].Message;
        Assert.Contains(localizer.GetString("Shutdown.BackupFailed") + "\n", knownMessage, StringComparison.Ordinal);
        Assert.Contains(localizer.GetString("Error.DiskFull"), knownMessage, StringComparison.Ordinal);
        Assert.Contains(FixedId, knownMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("raw path", knownMessage, StringComparison.Ordinal);

        string expectedMessage = messages.Actions[1].Message;
        Assert.Equal(
            localizer.GetString("Shutdown.BackupFailed") + "\nفشل النسخ الاحتياطي المخصص",
            expectedMessage);
    }

    private sealed class CapturingMessages : IMessageService
    {
        public List<ActionRequest> Actions { get; } = new();
        public List<ConfirmRequest> Confirms { get; } = new();

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info)
        {
        }

        public ILoadingHandle Loading(string message) => throw new NotSupportedException();

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            Confirms.Add(request);
            return Task.FromResult(new ConfirmResult(false, null, true));
        }

        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default)
        {
            Actions.Add(request);
            return Task.FromResult(0);
        }

        public void ReportValidation(IEnumerable<FieldValidation> issues)
        {
        }

        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised
        {
            add { }
            remove { }
        }

        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported
        {
            add { }
            remove { }
        }
    }
}
