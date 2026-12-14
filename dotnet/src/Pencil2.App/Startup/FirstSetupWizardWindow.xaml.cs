// Thin first-setup window: the flow lives in FirstSetupWizardViewModel, this
// window only moves the unbindable PasswordBox values (invitation token and
// the directeur passwords) into commands and clears them immediately,
// following the LoginWindow pattern. Closes with DialogResult=true only when
// the wizard reaches Completed.

using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;

namespace Pencil2.App.Startup;

public partial class FirstSetupWizardWindow : Window, IDisposable
{
    private readonly FirstSetupWizardViewModel _viewModel;
    private readonly Guid? _resumeTenantId;
    private readonly string? _resumeLoginCode;
    private bool _disposed;

    public FirstSetupWizardWindow(
        FirstSetupWizardViewModel viewModel,
        Guid? resumeTenantId = null,
        string? resumeLoginCode = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        _viewModel = viewModel;
        _resumeTenantId = resumeTenantId;
        _resumeLoginCode = resumeLoginCode;
        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelChanged;
        LoginCodeBox.Text = _viewModel.LoginCodeInput;
        Loaded += OnWindowLoadedAsync;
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
        string? resumeLoginCode = null)
        : this(
            new FirstSetupWizardViewModel(gateway, progressStore, errors, options, localizer),
            resumeTenantId,
            resumeLoginCode)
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

    private async void OnWindowLoadedAsync(object sender, RoutedEventArgs e)
    {
        // NoResize + SizeToContent must never push the verify panel's bottom
        // actions off a short work area: bound the height, the ScrollViewer
        // in the markup provides the rest.
        MaxHeight = System.Math.Max(320, SystemParameters.WorkArea.Height - 48);
        try
        {
            if (_resumeTenantId is { } tenantId && !string.IsNullOrWhiteSpace(_resumeLoginCode))
            {
                await _viewModel.ResumeAsync(tenantId, _resumeLoginCode);
            }
            else if (!string.IsNullOrWhiteSpace(_resumeLoginCode))
            {
                await _viewModel.ResumeByLoginCodeAsync(_resumeLoginCode);
            }
        }
        catch (OperationCanceledException)
        {
            // Window closed while resuming: the view-model discards the reply.
        }

        if (_viewModel.IsVerifyStep)
        {
            LoginCodeBox.Focus();
        }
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

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        SyncLoginCodeInput();
        string token = TokenBox.Password;
        TokenBox.Clear();
        try
        {
            await _viewModel.PreviewCommand.ExecuteAsync(token);
        }
        finally
        {
            TokenBox.Clear();
        }
    }

    private async void Activate_Click(object sender, RoutedEventArgs e)
    {
        SyncLoginCodeInput();
        string password = DirecteurPasswordBox.Password;
        string confirm = DirecteurConfirmBox.Password;
        DirecteurPasswordBox.Clear();
        DirecteurConfirmBox.Clear();
        try
        {
            await _viewModel.ActivateCommand.ExecuteAsync(new FirstSetupActivationInput(
                DirecteurUserBox.Text,
                password,
                confirm,
                string.IsNullOrWhiteSpace(DirecteurEmailBox.Text) ? null : DirecteurEmailBox.Text));
        }
        finally
        {
            DirecteurPasswordBox.Clear();
            DirecteurConfirmBox.Clear();
        }
    }

    private async void CompleteStep_Click(object sender, RoutedEventArgs e)
    {
        SyncLoginCodeInput();
        await _viewModel.CompleteStepCommand.ExecuteAsync(Guid.NewGuid().ToString("N"));
    }

    private async void DeferImport_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.DeferImportCommand.ExecuteAsync(Guid.NewGuid().ToString("N"));

    // RecordImport_Click is intentionally inert and unbound: the button is
    // disabled in markup until the coordinator wires the real approved import
    // attempt OperationId from the import center. This handler must never
    // invent an operation id — a fabricated id marked the import step
    // complete without any import having happened (review P0-1).
    private void RecordImport_Click(object sender, RoutedEventArgs e)
    {
    }

    private async void ResumeProgress_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.PinnedTenantId is { } tenantId && _viewModel.PinnedLoginCode is { } code)
        {
            await _viewModel.ResumeAsync(tenantId, code);
        }
        else if (_viewModel.PinnedLoginCode is { } loginCode)
        {
            await _viewModel.ResumeByLoginCodeAsync(loginCode);
        }
    }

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

    private async void AddTeam_Click(object sender, RoutedEventArgs e) =>
        await _viewModel.AddTeamMemberCommand.ExecuteAsync(null);

    private void Finish_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
