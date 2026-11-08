using System.Windows;

namespace Pencil2.App.Startup;

/// <summary>Prompts for the admin password or recovery key when DPAPI unlock fails.</summary>
public partial class UnlockWindow : Window
{
    public UnlockWindow(string? error)
    {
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
        if (string.IsNullOrWhiteSpace(secret))
        {
            return;
        }

        Result = new UnlockAttempt(recovery ? UnlockMode.RecoveryKey : UnlockMode.Password, secret);
        DialogResult = true;
    }
}
