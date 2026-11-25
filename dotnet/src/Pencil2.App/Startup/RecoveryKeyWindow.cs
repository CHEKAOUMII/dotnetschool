using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Services;

namespace Pencil2.App.Startup;

/// <summary>
/// Minimal modal prompt for the recovery key that was valid when a backup was
/// made. Code-only so the pre-shell restore path has no XAML resource dependency.
/// </summary>
public sealed class RecoveryKeyWindow : Window
{
    private readonly TextBox _keyBox;

    public RecoveryKeyWindow(ILocalizer localizer, string? guidance = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        Title = localizer.GetString("Backup.RecoveryKeyTitle");
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock
        {
            Text = guidance ?? localizer.GetString("Backup.RecoveryKeyMessage"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });
        panel.Children.Add(new TextBlock
        {
            Text = localizer.GetString("Backup.RecoveryKeyLabel"),
            Margin = new Thickness(0, 0, 0, 6),
        });
        _keyBox = new TextBox { Height = 32, Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(_keyBox);

        var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var accept = new Button
        {
            Content = localizer.GetString("DialogConfirmInfo"),
            IsDefault = true,
            Padding = new Thickness(24, 4, 24, 4),
            Margin = new Thickness(0, 0, 8, 0),
        };
        accept.Click += (_, _) => Accept();
        var cancel = new Button
        {
            Content = localizer.GetString("DialogCancel"),
            IsCancel = true,
            Padding = new Thickness(24, 4, 24, 4),
        };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        Content = panel;
        Loaded += (_, _) => _keyBox.Focus();
    }

    public string? RecoveryKey { get; private set; }

    private void Accept()
    {
        string key = _keyBox.Text.Trim();
        if (key.Length == 0)
        {
            return;
        }

        RecoveryKey = key;
        DialogResult = true;
    }
}
