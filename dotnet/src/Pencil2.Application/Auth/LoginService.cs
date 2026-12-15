using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;

namespace Pencil2.Application.Auth;

/// <summary>Authenticated user snapshot held in the in-memory session.</summary>
public sealed record SessionUser(long Id, string Name, string? Email, string Role);

/// <summary>In-memory session for the current desktop user (F9).</summary>
public sealed class SessionContext
{
    private readonly Lock _gate = new();
    private SessionUser? _current;
    private long _generation;

    public event Action? Changed;

    public long Generation
    {
        get { lock (_gate) { return _generation; } }
    }

    public SessionUser? Current
    {
        get
        {
            lock (_gate)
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
            _generation++;
        }
        Changed?.Invoke();
    }

    public void SignOut()
    {
        lock (_gate)
        {
            _current = null;
            _generation++;
        }
        Changed?.Invoke();
    }
}

/// <summary>Credential row needed by <see cref="LoginService"/>.</summary>
public sealed record UserCredential(
    long Id,
    string Name,
    string? Email,
    string Role,
    string? PasswordHash,
    bool MustChangePassword = false,
    DateTimeOffset? TemporaryPasswordExpiresAtUtc = null);

/// <summary>Persistence port for login (implemented by Infrastructure).</summary>
public interface IUserCredentialStore
{
    /// <summary>
    /// Every enabled account whose username or email matches the identifier the way
    /// sign-in compares it. The caller acts only on exactly one match.
    /// </summary>
    Task<IReadOnlyList<UserCredential>> FindByNameAsync(string userName, CancellationToken ct = default);
    Task<UserCredential?> FindByIdAsync(long userId, CancellationToken ct = default);
    Task<LockoutPolicy.AttemptRecord?> GetAttemptsAsync(long userId, CancellationToken ct = default);
    Task SaveAttemptsAsync(long userId, LockoutPolicy.AttemptRecord? record, CancellationToken ct = default);

    /// <summary>N11: one atomic increment; returns the post-update record.</summary>
    Task<LockoutPolicy.AttemptRecord> RegisterFailedAttemptAsync(
        long userId, long nowMs, CancellationToken ct = default);

    Task UpdatePasswordHashAsync(long userId, string newHash, CancellationToken ct = default);
    Task UpdatePasswordAsync(
        long userId, string newHash, bool mustChange, CancellationToken ct = default);
    Task TouchLastLoginAsync(long userId, CancellationToken ct = default);
}

public sealed record LoginResult(
    bool Succeeded,
    SessionUser? User,
    string? ErrorCode,
    string? Message,
    long RetryAfterMs = 0,
    bool PasswordChangeRequired = false,
    long UserId = 0);

/// <summary>
/// Login orchestration: lockout check → scrypt/PBKDF2 verify → rehash-on-login.
/// Time comes from <see cref="TimeProvider"/> for testability.
/// </summary>
public sealed class LoginService
{
    public const string PasswordChangeRequiredCode = "PASSWORD_CHANGE_REQUIRED";
    public const string PasswordReusedCode = "PASSWORD_REUSED";
    public const string WeakPasswordCode = "WEAK_PASSWORD";
    public const string TemporaryPasswordExpiredCode = "TEMPORARY_PASSWORD_EXPIRED";

    /// <summary>
    /// Spec 3.2 step 6: a temporary password is issued with a 72-hour validity.
    /// Reissue (account creation or a Directeur reset) restarts the window and
    /// replaces the stored hash, which also invalidates any outstanding
    /// password-change reference bound to the previous credential.
    /// </summary>
    public static readonly TimeSpan TemporaryPasswordLifetime = TimeSpan.FromHours(72);

    /// <summary>
    /// N11: a syntactically valid PBKDF2 hash. Unknown users are verified against
    /// it so the response time does not reveal whether the account exists.
    /// </summary>
    private const string DummyPasswordHash =
        "pbkdf2$600000$000102030405060708090a0b0c0d0e0f$" +
        "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";

    private const string InvalidCredentialsMessage = "اسم المستخدم أو كلمة المرور غير صحيحة";

