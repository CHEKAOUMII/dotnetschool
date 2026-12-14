// Batch-15 wave-8 platform-operator MFA (feature 15): per-operator password
// + TOTP authentication for the platform panel, following the monitoring
// pattern (MonitoringCredential/MonitoringAuthState: PBKDF2 always runs for
// well-formed input, username compared after hashing, all three TOTP steps
// computed with fixed-time compares, monotonic accepted-step replay
// protection) but WITHOUT the monitoring flaws for this use: there is no
// shared session token and no global attempt queue — every operator has its
// own credential, attempt window, last accepted TOTP step and session.
// DISABLED BY DEFAULT (PlatformOperatorMfaOptions.Enabled = false): every
// authentication attempt is denied until the coordinator enables it. Not
// registered in Program.cs; coordinator integration is a separate step.
// Held sessions live in memory only and never survive a process restart;
// credential material is supplied by a coordinator-owned store (secret
// storage stays with the coordinator/operator provisioning, not here).
// Wave-10 per-operator factor binding (additive, same service): an operator
// factor may be REVOKED for one operator only (RevokeOperatorFactor kills
// that operator's session immediately and blocks further authentication
// until a synthetic/coordinator enrollment clears the revocation with a
// new factor generation), and a login-free TOTP factor verification
// (TryVerifyTotpFactor) sharing this service's monotonic accepted-step
// replay state lets the wave-10 provider assert a FRESH factor proof for
// dual-control approval without issuing a second session. The production
// provider, durable credential store and enrollment policy remain human
// (D08) decisions; nothing here registers a provider anywhere.
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Buffers.Binary;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// One platform operator's credential material as provisioned by the
/// coordinator: the monitoring password-hash format
/// (<c>&lt;base64 16-byte salt&gt;.&lt;base64 32-byte PBKDF2-SHA256 hash&gt;</c>,
/// 600k iterations) plus a 32-character uppercase Base32 TOTP secret. Malformed
/// material is treated as an unknown operator (authentication fails closed,
/// password work still runs against a dummy salt/hash).
/// </summary>
public sealed record PlatformOperatorCredentialMaterial(
    Guid OperatorId,
    string Username,
    string PasswordHash,
    string TotpSecretBase32,
    bool Enabled);

/// <summary>Coordinator-owned credential lookup for platform operators.</summary>
public interface IPlatformOperatorCredentialStore
{
    bool TryGetByUsername(string username, out PlatformOperatorCredentialMaterial? credential);

    /// <summary>
    /// Wave-10: lookup by the operator's own id (never by a supplied
    /// username) so a factor proof can be bound to exactly one operator
    /// identity. Implementations must return the material enrolled for
    /// that id alone.
    /// </summary>
    bool TryGetByOperatorId(Guid operatorId, out PlatformOperatorCredentialMaterial? credential);
}

/// <summary>
/// In-memory credential store for tests and coordinator composition. Not a
/// production secret store: provisioning and persistence stay coordinator-side.
/// </summary>
public sealed class InMemoryPlatformOperatorCredentialStore : IPlatformOperatorCredentialStore
{
    private readonly ConcurrentDictionary<string, PlatformOperatorCredentialMaterial> _byUsername = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, PlatformOperatorCredentialMaterial> _byOperatorId = new();

    public void Add(PlatformOperatorCredentialMaterial credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        // Re-enrollment of the same operator under a new username must not
        // leave the old username resolving to the new material.
        if (_byOperatorId.TryGetValue(credential.OperatorId, out PlatformOperatorCredentialMaterial? previous)
            && previous.Username != credential.Username)
        {
            _byUsername.TryRemove(previous.Username, out _);
        }

        _byUsername[credential.Username] = credential;
        _byOperatorId[credential.OperatorId] = credential;
    }

    public bool TryGetByUsername(string username, out PlatformOperatorCredentialMaterial? credential)
    {
        credential = null;
        return username is not null && _byUsername.TryGetValue(username, out credential);
    }

    public bool TryGetByOperatorId(Guid operatorId, out PlatformOperatorCredentialMaterial? credential)
    {
        credential = null;
        return operatorId != Guid.Empty && _byOperatorId.TryGetValue(operatorId, out credential);
    }
}

/// <summary>
/// Coordinator-bound MFA options. <see cref="Enabled"/> defaults to false.
/// The numerical defaults mirror the monitoring pattern (5 attempts/minute,
/// 15-minute session) and are operational parameters the coordinator may
/// override — they are not subscription contract values and approve nothing.
/// </summary>
public sealed class PlatformOperatorMfaOptions
{
    public bool Enabled { get; init; }

