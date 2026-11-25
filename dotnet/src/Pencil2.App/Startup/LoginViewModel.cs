// Login dialog view-model: thin orchestration over LoginService (all
// verification/lockout logic stays in the service). The password travels as a
// command parameter because PasswordBox cannot bind. Unexpected failures show
// the generic error text (the pre-shell window has no toast surface).

using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;
using Serilog;

namespace Pencil2.App.Startup;

/// <summary>Login attempt input: password from the PasswordBox plus the remember flag.</summary>
public sealed record LoginRequest(string Password, bool RememberMe);

/// <summary>D-RF7 change-password step input (all three PasswordBoxes).</summary>
public sealed record PasswordChangeRequest(
    string CurrentPassword, string NewPassword, string ConfirmPassword);

public sealed class LoginViewModel : PageViewModel
{
    private readonly LoginService _login;
    private readonly RememberedLogin? _remembered;
    private string _username = string.Empty;
    private bool _rememberMe = true;
    private string? _errorMessage;
    private long _pendingUserId;

    public LoginViewModel(LoginService login, RememberedLogin? remembered, ICommandErrorSink errors)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(login);
        _login = login;
        _remembered = remembered;
        LoginCommand = GuardedCommand<object?>((parameter, ct) =>
            LoginAsync(parameter as LoginRequest ?? new LoginRequest(string.Empty, false), ct));
        ChangePasswordCommand = GuardedCommand<object?>((parameter, ct) =>
            ChangePasswordAsync(
                parameter as PasswordChangeRequest
                    ?? new PasswordChangeRequest(string.Empty, string.Empty, string.Empty),
                ct));
        string? saved = _remembered?.Load();
        if (saved is not null)
        {
            Username = saved;
            RememberMe = true;
        }
    }

    public IAsyncRelayCommand<object?> LoginCommand { get; }

    public IAsyncRelayCommand<object?> ChangePasswordCommand { get; }

    /// <summary>Raised after a successful login so the window can close.</summary>
    public event Action? LoginSucceeded;

    /// <summary>Raised after a failed login so the window can show ErrorMessage.</summary>
    public event Action? LoginFailed;

    /// <summary>D-RF7: the password is temporary; show the change step.</summary>
    public event Action? PasswordChangeRequired;

    /// <summary>Raised when the change step fails so the window can show ErrorMessage.</summary>
    public event Action? PasswordChangeFailed;

    public string Username
    {
        get => _username;
        set => SetProperty(ref _username, value);
    }

    public bool RememberMe
    {
        get => _rememberMe;
        set => SetProperty(ref _rememberMe, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public async Task<bool> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using IDisposable busy = BeginBusy();
        try
        {
            var result = await _login.LoginAsync(Username.Trim(), request.Password, ct).ConfigureAwait(true);
            if (result.PasswordChangeRequired)
            {
                _pendingUserId = result.UserId;
                ErrorMessage = null;
                PasswordChangeRequired?.Invoke();
                return false;
            }

            if (!result.Succeeded)
            {
                ErrorMessage = result.Message;
                LoginFailed?.Invoke();
                return false;
            }

            _remembered?.Save(request.RememberMe ? Username : null);
            ErrorMessage = null;
            LoginSucceeded?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return false;
            }

            ErrorMessage = error.Message;
            LoginFailed?.Invoke();
            return false;
        }
    }

    /// <summary>
    /// D-RF7: completes the temporary-password handoff. Only a successful change
    /// signs the user in and lets the window open the shell.
    /// </summary>
    public async Task<bool> ChangePasswordAsync(
        PasswordChangeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using IDisposable busy = BeginBusy();
        try
        {
            if (_pendingUserId <= 0)
            {
                ErrorMessage = "ابدأ بتسجيل الدخول من جديد";
                PasswordChangeFailed?.Invoke();
                return false;
            }

            if (!string.Equals(request.NewPassword, request.ConfirmPassword, StringComparison.Ordinal))
            {
                ErrorMessage = "كلمتا المرور الجديدتان غير متطابقتين";
                PasswordChangeFailed?.Invoke();
                return false;
            }

            LoginResult result = await _login.CompletePasswordChangeAsync(
                _pendingUserId, request.CurrentPassword, request.NewPassword, ct).ConfigureAwait(true);
            if (!result.Succeeded)
            {
                ErrorMessage = result.Message;
                PasswordChangeFailed?.Invoke();
                return false;
            }

            _remembered?.Save(RememberMe ? Username : null);
            _pendingUserId = 0;
            ErrorMessage = null;
            LoginSucceeded?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return false;
            }

            ErrorMessage = error.Message;
            PasswordChangeFailed?.Invoke();
            return false;
        }
    }
}
