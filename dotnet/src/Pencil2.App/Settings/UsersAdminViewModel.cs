// M0 minimum settings — users administration viewmodel (settings-users page).
// Admin-only user directory: create/disable, role assignment, cycle access
// (last-usable-cycle guard enforced in Application), password reset.

using System.Windows.Input;
using Pencil2.App.Students;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;

namespace Pencil2.App.Settings;

public sealed class UsersAdminViewModel : ViewModelBase
{
    private readonly UserAdminService _service;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;

    public UsersAdminViewModel(UserAdminService service, IActorProvider actor, IUserPrompts prompts)
    {
        _service = service;
        _actor = actor;
        _prompts = prompts;
        LoadCommand = new AsyncRelayCommand(_ => LoadAsync(_));
        CreateCommand = new AsyncRelayCommand(_ => CreateAsync(_));
    }

    public ICommand LoadCommand { get; }
    public ICommand CreateCommand { get; }

    public static IReadOnlyList<string> AvailableRoles => WellKnownRoles.Allowed;

    private IReadOnlyList<UserAdminDto> _users = Array.Empty<UserAdminDto>();
    public IReadOnlyList<UserAdminDto> Users
    {
        get => _users;
        private set => SetProperty(ref _users, value);
    }

    private UserAdminDto? _selected;
    public UserAdminDto? Selected { get => _selected; set => SetProperty(ref _selected, value); }

    private string _newName = string.Empty;
    public string NewName { get => _newName; set => SetProperty(ref _newName, value); }

    private string _newEmail = string.Empty;
    public string NewEmail { get => _newEmail; set => SetProperty(ref _newEmail, value); }

    private string _newRole = WellKnownRoles.Viewer;
    public string NewRole { get => _newRole; set => SetProperty(ref _newRole, value); }

    private string _newPassword = string.Empty;
    public string NewPassword { get => _newPassword; set => SetProperty(ref _newPassword, value); }

    private IReadOnlyList<string> _newCycleAccess = Array.Empty<string>();
    public IReadOnlyList<string> NewCycleAccess
    {
        get => _newCycleAccess;
        set => SetProperty(ref _newCycleAccess, value);
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try { Users = await _service.ListAsync(_actor.Current, ct); }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task CreateAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            await _service.CreateAsync(new CreateUserRequest(
                NewName, NewEmail, NewRole, NewPassword, NewCycleAccess), _actor.Current, ct);
            _prompts.Toast("تم إنشاء المستخدم");
            NewName = NewEmail = string.Empty;
            NewRole = WellKnownRoles.Viewer;
            await LoadAsync(ct);
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally
        {
            // M17: never keep the plaintext password after an attempt, even a
            // failed one.
            NewPassword = string.Empty;
            IsBusy = false;
        }
    }

    public async Task SetRoleAsync(long id, string role, CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            await _service.SetRoleAsync(id, role, _actor.Current, ct);
            _prompts.Toast("تم تحديث الدور");
            await LoadAsync(ct);
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default)
    {
        if (disabled)
        {
            bool ok = await _prompts.ConfirmAsync("تأكيد التعطيل",
                "سيتم تعطيل هذا الحساب ومنعه من تسجيل الدخول.", ct);
            if (!ok)
            {
                return;
            }
        }
        IsBusy = true;
        try
        {
            await _service.SetDisabledAsync(id, disabled, _actor.Current, ct);
            _prompts.Toast(disabled ? "تم تعطيل الحساب" : "تم تفعيل الحساب");
            await LoadAsync(ct);
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycles,
        CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            await _service.SetCycleAccessAsync(id, cycles, _actor.Current, ct);
            _prompts.Toast("تم تحديث الولوج للأسلاك");
            await LoadAsync(ct);
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task ResetPasswordAsync(long id, string newPassword, CancellationToken ct = default)
    {
        bool ok = await _prompts.ConfirmAsync("تأكيد إعادة التعيين",
            "سيتم إعادة تعيين كلمة المرور وسيُطلب من المستخدم تغييرها.", ct);
        if (!ok)
        {
            return;
        }

        IsBusy = true;
        try
        {
            PasswordResetResult result = await _service.ResetPasswordAsync(id, newPassword, _actor.Current, ct);
            _prompts.Toast("تمت إعادة تعيين كلمة المرور");
            if (result.KeySlotOwnerMismatch)
            {
                // D3: only the first-run admin's password unwraps the database key.
                _prompts.Toast(
                    "تنبيه: لم يتم تحديث كلمة فك تشفير قاعدة البيانات لأنها تخص حساب مدير الإعداد الأول.",
                    isError: true);
            }

            await LoadAsync(ct);
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }
}