    public TimeSpan SessionLifetime { get; init; } = TimeSpan.FromMinutes(15);

    public int MaxAttemptsPerWindow { get; init; } = 5;

    public TimeSpan AttemptWindow { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>An issued per-operator panel session. The token is shown once.</summary>
public sealed record PlatformOperatorSession(
    Guid OperatorId,
    string Token,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Per-operator password+TOTP authentication. Every call for well-formed
/// input runs the PBKDF2 verification (against the operator's salt or a fixed
/// dummy for unknown/disabled operators), compares the username only after
/// hashing, evaluates all three TOTP steps (-1/0/+1) with fixed-time compares
/// and rejects steps at or below the operator's last accepted step, so a
/// captured code cannot be replayed — by anyone, for any operator. Sessions
/// are per operator: revoking or expiring one operator's session never
/// affects another's, and a session token resolves to exactly one operator.
/// Only a SHA-256 hash of each session token is retained.
/// </summary>
public sealed class PlatformOperatorMfaService
{
    private const int Iterations = 600_000;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    // Fixed dummy salt/hash so unknown operators pay the same PBKDF2 work.
    private static readonly byte[] DummySalt = new byte[16];
    private static readonly byte[] DummyHash = new byte[32];

    private readonly IPlatformOperatorCredentialStore _store;
    private readonly TimeProvider _clock;
    private readonly PlatformOperatorMfaOptions _options;
    private readonly ConcurrentDictionary<Guid, OperatorAuthState> _states = new();

    public PlatformOperatorMfaService(
        IPlatformOperatorCredentialStore store,
        TimeProvider? clock,
        PlatformOperatorMfaOptions? options)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? TimeProvider.System;
        _options = options ?? new PlatformOperatorMfaOptions();
    }

    /// <summary>True only when MFA is enabled by the coordinator.</summary>
    public bool Enabled => _options.Enabled;

    /// <summary>
    /// Authenticates one operator. Returns a fresh session on success and
    /// <c>null</c> on every failure (unknown operator, wrong password, wrong
    /// or replayed TOTP code, attempt-window exhaustion, MFA disabled) —
    /// callers must not distinguish the reason.
    /// </summary>
    public PlatformOperatorSession? Authenticate(string? username, string? password, string? totpCode)
    {
        if (!_options.Enabled)
        {
            return null;
        }

        PlatformOperatorCredentialMaterial? credential =
            username is not null && _store.TryGetByUsername(username, out PlatformOperatorCredentialMaterial? found)
                ? found
                : null;
        OperatorAuthState state = credential is null
            ? DummyHolder.Dummy
            : _states.GetOrAdd(credential.OperatorId, static _ => new OperatorAuthState());

        if (!state.TryConsumeAttempt(_clock, _options))
        {
            return null;
        }

        // A revoked operator factor fails closed exactly like disabled or
        // malformed material (dummy PBKDF2 work, no distinguishing reply).
        ParsedCredential? parsed = credential is { Enabled: true } && !state.IsFactorRevoked
            ? ParsedCredential.TryCreate(credential)
            : null;
        if (!VerifyPassword(parsed, username, password))
        {
            return null;
        }

        // parsed is non-null here only when credential.Enabled and material
        // well-formed; VerifyPassword against the dummy cannot pass.
        long? step = parsed!.FindTotpStep(totpCode, _clock.GetUtcNow());
        if (step is null)
        {
            return null;
        }

        return state.IssueSession(credential!.OperatorId, _clock, _options.SessionLifetime, step.Value);
    }

    /// <summary>
    /// True when <paramref name="token"/> is the live session token of
    /// <paramref name="operatorId"/> (unexpired). A valid token presented for
    /// a different operator is rejected.
    /// </summary>
    public bool IsAuthenticated(Guid operatorId, string? token)
    {
        if (operatorId == Guid.Empty || string.IsNullOrEmpty(token))
        {
            return false;
        }

        return _states.TryGetValue(operatorId, out OperatorAuthState? state)
            && state.MatchesSession(token, _clock);
    }

    /// <summary>
    /// Resolves a live session token to its single operator id (used by the
    /// panel endpoints, which accept only the session header). Expired
    /// sessions resolve to nobody.
    /// </summary>
    public bool TryGetOperatorId(string? token, out Guid operatorId)
    {
        operatorId = Guid.Empty;
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        foreach (KeyValuePair<Guid, OperatorAuthState> pair in _states)
        {
            if (pair.Value.MatchesSession(token, _clock))
            {
                operatorId = pair.Key;
                return true;
            }
        }

        return false;
    }

    /// <summary>Revokes one operator's session if the token matches it.</summary>
    public void Revoke(Guid operatorId, string? token)
    {
        if (operatorId == Guid.Empty || string.IsNullOrEmpty(token))
        {
            return;
        }

        if (_states.TryGetValue(operatorId, out OperatorAuthState? state))
        {
            state.Revoke(token);
        }
    }

    /// <summary>
    /// True when <paramref name="token"/> is the live session of
    /// <paramref name="operatorId"/> AND it was issued within
    /// <paramref name="maxAge"/> (a still-valid but older session is not
    /// fresh). Revoking the operator factor clears the session, so a
    /// revoked operator is never fresh.
    /// </summary>
    public bool IsAuthenticatedFresh(Guid operatorId, string? token, TimeSpan maxAge)
    {
        if (operatorId == Guid.Empty || string.IsNullOrEmpty(token) || maxAge <= TimeSpan.Zero)
        {
            return false;
        }

        return _states.TryGetValue(operatorId, out OperatorAuthState? state)
            && state.IsSessionFresh(token, _clock, maxAge);
    }

    /// <summary>
    /// Wave-10 session-free factor verification for one operator: verifies
    /// a TOTP proof against the material enrolled for
    /// <paramref name="operatorId"/> alone, consuming the SAME monotonic
    /// accepted step as <see cref="Authenticate"/> (a code already spent on
    /// login — or on an earlier factor verification — can never be spent
    /// again, for any operator). Issues no session. Returns false for an
    /// unknown/disabled/revoked operator, a malformed, wrong, replayed or
    /// out-of-window (±1 step) code, and MFA disabled. Dummy password work
    /// still runs on the unknown/revoked paths.
    /// </summary>
    public bool TryVerifyTotpFactor(Guid operatorId, string? totpCode, out long factorGeneration)
    {
        factorGeneration = 0;
        if (!_options.Enabled || operatorId == Guid.Empty)
        {
            return false;
        }

        if (!_store.TryGetByOperatorId(operatorId, out PlatformOperatorCredentialMaterial? credential)
            || credential is not { Enabled: true })
        {
            _ = DummyHolder.Dummy.TryConsumeAttempt(_clock, _options);
            BurnDummyPasswordWork();
            return false;
        }

        OperatorAuthState state = _states.GetOrAdd(credential.OperatorId, static _ => new OperatorAuthState());
        if (!state.TryConsumeAttempt(_clock, _options))
        {
            return false;
        }

        factorGeneration = state.FactorGeneration;
        ParsedCredential? parsed = state.IsFactorRevoked ? null : ParsedCredential.TryCreate(credential);
        if (parsed is null)
        {
            BurnDummyPasswordWork();
            return false;
        }

        long? step = parsed.FindTotpStep(totpCode, _clock.GetUtcNow());
        return step is not null && state.TryAcceptStep(step.Value);
    }

    /// <summary>
    /// Wave-10: immediately revokes ONE operator's factor — its live
    /// session dies at once and further authentication / factor
    /// verification for that operator alone fails closed until a
    /// (synthetic or coordinator) enrollment clears the revocation.
    /// Other operators are untouched. Idempotent.
    /// </summary>
    public void RevokeOperatorFactor(Guid operatorId)
    {
        if (operatorId == Guid.Empty)
        {
            return;
        }

        _states.GetOrAdd(operatorId, static _ => new OperatorAuthState()).RevokeFactor();
    }

    /// <summary>
    /// Clears a factor revocation (the synthetic/coordinator enrollment
    /// seam) and bumps the operator's factor generation, so every
    /// assertion minted under an earlier generation stops being current.
    /// Production enrollment policy is a human decision, not made here.
    /// </summary>
    public bool ClearOperatorFactorRevocation(Guid operatorId)
    {
        if (operatorId == Guid.Empty)
        {
            return false;
        }

        _states.GetOrAdd(operatorId, static _ => new OperatorAuthState()).ClearFactorRevocation();
        return true;
    }

    /// <summary>True when this operator's factor was revoked (and not re-enrolled since).</summary>
    public bool IsOperatorFactorRevoked(Guid operatorId) =>
        operatorId != Guid.Empty
        && _states.TryGetValue(operatorId, out OperatorAuthState? state)
        && state.IsFactorRevoked;

    /// <summary>Current factor generation for one operator (0 when unknown). Bumps on revoke/re-enroll.</summary>
    public long GetOperatorFactorGeneration(Guid operatorId) =>
        operatorId != Guid.Empty && _states.TryGetValue(operatorId, out OperatorAuthState? state)
            ? state.FactorGeneration
            : 0;

    private static void BurnDummyPasswordWork()
    {
        // Same PBKDF2 cost as a real verification, result discarded: keeps
        // unknown/revoked factor probes indistinguishable in work.
        Span<byte> hash = stackalloc byte[32];
        Rfc2898DeriveBytes.Pbkdf2(
            "operator-factor-dummy-password"u8, DummySalt, hash, Iterations, HashAlgorithmName.SHA256);
        CryptographicOperations.ZeroMemory(hash);
    }

    private static bool VerifyPassword(ParsedCredential? parsed, string? username, string? password)
    {
        if (username is not { Length: > 0 and <= 128 } || password is not { Length: > 0 and <= 512 })
        {
            return false;
        }

        byte[] salt = parsed?.Salt ?? DummySalt;
        byte[] expectedHash = parsed?.Hash ?? DummyHash;
        Span<byte> actualHash = stackalloc byte[32];
        Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, actualHash, Iterations, HashAlgorithmName.SHA256);
        bool matches = CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        CryptographicOperations.ZeroMemory(actualHash);
        return parsed is not null && matches
            && string.Equals(parsed.Username, username, StringComparison.Ordinal);
    }

    private sealed record ParsedCredential(string Username, byte[] Salt, byte[] Hash, byte[] TotpKey)
    {
        internal static ParsedCredential? TryCreate(PlatformOperatorCredentialMaterial material)
        {
            if (material.OperatorId == Guid.Empty
                || string.IsNullOrWhiteSpace(material.Username) || material.Username.Length > 128
                || material.Username.Trim() != material.Username
                || material.PasswordHash is not { Length: 69 } || material.PasswordHash[24] != '.'
                || material.TotpSecretBase32 is not { Length: 32 })
            {
                return null;
            }

            byte[] salt = new byte[16];
            byte[] hash = new byte[32];
            if (!Convert.TryFromBase64Chars(material.PasswordHash.AsSpan(0, 24), salt, out int saltLength)
                || saltLength != salt.Length
                || !Convert.TryFromBase64Chars(material.PasswordHash.AsSpan(25), hash, out int hashLength)
                || hashLength != hash.Length)
            {
                return null;
            }

            byte[] key = new byte[20];
            int buffer = 0;
            int bufferedBits = 0;
            int output = 0;
            foreach (char digit in material.TotpSecretBase32)
            {
                int value = Base32Alphabet.IndexOf(digit);
                if (value < 0)
                {
                    return null;
                }

                buffer = (buffer << 5) | value;
                bufferedBits += 5;
                if (bufferedBits >= 8)
                {
                    bufferedBits -= 8;
                    key[output++] = (byte)(buffer >> bufferedBits);
                    buffer &= (1 << bufferedBits) - 1;
                }
            }

            if (output != key.Length)
            {
                return null;
            }

            return new ParsedCredential(material.Username, salt, hash, key);
        }

        internal long? FindTotpStep(string? code, DateTimeOffset now)
        {
            if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit))
            {
                return null;
            }

            long currentStep = now.ToUnixTimeSeconds() / 30;
            Span<byte> submitted = stackalloc byte[6];
            Encoding.ASCII.GetBytes(code, submitted);
            Span<byte> expected = stackalloc byte[6];
            Span<byte> counter = stackalloc byte[8];
            Span<byte> digest = stackalloc byte[20];
            long? match = null;
            for (long step = Math.Max(0, currentStep - 1); step <= currentStep + 1; step++)
            {
                BinaryPrimitives.WriteInt64BigEndian(counter, step);
                // HMAC-SHA1 is the RFC 6238 TOTP default for authenticator interoperability.
#pragma warning disable CA5350
                HMACSHA1.HashData(TotpKey, counter, digest);
#pragma warning restore CA5350
                int offset = digest[^1] & 0x0f;
                int value = (BinaryPrimitives.ReadInt32BigEndian(digest[offset..]) & int.MaxValue) % 1_000_000;
                for (int digit = expected.Length - 1; digit >= 0; digit--)
                {
                    expected[digit] = (byte)('0' + value % 10);
                    value /= 10;
                }

                if (CryptographicOperations.FixedTimeEquals(submitted, expected))
                {
                    match = step;
                }
            }

            return match;
        }
    }

    private sealed class OperatorAuthState
    {
        private readonly object _gate = new();
        private readonly Queue<long> _attempts = new();
        private byte[]? _sessionTokenHash;
        private long _sessionIssuedAtTimestamp;
        private TimeSpan _sessionLifetime = TimeSpan.FromMinutes(15);
        private long _lastAcceptedStep = -1;
        private bool _factorRevoked;
        private long _factorGeneration = 1;

        internal bool IsFactorRevoked
        {
            get
            {
                lock (_gate)
                {
                    return _factorRevoked;
                }
            }
        }

        internal long FactorGeneration
        {
            get
            {
                lock (_gate)
                {
                    return _factorGeneration;
                }
            }
        }

        internal void RevokeFactor()
        {
            lock (_gate)
            {
                _factorRevoked = true;
                _factorGeneration++;
                _sessionTokenHash = null;
            }
        }

        internal void ClearFactorRevocation()
        {
            lock (_gate)
            {
                _factorRevoked = false;
                _factorGeneration++;
            }
        }

        /// <summary>Consumes a TOTP step for session-free factor verification (shared replay state).</summary>
        internal bool TryAcceptStep(long step)
        {
            lock (_gate)
            {
                if (_factorRevoked || step <= _lastAcceptedStep)
                {
                    return false;
                }

                _lastAcceptedStep = step;
                return true;
            }
        }

        internal bool TryConsumeAttempt(TimeProvider clock, PlatformOperatorMfaOptions options)
        {
            lock (_gate)
            {
                long now = clock.GetTimestamp();
                while (_attempts.TryPeek(out long attempt) && clock.GetElapsedTime(attempt, now) >= options.AttemptWindow)
                {
                    _attempts.Dequeue();
                }

                if (_attempts.Count >= options.MaxAttemptsPerWindow)
                {
                    return false;
                }

                _attempts.Enqueue(now);
                return true;
            }
        }

        internal PlatformOperatorSession? IssueSession(Guid operatorId, TimeProvider clock, TimeSpan lifetime, long step)
        {
            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            lock (_gate)
            {
                if (_factorRevoked || step <= _lastAcceptedStep)
                {
                    return null;
                }

                _lastAcceptedStep = step;
                _sessionTokenHash = SHA256.HashData(Encoding.ASCII.GetBytes(token));
                _sessionIssuedAtTimestamp = clock.GetTimestamp();
                _sessionLifetime = lifetime;
            }

            return new PlatformOperatorSession(operatorId, token, clock.GetUtcNow() + lifetime);
        }

        internal bool MatchesSession(string token, TimeProvider clock)
        {
            lock (_gate)
            {
                return MatchesLiveSessionLocked(token, clock, out _);
            }
        }

        internal bool IsSessionFresh(string token, TimeProvider clock, TimeSpan maxAge)
        {
            lock (_gate)
            {
                return MatchesLiveSessionLocked(token, clock, out TimeSpan age) && age < maxAge;
            }
        }

        // Caller must hold _gate. Clears an expired session exactly as the
        // wave-8 path did; a revoked factor never has a live session.
        private bool MatchesLiveSessionLocked(string token, TimeProvider clock, out TimeSpan age)
        {
            age = TimeSpan.Zero;
            if (_factorRevoked || _sessionTokenHash is null)
            {
                return false;
            }

            age = clock.GetElapsedTime(_sessionIssuedAtTimestamp);
            if (age >= _sessionLifetime)
            {
                _sessionTokenHash = null;
                return false;
            }

            byte[] presented = SHA256.HashData(Encoding.ASCII.GetBytes(token));
            bool matches = presented.Length == _sessionTokenHash.Length
                && CryptographicOperations.FixedTimeEquals(
                    MemoryMarshal.AsBytes(presented.AsSpan()), MemoryMarshal.AsBytes(_sessionTokenHash.AsSpan()));
            CryptographicOperations.ZeroMemory(presented);
            return matches;
        }

        internal void Revoke(string token)
        {
            lock (_gate)
            {
                if (_sessionTokenHash is not null)
                {
                    byte[] presented = SHA256.HashData(Encoding.ASCII.GetBytes(token));
                    if (CryptographicOperations.FixedTimeEquals(presented, _sessionTokenHash))
                    {
                        _sessionTokenHash = null;
                    }

                    CryptographicOperations.ZeroMemory(presented);
                }
            }
        }

    }

    private static class DummyHolder
    {
        internal static readonly OperatorAuthState Dummy = new();
    }
}

