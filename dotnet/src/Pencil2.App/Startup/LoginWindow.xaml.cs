using System.Windows;
using Pencil2.Application.Auth;

namespace Pencil2.App.Startup;

/// <summary>Thin login form: all verification/lockout logic lives in <see cref="LoginService"/>.</summary>
public partial class LoginWindow : Window
{
    private readonly LoginService _login;

    public LoginWindow(LoginService login)
    {
        _login = login;
        InitializeComponent();
        Loaded += (_, _) => UserBox.Focus();
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        LoginButton.IsEnabled = false;
        try
        {
            LoginResult result = await _login.LoginAsync(UserBox.Text, PasswordBox.Password).ConfigureAwait(true);
            if (result.Succeeded)
            {
                DialogResult = true;
                return;
            }

            ErrorText.Text = result.Message ?? "تعذر تسجيل الدخول";
            ErrorText.Visibility = Visibility.Visible;
            PasswordBox.Clear();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Login failed unexpectedly");
            ErrorText.Text = "حدث خطأ غير متوقع";
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            LoginButton.IsEnabled = true;
        }
    }
}
