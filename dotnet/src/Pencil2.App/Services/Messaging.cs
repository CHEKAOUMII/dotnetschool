// Ports js/message-system.js (showConfirm + validation) and the toast API
// (showToast + loading toast in js/notifications.js).
using System.Windows;
using System.Windows.Threading;
using Pencil2.App.Common.Errors;
using Pencil2.UI.Controls;
using Serilog;

namespace Pencil2.App.Services;

public enum MessageSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>Confirm kinds mirroring TYPE_CONFIG (danger/warning/info).</summary>
public enum ConfirmType
{
    Info,
    Warning,
    Danger,
}

/// <summary>Confirm dialog input mirroring showConfirm(config).</summary>
public sealed record ConfirmRequest(
    string Title,
    string Message,
    ConfirmType Type = ConfirmType.Info,
    string? Detail = null,
    string? ConfirmText = null,
    string? CancelText = null,
    bool RequireInput = false,
    string? InputPlaceholder = null,
    string? InputValue = null,
    bool Wide = false);

public sealed record ConfirmResult(bool Confirmed, string? Input, bool Dismissed);

/// <summary>Custom-button dialog (Action in the plan).</summary>
public sealed record ActionRequest(
    string Title,
    string Message,
    IReadOnlyList<string> Buttons,
    ConfirmType Type = ConfirmType.Info,
    string? Detail = null);

/// <summary>Handle for an open loading toast; Dispose or Complete closes it.</summary>
public interface ILoadingHandle : IDisposable
{
    void Update(string message);
}

/// <summary>One field-validation message (setFieldValidation/clearValidation).</summary>
public sealed record FieldValidation(string Field, string Message, MessageSeverity Severity);

public interface IMessageService
{
    void Toast(string message, MessageSeverity severity = MessageSeverity.Info);
    ILoadingHandle Loading(string message);
    Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default);
    Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default);
    void ReportValidation(IEnumerable<FieldValidation> issues);
    event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised;
    event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported;
}

/// <summary>
/// WPF message service. Toasts are published as events for the shell to
/// render; Confirm/Action dialogs use the shared <see cref="DialogWindow"/>
/// (RTL, Esc to dismiss, focus restore).
/// </summary>
public sealed class WpfMessageService : IMessageService
{
    private readonly ILocalizer _localizer;

    public WpfMessageService(ILocalizer localizer)
    {
        _localizer = localizer;
    }

    internal Action<string, MessageSeverity>? NoSurfaceFallback { get; set; }
    public void EnableDialogFallback() => NoSurfaceFallback = ShowFallbackDialog;

    public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised;
    public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported;

