using System.Windows;
using Pencil2.Application.Auth;

namespace Pencil2.App.Startup;

/// <summary>Thin login form: all verification/lockout logic lives in <see cref="LoginService"/>.</summary>
public partial class LoginWindow : Window
{
    private readonly LoginService _login;
    private readonly RememberedLogin _remembered;

    public LoginWindow(LoginService login, RememberedLogin? remembered = null)
    {
        _login = login;
        _remembered = remembered ?? new RememberedLogin();
        InitializeComponent();

        string? savedUser = _remembered.Load();
        if (savedUser is not null)
        {
            UserBox.Text = savedUser;
            RememberCheck.IsChecked = true;
        }

        Loaded += (_, _) =>
        {
            if (savedUser is null)
            {
                UserBox.Focus();
            }
            else
            {
                PasswordBox.Focus();
            }
        };
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        LoginButton.IsEnabled = false;
        try
        {
            LoginResult result = await _login.LoginAsync(UserBox.Text, PasswordBox.Password).ConfigureAwait(true);
            if (result.Succeeded)
            {
                _remembered.Save(RememberCheck.IsChecked == true ? UserBox.Text : null);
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
