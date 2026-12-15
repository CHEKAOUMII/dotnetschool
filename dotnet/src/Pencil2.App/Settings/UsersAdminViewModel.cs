using System.ComponentModel;
using System.Globalization;
// Users administration (settings-users page, ADR 0004). Only a Directeur reaches
// this page. The directory is searchable by full name, username or email and
// shows the Arabic role label, status, password-change requirement and last
// login. Every write carries the revision the account was loaded with; a stale
// save is refused by the server and answered here with a reload prompt instead
// of overwriting newer data. Password fields are cleared after every attempt.

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;

namespace Pencil2.App.Settings;

/// <summary>One selectable role: canonical slug plus its Arabic display label.</summary>
public sealed record RoleOption(string Slug, string Label);

/// <summary>One directory row, already carrying its Arabic role and status labels.</summary>
public sealed record UserAccountRow(UserAdminDto Account, string RoleLabel)
{
    public long Id => Account.Id;
    public string FullName => Account.FullName;
    public string Name => Account.Name;
    public string? Email => Account.Email;
    public string Role => Account.Role;
    public string StatusLabel => Account.Disabled ? "معطل" : "نشط";
    public bool Disabled => Account.Disabled;
    public bool MustChangePassword => Account.MustChangePassword;
    public string LastLoginAt => DateTimeOffset.TryParse(
        Account.LastLoginAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp)
        ? timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : "—";
    public long Revision => Account.Revision;
}

/// <summary>One formatted account-history line. Secret fields never carry values.</summary>
public sealed record UserAccountHistoryRow(string At, string Action, string Actor, string? Reason, string Changes);

public sealed class UsersAdminViewModel : PageViewModel, IPageActivation
{
    private readonly IUserAdminOperations? _service;
    private readonly IUserAdminDirectory _directory;
    private readonly IUserPrompts? _prompts;
    private readonly IMessageService? _messages;
    private readonly IActorProvider? _actor;
    private readonly PilotSessionState? _pilotSession;
    private readonly SessionContext? _sessionContext;
    private readonly Func<IReadOnlyDictionary<string, string>?>? _roleLabelsProvider;

