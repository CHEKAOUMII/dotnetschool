// M0 minimum settings — users administration viewmodel (settings-users page).
// Admin-only user directory: create/disable, role assignment, cycle access
// (last-usable-cycle guard enforced in Application), password reset.

using System.Windows.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;

namespace Pencil2.App.Settings;

public sealed class UsersAdminViewModel : PageViewModel, IPageActivation
{
    private readonly IUserAdminOperations? _service;
    private readonly IUserAdminDirectory _directory;
    private readonly IUserPrompts? _prompts;
    private readonly IMessageService? _messages;

    public UsersAdminViewModel(
        UserAdminService service,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        IMessageService? messages = null)
        : this(service, service, prompts, errors, messages)
    {
    }

    public UsersAdminViewModel(
        IUserAdminOperations operations,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        IMessageService? messages = null)
        : this(operations, operations, prompts, errors, messages)
    {
    }

    internal UsersAdminViewModel(IUserAdminDirectory directory, ICommandErrorSink errors)
        : this(directory, null, null, errors, null)
    {
    }

    private UsersAdminViewModel(IUserAdminDirectory directory, IUserAdminOperations? service, IUserPrompts? prompts,
        ICommandErrorSink errors, IMessageService? messages)
        : base(errors)
    {
        _service = service;
        _directory = directory;
        _prompts = prompts;
        _messages = messages;
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        CreateCommand = GuardedCommand(ct => CreateAsync(ct), () => CanEdit);
    }

    public ICommand LoadCommand { get; }
    public bool CanEdit => _service is not null;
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

    public Task ActivateAsync(CancellationToken ct = default) => LoadAsync(ct);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try { Users = await _directory.ListAsync(ct); }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task CreateAsync(CancellationToken ct = default)
    {
        if (_service is null || _prompts is null)
        {
            NewPassword = string.Empty;
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await _service.CreateAsync(new CreateUserRequest(
                NewName, NewEmail, NewRole, NewPassword, NewCycleAccess), ct);
            _prompts.Toast("تم إنشاء المستخدم");
            NewName = NewEmail = string.Empty;
            NewRole = WellKnownRoles.Viewer;
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
        finally
        {
            // M17: never keep the plaintext password after an attempt, even a
            // failed one.
            NewPassword = string.Empty;
        }
    }

    public async Task SetRoleAsync(long id, string role, CancellationToken ct = default)
    {
        if (_service is null || _prompts is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await _service.SetRoleAsync(id, role, ct);
            _prompts.Toast("تم تحديث الدور");
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default)
    {
        if (_service is null || _prompts is null)
        {
            return;
        }

        if (disabled)
        {
            bool ok = _messages is not null
                ? (await _messages.ConfirmAsync(new ConfirmRequest(
                    "تأكيد تعطيل الحساب",
                    "سيتم تعطيل هذا الحساب ومنعه من تسجيل الدخول.",
                    ConfirmType.Danger,
                    ConfirmText: "تعطيل الحساب"), ct)).Confirmed
                : await _prompts.ConfirmAsync("تأكيد التعطيل",
                    "سيتم تعطيل هذا الحساب ومنعه من تسجيل الدخول.", ct);
            if (!ok)
            {
                return;
            }
        }
        using IDisposable busy = BeginBusy();
        try
        {
            await _service.SetDisabledAsync(id, disabled, ct);
            _prompts.Toast(disabled ? "تم تعطيل الحساب" : "تم تفعيل الحساب");
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycles,
        CancellationToken ct = default)
    {
        if (_service is null || _prompts is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await _service.SetCycleAccessAsync(id, cycles, ct);
            _prompts.Toast("تم تحديث الولوج للأسلاك");
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task ResetPasswordAsync(long id, string newPassword, CancellationToken ct = default)
    {
        if (_service is null || _prompts is null)
        {
            return;
        }

        bool ok = _messages is not null
            ? (await _messages.ConfirmAsync(new ConfirmRequest(
                "تأكيد إعادة تعيين كلمة المرور",
                "سيتم إعادة تعيين كلمة المرور وسيُطلب من المستخدم تغييرها.",
                ConfirmType.Danger,
                ConfirmText: "إعادة تعيين كلمة المرور"), ct)).Confirmed
            : await _prompts.ConfirmAsync("تأكيد إعادة التعيين",
                "سيتم إعادة تعيين كلمة المرور وسيُطلب من المستخدم تغييرها.", ct);
        if (!ok)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            PasswordResetResult result = await _service.ResetPasswordAsync(id, newPassword, ct);
            _prompts.Toast("تمت إعادة تعيين كلمة المرور");
            if (result.KeySlotOwnerMismatch)
            {
                // D3: only the first-run admin's password unwraps the database key.
                if (_messages is not null)
                {
                    _messages.Toast(
                        "تنبيه: لم يتم تحديث كلمة فك تشفير قاعدة البيانات لأنها تخص حساب مدير الإعداد الأول.",
                        MessageSeverity.Warning);
                }
                else
                {
                    _prompts.Toast(
                        "تنبيه: لم يتم تحديث كلمة فك تشفير قاعدة البيانات لأنها تخص حساب مدير الإعداد الأول.",
                        isError: true);
                }
            }

            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }
}
