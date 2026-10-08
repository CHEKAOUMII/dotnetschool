// M0 minimum settings — first-run setup flow viewmodel (setup page).
// Steps: Welcome -> CreateAdmin -> RecoveryKey -> Done. The heavy lifting
// (admin persistence with scrypt/PBKDF2 hashing, recovery-key generation and
// wrapping) belongs to auth-import-tools (F9) and data-security-core (F8); this
// viewmodel owns only the setup-page flow state and delegates via IFirstRunSetup.
// NEEDS (other packages): auth package implements IFirstRunSetup.

using System.Windows.Input;
using Pencil2.App.Students;

namespace Pencil2.App.Settings;

public enum SetupStep
{
    Welcome,
    CreateAdmin,
    RecoveryKey,
    Done,
}

/// <summary>
/// First-run setup backend (auth package implements: create initial admin +
/// generate/confirm recovery key). Kept minimal so F9 can adapt it.
/// </summary>
public interface IFirstRunSetup
{
    Task<bool> IsSetupRequiredAsync(CancellationToken ct = default);
    Task CreateInitialAdminAsync(string name, string email, string password, CancellationToken ct = default);
    Task<string> GenerateRecoveryKeyAsync(CancellationToken ct = default);
    Task ConfirmRecoveryKeySavedAsync(CancellationToken ct = default);
}

public sealed class SetupViewModel : ViewModelBase
{
    private readonly IFirstRunSetup _setup;
    private readonly IUserPrompts _prompts;

    public SetupViewModel(IFirstRunSetup setup, IUserPrompts prompts)
    {
        _setup = setup;
        _prompts = prompts;
        CheckRequiredCommand = new AsyncRelayCommand(_ => CheckRequiredAsync(_));
        CreateAdminCommand = new AsyncRelayCommand(_ => CreateAdminAsync(_), () => Step == SetupStep.CreateAdmin);
        GenerateKeyCommand = new AsyncRelayCommand(_ => GenerateKeyAsync(_), () => Step == SetupStep.RecoveryKey);
        ConfirmKeySavedCommand = new AsyncRelayCommand(_ => ConfirmKeySavedAsync(_),
            () => Step == SetupStep.RecoveryKey && RecoveryKeySaved);
    }

    public ICommand CheckRequiredCommand { get; }
    public ICommand CreateAdminCommand { get; }
    public ICommand GenerateKeyCommand { get; }
    public ICommand ConfirmKeySavedCommand { get; }

    private SetupStep _step = SetupStep.Welcome;
    public SetupStep Step
    {
        get => _step;
        private set
        {
            if (SetProperty(ref _step, value))
            {
                ((AsyncRelayCommand)CreateAdminCommand).RaiseCanExecuteChanged();
                ((AsyncRelayCommand)GenerateKeyCommand).RaiseCanExecuteChanged();
                ((AsyncRelayCommand)ConfirmKeySavedCommand).RaiseCanExecuteChanged();
            }
        }
    }

    private string _adminName = string.Empty;
    public string AdminName { get => _adminName; set => SetProperty(ref _adminName, value); }

    private string _adminEmail = string.Empty;
    public string AdminEmail { get => _adminEmail; set => SetProperty(ref _adminEmail, value); }

    private string _adminPassword = string.Empty;
    public string AdminPassword { get => _adminPassword; set => SetProperty(ref _adminPassword, value); }

    private string? _recoveryKey;
    /// <summary>Shown once; never logged, never persisted in plain text.</summary>
    public string? RecoveryKey { get => _recoveryKey; private set => SetProperty(ref _recoveryKey, value); }

    private bool _recoveryKeySaved;
    /// <summary>Mandatory «تم حفظ مفتاح الاسترداد» checkbox.</summary>
    public bool RecoveryKeySaved
    {
        get => _recoveryKeySaved;
        set
        {
            if (SetProperty(ref _recoveryKeySaved, value))
            {
                ((AsyncRelayCommand)ConfirmKeySavedCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public async Task CheckRequiredAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            Step = await _setup.IsSetupRequiredAsync(ct) ? SetupStep.CreateAdmin : SetupStep.Done;
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task CreateAdminAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            await _setup.CreateInitialAdminAsync(AdminName, AdminEmail, AdminPassword, ct);
            AdminPassword = string.Empty;
            Step = SetupStep.RecoveryKey;
            _prompts.Toast("تم إنشاء حساب المدير");
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task GenerateKeyAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try { RecoveryKey = await _setup.GenerateRecoveryKeyAsync(ct); }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task ConfirmKeySavedAsync(CancellationToken ct = default)
    {
        if (!RecoveryKeySaved)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _setup.ConfirmRecoveryKeySavedAsync(ct);
            RecoveryKey = null;
            Step = SetupStep.Done;
            _prompts.Toast("اكتمل الإعداد الأولي");
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }
}
