// Login dialog view-model: thin orchestration over LoginService (all
// verification/lockout logic stays in the service). The password travels as a
// command parameter because PasswordBox cannot bind. Unexpected failures show
// the generic error text (the pre-shell window has no toast surface).

using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;
using Serilog;

namespace Pencil2.App.Startup;

/// <summary>Login attempt input: password from the PasswordBox plus the remember flag.</summary>
public sealed record LoginRequest(string Password, bool RememberMe);

public sealed class LoginViewModel : PageViewModel
{
    private readonly LoginService _login;
    private readonly RememberedLogin? _remembered;
    private string _username = string.Empty;
    private bool _rememberMe = true;
    private string? _errorMessage;

    public LoginViewModel(LoginService login, RememberedLogin? remembered, ICommandErrorSink errors)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(login);
        _login = login;
        _remembered = remembered;
        LoginCommand = GuardedCommand<object?>((parameter, ct) =>
            LoginAsync(parameter as LoginRequest ?? new LoginRequest(string.Empty, false), ct));
        string? saved = _remembered?.Load();
        if (saved is not null)
        {
            Username = saved;
            RememberMe = true;
        }
    }

    public IAsyncRelayCommand<object?> LoginCommand { get; }

    /// <summary>Raised after a successful login so the window can close.</summary>
    public event Action? LoginSucceeded;

    /// <summary>Raised after a failed login so the window can show ErrorMessage.</summary>
    public event Action? LoginFailed;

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
            Log.Error(ex, "Login failed unexpectedly");
            ErrorMessage = "حدث خطأ غير متوقع";
            LoginFailed?.Invoke();
            return false;
        }
    }
}
