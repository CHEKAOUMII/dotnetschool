using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.StudentProfile;

/// <summary>
/// The production preview viewer. WPF's DocumentViewerBase binds
/// ApplicationCommands.Print to Ctrl+P and dispatches it to OnPrintCommand;
/// the public viewer <c>Print()</c> entry point calls the same virtual method.
/// This override forwards every such routed request to the preview's recorded
/// submission path instead of WPF's own unmanaged print dialog, so no print
/// operation can bypass the issuance coordinator, the submission gate, or the
/// window lifetime. The base implementation is never called: creating the
/// underlying XpsDocumentWriter would re-open the unmanaged print route.
/// </summary>
internal sealed class ProfilePrintPreviewViewer : FlowDocumentPageViewer
{
    internal event EventHandler? PrintRequested;

    protected override void OnPrintCommand()
    {
        PrintRequested?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Builds and owns the real preview window used by
/// <see cref="StudentProfilePrintService"/>. All print paths of the preview
/// (the طباعة button, the Ctrl+P print command and the public viewer Print
/// method) funnel through the same recorded submission routine, the same gate
/// and a lifetime token tied to the window's Closed event. When the preview
/// closes with a submission still in flight, the coordinator aborts before
/// opening the native dialog and before handing the document to the spooler.
/// Post-spool outcomes keep the truthful stored record; no feedback is
/// raised from a closed preview. If the production coordinator is missing,
/// printing stays disabled and no unmanaged fallback is offered.
/// </summary>
internal sealed class ProfilePrintPreviewController : IDisposable
{
    private readonly FlowDocument _document;
    private readonly StudentProfilePrintRequest _request;
    private readonly ProfilePrintPreviewFrame _frame;
    private readonly CancellationToken _callerCt;
    private readonly IStudentProfilePrintCoordinator? _coordinator;
    private readonly ICalculationIssuanceStore? _issuanceStore;
    private readonly IActorProvider? _actor;
    private readonly ICommandErrorSink _errorSink;
    private readonly Action<string, string>? _feedback;
    private readonly DocumentBrandingSnapshot? _branding;
    private readonly DateTimeOffset _capturedAt;

    private readonly ProfilePreviewSubmissionGate _gate = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly Window _window;
    private bool _submitted;
    private bool _disposed;

    internal ProfilePrintPreviewController(
        FlowDocument document,
        StudentProfilePrintRequest request,
        ProfilePrintPreviewFrame frame,
        IStudentProfilePrintCoordinator? coordinator,
        ICalculationIssuanceStore? issuanceStore,
        IActorProvider? actor,
        ICommandErrorSink errorSink,
        Action<string, string>? feedback = null,
        CancellationToken callerCt = default)
        : this(document, request, frame, coordinator, issuanceStore, actor, errorSink, feedback, null, null, callerCt)
    {
    }

    internal ProfilePrintPreviewController(
        FlowDocument document,
        StudentProfilePrintRequest request,
        ProfilePrintPreviewFrame frame,
        IStudentProfilePrintCoordinator? coordinator,
        ICalculationIssuanceStore? issuanceStore,
        IActorProvider? actor,
        ICommandErrorSink errorSink,
        Action<string, string>? feedback,
        DocumentBrandingSnapshot? branding,
        DateTimeOffset? capturedAt,
        CancellationToken callerCt = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(errorSink);

        _document = document;
        _request = request;
        _frame = frame;
        _callerCt = callerCt;
        _coordinator = coordinator;
        _issuanceStore = issuanceStore;
        _actor = actor;
        _errorSink = errorSink;
        _feedback = feedback;
        _branding = branding;
        _capturedAt = capturedAt ?? TimeProvider.System.GetLocalNow();

        Viewer = new ProfilePrintPreviewViewer { Document = document };
        Viewer.PrintRequested += (_, _) => RequestPrint();

        PrintButton = new Button
        {
            Content = "طباعة",
            Margin = new Thickness(8),
        };
        PrintButton.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Button.Primary");
        PrintButton.Click += (_, _) => RequestPrint();

        WrapPanel actionsPanel = new();
        actionsPanel.Children.Add(PrintButton);

        if (_branding is { HasSeal: true })
        {
            CheckBox sealBox = new()
            {
                Content = "إظهار طابع المؤسسة",
                IsChecked = _branding.ShowSeal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 8, 8, 8),
            };
            System.Windows.Automation.AutomationProperties.SetName(sealBox, "إظهار طابع المؤسسة");
            sealBox.Checked += (_, _) => ToggleSeal(true);
            sealBox.Unchecked += (_, _) => ToggleSeal(false);
            ShowSealCheckBox = sealBox;
            actionsPanel.Children.Add(sealBox);
        }

        if (_issuanceStore is not null
            && _frame.StudentCode is { } studentCode
            && !string.IsNullOrWhiteSpace(studentCode))
        {
            Button historyButton = new()
            {
                Content = "سجل الإصدارات",
                Margin = new Thickness(8),
            };
            historyButton.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Button.Secondary");
            historyButton.Click += (_, _) => OpenHistory();
            HistoryButton = historyButton;
            actionsPanel.Children.Add(historyButton);
        }

        DockPanel.SetDock(actionsPanel, Dock.Top);
        DockPanel content = new();
        content.Children.Add(actionsPanel);
        content.Children.Add(Viewer);

        _window = new Window
        {
            Title = "معاينة الطباعة",
            Width = 950,
            Height = 750,
            FlowDirection = FlowDirection.RightToLeft,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = content,
        };
        _window.SetResourceReference(FrameworkElement.StyleProperty, "Ui.Window");
        _window.Closed += OnWindowClosed;
        if (System.Windows.Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            _window.Owner = owner;
        }
    }

    public ProfilePrintPreviewViewer Viewer { get; }

    public Button PrintButton { get; }

    public CheckBox? ShowSealCheckBox { get; }

    public Button? HistoryButton { get; }

    public Window Window => _window;

    /// <summary>
    /// The most recent submission request, when one was made. Tests await this
    /// task to observe deterministic completion of the routed command/button paths.
    /// </summary>
    internal Task? LastSubmission { get; private set; }

    /// <summary>Opens the modal preview; returns when the preview is closed.</summary>
    public void ShowPreviewDialog() => _window.ShowDialog();

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        if (_disposed || !disposing)
        {
            return;
        }

        _disposed = true;
        // Cancel is idempotent. Already-issued tokens keep working for
        // IsCancellationRequested reads; nothing else uses this source after
        // the window closes, so disposing it here releases its registration
        // bookkeeping without dropping the cancellation signal.
        _lifetimeCts.Cancel();
        _lifetimeCts.Dispose();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }
        // Tie the actual window lifetime to any pending submission. The
        // coordinator re-checks the linked token before opening the native
        // print dialog and before handing the document to the spooler, so a
        // preview closed during preparation never spools a document.
        _lifetimeCts.Cancel();
    }

    private void ToggleSeal(bool showSeal)
    {
        if (_disposed || _submitted || _branding is null)
        {
            return;
        }

        StudentProfilePrintService.UpdateApprovalFooter(_document, _branding, _capturedAt, showSeal);
    }

    private void RequestPrint()
    {
        if (_disposed || _lifetimeCts.IsCancellationRequested)
        {
            return;
        }
        LastSubmission = RunSubmissionAsync();
    }

    private async Task RunSubmissionAsync()
    {
        await _gate.TryExecuteAsync(async () =>
        {
            if (_submitted)
            {
                // The preview already handed a document to the printer; a new
                // submission requires reopening the preview (fresh frame).
                return;
            }

            await SubmitAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
    }

    private async Task SubmitAsync()
    {
        PrintButton.IsEnabled = false;
        if (ShowSealCheckBox is not null)
        {
            ShowSealCheckBox.IsEnabled = false;
        }
        using CancellationTokenSource submission =
            CancellationTokenSource.CreateLinkedTokenSource(_callerCt, _lifetimeCts.Token);

        if (_coordinator is null)
        {
            // Missing coordinator: no printing at all, and no unmanaged fallback.
            Notify("تنبيه الطباعة", "تعذر إجراء الطباعة لعدم توفر خدمة تسجيل الإصدارات.");
            PrintButton.IsEnabled = true;
            if (ShowSealCheckBox is not null)
            {
                ShowSealCheckBox.IsEnabled = true;
            }
            return;
        }

        try
        {
            ProfilePrintSubmissionResult result = await _coordinator
                .ExecutePrintSubmissionAsync(_document, _request, _frame, submission.Token)
                .ConfigureAwait(true);
            ApplyResult(result);
        }
        catch (Exception failure)
        {
            // Never leave the preview wedged with a disabled button and no
            // explanation; the full failure is classified/logged through the
            // real sink and only its safe text reaches the preview. Cancelled
            // failures stay silent, as the sink defines no user text for them.
            PrintButton.IsEnabled = true;
            if (ShowSealCheckBox is not null)
            {
                ShowSealCheckBox.IsEnabled = true;
            }
            UserError presented = _errorSink.Describe(failure);
            if (IsPreviewActive && presented.Kind != ErrorKind.Cancelled
                && !string.IsNullOrWhiteSpace(presented.Message))
            {
                Notify("تنبيه الطباعة", presented.Message);
            }
        }
    }

    private void ApplyResult(ProfilePrintSubmissionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.SubmittedToPrinter)
        {
            _submitted = true;
            if (ShowSealCheckBox is not null)
            {
                ShowSealCheckBox.IsEnabled = false;
            }
            PrintButton.Content = result.Issuance is { } issuance
                ? $"تم الإرسال للطابعة ({issuance.IssuanceKey})"
                : "تم الإرسال للطابعة";
            if (result.PostSubmitDbFailure && IsPreviewActive)
            {
                Notify(
                    "تنبيه تأكيد التسجيل",
                    !string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? result.ErrorMessage
                        : "وصل المستند إلى قائمة انتظار الطباعة، لكن تعذر تأكيد ذلك في قاعدة البيانات. بقي سجل التجهيز محفوظاً، وحالة الطباعة الفعلية غير مؤكدة.");
            }

            return;
        }

        PrintButton.IsEnabled = true;
        if (ShowSealCheckBox is not null)
        {
            ShowSealCheckBox.IsEnabled = true;
        }
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage) && IsPreviewActive)
        {
            Notify("تنبيه الطباعة", result.ErrorMessage);
        }
    }

    private bool IsPreviewActive => _window.IsVisible && !_lifetimeCts.IsCancellationRequested;

    private void Notify(string title, string message)
    {
        if (_feedback is not null)
        {
            _feedback(title, message);
            return;
        }

        const MessageBoxOptions rtlOptions = MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign;
        if (_window.IsVisible)
        {
            MessageBox.Show(
                _window,
                message,
                title,
                MessageBoxButton.OK,
                MessageBoxImage.Warning,
                MessageBoxResult.OK,
                rtlOptions);
        }
        else
        {
            MessageBox.Show(
                message,
                title,
                MessageBoxButton.OK,
                MessageBoxImage.Warning,
                MessageBoxResult.OK,
                rtlOptions);
        }
    }

    private void OpenHistory()
    {
        if (_issuanceStore is null || _frame.StudentCode is not { } studentCode || string.IsNullOrWhiteSpace(studentCode))
        {
            return;
        }

        var viewModel = new StudentProfileIssuanceHistoryViewModel(
            _issuanceStore,
            _errorSink,
            studentCode,
            _frame.DocumentSchoolYear,
            _frame.StudentName,
            _frame.ActorCycleCode,
            _actor);
        var dialog = new Views.StudentProfileIssuanceHistoryDialog { DataContext = viewModel, Owner = _window };
        dialog.ShowDialog();
    }
}
