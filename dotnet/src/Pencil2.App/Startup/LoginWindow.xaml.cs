using System.Windows;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Contracts.Tenancy;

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

    // Wave 9: pin captured from a wizard run in THIS login session (tenant id
    // + login code + chosen directeur user name; routing identity only, never
    // a credential). It lets a reopened wizard resume after an interruption
    // before any sign-in created a pilot snapshot, and lets completion prefill
    // the first sign-in. A new LoginWindow (new pre-shell session) starts
    // empty, so a pin can never leak across sessions or schools.
    private Guid? _firstSetupTenantId;
    private string? _firstSetupLoginCode;
    private string? _firstSetupDirecteurUserName;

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

    /// <summary>
    /// Resolves which school a newly opened wizard should resume, in priority
    /// order: (1) a pin captured earlier in this login session, (2) the
    /// current pilot snapshot, (3) the typed login code alone (by-code resume;
    /// tenant id unknown before sign-in). A typed code that differs from a
    /// known pin/snapshot never resumes that other school. An unroutable
    /// typed code yields no resume identity. Internal for tests (wave 9).
    /// </summary>
    internal static (Guid? TenantId, string? LoginCode) ResolveFirstSetupResumeIdentity(
        string? typedLoginCode,
        (Guid TenantId, string LoginCode)? capturedPin,
        (Guid TenantId, string LoginCode)? pilotSnapshot)
    {
        string? typedNormalized = null;
        bool typedPresent = !string.IsNullOrWhiteSpace(typedLoginCode);
        if (typedPresent)
        {
            try
            {
                typedNormalized = LoginCode.Normalize(typedLoginCode!);
            }
            catch (ArgumentException)
            {
                return (null, null); // Unroutable typed code: resume nothing.
            }
        }

        if (capturedPin is { } pin
            && (typedNormalized is null
                || string.Equals(typedNormalized, pin.LoginCode, StringComparison.Ordinal)))
        {
            return (pin.TenantId, pin.LoginCode);
        }

        if (pilotSnapshot is { } snapshot
            && (typedNormalized is null
                || string.Equals(typedNormalized, snapshot.LoginCode, StringComparison.Ordinal)))
        {
            return (snapshot.TenantId, snapshot.LoginCode);
        }

        return typedNormalized is null ? (null, null) : (null, typedNormalized);
    }

    /// <summary>Wave-8 first-setup entry (visible only when FirstSetupEnabled).
    /// Activation issues no session: on wizard completion the ordinary login
    /// path below is used unchanged, prefilled with the pinned school code and
    /// the chosen directeur user name (wave 9 invitation-to-first-sign-in
    /// binding). Resume identity comes from a pin captured earlier in this
    /// login session, else the current pilot snapshot, else the typed code.</summary>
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

        (Guid TenantId, string LoginCode)? capturedPin =
            _firstSetupTenantId is { } capturedTenant && _firstSetupLoginCode is not null
                ? (capturedTenant, _firstSetupLoginCode)
                : null;
        (Guid TenantId, string LoginCode)? snapshot =
            _pilotSession.School is { } school
                ? (school.TenantId, school.LoginCode)
                : null;
        (Guid? resumeTenantId, string? resumeLoginCode) =
            ResolveFirstSetupResumeIdentity(SchoolCodeBox.Text, capturedPin, snapshot);

        using var gateway = new PilotFirstSetupGateway(options, serverUri!);
        using var progressStore = new FirstSetupProgressHttpStore(options, serverUri!,
            sessionTokenProvider: code =>
                _pilotSession.IsAuthenticated
                && _pilotSession.School is { } school
                && string.Equals(school.LoginCode, code, StringComparison.Ordinal)
                    ? _pilotSession.RequireClient().SessionToken
                    : null);
        var viewModel = new FirstSetupWizardViewModel(
            gateway, progressStore, _errors, new FirstSetupWizardOptions(options.FirstSetupEnabled), _localizer);

        // Capture the pin as soon as activation/completion proves progress
        // exists server-side, so closing the wizard mid-flow can resume the
        // same school on reopen (the invitation is consumed by then and a
        // fresh preview would fail). Values are routing identity only.
        void CapturePin()
        {
            if (viewModel.PinnedTenantId is { } tenantId && viewModel.PinnedLoginCode is not null)
            {
                _firstSetupTenantId = tenantId;
                _firstSetupLoginCode = viewModel.PinnedLoginCode;
                if (!string.IsNullOrWhiteSpace(viewModel.DirecteurUserName))
                {
                    _firstSetupDirecteurUserName = viewModel.DirecteurUserName.Trim();
                }
            }
        }

        viewModel.ActivationSucceeded += CapturePin;
        viewModel.WizardCompleted += CapturePin;
        try
        {
            var wizard = new FirstSetupWizardWindow(viewModel, resumeTenantId, resumeLoginCode)
            {
                Owner = this,
            };
            bool? completed = wizard.ShowDialog();

            if (completed == true
                && _firstSetupLoginCode is not null)
            {
                // Invitation -> completion -> first sign-in: prefill the
                // ordinary login form with the pinned school and the chosen
                // directeur user name; the password is never retained.
                _viewModel.SchoolCode = _firstSetupLoginCode;
                SchoolCodeBox.Text = _firstSetupLoginCode;
                if (!string.IsNullOrWhiteSpace(_firstSetupDirecteurUserName))
                {
                    _viewModel.Username = _firstSetupDirecteurUserName;
                    UserBox.Text = _firstSetupDirecteurUserName;
                }

                PasswordBox.Focus();
            }
        }
        finally
        {
            viewModel.ActivationSucceeded -= CapturePin;
            viewModel.WizardCompleted -= CapturePin;
        }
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
        HeadingText.Text = _localizer.GetString("Pilot.ChangePasswordHeading");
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
