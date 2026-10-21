namespace Pencil2.Application.Auth;

/// <summary>Authenticated user snapshot held in the in-memory session.</summary>
public sealed record SessionUser(long Id, string Name, string? Email, string Role);

/// <summary>In-memory session for the current desktop user (F9).</summary>
public sealed class SessionContext
{
    private readonly object _gate = new();
    private SessionUser? _current;

    public SessionUser? Current
    {
        get { lock (_gate)
            {
                return _current;
            }
        }
    }

    public void SignIn(SessionUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_gate)
        {
            _current = user;
        }
    }

    public void SignOut()
    {
        lock (_gate)
        {
            _current = null;
        }
    }
}

/// <summary>Credential row needed by <see cref="LoginService"/>.</summary>
public sealed record UserCredential(long Id, string Name, string? Email, string Role, string? PasswordHash);

/// <summary>Persistence port for login (implemented by Infrastructure).</summary>
public interface IUserCredentialStore
{
    Task<UserCredential?> FindByNameAsync(string userName, CancellationToken ct = default);
    Task<LockoutPolicy.AttemptRecord?> GetAttemptsAsync(long userId, CancellationToken ct = default);
    Task SaveAttemptsAsync(long userId, LockoutPolicy.AttemptRecord? record, CancellationToken ct = default);
    Task UpdatePasswordHashAsync(long userId, string newHash, CancellationToken ct = default);
    Task TouchLastLoginAsync(long userId, CancellationToken ct = default);
}

public sealed record LoginResult(
    bool Succeeded, SessionUser? User, string? ErrorCode, string? Message, long RetryAfterMs = 0);

/// <summary>
/// Login orchestration: lockout check → scrypt/PBKDF2 verify → rehash-on-login.
/// Time comes from <see cref="TimeProvider"/> for testability.
/// </summary>
public sealed class LoginService
{
    private readonly IPasswordHasher _hasher;
    private readonly IUserCredentialStore _store;
    private readonly SessionContext _session;
    private readonly TimeProvider _clock;

    public LoginService(
        IPasswordHasher hasher, IUserCredentialStore store, SessionContext session, TimeProvider clock)
    {
        _hasher = hasher;
        _store = store;
        _session = session;
        _clock = clock;
    }

    public async Task<LoginResult> LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        string name = (userName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return Fail("INVALID_CREDENTIALS", "اسم المستخدم أو كلمة المرور غير صحيحة");
        }

        var user = await _store.FindByNameAsync(name, ct).ConfigureAwait(false);
        if (user is null)
        {
            // Same message as a wrong password: do not reveal which users exist.
            return Fail("INVALID_CREDENTIALS", "اسم المستخدم أو كلمة المرور غير صحيحة");
        }

        long nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        var attempts = await _store.GetAttemptsAsync(user.Id, ct).ConfigureAwait(false);
        var evaluation = LockoutPolicy.EvaluateLoginAttempt(attempts, nowMs);
        if (!evaluation.Allowed)
        {
            return new LoginResult(false, null, "LOCKED_OUT", "الحساب مقفل مؤقتا بسبب محاولات فاشلة", evaluation.RetryAfterMs);
        }

        if (evaluation.Expired)
        {
            attempts = null;
            await _store.SaveAttemptsAsync(user.Id, null, ct).ConfigureAwait(false);
        }

        if (!_hasher.Verify(password ?? string.Empty, user.PasswordHash))
        {
            var next = LockoutPolicy.BuildFailedAttemptUpdate(attempts, nowMs);
            await _store.SaveAttemptsAsync(user.Id, next, ct).ConfigureAwait(false);
            return Fail("INVALID_CREDENTIALS", "اسم المستخدم أو كلمة المرور غير صحيحة");
        }

        await _store.SaveAttemptsAsync(user.Id, null, ct).ConfigureAwait(false);

        if (_hasher.NeedsRehash(user.PasswordHash))
        {
            await _store.UpdatePasswordHashAsync(user.Id, _hasher.Hash(password ?? string.Empty), ct).ConfigureAwait(false);
        }

        await _store.TouchLastLoginAsync(user.Id, ct).ConfigureAwait(false);

        var sessionUser = new SessionUser(user.Id, user.Name, user.Email, Roles.ResolveRole(user.Role));
        _session.SignIn(sessionUser);
        return new LoginResult(true, sessionUser, null, null);
    }

    private static LoginResult Fail(string code, string message) =>
        new(false, null, code, message);
}