    private const string TemporaryPasswordExpiredMessage =
        "انتهت صلاحية كلمة المرور المؤقتة. اطلب إعادة إصدارها من مدير المؤسسة.";

    private readonly IPasswordHasher _hasher;
    private readonly IUserCredentialStore _store;
    private readonly SessionContext _session;
    private readonly TimeProvider _clock;
    private readonly IDatabaseKeyPasswordSlot? _keySlot;
    private readonly IUnitOfWork? _unit;
    private readonly Action<Exception, long>? _reportPromotionFailure;

    public LoginService(
        IPasswordHasher hasher,
        IUserCredentialStore store,
        SessionContext session,
        TimeProvider clock,
        IDatabaseKeyPasswordSlot? keySlot = null,
        IUnitOfWork? unit = null,
        Action<Exception, long>? reportPromotionFailure = null)
    {
        _hasher = hasher;
        _store = store;
        _session = session;
        _clock = clock;
        _keySlot = keySlot;
        _unit = unit;
        _reportPromotionFailure = reportPromotionFailure;
    }

    public async Task<LoginResult> LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        string name = (userName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return Fail("INVALID_CREDENTIALS", InvalidCredentialsMessage);
        }

        IReadOnlyList<UserCredential> candidates = await _store.FindByNameAsync(name, ct).ConfigureAwait(false);
        UserCredential? matched = candidates.Count == 1 ? candidates[0] : null;

        // The identifier may belong to no account, to more than one account, or to
        // an account whose role cannot sign in. All three are refused, and each
        // does the same hashing work as a wrong password (D-RF10).
        if (matched is null || Roles.Normalize(matched.Role) is null)
        {
            _ = _hasher.Verify(password ?? string.Empty, matched?.PasswordHash ?? DummyPasswordHash);
            return Fail("INVALID_CREDENTIALS", InvalidCredentialsMessage);
        }

        UserCredential user = matched;

        long nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        var attempts = await _store.GetAttemptsAsync(user.Id, ct).ConfigureAwait(false);
        var evaluation = LockoutPolicy.EvaluateLoginAttempt(attempts, nowMs);
        if (!evaluation.Allowed)
        {
            return new LoginResult(false, null, "LOCKED_OUT", "الحساب مقفل مؤقتا بسبب محاولات فاشلة", evaluation.RetryAfterMs);
        }

        if (evaluation.Expired)
        {
            await _store.SaveAttemptsAsync(user.Id, null, ct).ConfigureAwait(false);
        }

        if (!_hasher.Verify(password ?? string.Empty, user.PasswordHash))
        {
            // N11: the store increments atomically, so two concurrent failures
            // cannot overwrite each other with the same count.
            await _store.RegisterFailedAttemptAsync(user.Id, nowMs, ct).ConfigureAwait(false);
            return Fail("INVALID_CREDENTIALS", InvalidCredentialsMessage);
        }

        await _store.SaveAttemptsAsync(user.Id, null, ct).ConfigureAwait(false);

        if (_hasher.NeedsRehash(user.PasswordHash))
        {
            await _store.UpdatePasswordHashAsync(user.Id, _hasher.Hash(password ?? string.Empty), ct).ConfigureAwait(false);
        }

        if (user.MustChangePassword)
        {
            // The credential itself proved correct above, so only now may the
            // response say that the temporary password has expired. No session
            // and no password-change reference are issued for an expired secret.
            if (IsTemporaryPasswordExpired(user, _clock.GetUtcNow()))
            {
                return Fail(TemporaryPasswordExpiredCode, TemporaryPasswordExpiredMessage);
            }

            // D-RF7: do not sign in and do not stamp last_login. The caller must
            // complete CompletePasswordChangeAsync before the shell opens.
            return new LoginResult(
                false, null, PasswordChangeRequiredCode,
                "يجب تغيير كلمة المرور المؤقتة قبل الدخول",
                PasswordChangeRequired: true, UserId: user.Id);
        }

