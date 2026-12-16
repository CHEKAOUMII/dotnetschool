using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Pencil2.App.Common;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.DirectorLicensing;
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
    private readonly DirectorLicensingViewModel? _directorViewModel;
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
        ILocalizer? localizer = null,
        DirectorLicensingOptions? directorLicensingOptions = null,
        IDirectorLicensingClient? directorLicensingClient = null,
        IDirectorSchoolIdentityFileInspector? directorSchoolIdentityInspector = null)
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
        _viewModel.BindingStateChanged += OnBindingStateChanged;
        _viewModel.BindingFailed += OnBindingFailed;
        ServerUrlBox.Text = _viewModel.ServerUrl;
        BindServerUrlBox.Text = _viewModel.ServerUrl;
        SchoolCodeBox.Text = _viewModel.SchoolCode;
        // Locked production builds: the authorized origin cannot be edited in the field.
        ServerUrlBox.IsReadOnly = _viewModel.IsServerUrlLocked;
        BindServerUrlBox.IsReadOnly = _viewModel.IsServerUrlLocked;
        UserBox.Text = _viewModel.Username;
        RememberCheck.IsChecked = _viewModel.RememberMe;
        UpdateBoundSchoolLogo();

        // Stage 13 director journeys: separate panel, separate view-model,
        // visible only when this workstation opted in (disabled by default)
        // and a pilot server transport exists to reuse. School sign-in above
        // is untouched; the panel additionally requires the server-side
        // capabilities probe before it opens (see DirectorLicensingEntry_Click).
        DirectorLicensingOptions directorOptions =
            directorLicensingOptions ?? DirectorLicensingOptions.FromEnvironment();
        if (directorOptions.Enabled && _pilotSession is not null)
        {
            _directorViewModel = new DirectorLicensingViewModel(
                errors,
                directorLicensingClient ?? new DirectorLicensingHttpClient(_pilotSession.Options),
                directorSchoolIdentityInspector ?? new InfrastructureDirectorSchoolIdentityFileInspector(),
                serverUriProvider: ResolveDirectorServerUri,
                officeBindingHeaderProvider: ResolveDirectorOfficeBindingHeader,
                boundSchoolCodeProvider: () => _viewModel.BoundSchoolCode, localizer: _localizer);
            _directorViewModel.AssignmentSchoolSessionReady += OnDirectorAssignmentSchoolSessionReady;
            DirectorLicensingPanel.DataContext = _directorViewModel;
            DirectorLicensingEntryPanel.Visibility = Visibility.Visible;
        }
        Loaded += (_, _) =>
        {
            if (_viewModel.IsBindOfficePanelVisible)
            {
                if (string.IsNullOrWhiteSpace(BindServerUrlBox.Text))
                {
                    BindServerUrlBox.Focus();
                    return;
                }

                if (string.IsNullOrWhiteSpace(BindSchoolCodeBox.Text))
                {
                    BindSchoolCodeBox.Focus();
                    return;
                }

                BindOfficeLabelBox.Focus();
                return;
            }

            if (_viewModel.IsLoginServerUrlVisible && string.IsNullOrWhiteSpace(ServerUrlBox.Text))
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
        EnrollmentTokenBox?.Clear();
        BindDirecteurPasswordBox?.Clear();
        CurrentPasswordBox?.Clear();
        NewPasswordBox?.Clear();
        ConfirmPasswordBox?.Clear();
        DirectorRegisterPasswordBox?.Clear();
        DirectorLoginPasswordBox?.Clear();
        ClearAccountSecrets();
        DirectorInvitationCodeBox?.Clear();
        if (_directorViewModel is not null)
        {
            _directorViewModel.AssignmentSchoolSessionReady -= OnDirectorAssignmentSchoolSessionReady;
        }

        _directorViewModel?.Dispose();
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

    private void BindOffice_Click(object sender, RoutedEventArgs e) =>
        BindOfficeAsync().LogFault(nameof(BindOffice_Click));

    private async Task BindOfficeAsync()
    {
        _viewModel.ServerUrl = BindServerUrlBox.Text;
        _viewModel.SchoolCode = BindSchoolCodeBox.Text;
        _viewModel.OfficeLabel = BindOfficeLabelBox.Text;
        _viewModel.DirecteurUsername = BindDirecteurUserBox.Text;
        BindOfficeButton.IsEnabled = false;
        string enrollmentToken = EnrollmentTokenBox.Password;
        string directeurPassword = BindDirecteurPasswordBox.Password;
        EnrollmentTokenBox.Clear();
        BindDirecteurPasswordBox.Clear();
        try
        {
            if (_viewModel.UseDirecteurBinding)
            {
                await _viewModel.BindWithDirecteurCommand.ExecuteAsync(
                    new DirecteurBindRequest(directeurPassword));
            }
            else
            {
                await _viewModel.BindWithEnrollmentCommand.ExecuteAsync(
                    new EnrollmentBindRequest(enrollmentToken));
            }
        }
        finally
        {
            EnrollmentTokenBox.Clear();
            BindDirecteurPasswordBox.Clear();
            BindOfficeButton.IsEnabled = true;
        }
    }

    private void ChangeSchool_Click(object sender, RoutedEventArgs e)
    {
        PasswordBox.Clear();
        _viewModel.ChangeSchoolCommand.ExecuteAsync(null).LogFault(nameof(ChangeSchool_Click));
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
        string rawServerUrl = _viewModel.IsBindOfficePanelVisible ? BindServerUrlBox.Text : ServerUrlBox.Text;
        string rawSchoolCode = _viewModel.IsBindOfficePanelVisible ? BindSchoolCodeBox.Text : SchoolCodeBox.Text;
        _viewModel.ServerUrl = rawServerUrl;
        _viewModel.SchoolCode = rawSchoolCode;
        if (_pilotSession is null || !_viewModel.IsFirstSetupVisible)
        {
            return;
        }

        ServerPilotOptions options = _pilotSession.Options;
        if (!ServerPilotOptions.TryValidateAuthorizedBaseUrl(rawServerUrl, options, out Uri? serverUri, out string errorKey))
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
            ResolveFirstSetupResumeIdentity(rawSchoolCode, capturedPin, snapshot);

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
            var wizard = new FirstSetupWizardWindow(viewModel, resumeTenantId, resumeLoginCode, _errors)
            {
                Owner = this,
            };
            bool? completed = wizard.ShowDialog();

            if (completed == true
                && _firstSetupLoginCode is not null)
            {
                // Invitation -> completion -> first sign-in / first-device binding:
                // prefill with the pinned school and chosen directeur user name;
                // the password is never retained.
                _viewModel.SchoolCode = _firstSetupLoginCode;
                if (_viewModel.IsOfficeBindingMode && !_viewModel.HasActiveOfficeBinding)
                {
                    BindSchoolCodeBox.Text = _firstSetupLoginCode;
                    _viewModel.UseDirecteurBinding = true;
                    BindDirecteurModeRadio.IsChecked = true;
                    if (!string.IsNullOrWhiteSpace(_firstSetupDirecteurUserName))
                    {
                        _viewModel.DirecteurUsername = _firstSetupDirecteurUserName;
                        BindDirecteurUserBox.Text = _firstSetupDirecteurUserName;
                    }

                    if (string.IsNullOrWhiteSpace(BindOfficeLabelBox.Text))
                    {
                        BindOfficeLabelBox.Focus();
                    }
                    else
                    {
                        BindDirecteurPasswordBox.Focus();
                    }
                }
                else
                {
                    SchoolCodeBox.Text = _firstSetupLoginCode;
                    if (!string.IsNullOrWhiteSpace(_firstSetupDirecteurUserName))
                    {
                        _viewModel.Username = _firstSetupDirecteurUserName;
                        UserBox.Text = _firstSetupDirecteurUserName;
                    }

                    PasswordBox.Focus();
                }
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

    private string DirectorServerUrlText =>
        _viewModel.IsBindOfficePanelVisible ? BindServerUrlBox.Text : ServerUrlBox.Text;

    /// <summary>
    /// Resolves the configured central-server address for director calls with
    /// the same authorized-origin validation as school sign-in. Returns null
    /// (and makes no network call) when the address is outside policy.
    /// </summary>
    private Uri? ResolveDirectorServerUri()
    {
        if (_pilotSession is null)
        {
            return null;
        }

        string rawServerUrl = DirectorServerUrlText;
        _viewModel.ServerUrl = rawServerUrl;
        return ServerPilotOptions.TryValidateAuthorizedBaseUrl(
            rawServerUrl, _pilotSession.Options, out Uri? serverUri, out _)
            ? serverUri
            : null;
    }

    private void DirectorLicensingEntry_Click(object sender, RoutedEventArgs e) =>
        DirectorLicensingEntryAsync().LogFault(nameof(DirectorLicensingEntry_Click));

    private async Task DirectorLicensingEntryAsync()
    {
        if (_directorViewModel is null || _pilotSession is null)
        {
            return;
        }

        if (!ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                DirectorServerUrlText, _pilotSession.Options, out _, out string errorKey))
        {
            ErrorText.Text = _localizer.GetString(errorKey);
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        bool supported = await _directorViewModel.ProbeCapabilitiesAsync().ConfigureAwait(true);
        if (supported)
        {
            ErrorText.Visibility = Visibility.Collapsed;
            DirectorLicensingEntryPanel.Visibility = Visibility.Collapsed;
            SchoolEntryPanel.Visibility = Visibility.Collapsed;
            PasswordBox.Clear();
            DirectorScroll.MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height - 282);
            Width = Math.Min(600, SystemParameters.WorkArea.Width);
            DirectorLicensingPanel.Visibility = Visibility.Visible;
            DirectorScroll.ScrollToTop();
            DirectorContactBox.Focus();
        }
        else if (!string.IsNullOrWhiteSpace(_directorViewModel.ErrorMessage))
        {
            ErrorText.Text = _directorViewModel.ErrorMessage;
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private async void DirectorRegister_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        DirectorRegisterButton.IsEnabled = false;
        string password = DirectorRegisterPasswordBox.Password;
        DirectorRegisterPasswordBox.Clear();
        try
        {
            await _directorViewModel.RegisterCommand.ExecuteAsync(password).ConfigureAwait(true);
        }
        finally
        {
            DirectorRegisterPasswordBox.Clear();
            DirectorRegisterButton.IsEnabled = true;
        }
    }

    private async void DirectorVerify_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        await _directorViewModel.VerifyCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private async void DirectorBack_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null || _directorViewModel.IsBusy || _disposed)
        {
            return;
        }

        DirectorLicensingPanel.IsEnabled = false;
        try
        {
            if (!await _directorViewModel.SignOutAsync().ConfigureAwait(true))
            {
                ErrorText.Text = "تم تسجيل الخروج على هذا الجهاز. تعذر تأكيد إنهاء الجلسة على الخادم.";
                ErrorText.Visibility = Visibility.Visible;
            }
            DirectorInvitationCodeBox.Clear();
            DirectorRegisterPasswordBox.Clear();
            DirectorLoginPasswordBox.Clear();
            ClearAccountSecrets();
            DirectorLicensingPanel.Visibility = Visibility.Collapsed;
            Width = 400;
            DirectorLicensingEntryPanel.Visibility = Visibility.Visible;
            SchoolEntryPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            DirectorLicensingPanel.IsEnabled = true;
        }
    }

    private async void DirectorLogin_Click(object sender, RoutedEventArgs e)
    {
        ClearAccountSecrets();
        if (_directorViewModel is null)
        {
            return;
        }

        DirectorLoginButton.IsEnabled = false;
        string password = DirectorLoginPasswordBox.Password;
        DirectorLoginPasswordBox.Clear();
        try
        {
            await _directorViewModel.LoginCommand.ExecuteAsync(password).ConfigureAwait(true);
        }
        finally
        {
            DirectorLoginPasswordBox.Clear();
            DirectorLoginButton.IsEnabled = true;
        }
    }

    private void ClearAccountSecrets()
    {
        DirectorRecoveryCodeBox.Clear();
        DirectorRecoveryPasswordBox.Clear();
        DirectorClosurePasswordBox.Clear();
    }

    private async Task RunDirectorActionAsync(Func<DirectorLicensingViewModel, Task<bool>> action)
    {
        if (_directorViewModel is null || _disposed || !DirectorLicensingPanel.IsEnabled)
        {
            return;
        }
        DirectorLicensingPanel.IsEnabled = false;
        try { await action(_directorViewModel).ConfigureAwait(true); }
        finally { DirectorLicensingPanel.IsEnabled = true; }
    }

    private void DirectorRequestCode_Click(object sender, RoutedEventArgs e) =>
        RunDirectorActionAsync(vm => vm.RequestRecoveryAsync(false)).LogFault(nameof(DirectorRequestCode_Click));

    private void DirectorManualRecovery_Click(object sender, RoutedEventArgs e) =>
        RunDirectorActionAsync(vm => vm.RequestRecoveryAsync(true)).LogFault(nameof(DirectorManualRecovery_Click));

    private void DirectorRecover_Click(object sender, RoutedEventArgs e)
    {
        string code = DirectorRecoveryCodeBox.Password;
        string password = DirectorRecoveryPasswordBox.Password;
        ClearAccountSecrets();
        RunDirectorActionAsync(vm => vm.CompleteRecoveryAsync(code, password)).LogFault(nameof(DirectorRecover_Click));
    }

    private void DirectorDevices_Click(object sender, RoutedEventArgs e) =>
        RunDirectorActionAsync(vm => vm.LoadDevicesAsync()).LogFault(nameof(DirectorDevices_Click));

    private void DirectorRevoke_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is not null && DirectorDevicesList.SelectedItem is DirectorPersonalDevice device
            && ConfirmDirectorAction(_directorViewModel["ConfirmRevoke"] + Environment.NewLine + device.Label))
        {
            ClearAccountSecrets();
            RunDirectorActionAsync(vm => vm.RevokeDeviceAsync(device)).LogFault(nameof(DirectorRevoke_Click));
        }
    }

    private void DirectorClosure_Click(object sender, RoutedEventArgs e)
    {
        string password = DirectorClosurePasswordBox.Password;
        ClearAccountSecrets();
        if (_directorViewModel is not null && ConfirmDirectorAction(_directorViewModel["ConfirmClosure"]))
        {
            RunDirectorActionAsync(vm => vm.RequestClosureAsync(password)).LogFault(nameof(DirectorClosure_Click));
        }
    }

    private void DirectorInspectFile_Click(object sender, RoutedEventArgs e) =>
        DirectorInspectFileAsync().LogFault(nameof(DirectorInspectFile_Click));

    private async Task DirectorInspectFileAsync()
    {
        if (_directorViewModel is null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "اختر ملف استخراج هوية المؤسسة",
            Filter = "ملفات هوية المؤسسة (*.xlsx;*.xml)|*.xlsx;*.xml",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
        {
            await _directorViewModel.InspectFileAsync(dialog.FileName, confirmCombination: ConfirmDirectorAction).ConfigureAwait(true);
        }
    }

    private async void DirectorCreateSchool_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        DirectorCreateSchoolButton.IsEnabled = false;
        try
        {
            await _directorViewModel.CreateSchoolRequestCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
        finally
        {
            DirectorCreateSchoolButton.IsEnabled = true;
        }
    }

    private async void DirectorCreateSubscription_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        DirectorCreateSubscriptionButton.IsEnabled = false;
        try
        {
            await _directorViewModel.CreateSubscriptionRequestCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
        finally
        {
            DirectorCreateSubscriptionButton.IsEnabled = true;
        }
    }

    private async void DirectorRefreshSubscriptions_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        await _directorViewModel.RefreshSubscriptionsCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private async void DirectorRedeem_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        DirectorRedeemButton.IsEnabled = false;
        // The invitation code is a one-time secret: read it, clear the box at once,
        // and hand it only to the redeem command (never stored or logged).
        string code = DirectorInvitationCodeBox.Password;
        DirectorInvitationCodeBox.Clear();
        try
        {
            await _directorViewModel.RedeemInvitationCommand.ExecuteAsync(code).ConfigureAwait(true);
        }
        finally
        {
            DirectorInvitationCodeBox.Clear();
            DirectorRedeemButton.IsEnabled = true;
        }
    }

    private async void DirectorRefreshSchoolRequest_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        await _directorViewModel.RefreshSchoolRequestCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private async void DirectorOpenAssignment_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        DirectorOpenAssignmentButton.IsEnabled = false;
        try
        {
            await _directorViewModel.OpenAssignmentCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
        finally
        {
            DirectorOpenAssignmentButton.IsEnabled = true;
        }
    }

    private async void DirectorCreateTransfer_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        DirectorCreateTransferButton.IsEnabled = false;
        try
        {
            await _directorViewModel.CreateTransferCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
        finally
        {
            DirectorCreateTransferButton.IsEnabled = true;
        }
    }

    private async void DirectorRefreshTransfer_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        await _directorViewModel.RefreshTransferCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private async void DirectorOpenTrial_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        await _directorViewModel.OpenTrialWorkspaceCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private async void DirectorCreateTrialReview_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        DirectorCreateTrialReviewButton.IsEnabled = false;
        try
        {
            await _directorViewModel.CreateTrialReviewCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
        finally
        {
            DirectorCreateTrialReviewButton.IsEnabled = true;
        }
    }

    private async void DirectorRefreshTrialReview_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        await _directorViewModel.RefreshTrialReviewCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private async void DirectorDiscoverTrial_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        await _directorViewModel.DiscoverTrialWorkspaceCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private async void DirectorPreviewTrialMerge_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        DirectorPreviewTrialMergeButton.IsEnabled = false;
        try
        {
            await _directorViewModel.PreviewTrialMergeCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
        finally
        {
            DirectorPreviewTrialMergeButton.IsEnabled = true;
        }
    }

    private async void DirectorCommitTrialMerge_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        // The button's IsEnabled stays bound to CanCommitTrialMerge (never set locally,
        // which would sever the binding); the async command itself refuses re-entry
        // while a commit is running, and an unknown result leaves retry enabled.
        await _directorViewModel.CommitTrialMergeCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    private void DirectorCancelTrialMerge_Click(object sender, RoutedEventArgs e)
    {
        if (_directorViewModel is null)
        {
            return;
        }

        _directorViewModel.CancelTrialMergeCommand.Execute(null);
    }

    private bool ConfirmDirectorAction(string message) =>
        MessageBox.Show(this, message, "نِبراس", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign) == MessageBoxResult.Yes;

    /// <summary>
    /// The single controlled crossing from a personal director session into the
    /// school shell: the view-model already proved (server-side) that the assignment
    /// is entitled and that <c>/auth/me</c> describes the opened tenant. This window
    /// re-checks the workstation's bound school against that tenant (stale-context
    /// guard, independent of the view-model's own check), then feeds the verified
    /// login response into the ordinary pilot session setup — the same establishment
    /// path as a normal school sign-in. Any failure leaves the window open with an
    /// error: no session is established and no local-password fallback is attempted.
    /// The school token is handed to <see cref="PilotSessionState"/> in memory only;
    /// nothing is written to the remembered-login stores from this flow.
    /// </summary>
    private void OnDirectorAssignmentSchoolSessionReady(DirectorAssignmentSchoolSessionReady ready)
    {
        if (_pilotSession is null || _directorViewModel is null)
        {
            return;
        }

        string? readyCode = DirectorAssignmentSchoolSessionGuard.TryNormalizeSchoolCode(ready.SchoolCode);
        string? boundCode = DirectorAssignmentSchoolSessionGuard.TryNormalizeSchoolCode(_viewModel.BoundSchoolCode);
        if (readyCode is null
            || (!ready.IsTrialWorkspace && boundCode is not null && !string.Equals(boundCode, readyCode, StringComparison.Ordinal)))
        {
            ErrorText.Text = "هذا المكتب مرتبط بمؤسسة أخرى. غيّر المؤسسة المرتبطة أولًا ثم افتح هذا التكليف.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            string? officeBindingHeader = null;
            if (!ready.IsTrialWorkspace && _viewModel.IsBoundLoginMode)
            {
                OfficeDeviceBindingWithSecret? binding = LoadBoundOfficeBinding();
                string? bindingCode = binding is null
                    ? null
                    : DirectorAssignmentSchoolSessionGuard.TryNormalizeSchoolCode(binding.Binding.SchoolCode);
                if (binding is null
                    || binding.Binding.TenantId != ready.TenantId
                    || !string.Equals(bindingCode, readyCode, StringComparison.Ordinal))
                {
                    ErrorText.Text = "ربط المكتب الحالي لا يطابق مؤسسة التكليف المفتوح. لم يتم الدخول إلى المؤسسة.";
                    ErrorText.Visibility = Visibility.Visible;
                    return;
                }

                officeBindingHeader = binding.HeaderValue;
            }

            _pilotSession.CompleteLoginAsync(
                ready.ServerUri, ready.LoginResponse, ready.SchoolCode, officeBindingHeader);
        }
        catch (Exception)
        {
            ErrorText.Text = "تعذر إنشاء جلسة المؤسسة من التكليف المفتوح. لم يتم الدخول؛ أعد المحاولة أو سجّل دخول المؤسسة بالطريقة المعتادة.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        DialogResult = true;
    }

    /// <summary>
    /// Loads the bound-workstation credential for the currently resolved server origin,
    /// or null when this workstation is not bound. The secret never leaves memory here:
    /// it is forwarded only as the office-binding header the normal pilot flow already uses.
    /// </summary>
    private OfficeDeviceBindingWithSecret? LoadBoundOfficeBinding()
    {
        if (_pilotSession is null || !_viewModel.IsBoundLoginMode)
        {
            return null;
        }

        try
        {
            return _pilotSession.OfficeBindingStore?.Load(_viewModel.ServerUrl);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string? ResolveDirectorOfficeBindingHeader() =>
        LoadBoundOfficeBinding()?.HeaderValue;

    private void OnLoginFailed()
    {
        ErrorText.Text = _viewModel.ErrorMessage;
        ErrorText.Visibility = Visibility.Visible;
        PasswordBox.Clear();
    }

    private void OnPasswordChangeRequired()
    {
        PasswordBox.Clear();
        EnrollmentTokenBox.Clear();
        BindDirecteurPasswordBox.Clear();
        ErrorText.Visibility = Visibility.Collapsed;
        CurrentPasswordBox.Focus();
    }

    private void OnPasswordChangeFailed()
    {
        ErrorText.Text = _viewModel.ErrorMessage;
        ErrorText.Visibility = Visibility.Visible;
        CurrentPasswordBox.Clear();
    }

    private void OnBindingStateChanged()
    {
        ServerUrlBox.Text = _viewModel.ServerUrl;
        BindServerUrlBox.Text = _viewModel.ServerUrl;
        BindSchoolCodeBox.Text = _viewModel.SchoolCode;
        BindOfficeLabelBox.Text = _viewModel.OfficeLabel;
        BindDirecteurUserBox.Text = _viewModel.DirecteurUsername;
        BindDirecteurModeRadio.IsChecked = _viewModel.UseDirecteurBinding;
        BindEnrollmentModeRadio.IsChecked = !_viewModel.UseDirecteurBinding;
        UserBox.Text = _viewModel.Username;
        PasswordBox.Clear();
        EnrollmentTokenBox.Clear();
        BindDirecteurPasswordBox.Clear();
        UpdateBoundSchoolLogo();

        if (!string.IsNullOrWhiteSpace(_viewModel.ErrorMessage))
        {
            ErrorText.Text = _viewModel.ErrorMessage;
            ErrorText.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorText.Text = string.Empty;
            ErrorText.Visibility = Visibility.Collapsed;
        }

        if (_viewModel.IsBindOfficePanelVisible)
        {
            BindSchoolCodeBox.Focus();
        }
        else if (_viewModel.IsLoginPanelVisible)
        {
            if (string.IsNullOrWhiteSpace(UserBox.Text))
            {
                UserBox.Focus();
            }
            else
            {
                PasswordBox.Focus();
            }
        }
    }

    private void OnBindingFailed()
    {
        ErrorText.Text = _viewModel.ErrorMessage;
        ErrorText.Visibility = Visibility.Visible;
        EnrollmentTokenBox.Clear();
        BindDirecteurPasswordBox.Clear();
    }

    private void UpdateBoundSchoolLogo()
    {
        string? rawBase64 = _viewModel.BoundSchoolLogoBase64;
        if (string.IsNullOrWhiteSpace(rawBase64))
        {
            BoundSchoolLogoImage.Source = null;
            BoundSchoolLogoImage.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(rawBase64);
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            BoundSchoolLogoImage.Source = bitmap;
            BoundSchoolLogoImage.Visibility = Visibility.Visible;
        }
        catch (Exception)
        {
            BoundSchoolLogoImage.Source = null;
            BoundSchoolLogoImage.Visibility = Visibility.Collapsed;
        }
    }
}
