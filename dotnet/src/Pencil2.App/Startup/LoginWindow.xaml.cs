using System.Windows;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;

namespace Pencil2.App.Startup;

/// <summary>Thin login form: the flow lives in LoginViewModel, this window only
/// moves the unbindable PasswordBox value into the login command.</summary>
public partial class LoginWindow : Window
{
    private readonly LoginViewModel _viewModel;

    public LoginWindow(LoginService login, ICommandErrorSink errors, RememberedLogin? remembered = null)
    {
        InitializeComponent();
        _viewModel = new LoginViewModel(login, remembered, errors);
        _viewModel.LoginSucceeded += () => DialogResult = true;
        _viewModel.LoginFailed += OnLoginFailed;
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

    private void OnLoginFailed()
    {
        ErrorText.Text = _viewModel.ErrorMessage;
        ErrorText.Visibility = Visibility.Visible;
        PasswordBox.Clear();
    }
}
