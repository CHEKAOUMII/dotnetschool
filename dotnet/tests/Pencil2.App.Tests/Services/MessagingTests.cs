using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI.Controls;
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

    [Fact]
    public async Task ValidationAndLoadingHandleMarshalEventsOntoTheDispatcherThread()
    {
        int uiThreadId = WpfTestApp.Run(() => Environment.CurrentManagedThreadId);
        WpfMessageService messages = new(new ResxLocalizer());
        List<int> handlerThreads = [];
        List<(string Message, MessageSeverity Severity)> toasts = [];
        IReadOnlyList<FieldValidation>? reportedIssues = null;

        messages.ValidationReported += (_, issues) =>
        {
            handlerThreads.Add(Environment.CurrentManagedThreadId);
            reportedIssues = issues;
        };
        messages.ToastRaised += (_, toast) =>
        {
            handlerThreads.Add(Environment.CurrentManagedThreadId);
            toasts.Add(toast);
        };

        await Task.Run(() =>
        {
            messages.ReportValidation([new FieldValidation("Code", "مطلوب", MessageSeverity.Error)]);
            using ILoadingHandle loading = messages.Loading("جار التحميل...");
            loading.Update("الخطوة الثانية...");
        });

        Assert.NotNull(reportedIssues);
        Assert.Single(reportedIssues!);
        Assert.All(handlerThreads, tid => Assert.Equal(uiThreadId, tid));
        Assert.Equal(
            [
                ("جار التحميل...", MessageSeverity.Info),
                ("DONE:جار التحميل...", MessageSeverity.Info),
                ("الخطوة الثانية...", MessageSeverity.Info),
                ("DONE:الخطوة الثانية...", MessageSeverity.Info),
            ],
            toasts);
    }

    [Fact]
    public void InfoBarAndToastTemplateConfigureLiveRegionSettingsBySeverity()
    {
        WpfTestApp.Run(() =>
        {
            var bar = new InfoBar
            {
                Severity = InfoBarSeverity.Info,
                Message = "معلومة",
                IsOpen = true,
            };
            bar.Measure(new Size(400, 100));
            bar.Arrange(new Rect(0, 0, 400, 100));
            bar.UpdateLayout();
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(bar));

            bar.Severity = InfoBarSeverity.Danger;
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(bar));

            bar.Severity = InfoBarSeverity.Warning;
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(bar));

            var template = (DataTemplate)System.Windows.Application.Current!.FindResource("Ui.Toast");

            var infoHost = new ContentPresenter
            {
                ContentTemplate = template,
                Content = new Pencil2.App.Shell.ToastItem("معلومة", MessageSeverity.Info),
            };
            infoHost.Measure(new Size(400, 100));
            infoHost.Arrange(new Rect(0, 0, 400, 100));
            infoHost.UpdateLayout();
            var infoMessageText = (TextBlock)template.FindName("MessageText", infoHost);
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(infoMessageText));

            var warnHost = new ContentPresenter
            {
                ContentTemplate = template,
                Content = new Pencil2.App.Shell.ToastItem("تنبيه", MessageSeverity.Warning),
            };
            warnHost.Measure(new Size(400, 100));
            warnHost.Arrange(new Rect(0, 0, 400, 100));
            warnHost.UpdateLayout();
            var warnMessageText = (TextBlock)template.FindName("MessageText", warnHost);
            Assert.Equal(AutomationLiveSetting.Assertive, AutomationProperties.GetLiveSetting(warnMessageText));
        });
    }
}

public sealed class MessagingTests
{
    [Fact]
    public void BuildActionButtonsMarksLastButtonAsCancelOnlyWhenMultipleButtonsExist()
    {
        List<DialogButton> single = WpfMessageService.BuildActionButtons(
            new ActionRequest("Title", "Message", ["حسنا"]));
        Assert.Single(single);
        Assert.True(single[0].IsDefault);
        Assert.False(single[0].IsCancel);

        List<DialogButton> multi = WpfMessageService.BuildActionButtons(
            new ActionRequest("Title", "Message", ["حفظ", "تجاهل", "البقاء"], ConfirmType.Warning));
        Assert.Equal(3, multi.Count);
        Assert.True(multi[0].IsDefault);
        Assert.False(multi[0].IsCancel);
        Assert.False(multi[1].IsCancel);
        Assert.True(multi[2].IsCancel);
    }

    [Fact]
    public async Task WpfUserPromptsSuppliesLocalizedDangerConfirmTextWhenLocalizerIsProvided()
    {
        ResxLocalizer localizer = new();
        ConfirmRequest? captured = null;
        var fakeMessages = new CapturingConfirmService(req => captured = req);
        var prompts = new WpfUserPrompts(fakeMessages, localizer);

        bool confirmed = await prompts.ConfirmAsync("حذف", "هل أنت متأكد؟", ConfirmType.Danger);

        Assert.True(confirmed);
        Assert.NotNull(captured);
        Assert.Equal(ConfirmType.Danger, captured!.Type);
        Assert.Equal(localizer.GetString("DialogConfirmDanger"), captured.ConfirmText);
    }

    private sealed class CapturingConfirmService(Action<ConfirmRequest> onConfirm) : IMessageService
    {
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            onConfirm(request);
            return Task.FromResult(new ConfirmResult(true, null, false));
        }
    }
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