    public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) =>
        // The shell mutates its ObservableCollection of toasts; a background
        // failure must not touch it from a thread-pool thread.
        RunOnUi(() => ToastCore(message, severity));

    private void ToastCore(string message, MessageSeverity severity)
    {
        var handler = ToastRaised;
        if (handler != null)
        {
            handler.Invoke(this, (message, severity));
        }
        else if (severity is MessageSeverity.Warning or MessageSeverity.Error)
        {
            NoSurfaceFallback?.Invoke(message, severity);
        }
        else
        {
            Log.Debug("Dropped toast before shell: {Severity} {Message}", severity, message);
        }
    }

    private void ShowFallbackDialog(string message, MessageSeverity severity)
    {
        if (severity is MessageSeverity.Info or MessageSeverity.Success)
        {
            Log.Debug("Dropped toast before shell: {Severity} {Message}", severity, message);
            return;
        }

        if (severity is MessageSeverity.Warning or MessageSeverity.Error)
        {
            RunOnUi(() =>
            {
                DialogSeverity dialogSeverity = severity == MessageSeverity.Error ? DialogSeverity.Danger : DialogSeverity.Warning;
                string title = severity == MessageSeverity.Error
                    ? _localizer.GetString(KnownFailureKeys.DialogErrorTitle)
                    : _localizer.GetString(KnownFailureKeys.DialogWarningTitle);
                var dialog = CreateDialog();
                dialog.Configure(
                    title,
                    message,
                    detail: null,
                    dialogSeverity,
                    wide: false,
                    [new DialogButton(_localizer.GetString("DialogConfirmInfo"), Primary: true, IsDefault: true, IsCancel: true)]);
                dialog.ShowDialog();
            });
        }
    }

    public ILoadingHandle Loading(string message) => new LoadingHandle(this, message);

    public void ReportValidation(IEnumerable<FieldValidation> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        List<FieldValidation> snapshot = issues.ToList();
        RunOnUi(() => ValidationReported?.Invoke(this, snapshot));
    }

    public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromResult(new ConfirmResult(false, null, true));
        }

        var tcs = new TaskCompletionSource<ConfirmResult>();
        RunOnUi(() =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetResult(new ConfirmResult(false, null, true));
                return;
            }

            var dialog = CreateDialog();
            string confirmText = request.ConfirmText ?? DefaultConfirmText(request.Type);
            string cancelText = request.CancelText ?? _localizer.GetString("DialogCancel");
            bool danger = request.Type == ConfirmType.Danger;
            dialog.Configure(
                request.Title,
                request.Message,
                request.Detail,
                ToSeverity(request.Type),
                request.Wide,
                [
                    // Reading order (RTL): Primary first (right), Cancel second (left).
                    new DialogButton(confirmText, Primary: !danger, Danger: danger, IsDefault: true),
                    new DialogButton(cancelText, IsCancel: true),
                ],
                request.RequireInput,
                request.InputPlaceholder,
                request.InputValue);

            dialog.Closed += (_, _) =>
            {
                bool confirmed = dialog.SelectedButtonIndex == 0;
                tcs.TrySetResult(confirmed
                    ? new ConfirmResult(true, request.RequireInput ? dialog.InputText : null, false)
                    : new ConfirmResult(false, null, true));
            };

            using (ct.Register(() => RunOnUi(() =>
            {
                try
                {
                    dialog.Close();
                }
                catch (InvalidOperationException)
                {
                    // already closing
                }
            })))
            {
                if (!ct.IsCancellationRequested)
                {
                    try
                    {
                        dialog.ShowDialog();
                    }
                    catch (InvalidOperationException) when (ct.IsCancellationRequested)
                    {
                    }
                }
            }

            tcs.TrySetResult(new ConfirmResult(false, null, true));
        });
        return tcs.Task;
    }

    public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromResult(-1);
        }

        var tcs = new TaskCompletionSource<int>();
        RunOnUi(() =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetResult(-1);
                return;
            }

            var dialog = CreateDialog();
            List<DialogButton> buttons = BuildActionButtons(request);

            dialog.Configure(
                request.Title,
                request.Message,
                request.Detail,
                ToSeverity(request.Type),
                wide: false,
                buttons);

            dialog.Closed += (_, _) => tcs.TrySetResult(dialog.SelectedButtonIndex);
            using (ct.Register(() => RunOnUi(() =>
            {
                try
                {
                    dialog.Close();
                }
                catch (InvalidOperationException)
                {
                    // already closing
                }
            })))
            {
                if (!ct.IsCancellationRequested)
                {
                    try
                    {
                        dialog.ShowDialog();
                    }
                    catch (InvalidOperationException) when (ct.IsCancellationRequested)
                    {
                    }
                }
            }

            tcs.TrySetResult(-1);
        });
        return tcs.Task;
    }

    internal static List<DialogButton> BuildActionButtons(ActionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var buttons = new List<DialogButton>(request.Buttons.Count);
        for (int i = 0; i < request.Buttons.Count; i++)
        {
            bool emphasis = i == 0;
            bool isCancel = request.Buttons.Count > 1 && i == request.Buttons.Count - 1;
            buttons.Add(new DialogButton(
                request.Buttons[i],
                Primary: emphasis && request.Type != ConfirmType.Danger,
                Danger: emphasis && request.Type == ConfirmType.Danger,
                IsDefault: emphasis,
                IsCancel: isCancel));
        }

        return buttons;
    }

    private string DefaultConfirmText(ConfirmType type) => type switch
    {
        ConfirmType.Danger => _localizer.GetString("DialogConfirmDanger"),
        ConfirmType.Warning => _localizer.GetString("DialogConfirmWarning"),
        _ => _localizer.GetString("DialogConfirmInfo"),
    };

    private static DialogSeverity ToSeverity(ConfirmType type) => type switch
    {
        ConfirmType.Danger => DialogSeverity.Danger,
        ConfirmType.Warning => DialogSeverity.Warning,
        _ => DialogSeverity.Info,
    };

    private static DialogWindow CreateDialog()
    {
        Window? owner = null;
        if (System.Windows.Application.Current is { } app)
        {
            owner = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                 ?? (app.MainWindow is { IsVisible: true } mw ? mw : null);
        }

        return new DialogWindow
        {
            Owner = owner,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
        };
    }

    private static void RunOnUi(Action action)
    {
        Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess() || dispatcher.HasShutdownStarted)
        {
            action();
        }
        else
        {
            dispatcher.Invoke(action, DispatcherPriority.Normal);
        }
    }

    private sealed class LoadingHandle : ILoadingHandle
    {
        private readonly WpfMessageService _owner;
        private string _message;
        private int _disposed;

        public LoadingHandle(WpfMessageService owner, string message)
        {
            _owner = owner;
            _message = message;
            RunOnUi(() => _owner.ToastRaised?.Invoke(_owner, (message, MessageSeverity.Info)));
        }

        public void Update(string message) =>
            RunOnUi(() =>
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                string previous = _message;
                _message = message;
                if (!string.Equals(previous, message, StringComparison.Ordinal))
                {
                    _owner.ToastRaised?.Invoke(_owner, ($"DONE:{previous}", MessageSeverity.Info));
                }

                _owner.ToastRaised?.Invoke(_owner, (message, MessageSeverity.Info));
            });

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            RunOnUi(() => _owner.ToastRaised?.Invoke(_owner, ($"DONE:{_message}", MessageSeverity.Info)));
        }
    }
}
