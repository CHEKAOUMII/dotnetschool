// Ports js/message-system.js (showConfirm + validation) and the toast API
// (showToast + loading toast in js/notifications.js).
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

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
/// render; Confirm/Action dialogs are code-built modal windows (RTL, focus
/// restore, Esc to dismiss) so no extra XAML files are needed.
/// </summary>
public sealed class WpfMessageService : IMessageService
{
    private readonly ILocalizer _localizer;

    public WpfMessageService(ILocalizer localizer)
    {
        _localizer = localizer;
    }

    public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised;
    public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported;

    public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) =>
        ToastRaised?.Invoke(this, (message, severity));

    public ILoadingHandle Loading(string message) => new LoadingHandle(this, message);

    public void ReportValidation(IEnumerable<FieldValidation> issues) =>
        ValidationReported?.Invoke(this, issues.ToList());

    public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<ConfirmResult>();
        RunOnUi(() =>
        {
            var (dialog, input) = BuildDialog(request.Title, request.Message, request.Detail, request.Wide, request.RequireInput);
            string confirmText = request.ConfirmText ?? DefaultConfirmText(request.Type);
            string cancelText = request.CancelText ?? _localizer.GetString("Dialog.Cancel");
            var (ok, cancel) = AddButtons(dialog, confirmText, cancelText, request.Type);
            if (request.RequireInput)
            {
                input!.Text = request.InputValue ?? string.Empty;
                input.ToolTip = request.InputPlaceholder;
                ok.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
                input.TextChanged += (_, _) => ok.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
            }

            var result = new ConfirmResult(false, null, true);
            ok.Click += (_, _) =>
            {
                result = new ConfirmResult(true, request.RequireInput ? input!.Text : null, false);
                dialog.DialogResult = true;
            };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            dialog.Closed += (_, _) => tcs.TrySetResult(result);
            using (ct.Register(() => RunOnUi(() => dialog.Close())))
            {
                dialog.ShowDialog();
            }
        });
        return tcs.Task;
    }

    public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<int>();
        RunOnUi(() =>
        {
            var (dialog, _) = BuildDialog(request.Title, request.Message, request.Detail, Wide: false);
            var panel = (StackPanel)dialog.Tag;
            int chosen = -1;
            for (int i = 0; i < request.Buttons.Count; i++)
            {
                int index = i;
                var button = new Button { Content = request.Buttons[i], MinWidth = 96, Margin = new Thickness(4) };
                button.Click += (_, _) =>
                {
                    chosen = index;
                    dialog.DialogResult = true;
                };
                panel.Children.Add(button);
            }

            dialog.Closed += (_, _) => tcs.TrySetResult(chosen);
            using (ct.Register(() => RunOnUi(() => dialog.Close())))
            {
                dialog.ShowDialog();
            }
        });
        return tcs.Task;
    }

    private string DefaultConfirmText(ConfirmType type) => type switch
    {
        ConfirmType.Danger => _localizer.GetString("DialogConfirmDanger"),
        ConfirmType.Warning => _localizer.GetString("DialogConfirmWarning"),
        _ => _localizer.GetString("DialogConfirmInfo"),
    };

    private static (Window Dialog, TextBox? Input) BuildDialog(string title, string message, string? detail, bool Wide, bool requireInput = false)
    {
        var owner = System.Windows.Application.Current?.MainWindow;
        var dialog = new Window
        {
            Title = title,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height,
            Width = Wide ? 640 : 480,
            FlowDirection = FlowDirection.RightToLeft,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
        };
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 });
        if (!string.IsNullOrEmpty(detail))
        {
            root.Children.Add(new TextBlock
            {
                Text = detail,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Opacity = 0.75,
                Margin = new Thickness(0, 8, 0, 0),
            });
        }

        var input = new TextBox { Margin = new Thickness(0, 8, 0, 0) };
        if (!requireInput)
        {
            input.Visibility = Visibility.Collapsed;
        }

        root.Children.Add(input);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 16, 0, 0),
        };
        dialog.Tag = buttons;
        root.Children.Add(buttons);
        dialog.Content = root;
        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                dialog.DialogResult = false;
            }
        };

        // Focus restore: return focus to the previously focused element.
        var previous = System.Windows.Input.FocusManager.GetFocusedElement(owner);
        dialog.Closed += (_, _) =>
        {
            if (previous is System.Windows.IInputElement element)
            {
                System.Windows.Input.Keyboard.Focus(element);
            }
        };
        return (dialog, input);
    }

    private static (Button Ok, Button Cancel) AddButtons(Window dialog, string okText, string cancelText, ConfirmType type)
    {
        var panel = (StackPanel)dialog.Tag;
        var cancel = new Button { Content = cancelText, MinWidth = 96, Margin = new Thickness(4) };
        var ok = new Button { Content = okText, MinWidth = 96, Margin = new Thickness(4), IsDefault = true };
        panel.Children.Add(cancel);
        panel.Children.Add(ok);
        dialog.Loaded += (_, _) => (type == ConfirmType.Danger ? cancel : ok).Focus();
        return (ok, cancel);
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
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
        private bool _disposed;

        public LoadingHandle(WpfMessageService owner, string message)
        {
            _owner = owner;
            _message = message;
        }

        public void Update(string message)
        {
            _message = message;
            _owner.ToastRaised?.Invoke(_owner, (message, MessageSeverity.Info));
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _owner.ToastRaised?.Invoke(_owner, ($"DONE:{_message}", MessageSeverity.Info));
        }
    }
}
