// Thin first-setup window: the flow lives in FirstSetupWizardViewModel, this
// window only moves the unbindable PasswordBox values (invitation token and
// the directeur passwords) into commands and clears them immediately,
// following the LoginWindow pattern. Closes with DialogResult=true only when
// the wizard reaches Completed.

using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Pencil2.App.Common;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;

namespace Pencil2.App.Startup;

public partial class FirstSetupWizardWindow : Window, IDisposable
{
    private readonly FirstSetupWizardViewModel _viewModel;
    private readonly ICommandErrorSink? _errors;
    private readonly Guid? _resumeTenantId;
    private readonly string? _resumeLoginCode;
    private bool _disposed;

    public FirstSetupWizardWindow(
        FirstSetupWizardViewModel viewModel,
        Guid? resumeTenantId = null,
        string? resumeLoginCode = null,
        ICommandErrorSink? errors = null,
        string? activationLink = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        _viewModel = viewModel;
        _errors = errors;
        _resumeTenantId = resumeTenantId;
        _resumeLoginCode = resumeLoginCode;
        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelChanged;
        if (!string.IsNullOrWhiteSpace(activationLink))
        {
            _viewModel.ApplyActivationLink(activationLink);
        }

        LoginCodeBox.Text = _viewModel.LoginCodeInput;
        Loaded += OnWindowLoaded;
        Closed += (_, _) => Dispose();
    }

