using Pencil2.App.Services;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Services;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class MessagingUiThreadTests
{
    [Fact]
    public async Task ToastFromThreadPoolAddsTheItemOnTheDispatcherThread()
    {
        int uiThreadId = WpfTestApp.Run(() => Environment.CurrentManagedThreadId);
        WpfMessageService messages = new(new ResxLocalizer());
        int? handlerThreadId = null;
        messages.ToastRaised += (_, _) => handlerThreadId = Environment.CurrentManagedThreadId;

        await Task.Run(() => messages.Toast("from the pool", MessageSeverity.Warning));

        Assert.Equal(uiThreadId, handlerThreadId);
    }
}

public sealed class MessagingTests
{
    [Fact]
    public void ToastWithNoSubscriberCallsNoSurfaceFallbackForWarningAndErrorOnly()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        List<(string Message, MessageSeverity Severity)> dispatched = [];
        messages.NoSurfaceFallback = (msg, sev) => dispatched.Add((msg, sev));

        messages.Toast("info message", MessageSeverity.Info);
        messages.Toast("success message", MessageSeverity.Success);
        messages.Toast("warning message", MessageSeverity.Warning);
        messages.Toast("error message", MessageSeverity.Error);

        Assert.Equal(2, dispatched.Count);
        Assert.Equal(("warning message", MessageSeverity.Warning), dispatched[0]);
        Assert.Equal(("error message", MessageSeverity.Error), dispatched[1]);
    }

    [Fact]
    public void ToastWithSubscriberNeverCallsNoSurfaceFallback()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        bool fallbackCalled = false;
        messages.NoSurfaceFallback = (_, _) => fallbackCalled = true;

        List<(string Message, MessageSeverity Severity)> received = [];
        messages.ToastRaised += (_, args) => received.Add(args);

        messages.Toast("warning message", MessageSeverity.Warning);
        messages.Toast("error message", MessageSeverity.Error);
        messages.Toast("info message", MessageSeverity.Info);

        Assert.False(fallbackCalled);
        Assert.Equal(3, received.Count);
    }

    [Fact]
    public void ToastWithNoSubscriberAndNullFallbackIsNoOp()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        Assert.Null(messages.NoSurfaceFallback);

        // Does not throw
        messages.Toast("info message", MessageSeverity.Info);
        messages.Toast("warning message", MessageSeverity.Warning);
        messages.Toast("error message", MessageSeverity.Error);
    }
}
