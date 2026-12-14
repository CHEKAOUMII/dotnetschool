using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.UI.Controls;

public enum DialogSeverity
{
    Info,
    Warning,
    Danger,
}

/// <summary>One button in a <see cref="DialogWindow"/>; the index is the dialog result.</summary>
public sealed record DialogButton(
    string Text,
    bool Primary = false,
    bool Danger = false,
    bool IsDefault = false,
    bool IsCancel = false);

/// <summary>
/// Shared modal dialog: severity icon, title, message, optional detail and input, and a button
/// row. Callers open it with <see cref="Window.ShowDialog"/> and read
/// <see cref="SelectedButtonIndex"/> after it closes (-1 = cancelled or dismissed).
/// Esc cancels, focus is restored to the previously focused element, and Danger dialogs focus
/// their cancel button by default.
/// </summary>
public partial class DialogWindow : Window
{
    private IInputElement? _previousFocus;
    private Button? _defaultButton;
    private bool _requireInput;

    public DialogWindow()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
        InputBox.TextChanged += (_, _) => UpdateInputState();
    }

    /// <summary>Index of the clicked button, or -1 when the dialog was cancelled or dismissed.</summary>
    public int SelectedButtonIndex { get; private set; } = -1;

    /// <summary>Text entered in the optional input (empty when the dialog has no input).</summary>
    public string InputText => InputBox.Text;

    public void Configure(
        string title,
        string message,
        string? detail,
        DialogSeverity severity,
        bool wide,
        IReadOnlyList<DialogButton> buttons,
        bool requireInput = false,
        string? inputPlaceholder = null,
        string? inputValue = null)
    {
        Title = title;
        HeaderText.Text = title;
        MessageText.Text = message;
        MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        DetailText.Text = detail ?? string.Empty;
        DetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        Width = wide ? 640 : 480;

        SetSeverity(severity);
        ConfigureInput(requireInput, inputPlaceholder, inputValue);
        BuildButtons(buttons, requireInput);
        Loaded += (_, _) => FocusInitial(severity, requireInput);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Window? owner = Owner ?? System.Windows.Application.Current?.MainWindow;
        _previousFocus = owner is null ? null : FocusManager.GetFocusedElement(owner) as IInputElement;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_previousFocus is not null)
        {
            Keyboard.Focus(_previousFocus);
        }
    }

    private void ConfigureInput(bool requireInput, string? placeholder, string? value)
    {
        _requireInput = requireInput;
        InputBox.Visibility = requireInput ? Visibility.Visible : Visibility.Collapsed;
        if (!requireInput)
        {
            return;
        }

        Placeholder.SetText(InputBox, placeholder ?? string.Empty);
        InputBox.Text = value ?? string.Empty;
        InputBox.CaretIndex = InputBox.Text.Length;
    }

    private void BuildButtons(IReadOnlyList<DialogButton> buttons, bool requireInput)
    {
        ButtonsPanel.Children.Clear();
        for (int i = 0; i < buttons.Count; i++)
        {
            DialogButton definition = buttons[i];
            int index = i;
            var button = new Button
            {
                Content = definition.Text,
                MinWidth = 88,
                IsDefault = definition.IsDefault && !definition.Danger,
                IsCancel = definition.IsCancel,
                Margin = i == 0 ? new Thickness(0) : new Thickness(8, 0, 0, 0),
            };
            button.SetValue(AutomationProperties.NameProperty, definition.Text);

            if (definition.Danger)
            {
                button.SetResourceReference(StyleProperty, "Ui.Button.Danger");
            }
            else if (definition.Primary)
            {
                button.SetResourceReference(StyleProperty, "Ui.Button.Primary");
            }

            button.Click += (_, _) => CloseWith(definition.IsCancel ? -1 : index);
            ButtonsPanel.Children.Add(button);

            if (definition.IsDefault)
            {
                _defaultButton = button;
            }
        }

        if (requireInput)
        {
            UpdateInputState();
        }
    }

    private void FocusInitial(DialogSeverity severity, bool requireInput)
    {
        if (requireInput)
        {
            InputBox.Focus();
            return;
        }

        List<Button> candidates = severity == DialogSeverity.Danger
            ? [.. ButtonsPanel.Children.OfType<Button>().Reverse()]
            : [.. ButtonsPanel.Children.OfType<Button>()];

        Button? target = severity == DialogSeverity.Danger
            ? candidates.FirstOrDefault(b => b.IsCancel) ?? candidates.FirstOrDefault(b => !b.IsDefault) ?? candidates.FirstOrDefault()
            : candidates.FirstOrDefault(b => b.IsDefault) ?? candidates.FirstOrDefault();
        target?.Focus();
    }

    private void UpdateInputState()
    {
        if (_defaultButton is not null && _requireInput)
        {
            _defaultButton.IsEnabled = !string.IsNullOrWhiteSpace(InputBox.Text);
        }
    }

    private void SetSeverity(DialogSeverity severity)
    {
        string glyph = severity switch
        {
            DialogSeverity.Warning => Icons.Warning,
            DialogSeverity.Danger => Icons.Error,
            _ => Icons.Info,
        };
        string brush = severity switch
        {
            DialogSeverity.Warning => "Pencil.Warning",
            DialogSeverity.Danger => "Pencil.Danger",
            _ => "Pencil.Info",
        };

        SeverityIcon.Text = glyph;
        SeverityIcon.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseWith(-1);
            e.Handled = true;
        }
    }

    private void CloseWith(int result)
    {
        SelectedButtonIndex = result;
        Close();
    }
}