    /// <summary>
    /// Coordinator convenience constructor: builds the view-model from the
    /// gateway/store seams. When a resume identity is supplied (tenant id +
    /// login code from the login snapshot or a pin captured earlier in this
    /// login session), the window resumes that school's stored progress on
    /// open; when only the login code is known (pre-sign-in interruption) it
    /// resumes by code alone. A missing or foreign progress surfaces the
    /// view-model's uniform Arabic rejection and leaves the verify step.
    /// </summary>
    public FirstSetupWizardWindow(
        IFirstSetupGateway gateway,
        IFirstSetupProgressStore progressStore,
        ICommandErrorSink errors,
        FirstSetupWizardOptions? options = null,
        ILocalizer? localizer = null,
        Guid? resumeTenantId = null,
        string? resumeLoginCode = null,
        string? activationLink = null)
        : this(
            new FirstSetupWizardViewModel(gateway, progressStore, errors, options, localizer),
            resumeTenantId,
            resumeLoginCode,
            errors,
            activationLink)
    {
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        TokenBox?.Clear();
        DirecteurPasswordBox?.Clear();
        DirecteurConfirmBox?.Clear();
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        // NoResize + SizeToContent must never push the verify panel's bottom
        // actions off a short work area: bound the height, the ScrollViewer
        // in the markup provides the rest.
        MaxHeight = System.Math.Max(320, SystemParameters.WorkArea.Height - 48);
        RunWindowOperationAsync(() => ResumeAsync(_resumeTenantId, _resumeLoginCode), () =>
        {
            if (!_disposed && _viewModel.IsVerifyStep)
            {
                if (_viewModel.IsSchoolCodeSuppliedByLink)
                {
                    TokenBox.Focus();
                }
                else
                {
                    LoginCodeBox.Focus();
                }
            }
        }).LogFault(nameof(OnWindowLoaded));
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FirstSetupWizardViewModel.LoginCodeInput)
            && _viewModel.LoginCodeInput.Length > 0
            && !string.Equals(LoginCodeBox.Text, _viewModel.LoginCodeInput, StringComparison.Ordinal))
        {
            // The pin rejected an edit: show the pinned code again.
            LoginCodeBox.Text = _viewModel.LoginCodeInput;
        }

        if (e.PropertyName == nameof(FirstSetupWizardViewModel.CurrentStep))
        {
            FocusFirstFieldForStep(_viewModel.CurrentStep);
            // Completed stays open on its panel; Finish_Click closes the dialog.
        }
    }

    private void SyncLoginCodeInput() => _viewModel.LoginCodeInput = LoginCodeBox.Text;

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        string candidate = LoginCodeBox.Text.Trim();
        if (_viewModel.ShowManualLoginCodeInput && candidate.Contains(':'))
        {
            LoginCodeBox.Clear();
            if (!_viewModel.ApplyActivationLink(candidate))
            {
                TokenBox.Clear();
                LoginCodeBox.Focus();
                return;
            }
            LoginCodeBox.Text = _viewModel.LoginCodeInput;
        }
        SyncLoginCodeInput();
        string token = TokenBox.Password;
        TokenBox.Clear();
        RunWindowOperationAsync(() => _viewModel.PreviewCommand.ExecuteAsync(token), TokenBox.Clear)
            .LogFault(nameof(Preview_Click));
    }

    private void Activate_Click(object sender, RoutedEventArgs e)
    {
        SyncLoginCodeInput();
        string password = DirecteurPasswordBox.Password;
        string confirm = DirecteurConfirmBox.Password;
        DirecteurPasswordBox.Clear();
        DirecteurConfirmBox.Clear();
        var input = new FirstSetupActivationInput(
            DirecteurUserBox.Text,
            password,
            confirm,
            string.IsNullOrWhiteSpace(DirecteurEmailBox.Text) ? null : DirecteurEmailBox.Text,
            string.IsNullOrWhiteSpace(DirecteurDocumentSchoolNameBox.Text) ? null : DirecteurDocumentSchoolNameBox.Text);
        RunWindowOperationAsync(() => _viewModel.ActivateCommand.ExecuteAsync(input), () =>
        {
            DirecteurPasswordBox.Clear();
            DirecteurConfirmBox.Clear();
        }).LogFault(nameof(Activate_Click));
    }

    private void CompleteStep_Click(object sender, RoutedEventArgs e)
    {
        SyncLoginCodeInput();
        RunWindowOperationAsync(() => _viewModel.CompleteStepCommand.ExecuteAsync(Guid.NewGuid().ToString("N")))
            .LogFault(nameof(CompleteStep_Click));
    }

    private void DeferImport_Click(object sender, RoutedEventArgs e) =>
        RunWindowOperationAsync(() => _viewModel.DeferImportCommand.ExecuteAsync(Guid.NewGuid().ToString("N")))
            .LogFault(nameof(DeferImport_Click));

    // RecordImport_Click is intentionally inert and unbound: the button is
    // disabled in markup until the coordinator wires the real approved import
    // attempt OperationId from the import center. This handler must never
    // invent an operation id — a fabricated id marked the import step
    // complete without any import having happened (review P0-1).
    private void RecordImport_Click(object sender, RoutedEventArgs e)
    {
    }

    private void ResumeProgress_Click(object sender, RoutedEventArgs e) =>
        RunWindowOperationAsync(() => ResumeAsync(_viewModel.PinnedTenantId, _viewModel.PinnedLoginCode))
            .LogFault(nameof(ResumeProgress_Click));

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.Reset();
        LoginCodeBox.Text = string.Empty;
        LoginCodeBox.Focus();
    }

    private void TokenBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Preview_Click(sender, e);
        }
    }

    private void FocusFirstFieldForStep(FirstSetupStep step)
    {
        switch (step)
        {
            case FirstSetupStep.VerifyAndActivate:
                LoginCodeBox.Focus();
                break;
            case FirstSetupStep.DocumentIdentity:
                DocumentAcademyBox.Focus();
                break;
            case FirstSetupStep.CalendarAndCycles:
                CurrentSchoolYearBox.Focus();
                break;
            case FirstSetupStep.Team:
                NewTeamFullNameBox.Focus();
                break;
            case FirstSetupStep.Import:
                DeferImportButton.Focus();
                break;
        }
    }

    private void AddTeam_Click(object sender, RoutedEventArgs e) =>
        RunWindowOperationAsync(() => _viewModel.AddTeamMemberCommand.ExecuteAsync(null)).LogFault(nameof(AddTeam_Click));

    private void GoToImport_Click(object sender, RoutedEventArgs e) =>
        _viewModel.GoToImportStep();

    private void EditDocumentsManually_Click(object sender, RoutedEventArgs e) =>
        _viewModel.EditDocumentIdentityManually();

    private void Finish_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private Task ResumeAsync(Guid? tenantId, string? loginCode)
    {
        if (string.IsNullOrWhiteSpace(loginCode))
        {
            return Task.CompletedTask;
        }

        return tenantId is { } id
            ? _viewModel.ResumeAsync(id, loginCode)
            : _viewModel.ResumeByLoginCodeAsync(loginCode);
    }

    private async Task RunWindowOperationAsync(Func<Task> operation, Action? onFinished = null)
    {
        try
        {
            await operation().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Closing or resetting the wizard cancels work in progress.
        }
        catch (Exception ex)
        {
            if (_errors is not null)
            {
                _errors.Report(ex);
            }
            else
            {
                Serilog.Log.Error(ex, "First-setup wizard operation failed.");
            }
        }
        finally
        {
            onFinished?.Invoke();
        }
    }
}
