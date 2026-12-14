using System.Windows;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;

namespace Pencil2.App.Startup;

/// <summary>Thin login form: the flow lives in LoginViewModel, this window only
/// moves the unbindable PasswordBox values into the commands.</summary>
public partial class LoginWindow : Window, IDisposable
{
    private readonly LoginViewModel _viewModel;
    private readonly PilotSessionState? _pilotSession;
    private readonly ILocalizer _localizer;
    private readonly ICommandErrorSink _errors;
    private bool _disposed;

    public LoginWindow(
        LoginService? login,
        ICommandErrorSink errors,
        RememberedLogin? remembered = null,
        PilotSessionState? pilotSession = null,
        RememberedPilotLogin? rememberedPilot = null,
        ILocalizer? localizer = null)
    {
        InitializeComponent();
        _pilotSession = pilotSession;
        _localizer = localizer ?? new ResxLocalizer();
        _errors = errors;
        _viewModel = new LoginViewModel(login, remembered, errors, pilotSession, rememberedPilot, localizer);
        DataContext = _viewModel;
        _viewModel.LoginSucceeded += () => DialogResult = true;
        _viewModel.LoginFailed += OnLoginFailed;
        _viewModel.PasswordChangeRequired += OnPasswordChangeRequired;
        _viewModel.PasswordChangeFailed += OnPasswordChangeFailed;
        ServerUrlBox.Text = _viewModel.ServerUrl;
        SchoolCodeBox.Text = _viewModel.SchoolCode;
        // Locked production builds: the authorized origin cannot be edited in the field.
        ServerUrlBox.IsReadOnly = _viewModel.IsServerUrlLocked;
        UserBox.Text = _viewModel.Username;
        RememberCheck.IsChecked = _viewModel.RememberMe;
        Loaded += (_, _) =>
        {
            if (_viewModel.IsPilotMode && string.IsNullOrWhiteSpace(ServerUrlBox.Text))
            {
                ServerUrlBox.Focus();
                return;
            }

            if (_viewModel.IsSchoolCodeVisible && string.IsNullOrWhiteSpace(SchoolCodeBox.Text))
            {
                SchoolCodeBox.Focus();
                return;
            }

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
        PasswordBox?.Clear();
        CurrentPasswordBox?.Clear();
        NewPasswordBox?.Clear();
        ConfirmPasswordBox?.Clear();
        _viewModel.Dispose();
        GC.SuppressFinalize(this);
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ServerUrl = ServerUrlBox.Text;
        _viewModel.SchoolCode = SchoolCodeBox.Text;
        _viewModel.Username = UserBox.Text;
        LoginButton.IsEnabled = false;
        // Clear the password control immediately after reading it, not only on failure.
        string password = PasswordBox.Password;
        PasswordBox.Clear();
        try
        {
            await _viewModel.LoginCommand.ExecuteAsync(
                new LoginRequest(password, RememberCheck.IsChecked == true));
        }
        finally
        {
            PasswordBox.Clear();
            LoginButton.IsEnabled = true;
        }
    }

    /// <summary>Wave-8 first-setup entry (visible only when FirstSetupEnabled).
    /// Activation issues no session: on wizard completion the ordinary login
    /// path below is used unchanged. Resume identity comes from the current
    /// pilot snapshot when a directeur session already exists.</summary>
    private void FirstSetup_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ServerUrl = ServerUrlBox.Text;
        _viewModel.SchoolCode = SchoolCodeBox.Text;
        if (_pilotSession is null || !_viewModel.IsFirstSetupVisible)
        {
            return;
        }

        ServerPilotOptions options = _pilotSession.Options;
        if (!ServerPilotOptions.TryValidateAuthorizedBaseUrl(ServerUrlBox.Text, options, out Uri? serverUri, out string errorKey))
        {
            ErrorText.Text = _localizer.GetString(errorKey);
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        var gateway = new PilotFirstSetupGateway(options, serverUri!);
        var progressStore = new FirstSetupProgressHttpStore(options, serverUri!);
        var viewModel = new FirstSetupWizardViewModel(
            gateway, progressStore, _errors, new FirstSetupWizardOptions(options.FirstSetupEnabled), _localizer);
        var wizard = new FirstSetupWizardWindow(
            viewModel, _pilotSession.School?.TenantId, _pilotSession.School?.LoginCode)
        {
            Owner = this,
        };
        wizard.ShowDialog();
    }

    private async void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        ChangePasswordButton.IsEnabled = false;
        // Clear all three password controls immediately after reading them.
        string currentPassword = CurrentPasswordBox.Password;
        string newPassword = NewPasswordBox.Password;
        string confirmPassword = ConfirmPasswordBox.Password;
        CurrentPasswordBox.Clear();
        NewPasswordBox.Clear();
        ConfirmPasswordBox.Clear();
        try
        {
            await _viewModel.ChangePasswordCommand.ExecuteAsync(new PasswordChangeRequest(
                currentPassword, newPassword, confirmPassword));
        }
        finally
        {
            CurrentPasswordBox.Clear();
            NewPasswordBox.Clear();
            ConfirmPasswordBox.Clear();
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
        PasswordBox.Clear();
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
