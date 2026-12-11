using System.Windows;
using Pencil2.App.Services;

namespace Pencil2.App.Startup;

/// <summary>Prompts for the admin password or recovery key when DPAPI unlock fails.</summary>
public partial class UnlockWindow : Window
{
    private readonly ILocalizer? _localizer;

    public UnlockWindow(string? error, ILocalizer? localizer = null)
    {
        _localizer = localizer;
        InitializeComponent();
        if (!string.IsNullOrEmpty(error))
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    public UnlockAttempt? Result { get; private set; }

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        bool recovery = UseRecovery.IsChecked == true;
        RecoveryBox.Visibility = recovery ? Visibility.Visible : Visibility.Collapsed;
        SecretBox.Visibility = recovery ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        bool recovery = UseRecovery.IsChecked == true;
        string secret = recovery ? RecoveryBox.Text : SecretBox.Password;
        // Clear the secret controls immediately after reading them.
        SecretBox.Clear();
        RecoveryBox.Clear();
        if (string.IsNullOrWhiteSpace(secret))
        {
            ErrorText.Text = StartupCoordinator.DescribeUnlockFailure(new ArgumentException("Secret is required."), _localizer);
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        Result = new UnlockAttempt(recovery ? UnlockMode.RecoveryKey : UnlockMode.Password, secret);
        DialogResult = true;
    }
}
