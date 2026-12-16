using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Operational bounds for the owner web session and decision proofs.</summary>
internal sealed class OwnerAuthOptions
{
    public TimeSpan SessionLifetime { get; init; } = TimeSpan.FromMinutes(30);

    public TimeSpan ChallengeLifetime { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan RecoveryLifetime { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan AttemptWindow { get; init; } = TimeSpan.FromMinutes(1);

    public int MaxFailedAttemptsPerWindow { get; init; } = 5;
}

internal enum OwnerLoginOutcome
{
    Success,
    InvalidCredentials,
    RateLimited,
}

internal sealed record OwnerLoginResult(
    OwnerLoginOutcome Outcome,
    Guid OwnerId,
    string? SessionToken,
    string? CsrfToken,
    DateTimeOffset? ExpiresAtUtc);

internal enum OwnerChallengeOutcome
{
    Success,
    InvalidRequest,
    InvalidCode,
    SessionInvalid,
}

internal sealed record OwnerChallengeResult(
    OwnerChallengeOutcome Outcome,
    Guid ChallengeId,
    string? Proof,
    DateTimeOffset? ExpiresAtUtc);

internal sealed record OwnerAuthSessionInfo(Guid OwnerId, DateTimeOffset ExpiresAtUtc);

internal enum OwnerRecoveryOutcome
{
    Success,
    InvalidCredentials,
    RateLimited,
}

internal sealed record OwnerRecoveryStartResult(
    OwnerRecoveryOutcome Outcome,
    Guid RecoveryId,
    string? RecoveryToken,
    DateTimeOffset? ExpiresAtUtc);

internal enum OwnerRecoveryCompleteOutcome
{
    Success,
    InvalidCredentials,
    InvalidRequest,
}

/// <summary>
/// Cross-site guards for the owner browser session: unsafe methods need a
/// same-origin signal (when the browser sends one) plus the per-session
/// <c>X-CSRF-Token</c> anti-forgery header verified against its stored hash.
/// </summary>
internal static class OwnerAuthWebGuard
{
    internal const string CsrfHeaderName = "X-CSRF-Token";

    internal static bool IsUnsafeMethod(string? method) =>
        !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase);

    internal static bool HasTrustedOrigin(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite.Length != 0
            && !string.Equals(fetchSite, "same-origin", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fetchSite, "none", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return OriginMatches(request, request.Headers.Origin.ToString())
            && OriginMatches(request, request.Headers.Referer.ToString());
    }

    private static bool OriginMatches(HttpRequest request, string headerValue)
    {
        if (headerValue.Length == 0)
        {
            return true;
        }

        if (!Uri.TryCreate(headerValue, UriKind.Absolute, out Uri? uri)
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        int requestPort = request.Host.Port
            ?? (string.Equals(request.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? 443 : 80);
        return string.Equals(uri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase)
            && uri.Port == requestPort;
    }

    internal static bool CsrfMatches(string? presentedToken, string? storedCsrfHashHex) =>
        presentedToken is { Length: > 0 and <= 512 }
        && OwnerAuthCrypto.FixedTimeHashEquals(presentedToken, storedCsrfHashHex);
}

/// <summary>
/// Exact binding rules for one-time owner decision proofs: a proof is bound
/// to the owner, the browser session, the factor generation, the resource
/// (plural path segment), the resource id, the expected revision, the
/// action, and the SHA-256 fingerprint of the exact payload string.
/// </summary>
internal static class OwnerAuthDecisionBinding
{
    internal const int MaxPayloadLength = 65_536;

    internal static bool IsValidResource(string? resource)
    {
        if (resource is not { Length: >= 1 and <= 64 })
        {
            return false;
        }

        if (resource[0] is not (>= 'a' and <= 'z') && !char.IsAsciiDigit(resource[0]))
        {
            return false;
        }

        return resource.All(symbol =>
            symbol is >= 'a' and <= 'z' || char.IsAsciiDigit(symbol) || symbol == '-');
    }

    internal static bool IsValidAction(string? action)
    {
        if (action is not { Length: >= 1 and <= 64 } || !char.IsAsciiLetter(action[0]))
        {
            return false;
        }

        return action.All(symbol =>
            char.IsAsciiLetterOrDigit(symbol) || symbol == '-' || symbol == '_');
    }

    internal static bool IsValidPayload(string? payload)
    {
        if (payload is not { Length: >= 2 and <= MaxPayloadLength })
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string PayloadHash(string payload) => OwnerAuthCrypto.Sha256Hex(payload);

    internal static bool TryValidateChallenge(
        OwnerDecisionChallengeRequest? request, out string payloadHash)
    {
        payloadHash = string.Empty;
        string? code = request?.Code;
        if (request is null
            || !IsValidResource(request.Resource)
            || request.ResourceId == Guid.Empty
            || request.Revision < 0
            || !IsValidAction(request.Action)
            || !IsValidPayload(request.Payload)
            || code is not { Length: 6 }
            || !code.All(char.IsAsciiDigit))
        {
            return false;
        }

        payloadHash = PayloadHash(request.Payload!);
        return true;
    }
}

/// <summary>
/// Persistent, owner-only web authentication backed by the Owner data
/// source (PostgreSQL <c>director.owner_*</c> tables, see OwnerAuth.sql):
/// password + TOTP login issuing a hashed opaque session cookie and a
/// per-session CSRF token, durable TOTP-step anti-replay shared by login
/// and decision challenges, one-time decision proofs minted only after a
/// fresh TOTP verification at challenge creation, atomic proof consumption
/// inside the caller's decision transaction, and single-use backup-code
/// recovery that revokes every session/challenge and re-enrolls the factor.
/// The single owner identity always comes from the provisioned account row
/// — never from request JSON — and secrets are never logged.
/// </summary>
internal sealed class OwnerAuthSessions : IOwnerSessions
{
    private const string SelectAccountByContactForUpdateSql = """
        SELECT id, contact, password_hash, totp_secret_base32, backup_code_hashes,
               factor_generation, security_version, last_accepted_totp_step, status, factor_revoked_at
        FROM director.owner_accounts
        WHERE contact = @key
        FOR UPDATE
        """;

    private const string SelectAccountByIdForUpdateSql = """
        SELECT id, contact, password_hash, totp_secret_base32, backup_code_hashes,
               factor_generation, security_version, last_accepted_totp_step, status, factor_revoked_at
        FROM director.owner_accounts
        WHERE id = @key
        FOR UPDATE
        """;

    private readonly DirectorDatabase _database;
    private readonly TimeProvider _clock;
    private readonly OwnerAuthOptions _options;

    internal OwnerAuthSessions(DirectorDatabase database, TimeProvider clock, OwnerAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        if (options.SessionLifetime <= TimeSpan.Zero
            || options.ChallengeLifetime <= TimeSpan.Zero
            || options.RecoveryLifetime <= TimeSpan.Zero
            || options.AttemptWindow <= TimeSpan.Zero
            || options.MaxFailedAttemptsPerWindow < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Owner-auth lifetimes and limits must be positive.");
        }

        _database = database;
        _clock = clock;
        _options = options;
    }

    public async Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();
        string? sessionToken = context.Request.Cookies[DirectorActor.OwnerCookie];
        if (string.IsNullOrEmpty(sessionToken))
        {
            return null;
        }

        bool unsafeMethod = OwnerAuthWebGuard.IsUnsafeMethod(context.Request.Method);
        if (unsafeMethod && !OwnerAuthWebGuard.HasTrustedOrigin(context.Request))
        {
            return null;
        }

        OwnerSessionRow? session = await LoadLiveSessionAsync(
            OwnerAuthCrypto.Sha256Hex(sessionToken), ct).ConfigureAwait(false);
        if (session is null)
        {
            return null;
        }

        if (unsafeMethod
            && !OwnerAuthWebGuard.CsrfMatches(
                context.Request.Headers[OwnerAuthWebGuard.CsrfHeaderName].ToString(), session.CsrfTokenHash))
        {
            return null;
        }

        context.Items[typeof(DirectorActor)] = session.OwnerId;
        return session.OwnerId;
    }

    /// <summary>
    /// Password + TOTP login for {contact, password, code}. Every failure is
    /// the same <see cref="OwnerLoginOutcome.InvalidCredentials"/> (unknown
    /// contact, disabled/revoked owner, wrong password, wrong or replayed
    /// code) except the durable attempt-window rate limit. A successful
    /// code durably consumes its TOTP step, so it can never be replayed for
    /// a second login or a decision challenge.
    /// </summary>
    internal async Task<OwnerLoginResult> LoginAsync(OwnerLoginRequest? request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? code = request?.Code;
        if (request is null
            || !IsWellFormedContact(request.Contact)
            || request.Password is not { Length: >= 1 and <= 512 }
            || code is not { Length: 6 }
            || !code.All(char.IsAsciiDigit))
        {
            return new OwnerLoginResult(OwnerLoginOutcome.InvalidCredentials, Guid.Empty, null, null, null);
        }

        string contact = OwnerAuthCrypto.NormalizeContact(request.Contact!);
        string contactHash = OwnerAuthCrypto.Sha256Hex(contact);
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();

        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        if (await CountFailedAttemptsAsync(connection, null, null, contactHash, now, ct).ConfigureAwait(false)
            >= _options.MaxFailedAttemptsPerWindow)
        {
            return new OwnerLoginResult(OwnerLoginOutcome.RateLimited, Guid.Empty, null, null, null);
        }

        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        OwnerAccountRow? account = await SelectAccountForUpdateAsync(
            connection, transaction, SelectAccountByContactForUpdateSql, contact, ct).ConfigureAwait(false);

        string? sessionToken = null;
        string? csrfToken = null;
        Guid ownerId = Guid.Empty;
        DateTimeOffset? expiresAt = null;
        bool authenticated = false;

        byte[]? totpKey = account is null ? null : OwnerAuthCrypto.TryDecodeTotpSecret(account.TotpSecretBase32);
        if (account is { Status: "Active" } && account.FactorRevokedAt is null && totpKey is not null
            && OwnerAuthCrypto.VerifyPassword(account.PasswordHash, request.Password))
        {
            long? step = OwnerAuthCrypto.FindTotpStep(totpKey, request.Code, now);
            if (step is not null && step.Value > account.LastAcceptedTotpStep)
            {
                await using NpgsqlCommand update = Command(
                    connection, transaction,
                    "UPDATE director.owner_accounts SET last_accepted_totp_step = @step, updated_at = @now WHERE id = @id");
                Param(update, "@step", step.Value);
                Param(update, "@now", now);
                Param(update, "@id", account.Id);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

                sessionToken = OwnerAuthCrypto.NewOpaqueToken();
                csrfToken = OwnerAuthCrypto.Sha256Hex("owner-csrf-v1:" + sessionToken);
                expiresAt = now + _options.SessionLifetime;
                ownerId = account.Id;
                await using (NpgsqlCommand insert = Command(
                    connection, transaction,
                    """
                    INSERT INTO director.owner_sessions
                        (id, owner_id, token_hash, csrf_token_hash, factor_generation, security_version, created_at, expires_at)
                    VALUES (@id, @ownerId, @tokenHash, @csrfHash, @factorGeneration, @securityVersion, @now, @expiresAt)
                    """))
                {
                    Param(insert, "@id", Guid.NewGuid());
                    Param(insert, "@ownerId", account.Id);
                    Param(insert, "@tokenHash", OwnerAuthCrypto.Sha256Hex(sessionToken));
                    Param(insert, "@csrfHash", OwnerAuthCrypto.Sha256Hex(csrfToken));
                    Param(insert, "@factorGeneration", account.FactorGeneration);
                    Param(insert, "@securityVersion", account.SecurityVersion);
                    Param(insert, "@now", now);
                    Param(insert, "@expiresAt", expiresAt.Value);
                    await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                authenticated = true;
            }
        }
        else if (account is null || totpKey is null)
        {
            OwnerAuthCrypto.BurnDummyPasswordWork(request.Password);
        }

        await InsertAttemptAsync(connection, transaction, account?.Id, contactHash, authenticated, now, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        return authenticated
            ? new OwnerLoginResult(OwnerLoginOutcome.Success, ownerId, sessionToken, csrfToken, expiresAt)
            : new OwnerLoginResult(OwnerLoginOutcome.InvalidCredentials, Guid.Empty, null, null, null);
    }

    /// <summary>
    /// Mints a one-time decision proof. Requires the already-authenticated
    /// owner session (cookie + CSRF + origin checked by
    /// <see cref="AuthenticateAsync"/>) and a FRESH TOTP code in
    /// <see cref="OwnerDecisionChallengeRequest.Code"/> — a code already
    /// spent on login or an earlier challenge is rejected durably. The
    /// returned proof is shown once; only its hash is stored, bound to the
    /// owner, session, factor generation, resource, resource id, revision,
    /// action and exact payload fingerprint.
    /// </summary>
    internal async Task<OwnerChallengeResult> CreateChallengeAsync(
        Guid ownerId, string? sessionToken, OwnerDecisionChallengeRequest? request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ownerId == Guid.Empty || string.IsNullOrEmpty(sessionToken)
            || !OwnerAuthDecisionBinding.TryValidateChallenge(request, out string payloadHash))
        {
            return new OwnerChallengeResult(OwnerChallengeOutcome.InvalidRequest, Guid.Empty, null, null);
        }

        OwnerDecisionChallengeRequest challengeRequest = request!;

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        OwnerAccountRow? account = await SelectAccountForUpdateAsync(
            connection, transaction, SelectAccountByIdForUpdateSql, ownerId, ct).ConfigureAwait(false);
        if (account is not { Status: "Active" } || account.FactorRevokedAt is not null)
        {
            return new OwnerChallengeResult(OwnerChallengeOutcome.SessionInvalid, Guid.Empty, null, null);
        }

        OwnerSessionRow? session = await LoadLiveSessionAsync(
            connection, transaction, OwnerAuthCrypto.Sha256Hex(sessionToken), ct).ConfigureAwait(false);
        if (session is null || session.OwnerId != ownerId
            || session.FactorGeneration != account.FactorGeneration
            || session.SecurityVersion != account.SecurityVersion)
        {
            return new OwnerChallengeResult(OwnerChallengeOutcome.SessionInvalid, Guid.Empty, null, null);
        }

        string contactHash = OwnerAuthCrypto.Sha256Hex(account.Contact);
        if (await CountFailedAttemptsAsync(connection, transaction, account.Id, contactHash, now, ct)
                .ConfigureAwait(false) >= _options.MaxFailedAttemptsPerWindow)
        {
            return new OwnerChallengeResult(OwnerChallengeOutcome.InvalidCode, Guid.Empty, null, null);
        }

        byte[]? totpKey = OwnerAuthCrypto.TryDecodeTotpSecret(account.TotpSecretBase32);
        long? step = totpKey is null ? null : OwnerAuthCrypto.FindTotpStep(totpKey, challengeRequest.Code, now);
        if (step is null || step.Value <= account.LastAcceptedTotpStep)
        {
            await InsertAttemptAsync(connection, transaction, account.Id, contactHash, false, now, ct)
                .ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new OwnerChallengeResult(OwnerChallengeOutcome.InvalidCode, Guid.Empty, null, null);
        }

        await using (NpgsqlCommand update = Command(
            connection, transaction,
            "UPDATE director.owner_accounts SET last_accepted_totp_step = @step, updated_at = @now WHERE id = @id"))
        {
            Param(update, "@step", step.Value);
            Param(update, "@now", now);
            Param(update, "@id", account.Id);
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        string proof = OwnerAuthCrypto.NewOpaqueToken();
        Guid challengeId = Guid.NewGuid();
        DateTimeOffset expiresAt = now + _options.ChallengeLifetime;
        await using (NpgsqlCommand insert = Command(
            connection, transaction,
            """
            INSERT INTO director.owner_decision_challenges
                (id, owner_id, session_id, session_token_hash, factor_generation, proof_hash,
                 resource, resource_id, revision, action, payload_hash, created_at, expires_at)
            VALUES (@id, @ownerId, @sessionId, @sessionHash, @factorGeneration, @proofHash,
                    @resource, @resourceId, @revision, @action, @payloadHash, @now, @expiresAt)
            """))
        {
            Param(insert, "@id", challengeId);
            Param(insert, "@ownerId", account.Id);
            Param(insert, "@sessionId", session.SessionId);
            Param(insert, "@sessionHash", OwnerAuthCrypto.Sha256Hex(sessionToken));
            Param(insert, "@factorGeneration", account.FactorGeneration);
            Param(insert, "@proofHash", OwnerAuthCrypto.Sha256Hex(proof));
            Param(insert, "@resource", challengeRequest.Resource!);
            Param(insert, "@resourceId", challengeRequest.ResourceId);
            Param(insert, "@revision", challengeRequest.Revision);
            Param(insert, "@action", challengeRequest.Action!);
            Param(insert, "@payloadHash", payloadHash);
            Param(insert, "@now", now);
            Param(insert, "@expiresAt", expiresAt);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await InsertAttemptAsync(connection, transaction, account.Id, contactHash, true, now, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new OwnerChallengeResult(OwnerChallengeOutcome.Success, challengeId, proof, expiresAt);
    }

    /// <summary>Revokes the presented session (idempotent). Challenges bound to it die with it.</summary>
    internal async Task<bool> LogoutAsync(string? sessionToken, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(sessionToken))
        {
            return false;
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(
            connection, null,
            "UPDATE director.owner_sessions SET revoked_at = @now WHERE token_hash = @tokenHash AND revoked_at IS NULL");
        Param(command, "@now", now);
        Param(command, "@tokenHash", OwnerAuthCrypto.Sha256Hex(sessionToken));
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    internal async Task<OwnerAuthSessionInfo?> GetSessionInfoAsync(string? sessionToken, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(sessionToken))
        {
            return null;
        }

        OwnerSessionRow? session = await LoadLiveSessionAsync(
            OwnerAuthCrypto.Sha256Hex(sessionToken), ct).ConfigureAwait(false);
        return session is null ? null : new OwnerAuthSessionInfo(session.OwnerId, session.ExpiresAtUtc);
    }

    /// <summary>
    /// Step 1 of owner recovery: a single-use backup code (hashed at rest)
    /// is consumed atomically, every session and open challenge is revoked,
    /// and a short-lived recovery token (shown once, hashed at rest) is
    /// issued. The same backup code can never be used twice.
    /// </summary>
    internal async Task<OwnerRecoveryStartResult> StartRecoveryAsync(
        OwnerRecoveryStartRequest? request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (request is null || !IsWellFormedContact(request.Contact)
            || !IsWellFormedBackupCode(request.Code))
        {
            return new OwnerRecoveryStartResult(OwnerRecoveryOutcome.InvalidCredentials, Guid.Empty, null, null);
        }

        string contact = OwnerAuthCrypto.NormalizeContact(request.Contact!);
        string contactHash = OwnerAuthCrypto.Sha256Hex(contact);
        string presentedHash = OwnerAuthCrypto.HashBackupCode(request.Code!);
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();

        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        if (await CountFailedAttemptsAsync(connection, null, null, contactHash, now, ct).ConfigureAwait(false)
            >= _options.MaxFailedAttemptsPerWindow)
        {
            return new OwnerRecoveryStartResult(OwnerRecoveryOutcome.RateLimited, Guid.Empty, null, null);
        }

        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        OwnerAccountRow? account = await SelectAccountForUpdateAsync(
            connection, transaction, SelectAccountByContactForUpdateSql, contact, ct).ConfigureAwait(false);

        bool backupMatches = account is not null
            && account.BackupCodeHashes.Any(stored => OwnerAuthCrypto.FixedTimeHexEquals(presentedHash, stored));
        if (account is null || !backupMatches)
        {
            if (account is null)
            {
                OwnerAuthCrypto.BurnDummyPasswordWork(null);
            }

            await InsertAttemptAsync(connection, transaction, account?.Id, contactHash, false, now, ct)
                .ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new OwnerRecoveryStartResult(OwnerRecoveryOutcome.InvalidCredentials, Guid.Empty, null, null);
        }

        await using (NpgsqlCommand consume = Command(
            connection, transaction,
            """
            UPDATE director.owner_accounts
            SET backup_code_hashes = array_remove(backup_code_hashes, @codeHash),
                security_version = security_version + 1,
                updated_at = @now
            WHERE id = @id AND @codeHash = ANY (backup_code_hashes)
            """))
        {
            Param(consume, "@codeHash", presentedHash);
            Param(consume, "@now", now);
            Param(consume, "@id", account.Id);
            if (await consume.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
            {
                return new OwnerRecoveryStartResult(OwnerRecoveryOutcome.InvalidCredentials, Guid.Empty, null, null);
            }
        }

        await RevokeOwnerAccessAsync(connection, transaction, account.Id, now, ct).ConfigureAwait(false);

        string recoveryToken = OwnerAuthCrypto.NewOpaqueToken();
        Guid recoveryId = Guid.NewGuid();
        DateTimeOffset expiresAt = now + _options.RecoveryLifetime;
        await using (NpgsqlCommand insert = Command(
            connection, transaction,
            """
            INSERT INTO director.owner_recovery_challenges (id, owner_id, token_hash, created_at, expires_at)
            VALUES (@id, @ownerId, @tokenHash, @now, @expiresAt)
            """))
        {
            Param(insert, "@id", recoveryId);
            Param(insert, "@ownerId", account.Id);
            Param(insert, "@tokenHash", OwnerAuthCrypto.Sha256Hex(recoveryToken));
            Param(insert, "@now", now);
            Param(insert, "@expiresAt", expiresAt);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await InsertAttemptAsync(connection, transaction, account.Id, contactHash, true, now, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new OwnerRecoveryStartResult(OwnerRecoveryOutcome.Success, recoveryId, recoveryToken, expiresAt);
    }

    /// <summary>
    /// Step 2 of owner recovery: proves possession of the NEW authenticator
    /// (<c>code</c> against <c>totpSecretBase32</c>), then atomically sets
    /// the new password + factor, bumps factor/security generations (every
    /// earlier session, challenge and proof stops being current), clears
    /// all remaining backup codes, and consumes the recovery token.
    /// </summary>
    internal async Task<OwnerRecoveryCompleteOutcome> CompleteRecoveryAsync(
        OwnerRecoveryCompleteRequest? request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? code = request?.Code;
        if (request is null || request.RecoveryId == Guid.Empty
            || request.RecoveryToken is not { Length: >= 1 and <= 512 }
            || request.Password is not { Length: >= 12 and <= 512 }
            || !OwnerAuthCrypto.IsValidTotpSecret(request.TotpSecretBase32)
            || code is not { Length: 6 }
            || !code.All(char.IsAsciiDigit))
        {
            return OwnerRecoveryCompleteOutcome.InvalidRequest;
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        Guid ownerId;
        await using (NpgsqlCommand select = Command(
            connection, transaction,
            """
            SELECT owner_id, token_hash, expires_at, consumed_at
            FROM director.owner_recovery_challenges
            WHERE id = @id FOR UPDATE
            """))
        {
            Param(select, "@id", request.RecoveryId);
            await using NpgsqlDataReader reader = await select.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return OwnerRecoveryCompleteOutcome.InvalidCredentials;
            }

            ownerId = reader.GetFieldValue<Guid>(0);
            string storedHash = reader.GetString(1);
            DateTimeOffset expiresAt = reader.GetFieldValue<DateTimeOffset>(2);
            bool consumed = !reader.IsDBNull(3);
            if (consumed || expiresAt <= now
                || !OwnerAuthCrypto.FixedTimeHashEquals(request.RecoveryToken, storedHash))
            {
                return OwnerRecoveryCompleteOutcome.InvalidCredentials;
            }
        }

        OwnerAccountRow? account = await SelectAccountForUpdateAsync(
            connection, transaction, SelectAccountByIdForUpdateSql, ownerId, ct).ConfigureAwait(false);
        if (account is not { Status: "Active" })
        {
            return OwnerRecoveryCompleteOutcome.InvalidCredentials;
        }

        byte[] newKey = OwnerAuthCrypto.TryDecodeTotpSecret(request.TotpSecretBase32)!;
        long? step = OwnerAuthCrypto.FindTotpStep(newKey, request.Code, now);
        if (step is null)
        {
            return OwnerRecoveryCompleteOutcome.InvalidCredentials;
        }

        await using (NpgsqlCommand update = Command(
            connection, transaction,
            """
            UPDATE director.owner_accounts
            SET password_hash = @passwordHash,
                totp_secret_base32 = @totpSecret,
                backup_code_hashes = '{}',
                factor_generation = factor_generation + 1,
                security_version = security_version + 1,
                last_accepted_totp_step = @step,
                factor_revoked_at = NULL,
                updated_at = @now
            WHERE id = @id
            """))
        {
            Param(update, "@passwordHash", OwnerAuthCrypto.HashPassword(request.Password));
            Param(update, "@totpSecret", request.TotpSecretBase32!.Trim().ToUpperInvariant());
            Param(update, "@step", step.Value);
            Param(update, "@now", now);
            Param(update, "@id", account.Id);
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (NpgsqlCommand consume = Command(
            connection, transaction,
            "UPDATE director.owner_recovery_challenges SET consumed_at = @now WHERE id = @id AND consumed_at IS NULL"))
        {
            Param(consume, "@now", now);
            Param(consume, "@id", request.RecoveryId);
            if (await consume.ExecuteNonQueryAsync(ct).ConfigureAwait(false) != 1)
            {
                return OwnerRecoveryCompleteOutcome.InvalidCredentials;
            }
        }

        await RevokeOwnerAccessAsync(connection, transaction, account.Id, now, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return OwnerRecoveryCompleteOutcome.Success;
    }

    /// <summary>
    /// Atomically consumes a decision proof inside the caller's transaction:
    /// a single conditional UPDATE matches owner, session token, proof hash,
    /// resource, resource id, revision, action and payload fingerprint,
    /// requires the challenge unconsumed and unexpired, and requires the
    /// session and account still live under the challenge's factor
    /// generation. Exactly one concurrent caller wins; a rolled-back
    /// decision transaction rolls the consumption back with it, and a
    /// committed consumption can never be replayed — even after a restart.
    /// The caller owns connection and transaction and must commit or roll
    /// back; this method never commits.
    /// </summary>
    public async Task<bool> ConsumeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid ownerId, string sessionToken, Guid challengeId, string proof,
        string resource, Guid resourceId, long revision, string action, string payload,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ct.ThrowIfCancellationRequested();
        if (ownerId == Guid.Empty || string.IsNullOrEmpty(sessionToken)
            || challengeId == Guid.Empty || string.IsNullOrEmpty(proof)
            || !OwnerAuthDecisionBinding.IsValidResource(resource)
            || resourceId == Guid.Empty || revision < 0
            || !OwnerAuthDecisionBinding.IsValidAction(action)
            || !OwnerAuthDecisionBinding.IsValidPayload(payload))
        {
            return false;
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using NpgsqlCommand command = Command(
            connection, transaction,
            """
            UPDATE director.owner_decision_challenges AS challenge
            SET consumed_at = @now
            WHERE challenge.id = @challengeId
              AND challenge.owner_id = @ownerId
              AND challenge.session_token_hash = @sessionHash
              AND challenge.proof_hash = @proofHash
              AND challenge.resource = @resource
              AND challenge.resource_id = @resourceId
              AND challenge.revision = @revision
              AND challenge.action = @action
              AND challenge.payload_hash = @payloadHash
              AND challenge.consumed_at IS NULL
              AND challenge.expires_at > @now
              AND EXISTS (
                    SELECT 1
                    FROM director.owner_sessions AS session
                    JOIN director.owner_accounts AS account ON account.id = session.owner_id
                    WHERE session.id = challenge.session_id
                      AND session.token_hash = @sessionHash
                      AND session.owner_id = @ownerId
                      AND session.revoked_at IS NULL
                      AND session.expires_at > @now
                      AND session.factor_generation = account.factor_generation
                      AND session.security_version = account.security_version
                      AND challenge.factor_generation = account.factor_generation
                      AND account.status = 'Active'
                      AND account.factor_revoked_at IS NULL)
            """);
        Param(command, "@now", now);
        Param(command, "@challengeId", challengeId);
        Param(command, "@ownerId", ownerId);
        Param(command, "@sessionHash", OwnerAuthCrypto.Sha256Hex(sessionToken));
        Param(command, "@proofHash", OwnerAuthCrypto.Sha256Hex(proof));
        Param(command, "@resource", resource);
        Param(command, "@resourceId", resourceId);
        Param(command, "@revision", revision);
        Param(command, "@action", action);
        Param(command, "@payloadHash", OwnerAuthDecisionBinding.PayloadHash(payload));
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    private async Task<OwnerSessionRow?> LoadLiveSessionAsync(string sessionTokenHash, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _database.Owner.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await LoadLiveSessionAsync(connection, null, sessionTokenHash, ct).ConfigureAwait(false);
    }

    private async Task<OwnerSessionRow?> LoadLiveSessionAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sessionTokenHash, CancellationToken ct)
    {
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using NpgsqlCommand command = Command(
            connection, transaction,
            """
            SELECT session.id, session.owner_id, session.csrf_token_hash, session.expires_at,
                   session.factor_generation, session.security_version
            FROM director.owner_sessions AS session
            JOIN director.owner_accounts AS account ON account.id = session.owner_id
            WHERE session.token_hash = @tokenHash
              AND session.revoked_at IS NULL
              AND session.expires_at > @now
              AND session.factor_generation = account.factor_generation
              AND session.security_version = account.security_version
              AND account.status = 'Active'
              AND account.factor_revoked_at IS NULL
            """);
        Param(command, "@tokenHash", sessionTokenHash);
        Param(command, "@now", now);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new OwnerSessionRow(
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<Guid>(1),
            reader.GetString(2),
            reader.GetFieldValue<DateTimeOffset>(3),
            reader.GetFieldValue<long>(4),
            reader.GetFieldValue<long>(5));
    }

    private static async Task<OwnerAccountRow?> SelectAccountForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        string sql, object key, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, transaction, sql);
        Param(command, "@key", key);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new OwnerAccountRow(
            reader.GetFieldValue<Guid>(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetFieldValue<string[]>(4),
            reader.GetFieldValue<long>(5),
            reader.GetFieldValue<long>(6),
            reader.GetFieldValue<long>(7),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9));
    }

    private static async Task RevokeOwnerAccessAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid ownerId, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlCommand sessions = Command(
            connection, transaction,
            "UPDATE director.owner_sessions SET revoked_at = @now WHERE owner_id = @ownerId AND revoked_at IS NULL");
        Param(sessions, "@now", now);
        Param(sessions, "@ownerId", ownerId);
        await sessions.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await using NpgsqlCommand challenges = Command(
            connection, transaction,
            "UPDATE director.owner_decision_challenges SET consumed_at = @now WHERE owner_id = @ownerId AND consumed_at IS NULL");
        Param(challenges, "@now", now);
        Param(challenges, "@ownerId", ownerId);
        await challenges.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<long> CountFailedAttemptsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction,
        Guid? accountId, string contactHash, DateTimeOffset now, CancellationToken ct)
    {
        string sql = accountId is null
            ? """
              SELECT COUNT(*)
              FROM director.owner_auth_attempts
              WHERE contact_hash = @contactHash
                AND NOT succeeded
                AND attempted_at > @windowStart
              """
            : """
              SELECT COUNT(*)
              FROM director.owner_auth_attempts
              WHERE account_id = @accountId
                AND NOT succeeded
                AND attempted_at > @windowStart
              """;
        await using NpgsqlCommand command = Command(connection, transaction, sql);
        if (accountId is not null)
        {
            Param(command, "@accountId", accountId.Value);
        }

        Param(command, "@contactHash", contactHash);
        Param(command, "@windowStart", now - _options.AttemptWindow);
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static async Task InsertAttemptAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid? accountId, string contactHash, bool succeeded, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(
            connection, transaction,
            """
            INSERT INTO director.owner_auth_attempts (id, account_id, contact_hash, succeeded, attempted_at)
            VALUES (@id, @accountId, @contactHash, @succeeded, @attemptedAt)
            """);
        Param(command, "@id", Guid.NewGuid());
        command.Parameters.Add(new NpgsqlParameter("@accountId", NpgsqlTypes.NpgsqlDbType.Uuid)
        {
            Value = (object?)accountId ?? DBNull.Value,
        });
        Param(command, "@contactHash", contactHash);
        Param(command, "@succeeded", succeeded);
        Param(command, "@attemptedAt", now);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static bool IsWellFormedContact(string? contact)
    {
        if (contact is null)
        {
            return false;
        }

        string trimmed = contact.Trim();
        return trimmed.Length is >= 1 and <= 254
            && trimmed.All(symbol => !char.IsControl(symbol));
    }

    private static bool IsWellFormedBackupCode(string? code)
    {
        if (code is null)
        {
            return false;
        }

        string normalized = OwnerAuthCrypto.NormalizeBackupCode(code);
        return normalized.Length is >= 8 and <= 64
            && normalized.All(symbol => char.IsLetterOrDigit(symbol));
    }

    private static NpgsqlCommand Command(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql) =>
        new(sql, connection, transaction);

    private static void Param(NpgsqlCommand command, string name, object value) =>
        command.Parameters.AddWithValue(name, value);

    private sealed record OwnerAccountRow(
        Guid Id,
        string Contact,
        string PasswordHash,
        string TotpSecretBase32,
        string[] BackupCodeHashes,
        long FactorGeneration,
        long SecurityVersion,
        long LastAcceptedTotpStep,
        string Status,
        DateTimeOffset? FactorRevokedAt);

    private sealed record OwnerSessionRow(
        Guid SessionId,
        Guid OwnerId,
        string CsrfTokenHash,
        DateTimeOffset ExpiresAtUtc,
        long FactorGeneration,
        long SecurityVersion);
}
