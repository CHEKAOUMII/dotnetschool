using System.Windows;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;

namespace Pencil2.App.Startup;

/// <summary>Thin login form: the flow lives in LoginViewModel, this window only
/// moves the unbindable PasswordBox values into the commands.</summary>
public partial class LoginWindow : Window, IDisposable
{
    private readonly LoginViewModel _viewModel;
    private bool _disposed;

    public LoginWindow(LoginService login, ICommandErrorSink errors, RememberedLogin? remembered = null)
    {
        InitializeComponent();
        _viewModel = new LoginViewModel(login, remembered, errors);
        _viewModel.LoginSucceeded += () => DialogResult = true;
        _viewModel.LoginFailed += OnLoginFailed;
        _viewModel.PasswordChangeRequired += OnPasswordChangeRequired;
        _viewModel.PasswordChangeFailed += OnPasswordChangeFailed;
        UserBox.Text = _viewModel.Username;
        RememberCheck.IsChecked = _viewModel.RememberMe;
        Loaded += (_, _) =>
        {
            UserBox.Focus();
            if (UserBox.Text.Length > 0)
            {
                PasswordBox.Focus();
            }
        };
        Closed += (_, _) => Dispose();
    }

    /// <summary>Releases the page token and subscriptions owned by the view-model.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _viewModel.Dispose();
        GC.SuppressFinalize(this);
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.Username = UserBox.Text;
        LoginButton.IsEnabled = false;
        try
        {
            await _viewModel.LoginCommand.ExecuteAsync(
                new LoginRequest(PasswordBox.Password, RememberCheck.IsChecked == true));
        }
        finally
        {
            LoginButton.IsEnabled = true;
        }
    }

    private async void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        ChangePasswordButton.IsEnabled = false;
        try
        {
            await _viewModel.ChangePasswordCommand.ExecuteAsync(new PasswordChangeRequest(
                CurrentPasswordBox.Password, NewPasswordBox.Password, ConfirmPasswordBox.Password));
        }
        finally
        {
            ChangePasswordButton.IsEnabled = true;
        }
    }

    private void OnLoginFailed()
    {
        ErrorText.Text = _viewModel.ErrorMessage;
        ErrorText.Visibility = Visibility.Visible;
        PasswordBox.Clear();
    }

    private void OnPasswordChangeRequired()
    {
        HeadingText.Text = "تغيير كلمة المرور";
        LoginPanel.Visibility = Visibility.Collapsed;
        ChangePanel.Visibility = Visibility.Visible;
        ErrorText.Visibility = Visibility.Collapsed;
        CurrentPasswordBox.Focus();
    }

    private void OnPasswordChangeFailed()
    {
        ErrorText.Text = _viewModel.ErrorMessage;
        ErrorText.Visibility = Visibility.Visible;
        CurrentPasswordBox.Clear();
    }
}