        await _store.TouchLastLoginAsync(user.Id, ct).ConfigureAwait(false);
        return SignIn(user);
    }

    /// <summary>
    /// D-RF7: verifies the temporary password, stores the new hash and clears the
    /// must-change flag. When the account owns the DB-key slot, the slot is staged
    /// inside the same unit and promoted after the commit (D-RF18).
    /// </summary>
    public async Task<LoginResult> CompletePasswordChangeAsync(
        long userId, string oldPassword, string newPassword, CancellationToken ct = default)
    {
        if (userId <= 0)
        {
            return Fail("INVALID_CREDENTIALS", InvalidCredentialsMessage);
        }

        UserCredential? user = await _store.FindByIdAsync(userId, ct).ConfigureAwait(false);

        // A role that cannot sign in cannot complete a password change either.
        if (user is null || Roles.Normalize(user.Role) is null)
        {
            return Fail("INVALID_CREDENTIALS", InvalidCredentialsMessage);
        }

        if (!user.MustChangePassword)
        {
            return Fail("INVALID_CREDENTIALS", InvalidCredentialsMessage);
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
            await _store.SaveAttemptsAsync(user.Id, null, ct).ConfigureAwait(false);
        }

        if (!_hasher.Verify(oldPassword ?? string.Empty, user.PasswordHash))
        {
            await _store.RegisterFailedAttemptAsync(userId, nowMs, ct).ConfigureAwait(false);
            return Fail("INVALID_CREDENTIALS", InvalidCredentialsMessage);
        }

        // Re-checked after verification: a temporary password that expired
        // between sign-in and this call cannot complete the change either.
        if (IsTemporaryPasswordExpired(user, _clock.GetUtcNow()))
        {
            return Fail(TemporaryPasswordExpiredCode, TemporaryPasswordExpiredMessage);
        }

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
        {
            return Fail(WeakPasswordCode, "كلمة المرور الجديدة يجب أن تكون 8 أحرف على الأقل");
        }

        if (string.Equals(newPassword, oldPassword, StringComparison.Ordinal))
        {
            return Fail(PasswordReusedCode, "لا يمكن إعادة استخدام كلمة المرور الحالية");
        }

        string newHash = _hasher.Hash(newPassword);
        long owner = _keySlot is null
            ? 0
            : await _keySlot.GetOwnerUserIdAsync(ct).ConfigureAwait(false);
        bool stageOwner = _keySlot is not null && owner == userId;
        bool staged = false;
        await ExecuteAsync(async token =>
        {
            await _store.UpdatePasswordAsync(userId, newHash, mustChange: false, token)
                .ConfigureAwait(false);
            if (stageOwner)
            {
                staged = await _keySlot!.StagePasswordAsync(userId, newPassword, token)
                    .ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);

        if (staged)
        {
            try
            {
                await _keySlot!
                    .PromoteStagedPasswordAsync(userId, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _reportPromotionFailure?.Invoke(ex, userId);
            }
        }

        await _store.SaveAttemptsAsync(userId, null, ct).ConfigureAwait(false);
        await _store.TouchLastLoginAsync(userId, ct).ConfigureAwait(false);
        return SignIn(user);
    }

    /// <summary>
    /// True when a must-change credential carries a recorded expiry that has
    /// passed. Accounts issued before expiry recording have no value and never
    /// expire here; reissue writes a fresh expiry with the new hash.
    /// </summary>
    private static bool IsTemporaryPasswordExpired(UserCredential user, DateTimeOffset nowUtc) =>
        user.MustChangePassword
        && user.TemporaryPasswordExpiresAtUtc is { } expiresAtUtc
        && expiresAtUtc <= nowUtc;

    /// <summary>Opens the session on the account's canonical role.</summary>
    private LoginResult SignIn(UserCredential user)
    {
        var sessionUser = new SessionUser(user.Id, user.Name, user.Email, Roles.Normalize(user.Role)!);
        _session.SignIn(sessionUser);
        return new LoginResult(true, sessionUser, null, null);
    }

    private async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct)
    {
        if (_unit is null)
        {
            await work(ct).ConfigureAwait(false);
            return;
        }

        await _unit.ExecuteAsync(work, ct).ConfigureAwait(false);
    }

    private static LoginResult Fail(string code, string message) =>
        new(false, null, code, message);
}