    private readonly List<IAsyncRelayCommand> _commands = [];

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
        IMessageService? messages = null,
        IActorProvider? actor = null,
        PilotSessionState? pilotSession = null,
        SessionContext? sessionContext = null,
        Func<IReadOnlyDictionary<string, string>?>? roleLabelsProvider = null)
        : this(operations, operations, prompts, errors, messages, actor, pilotSession, sessionContext, roleLabelsProvider)
    {
    }

    internal UsersAdminViewModel(IUserAdminDirectory directory, ICommandErrorSink errors)
        : this(directory, null, null, errors, null)
    {
    }

    private UsersAdminViewModel(
        IUserAdminDirectory directory,
        IUserAdminOperations? service,
        IUserPrompts? prompts,
        ICommandErrorSink errors,
        IMessageService? messages,
        IActorProvider? actor = null,
        PilotSessionState? pilotSession = null,
        SessionContext? sessionContext = null,
        Func<IReadOnlyDictionary<string, string>?>? roleLabelsProvider = null)
        : base(errors)
    {
        _service = service;
        _directory = directory;
        _prompts = prompts;
        _messages = messages;
        _actor = actor;
        _pilotSession = pilotSession;
        _sessionContext = sessionContext;
        _roleLabelsProvider = roleLabelsProvider;

        RoleOptions = BuildRoleOptions();
        IAsyncRelayCommand Command(Func<CancellationToken, Task> run, Func<bool> enabled,
            Func<bool>? discardsEdits = null)
        {
            bool Available() => !IsBusy && enabled();
            var command = CreateGuardedAsyncCommand(errors, async ct =>
            {
                if (!Available())
                {
                    return;
                }

                using IDisposable busy = BeginBusy();
                if (discardsEdits?.Invoke() == true && !await ConfirmSensitiveAsync(
                    "تعديلات غير محفوظة", $"ستُلغى التعديلات الأخرى على حساب {SelectedAccountLabel} عند نجاح العملية. هل تريد المتابعة؟",
                    "متابعة", ct).ConfigureAwait(true))
                {
                    return;
                }

                await run(ct).ConfigureAwait(true);
            }, Available);
            _commands.Add(command);
            return command;
        }

        bool CanAct() => CanEdit && HasSelection;
        LoadCommand = Command(LoadAsync, () => true, () => HasAccountEdits);
        CreateCommand = Command(CreateAsync, () => CanEdit, () => HasAccountEdits);
        SaveProfileCommand = Command(SaveProfileAsync, CanAct, () => RoleEdited || PasswordEdited);
        ChangeRoleCommand = Command(ChangeRoleAsync, () => CanEdit && SelectedIsEnabled,
            () => ProfileEdited || PasswordEdited);
        ResetPasswordCommand = Command(ResetPasswordAsync, CanAct, () => ProfileEdited || RoleEdited);
        DisableCommand = Command(DisableAsync, () => CanDisable, () => HasAccountEdits);
        ReactivateCommand = Command(ReactivateAsync, () => CanEdit && SelectedIsDisabled,
            () => ProfileEdited || PasswordEdited);
        RevokeSessionsCommand = Command(RevokeSessionsAsync, CanAct, () => HasAccountEdits);
        LoadHistoryCommand = Command(ct => LoadHistoryAsync(false, ct), CanAct);
        LoadMoreHistoryCommand = Command(ct => LoadHistoryAsync(true, ct), () => CanAct() && HistoryHasMore);
        CancelActionsCommand = Command(_ =>
        {
            CancelActions();
            return Task.CompletedTask;
        }, CanAct);
    }

    public ICommand LoadCommand { get; }
    public ICommand CreateCommand { get; }
    public ICommand SaveProfileCommand { get; }
    public ICommand ChangeRoleCommand { get; }
    public ICommand ResetPasswordCommand { get; }
    public ICommand DisableCommand { get; }
    public ICommand ReactivateCommand { get; }
    public ICommand RevokeSessionsCommand { get; }
    public ICommand LoadHistoryCommand { get; }
    public ICommand LoadMoreHistoryCommand { get; }
    public ICommand CancelActionsCommand { get; }

    public bool CanEdit => _service is not null;

    /// <summary>Every role an account may hold (canonical slugs, ADR 0004).</summary>
    public static IReadOnlyList<string> AvailableRoles => WellKnownRoles.Allowed;

    /// <summary>Raised when revoking the signed-in account ends the local session.</summary>
    public event Action? SessionInvalidated;

    private IReadOnlyList<RoleOption> _roleOptions = [];
    public IReadOnlyList<RoleOption> RoleOptions
    {
        get => _roleOptions;
        private set => SetProperty(ref _roleOptions, value);
    }

    private IReadOnlyList<UserAccountRow> _allRows = [];
    private IReadOnlyList<UserAccountRow> _users = [];
    public IReadOnlyList<UserAccountRow> Users
    {
        get => _users;
        private set => SetProperty(ref _users, value);
    }

    private UserAccountRow? _selected;
    public UserAccountRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectedAccountLabel));
            OnPropertyChanged(nameof(SelectedIsDisabled));
            OnPropertyChanged(nameof(SelectedIsEnabled));
            OnPropertyChanged(nameof(CanDisable));
            if (value is not null)
            {
                EditFullName = value.FullName;
                EditUserName = value.Name;
                EditEmail = value.Email ?? string.Empty;
                // Reactivation needs a freshly chosen role: a disabled account
                // starts with nothing selected, never with its stored role.
                SelectedRole = value.Disabled ? null : value.Role;
            }

            ResetPassword = string.Empty;
            HistoryEntries = [];
            HistoryHasMore = false;
            _historyPage = 0;
            RefreshCommands();
        }
    }

    public bool HasSelection => Selected is not null;
    public bool SelectedIsDisabled => Selected is { Disabled: true };
    public bool SelectedIsEnabled => Selected is { Disabled: false };

    public bool CanDisable => CanEdit && SelectedIsEnabled && Selected!.Id != CurrentUserId();
    public bool IsIdle => !IsBusy;
    private bool ProfileEdited => Selected is { } row && (EditFullName != row.FullName
        || EditUserName != row.Name || EditEmail != (row.Email ?? string.Empty));
    private bool RoleEdited => Selected is { } row && SelectedRole != (row.Disabled ? null : row.Role);
    private bool PasswordEdited => ResetPassword.Length > 0;
    public bool HasAccountEdits => ProfileEdited || RoleEdited || PasswordEdited;
    public bool CanBrowse => !HasAccountEdits;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case nameof(IsBusy):
                OnPropertyChanged(nameof(IsIdle));
                RefreshCommands();
                break;
            case nameof(Selected) or nameof(EditFullName) or nameof(EditUserName) or nameof(EditEmail)
                or nameof(SelectedRole) or nameof(ResetPassword):
                OnPropertyChanged(nameof(HasAccountEdits));
                OnPropertyChanged(nameof(CanBrowse));
                UpdateDirtyState();
                break;
            case nameof(NewFullName) or nameof(NewUserName) or nameof(NewEmail)
                or nameof(NewRole) or nameof(NewPassword):
                UpdateDirtyState();
                break;
        }
    }

    private void UpdateDirtyState() => IsDirty = HasAccountEdits || NewFullName.Length > 0
        || NewUserName.Length > 0 || NewEmail.Length > 0 || NewRole is not null || NewPassword.Length > 0;

    /// <summary>The selected account named the way confirmations address it.</summary>
    public string SelectedAccountLabel => Selected is null
        ? string.Empty
        : $"«{Selected.FullName}» ({Selected.Name})";

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplyFilter();
            }
        }
    }

    // Creation form. NewRole starts unselected: a role is always chosen explicitly.
    private string _newFullName = string.Empty;
    public string NewFullName { get => _newFullName; set => SetProperty(ref _newFullName, value); }

    private string _newUserName = string.Empty;
    public string NewUserName { get => _newUserName; set => SetProperty(ref _newUserName, value); }

    private string _newEmail = string.Empty;
    public string NewEmail { get => _newEmail; set => SetProperty(ref _newEmail, value); }

    private string? _newRole;
    public string? NewRole { get => _newRole; set => SetProperty(ref _newRole, value); }

    private string _newPassword = string.Empty;
    public string NewPassword { get => _newPassword; set => SetProperty(ref _newPassword, value); }

    // Selected-account forms.
    private string _editFullName = string.Empty;
    public string EditFullName { get => _editFullName; set => SetProperty(ref _editFullName, value); }

    private string _editUserName = string.Empty;
    public string EditUserName { get => _editUserName; set => SetProperty(ref _editUserName, value); }

    private string _editEmail = string.Empty;
    public string EditEmail { get => _editEmail; set => SetProperty(ref _editEmail, value); }

    private string? _selectedRole;
    public string? SelectedRole { get => _selectedRole; set => SetProperty(ref _selectedRole, value); }

    private string _resetPassword = string.Empty;
    public string ResetPassword { get => _resetPassword; set => SetProperty(ref _resetPassword, value); }

    private IReadOnlyList<UserAccountHistoryRow> _historyEntries = [];
    public IReadOnlyList<UserAccountHistoryRow> HistoryEntries
    {
        get => _historyEntries;
        private set => SetProperty(ref _historyEntries, value);
    }

    private bool _historyHasMore;
    public bool HistoryHasMore
    {
        get => _historyHasMore;
        private set
        {
            if (SetProperty(ref _historyHasMore, value))
            {
                RefreshCommands();
            }
        }
    }

    private int _historyPage;

    public Task ActivateAsync(CancellationToken ct = default) =>
        IsBusy || IsDirty ? Task.CompletedTask : LoadAsync(ct);

    public Task LoadAsync(CancellationToken ct = default) => ReloadAsync(ct);

    private async Task<bool> ReloadAsync(CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            long? selectedId = Selected?.Id;
            IReadOnlyList<UserAdminDto> accounts = await _directory.ListAsync(ct).ConfigureAwait(true);
            RefreshRoleLabels();
            _allRows = accounts.Select(ToRow).ToArray();
            ApplyFilter();
            if (selectedId is { } id)
            {
                Selected = Users.FirstOrDefault(row => row.Id == id);
                CancelActions();
            }
            return true;
        }
        catch (Exception ex)
        {
            ReportError(ex);
            return false;
        }
    }

    public async Task CreateAsync(CancellationToken ct = default)
    {
        if (_service is null || _prompts is null)
        {
            NewPassword = string.Empty;
            return;
        }

        try
        {
            if (!ValidateCreateForm())
            {
                return;
            }

            using IDisposable busy = BeginBusy();
            await _service.CreateAsync(new CreateUserRequest(
                NewFullName.Trim(),
                NewUserName.Trim(),
                NewRole!,
                NewPassword,
                NormalizeOptional(NewEmail)), ct).ConfigureAwait(true);
            _prompts.Toast("تم إنشاء المستخدم");
            ClearCreateForm();
            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
        finally
        {
            // Never keep the plaintext password after an attempt, even a failed one.
            NewPassword = string.Empty;
        }
    }

    public async Task SaveProfileAsync(CancellationToken ct = default)
    {
        if (_service is null || _prompts is null || Selected is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(EditFullName) || string.IsNullOrWhiteSpace(EditUserName))
        {
            FailValidation("الاسم الكامل واسم المستخدم مطلوبان");
            return;
        }

        UserAccountRow target = Selected;
        using IDisposable busy = BeginBusy();
        try
        {
            await _service.UpdateProfileAsync(target.Id, new UpdateUserProfileRequest(
                EditFullName.Trim(),
                EditUserName.Trim(),
                NormalizeOptional(EditEmail),
                target.Revision), ct).ConfigureAwait(true);
            _prompts.Toast("تم حفظ معلومات الحساب");
            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsRevisionConflict(ex))
        {
            await OnRevisionConflictAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    public async Task ChangeRoleAsync(CancellationToken ct = default)
    {
        if (_service is null || _prompts is null || Selected is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SelectedRole))
        {
            FailValidation("اختر دوراً للحساب");
            return;
        }

        if (string.Equals(SelectedRole, Selected.Role, StringComparison.Ordinal))
        {
            FailValidation("اختر دوراً مختلفاً عن الدور الحالي");
            return;
        }

        UserAccountRow target = Selected;
        string role = SelectedRole;
        string label = RoleLabelFor(role);
        bool ok = await ConfirmSensitiveAsync(
            "تأكيد تغيير الدور",
            $"سيتم تغيير دور حساب {SelectedAccountLabel} إلى «{label}» وسينتهي كل جلساته.",
            "تغيير الدور",
            ct).ConfigureAwait(true);
        if (!ok)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await _service.SetRoleAsync(target.Id,
                new ChangeUserRoleRequest(role, target.Revision), ct).ConfigureAwait(true);
            _prompts.Toast("تم تحديث الدور");
            if (CurrentUserId() == target.Id)
            {
                EndOwnSession();
                return;
            }

            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsRevisionConflict(ex))
        {
            await OnRevisionConflictAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    public async Task ResetPasswordAsync(CancellationToken ct = default)
    {
        if (_service is null || _prompts is null || Selected is null)
        {
            ResetPassword = string.Empty;
            return;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(ResetPassword) || ResetPassword.Length < UserAdminService.MinPasswordLength)
            {
                FailValidation($"كلمة المرور مطلوبة ({UserAdminService.MinPasswordLength} أحرف على الأقل)");
                return;
            }

            UserAccountRow target = Selected;
            string password = ResetPassword;
            bool ok = await ConfirmSensitiveAsync(
                "تأكيد إعادة تعيين كلمة المرور",
                $"سيتم إعادة تعيين كلمة مرور حساب {SelectedAccountLabel} وسيُطلب منه تغييرها عند الدخول التالي، وتنتهي كل جلساته.",
                "إعادة تعيين كلمة المرور",
                ct).ConfigureAwait(true);
            if (!ok)
            {
                return;
            }

            using IDisposable busy = BeginBusy();
            PasswordResetResult result = await _service.ResetPasswordAsync(target.Id,
                new ResetUserPasswordRequest(password, target.Revision), ct).ConfigureAwait(true);
            _prompts.Toast("تمت إعادة تعيين كلمة المرور");
            if (CurrentUserId() == target.Id)
            {
                EndOwnSession();
                return;
            }

            if (result.KeySlotOwnerMismatch)
            {
                // Only the first-run admin's password unwraps the database key.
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

            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsRevisionConflict(ex))
        {
            await OnRevisionConflictAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
        finally
        {
            ResetPassword = string.Empty;
        }
    }

    public async Task DisableAsync(CancellationToken ct = default)
    {
        if (_service is null || _prompts is null || Selected is null || !CanDisable)
        {
            return;
        }

        UserAccountRow target = Selected;
        bool ok = await ConfirmSensitiveAsync(
            "تأكيد تعطيل الحساب",
            $"سيتم تعطيل حساب {SelectedAccountLabel} ومنعه من تسجيل الدخول، وتنتهي كل جلساته.",
            "تعطيل الحساب",
            ct).ConfigureAwait(true);
        if (!ok)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await _service.SetDisabledAsync(target.Id,
                new SetUserDisabledRequest(Disabled: true, target.Revision), ct).ConfigureAwait(true);
            _prompts.Toast("تم تعطيل الحساب");
            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsRevisionConflict(ex))
        {
            await OnRevisionConflictAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    public async Task ReactivateAsync(CancellationToken ct = default)
    {
        if (_service is null || _prompts is null || Selected is null)
        {
            return;
        }

        // A stored placeholder can never authorize an account on its own: the
        // Directeur must choose a role explicitly, in the same request.
        if (string.IsNullOrWhiteSpace(SelectedRole))
        {
            FailValidation("اختر دور الحساب عند تفعيله");
            return;
        }

        UserAccountRow target = Selected;
        string role = SelectedRole;
        string label = RoleLabelFor(role);
        bool ok = await ConfirmSensitiveAsync(
            "تأكيد تفعيل الحساب",
            $"سيتم تفعيل حساب {SelectedAccountLabel} بدور «{label}».",
            "تفعيل الحساب",
            ct).ConfigureAwait(true);
        if (!ok)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await _service.SetDisabledAsync(target.Id,
                new SetUserDisabledRequest(Disabled: false, target.Revision, Role: role), ct)
                .ConfigureAwait(true);
            _prompts.Toast("تم تفعيل الحساب");
            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsRevisionConflict(ex))
        {
            await OnRevisionConflictAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    public async Task RevokeSessionsAsync(CancellationToken ct = default)
    {
        if (_service is null || _prompts is null || Selected is null)
        {
            return;
        }

        UserAccountRow target = Selected;
        bool isSelf = CurrentUserId() == target.Id;
        bool ok = await ConfirmSensitiveAsync(
            "تأكيد إنهاء الجلسات",
            isSelf
                ? $"سيتم إنهاء جميع جلسات حسابك الحالي {SelectedAccountLabel} وستعود إلى شاشة الدخول."
                : $"سيتم إنهاء جميع جلسات حساب {SelectedAccountLabel}.",
            "إنهاء جميع الجلسات",
            ct).ConfigureAwait(true);
        if (!ok)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await _service.RevokeSessionsAsync(target.Id, ct).ConfigureAwait(true);
            _prompts.Toast("تم إنهاء جميع الجلسات");
            if (isSelf)
            {
                EndOwnSession();
                return;
            }

            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsRevisionConflict(ex))
        {
            await OnRevisionConflictAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    public async Task LoadHistoryAsync(bool append = false, CancellationToken ct = default)
    {
        if (_service is null || Selected is null)
        {
            return;
        }

        int page = append ? _historyPage + 1 : 1;
        long targetId = Selected.Id;
        using IDisposable busy = BeginBusy();
        try
        {
            UserAccountHistoryPage history = await _service
                .GetHistoryAsync(targetId, page, UserAdminService.DefaultHistoryPageSize, ct)
                .ConfigureAwait(true);
            if (Selected?.Id != targetId)
            {
                return;
            }

            IReadOnlyList<UserAccountHistoryRow> rows = history.Entries.Select(ToHistoryRow).ToArray();
            HistoryEntries = append ? [.. HistoryEntries, .. rows] : rows;
            _historyPage = history.Page;
            HistoryHasMore = history.HasMore;
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    /// <summary>Restores the edit fields from the selected account and clears passwords.</summary>
    public void CancelActions()
    {
        if (Selected is { } selected)
        {
            EditFullName = selected.FullName;
            EditUserName = selected.Name;
            EditEmail = selected.Email ?? string.Empty;
            SelectedRole = selected.Disabled ? null : selected.Role;
        }

        ResetPassword = string.Empty;
    }

    /// <summary>Arabic label of a role slug, from the server catalog when present.</summary>
    public string RoleLabelFor(string? slug)
    {
        string? canonical = Roles.Normalize(slug);
        if (canonical is null)
        {
            return slug ?? string.Empty;
        }

        IReadOnlyDictionary<string, string>? labels = _roleLabelsProvider?.Invoke();
        if (labels is not null && labels.TryGetValue(canonical, out string? label)
            && !string.IsNullOrWhiteSpace(label))
        {
            return label;
        }

        return Roles.Labels.TryGetValue(canonical, out string? fallback) ? fallback : canonical;
    }

    private RoleOption[] BuildRoleOptions()
    {
        IReadOnlyDictionary<string, string>? labels = _roleLabelsProvider?.Invoke();
        return Roles.All.Select(slug => new RoleOption(slug, ResolveLabel(labels, slug))).ToArray();
    }

    private static string ResolveLabel(IReadOnlyDictionary<string, string>? labels, string slug) =>
        labels is not null && labels.TryGetValue(slug, out string? label) && !string.IsNullOrWhiteSpace(label)
            ? label
            : Roles.Labels.TryGetValue(slug, out string? fallback) ? fallback : slug;

    private void RefreshRoleLabels()
    {
        var options = BuildRoleOptions();
        if (!RoleOptions.SequenceEqual(options))
        {
            string? draftRole = NewRole;
            RoleOptions = options;
            NewRole = draftRole;
        }
    }

    private UserAccountRow ToRow(UserAdminDto dto) => new(dto, RoleLabelFor(dto.Role));

    private UserAccountHistoryRow ToHistoryRow(UserAccountHistoryEntry entry) => new(
        entry.UtcAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        entry.Action switch
        {
            AuditAction.Created => "إنشاء",
            AuditAction.Updated => "تعديل",
            AuditAction.SessionsRevoked => "إنهاء الجلسات",
            _ => "تغيير الحساب",
        },
        entry.ActorUserId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "النظام",
        entry.Reason switch
        {
            "account-created" => "إنشاء الحساب",
            "account-disabled" => "تعطيل الحساب",
            "account-enabled" => "تفعيل الحساب",
            "role-changed" => "تغيير الدور",
            "profile-updated" => "تعديل المعلومات",
            "password-reset" => "إعادة تعيين كلمة المرور",
            "sessions-revoked" => "إنهاء جميع الجلسات",
            _ => entry.Reason,
        },
        string.Join("، ", entry.Changes.Select(DescribeChange)));

    private string DescribeChange(UserAccountChange change)
    {
        if (change.Field == "password")
        {
            return "تغيير كلمة المرور";
        }

        if (change.Field == "sessions")
        {
            return "إنهاء الجلسات";
        }

        string label = change.Field switch
        {
            "fullName" => "الاسم الكامل",
            "userName" => "اسم المستخدم",
            "email" => "البريد الإلكتروني",
            "role" => "الدور",
            "disabled" => "تعطيل الحساب",
            "mustChangePassword" => "طلب تغيير كلمة المرور",
            _ => change.Field,
        };
        string Display(string? value) => change.Field switch
        {
            _ when value is null => "—",
            "role" => RoleLabelFor(value),
            "disabled" or "mustChangePassword" when bool.TryParse(value, out bool flag) => flag ? "نعم" : "لا",
            _ => value,
        };
        return $"{label} من {Display(change.OldValue)} إلى {Display(change.NewValue)}";
    }

    private void ApplyFilter()
    {
        string query = SearchText.Trim();
        Users = query.Length == 0
            ? _allRows
            : _allRows.Where(row => Matches(row, query)).ToArray();
        if (Selected is not null && !Users.Any(row => row.Id == Selected.Id))
        {
            Selected = null;
        }
    }

    private static bool Matches(UserAccountRow row, string query) =>
        row.FullName.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || (row.Email?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);

    private bool ValidateCreateForm()
    {
        if (string.IsNullOrWhiteSpace(NewFullName))
        {
            FailValidation("الاسم الكامل مطلوب");
            return false;
        }

        if (string.IsNullOrWhiteSpace(NewUserName))
        {
            FailValidation("اسم المستخدم مطلوب");
            return false;
        }

        if (string.IsNullOrWhiteSpace(NewRole))
        {
            FailValidation("اختر دور المستخدم");
            return false;
        }

        if (string.IsNullOrWhiteSpace(NewPassword) || NewPassword.Length < UserAdminService.MinPasswordLength)
        {
            FailValidation($"كلمة المرور مطلوبة ({UserAdminService.MinPasswordLength} أحرف على الأقل)");
            return false;
        }

        return true;
    }

    private void ClearCreateForm()
    {
        NewFullName = string.Empty;
        NewUserName = string.Empty;
        NewEmail = string.Empty;
        NewRole = null;
    }

    private void FailValidation(string message)
    {
        if (_messages is not null)
        {
            _messages.Toast(message, MessageSeverity.Error);
        }
        else
        {
            _prompts?.Toast(message, isError: true);
        }
    }

    private async Task<bool> ConfirmSensitiveAsync(string title, string message, string confirmText, CancellationToken ct)
    {
        if (_messages is not null)
        {
            return (await _messages.ConfirmAsync(new ConfirmRequest(
                title, message, ConfirmType.Danger, ConfirmText: confirmText), ct).ConfigureAwait(true)).Confirmed;
        }

        return _prompts is not null
            && await _prompts.ConfirmAsync(title, message, ct).ConfigureAwait(true);
    }

    private async Task OnRevisionConflictAsync(CancellationToken ct)
    {
        if (!await ConfirmSensitiveAsync("تغيّرت بيانات الحساب",
            "عدّل مستخدم آخر هذا الحساب. هل تريد إلغاء تعديلاتك وتحميل أحدث البيانات؟",
            "إعادة التحميل", ct).ConfigureAwait(true) || !await ReloadAsync(ct).ConfigureAwait(true))
        {
            return;
        }

        const string message = "أُعيد تحميل القائمة بأحدث البيانات. راجعها ثم حاول مجدداً.";
        if (_messages is not null)
        {
            _messages.Toast(message, MessageSeverity.Warning);
        }
        else
        {
            _prompts?.Toast(message);
        }
    }

    private static bool IsRevisionConflict(Exception ex) =>
        ex is UserAdminException { Code: UserAdminException.RevisionConflictCode }
        || ex is Pencil2ApiException apiEx
            && string.Equals(apiEx.ErrorCode, UserAdminException.RevisionConflictCode, StringComparison.OrdinalIgnoreCase);

    private long? CurrentUserId()
    {
        try
        {
            if (_actor is not null)
            {
                return _actor.Current.UserId;
            }
        }
        catch (AuthorizationException)
        {
            // Fall through to the ambient session snapshots below.
        }

        return _sessionContext?.Current?.Id ?? _pilotSession?.SessionInfo?.UserId;
    }

    private void EndOwnSession()
    {
        try
        {
            if (_pilotSession is not null)
            {
                _pilotSession.NotifyUnauthorized(_pilotSession.RequireClient().SessionToken);
            }
        }
        catch (Exception ex) when (ex is AuthorizationException or InvalidOperationException)
        {
            _pilotSession?.ClearLocalSession();
        }

        _sessionContext?.SignOut();
        SessionInvalidated?.Invoke();
    }

    private static string? NormalizeOptional(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private void RefreshCommands()
    {
        foreach (var command in _commands)
        {
            command.NotifyCanExecuteChanged();
        }
    }
}
