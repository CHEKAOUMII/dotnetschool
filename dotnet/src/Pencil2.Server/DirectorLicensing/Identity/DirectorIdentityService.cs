using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Pencil2.Application.Auth;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>HTTP-shaped failure raised by the identity service; endpoints map it to the standard error payload.</summary>
internal sealed class DirectorIdentityHttpException(string code, int statusCode, string message, TimeSpan? retryAfter = null)
    : Exception(message)
{
    internal string Code { get; } = code;
    internal int StatusCode { get; } = statusCode;
    internal TimeSpan? RetryAfter { get; } = retryAfter;
}

internal sealed record DirectorIdentityRegisterResult(bool Accepted, string Status, bool Verified, string Contact);
internal sealed record DirectorIdentityVerifyResult(Guid DirectorId, bool Verified, string Status);
internal sealed record DirectorIdentityLoginResult(
    string Token, Guid DirectorId, DateTimeOffset ExpiresAtUtc, string Status, Guid DeviceId, string? DeviceKey);
internal sealed record DirectorIdentityDeviceRegistration(
    Guid DeviceId, string DisplayName, string Status, string DeviceKey, DateTimeOffset CreatedAtUtc);
internal sealed record DirectorIdentityClosureResult(
    Guid Id, string Status, DateTimeOffset RequestedAtUtc, DateTimeOffset? ResolvedAtUtc);

/// <summary>Shared hashing for opaque tokens, challenge codes and rate-limit subjects. Raw secrets are never stored.</summary>
internal static class DirectorIdentityHashing
{
    internal static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    internal static string TokenHash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    internal static string CodeHash(string purpose, string contact, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(purpose + ":" + contact + ":" + code)))
            .ToLowerInvariant();

    internal static string SubjectHash(string subject) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject))).ToLowerInvariant();
}

/// <summary>
/// Stage 03 personal director identity over the shared <c>director.accounts</c> table plus the
/// Identity-owned tables in Identity.sql. All access goes through the Identity data source.
/// Personal sessions are deliberately independent of school sessions: registering, verifying,
/// logging in and recovering never touches a school database (V03). Codes are delivered through
/// <see cref="IDirectorContactDelivery"/>; when delivery is unavailable the issued challenge is
/// invalidated and the caller fails closed instead of receiving a usable code.
/// </summary>
internal sealed class DirectorIdentityService
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static readonly Action<ILogger, Exception?> LogRecoveryDeliveryUnavailable = LoggerMessage.Define(
        LogLevel.Warning, new EventId(3101, nameof(LogRecoveryDeliveryUnavailable)),
        "Director recovery code delivery unavailable; challenge invalidated.");

    private readonly NpgsqlDataSource _identity;
    private readonly IPasswordHasher _hasher;
    private readonly TimeProvider _clock;
    private readonly IDirectorContactDelivery _delivery;
    private readonly DirectorIdentityOptions _options;
    private readonly ILogger<DirectorIdentityService>? _logger;
    private readonly string _dummyHash;

    public DirectorIdentityService(
        NpgsqlDataSource identity,
        IPasswordHasher hasher,
        TimeProvider clock,
        IDirectorContactDelivery delivery,
        DirectorIdentityOptions options,
        ILogger<DirectorIdentityService>? logger = null)
    {
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _delivery = delivery ?? throw new ArgumentNullException(nameof(delivery));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger;
        // Fixed dummy credential material so unknown contacts pay the same PBKDF2 cost as real ones.
        _dummyHash = _hasher.Hash("director-identity-timing-dummy");
    }

    internal static string? NormalizeContact(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string value = raw.Trim();
        if (value.Length > 254)
        {
            return null;
        }

        if (value.Contains('@'))
        {
            if (value.Any(char.IsWhiteSpace))
            {
                return null;
            }

            string lowered = value.ToLowerInvariant();
            int at = lowered.IndexOf('@');
            string domain = lowered[(at + 1)..];
            if (at <= 0 || at != lowered.LastIndexOf('@') || !domain.Contains('.', StringComparison.Ordinal)
                || domain[0] == '.' || domain[^1] == '.')
            {
                return null;
            }

            return lowered;
        }

        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c is not (' ' or '-' or '(' or ')'))
            {
                builder.Append(c);
            }
        }

        string phone = builder.ToString();
        string digits = phone.StartsWith('+') ? phone[1..] : phone;
        if (digits.Length is < 9 or > 15 || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        return phone;
    }

    public async Task<DirectorIdentityRegisterResult> RegisterAsync(
        string? fullName, string? contactRaw, string? password, string? sourceKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? contact = NormalizeContact(contactRaw);
        string name = fullName?.Trim() ?? string.Empty;
        if (name.Length is 0 or > 200 || contact is null || password is null || password.Length < 8)
        {
            throw Error("INVALID_INPUT", 422,
                "Full name, a valid contact and a password of at least 8 characters are required.");
        }

        DateTimeOffset now = Now();
        await AcquireRateLimitAsync("register", SourceSubject(sourceKey), _options.RegisterMaxPerHour, Hour, now, ct)
            .ConfigureAwait(false);
        await AcquireRateLimitAsync("code-send", ContactSubject(contact), _options.CodeSendMaxPerHour, Hour, now, ct)
            .ConfigureAwait(false);

        string passwordHash = _hasher.Hash(password);
        Guid? challengeIdToDeliver = null;
        string? codeToDeliver = null;
        await using (NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false))
        await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            await using NpgsqlCommand insert = Command(connection, tx, """
                INSERT INTO director.accounts (id, full_name, contact, password_hash, security_version, status, created_at)
                VALUES (@p1, @p2, @p3, @p4, 1, 'Pending', @p5)
                ON CONFLICT (contact) DO NOTHING
                RETURNING id;
                """, P("p1", Guid.NewGuid()), P("p2", name), P("p3", contact), P("p4", passwordHash), P("p5", now));
            object? insertedScalar = await insert.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (insertedScalar is Guid insertedId)
            {
                (Guid challengeId, string code) = await IssueChallengeAsync(
                    connection, tx, insertedId, contact, DirectorIdentityPurposes.Verify, now, ct).ConfigureAwait(false);
                await InsertOutboxAsync(connection, tx, "verify:" + challengeId.ToString("D", CultureInfo.InvariantCulture),
                    insertedId, "ContactVerification", now, ct).ConfigureAwait(false);
                await InsertEventAsync(connection, tx, insertedId, insertedId, "AccountRegistered", now, ct)
                    .ConfigureAwait(false);
                challengeIdToDeliver = challengeId;
                codeToDeliver = code;
            }
            else
            {
                // Uniform response & pending-secret protection (B4): never reveal whether the
                // contact is pending or already registered, and never overwrite full_name or
                // password_hash of an existing Pending account. Re-issue a verification code only
                // if the caller proves knowledge of the existing Pending secret.
                (Guid existingId, string existingStatus, bool existingVerified, string existingPasswordHash) =
                    await LoadAccountForRegistrationConflictAsync(connection, tx, contact, ct).ConfigureAwait(false);
                bool isPending = !existingVerified
                    && string.Equals(existingStatus, DirectorIdentityAccountStatuses.Pending, StringComparison.Ordinal);
                bool secretMatches = isPending
                    ? _hasher.Verify(password, existingPasswordHash)
                    : _hasher.Verify(password, _dummyHash);
                if (isPending && secretMatches)
                {
                    (Guid challengeId, string code) = await IssueChallengeAsync(
                        connection, tx, existingId, contact, DirectorIdentityPurposes.Verify, now, ct).ConfigureAwait(false);
                    await InsertOutboxAsync(connection, tx, "verify:" + challengeId.ToString("D", CultureInfo.InvariantCulture),
                        existingId, "ContactVerification", now, ct).ConfigureAwait(false);
                    challengeIdToDeliver = challengeId;
                    codeToDeliver = code;
                }
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        if (challengeIdToDeliver is { } issuedChallengeId && codeToDeliver is not null)
        {
            await DeliverOrInvalidateAsync(issuedChallengeId, contact, codeToDeliver, DirectorIdentityPurposes.Verify, ct)
                .ConfigureAwait(false);
        }

        return new DirectorIdentityRegisterResult(
            Accepted: true, DirectorIdentityAccountStatuses.Pending, Verified: false, contact);
    }

    public async Task<DirectorIdentityVerifyResult> VerifyAsync(
        string? contactRaw, string? codeRaw, string? sourceKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? contact = NormalizeContact(contactRaw);
        string code = codeRaw?.Trim() ?? string.Empty;
        DateTimeOffset now = Now();
        string subject = contact is null
            ? DirectorIdentityHashing.SubjectHash("contact-invalid:" + (contactRaw?.Trim().ToLowerInvariant() ?? string.Empty))
            : ContactSubject(contact);
        await AcquireRateLimitAsync("verify", subject, _options.VerifyMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        await AcquireRateLimitAsync("verify", SourceSubject(sourceKey), _options.VerifyMaxPerHour, Hour, now, ct)
            .ConfigureAwait(false);
        if (contact is null || code.Length is 0 or > 32)
        {
            throw InvalidCode();
        }

        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        ChallengeRow challenge = await LoadLatestChallengeAsync(
            connection, tx, contact, DirectorIdentityPurposes.Verify, now, code, ct).ConfigureAwait(false);
        (Guid accountId, _, _) = await LoadAccountForUpdateAsync(connection, tx, contact, ct).ConfigureAwait(false);
        if (challenge.DirectorId is Guid ownerId && ownerId != accountId)
        {
            await ConsumeChallengeAsync(connection, tx, challenge.Id, now, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            throw InvalidCode();
        }

        await using NpgsqlCommand update = Command(connection, tx, """
            UPDATE director.accounts SET verified_at = @p1, status = 'Active'
            WHERE id = @p2 AND verified_at IS NULL;
            """, P("p1", now), P("p2", accountId));
        await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await ConsumeChallengeAsync(connection, tx, challenge.Id, now, ct).ConfigureAwait(false);
        await InsertEventAsync(connection, tx, accountId, accountId, "AccountVerified", now, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorIdentityVerifyResult(accountId, true, DirectorIdentityAccountStatuses.Active);
    }

    public Task<DirectorIdentityLoginResult> LoginAsync(
        string? contactRaw, string? password, string? sourceKey, CancellationToken ct) =>
        LoginAsync(contactRaw, password, deviceKeyRaw: null, displayNameRaw: null, sourceKey, ct);

    public async Task<DirectorIdentityLoginResult> LoginAsync(
        string? contactRaw, string? password, string? deviceKeyRaw, string? displayNameRaw,
        string? sourceKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(password) && NormalizeContact(contactRaw) is null)
        {
            throw Error("INVALID_INPUT", 400, "Contact and password are required.");
        }

        if (string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(contactRaw))
        {
            throw Error("INVALID_INPUT", 400, "Contact and password are required.");
        }

        string? trimmedDisplayName = string.IsNullOrWhiteSpace(displayNameRaw) ? null : displayNameRaw.Trim();
        if (trimmedDisplayName is { Length: > 100 })
        {
            throw Error("INVALID_INPUT", 422, "Device display name must not exceed 100 characters.");
        }

        string effectiveDisplayName = trimmedDisplayName ?? "Personal Device";
        string contact = NormalizeContact(contactRaw)!;
        DateTimeOffset now = Now();
        await AcquireRateLimitAsync(
            "login", ContactSubject(contact) + ":" + SourceSubject(sourceKey),
            _options.LoginMaxPerWindow, TimeSpan.FromMinutes(_options.LoginWindowMinutes), now, ct)
            .ConfigureAwait(false);

        AccountRow? account = await LoadAccountByContactAsync(contact, ct).ConfigureAwait(false);
        bool passwordOk;
        if (account is null)
        {
            _ = _hasher.Verify(password, _dummyHash);
            passwordOk = false;
        }
        else
        {
            passwordOk = _hasher.Verify(password, account.PasswordHash);
        }

        if (!passwordOk || account is null)
        {
            throw InvalidCredentials();
        }

        if (account.VerifiedAt is null
            || !string.Equals(account.Status, DirectorIdentityAccountStatuses.Active, StringComparison.Ordinal))
        {
            throw Error("ACCOUNT_NOT_VERIFIED", 403, "The account contact must be verified before sign-in.");
        }

        if (_hasher.NeedsRehash(account.PasswordHash))
        {
            string upgraded = _hasher.Hash(password);
            await using NpgsqlConnection upgradeConnection = await OpenAsync(ct).ConfigureAwait(false);
            await using NpgsqlCommand upgrade = Command(upgradeConnection, null, """
                UPDATE director.accounts SET password_hash = @p1 WHERE id = @p2;
                """, P("p1", upgraded), P("p2", account.Id));
            await upgrade.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        string token = DirectorIdentityHashing.NewToken();
        string tokenHash = DirectorIdentityHashing.TokenHash(token);
        DateTimeOffset expiresAt = now.AddDays(_options.SessionLifetimeDays);
        Guid deviceId;
        string? issuedDeviceKey = null;
        string? suppliedDeviceKey = string.IsNullOrWhiteSpace(deviceKeyRaw) ? null : deviceKeyRaw.Trim();

        await using (NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false))
        await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            await using (NpgsqlCommand lockAccount = Command(connection, tx, """
                SELECT id FROM director.accounts WHERE id = @p1 FOR UPDATE;
                """, P("p1", account.Id)))
            await using (NpgsqlDataReader lockReader = await lockAccount.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                if (!await lockReader.ReadAsync(ct).ConfigureAwait(false))
                {
                    throw InvalidCredentials();
                }
            }

            if (suppliedDeviceKey is not null)
            {
                string suppliedHash = DirectorIdentityHashing.TokenHash(suppliedDeviceKey);
                string? deviceStatus = null;
                DateTimeOffset? deviceRevokedAt = null;
                Guid? foundDeviceId = null;
                await using (NpgsqlCommand findDevice = Command(connection, tx, """
                    SELECT id, status, revoked_at
                    FROM director.director_devices
                    WHERE key_hash = @p1 AND director_id = @p2
                    FOR UPDATE;
                    """, P("p1", suppliedHash), P("p2", account.Id)))
                await using (NpgsqlDataReader deviceReader = await findDevice.ExecuteReaderAsync(ct).ConfigureAwait(false))
                {
                    if (await deviceReader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        foundDeviceId = deviceReader.GetFieldValue<Guid>(0);
                        deviceStatus = deviceReader.GetFieldValue<string>(1);
                        deviceRevokedAt = deviceReader.IsDBNull(2) ? null : deviceReader.GetFieldValue<DateTimeOffset>(2);
                    }
                }

                if (foundDeviceId is null)
                {
                    throw Error("DEVICE_KEY_INVALID", 401, "The supplied device key is invalid.");
                }

                if (!string.Equals(deviceStatus, "Active", StringComparison.Ordinal) || deviceRevokedAt is not null)
                {
                    throw Error("DEVICE_REVOKED", 401, "This device has been revoked.");
                }

                deviceId = foundDeviceId.Value;
                await using NpgsqlCommand touchDevice = Command(connection, tx, """
                    UPDATE director.director_devices SET last_used_at = @p1
                    WHERE id = @p2 AND director_id = @p3;
                    """, P("p1", now), P("p2", deviceId), P("p3", account.Id));
                await touchDevice.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            else
            {
                long activeCount;
                await using (NpgsqlCommand countCommand = Command(connection, tx, """
                    SELECT count(*) FROM director.director_devices
                    WHERE director_id = @p1 AND status = 'Active' AND revoked_at IS NULL;
                    """, P("p1", account.Id)))
                {
                    object? scalar = await countCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    activeCount = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
                }

                if (activeCount >= _options.MaxActiveDevices)
                {
                    throw Error("DEVICE_LIMIT_REACHED", 409,
                        "The active device limit has been reached. Sign in from an existing device or replace a device with step-up verification.");
                }

                deviceId = Guid.NewGuid();
                issuedDeviceKey = DirectorIdentityHashing.NewToken();
                string keyHash = DirectorIdentityHashing.TokenHash(issuedDeviceKey);
                await using NpgsqlCommand insertDevice = Command(connection, tx, """
                    INSERT INTO director.director_devices (id, director_id, display_name, key_hash, status, created_at, last_used_at)
                    VALUES (@p1, @p2, @p3, @p4, 'Active', @p5, @p5);
                    """, P("p1", deviceId), P("p2", account.Id), P("p3", effectiveDisplayName), P("p4", keyHash), P("p5", now));
                await insertDevice.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                await InsertEventAsync(connection, tx, account.Id, deviceId, "DeviceRegistered", now, ct)
                    .ConfigureAwait(false);
            }

            await using NpgsqlCommand insert = Command(connection, tx, """
                INSERT INTO director.director_sessions
                    (id, director_id, token_hash, security_version, device_id, created_at, expires_at, last_used_at)
                VALUES (@p1, @p2, @p3, @p4, @p5, @p6, @p7, @p6);
                """, P("p1", Guid.NewGuid()), P("p2", account.Id), P("p3", tokenHash),
                P("p4", account.SecurityVersion), P("p5", deviceId), P("p6", now), P("p7", expiresAt));
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await InsertEventAsync(connection, tx, account.Id, account.Id, "DirectorLoggedIn", now, ct)
                .ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        return new DirectorIdentityLoginResult(token, account.Id, expiresAt, account.Status, deviceId, issuedDeviceKey);
    }

    /// <summary>
    /// Starts contact-code recovery. The response is deliberately identical whether or not the
    /// contact is registered (V26 anti-enumeration): unknown contacts simply receive no code.
    /// </summary>
    public async Task StartRecoveryAsync(string? contactRaw, string? sourceKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? contact = NormalizeContact(contactRaw);
        DateTimeOffset now = Now();
        string contactKey = contact ?? ("invalid:" + (contactRaw?.Trim().ToLowerInvariant() ?? string.Empty));
        await AcquireRateLimitAsync("recovery-start", ContactSubject(contactKey),
            _options.RecoveryStartMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        await AcquireRateLimitAsync("recovery-start", SourceSubject(sourceKey),
            _options.RecoveryStartMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        await AcquireRateLimitAsync("code-send", ContactSubject(contactKey),
            _options.CodeSendMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        if (contact is null)
        {
            return;
        }

        AccountRow? account = await LoadAccountByContactAsync(contact, ct).ConfigureAwait(false);
        if (account is null || account.VerifiedAt is null
            || !string.Equals(account.Status, DirectorIdentityAccountStatuses.Active, StringComparison.Ordinal))
        {
            return;
        }

        Guid challengeId;
        string code;
        await using (NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false))
        await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            (challengeId, code) = await IssueChallengeAsync(
                connection, tx, account.Id, contact, DirectorIdentityPurposes.Recovery, now, ct).ConfigureAwait(false);
            await InsertOutboxAsync(connection, tx, "recovery:" + challengeId.ToString("D", CultureInfo.InvariantCulture),
                account.Id, "AccountRecovery", now, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await DeliverOrInvalidateAsync(challengeId, contact, code, DirectorIdentityPurposes.Recovery, ct)
                .ConfigureAwait(false);
        }
        catch (DirectorIdentityDeliveryUnavailableException)
        {
            // Fail closed and stay generic: the caller must not learn whether the contact exists.
            if (_logger is not null)
            {
                LogRecoveryDeliveryUnavailable(_logger, null);
            }
        }
    }

    /// <summary>
    /// Completes recovery: sets the new password, bumps <c>security_version</c> and revokes every
    /// existing personal session, so all pre-recovery sessions stop working immediately.
    /// </summary>
    public async Task<long> CompleteRecoveryAsync(
        string? contactRaw, string? codeRaw, string? newPassword, string? sourceKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (newPassword is null || newPassword.Length < 8)
        {
            throw Error("INVALID_INPUT", 422, "A new password of at least 8 characters is required.");
        }

        string? contact = NormalizeContact(contactRaw);
        string code = codeRaw?.Trim() ?? string.Empty;
        DateTimeOffset now = Now();
        string subject = contact is null
            ? DirectorIdentityHashing.SubjectHash("contact-invalid:" + (contactRaw?.Trim().ToLowerInvariant() ?? string.Empty))
            : ContactSubject(contact);
        await AcquireRateLimitAsync("recovery-complete", subject,
            _options.RecoveryCompleteMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        await AcquireRateLimitAsync("recovery-complete", SourceSubject(sourceKey),
            _options.RecoveryCompleteMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        if (contact is null || code.Length is 0 or > 32)
        {
            throw InvalidCode();
        }

        string newHash = _hasher.Hash(newPassword);
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        ChallengeRow challenge = await LoadLatestChallengeAsync(
            connection, tx, contact, DirectorIdentityPurposes.Recovery, now, code, ct).ConfigureAwait(false);
        (Guid accountId, string status, bool verified) = await LoadAccountForUpdateAsync(connection, tx, contact, ct)
            .ConfigureAwait(false);
        if (!verified || !string.Equals(status, DirectorIdentityAccountStatuses.Active, StringComparison.Ordinal)
            || (challenge.DirectorId is Guid ownerId && ownerId != accountId))
        {
            await ConsumeChallengeAsync(connection, tx, challenge.Id, now, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            throw InvalidCode();
        }

        long newVersion;
        await using (NpgsqlCommand update = Command(connection, tx, """
            UPDATE director.accounts
            SET password_hash = @p1, security_version = security_version + 1
            WHERE id = @p2
            RETURNING security_version;
            """, P("p1", newHash), P("p2", accountId)))
        {
            object? scalar = await update.ExecuteScalarAsync(ct).ConfigureAwait(false);
            newVersion = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }

        await ConsumeChallengeAsync(connection, tx, challenge.Id, now, ct).ConfigureAwait(false);
        await using (NpgsqlCommand invalidateRest = Command(connection, tx, """
            UPDATE director.contact_challenges SET consumed_at = @p1
            WHERE contact = @p2 AND consumed_at IS NULL;
            """, P("p1", now), P("p2", contact)))
        {
            await invalidateRest.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (NpgsqlCommand revokeSessions = Command(connection, tx, """
            UPDATE director.director_sessions SET revoked_at = @p1
            WHERE director_id = @p2 AND revoked_at IS NULL;
            UPDATE director.director_devices SET status = 'Revoked', revoked_at = @p1
            WHERE director_id = @p2 AND status = 'Active';
            """, P("p1", now), P("p2", accountId)))
        {
            await revokeSessions.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await RevokeSchoolSessionBindingsForDirectorAsync(connection, tx, accountId, ct).ConfigureAwait(false);

        await InsertEventAsync(connection, tx, accountId, accountId, "RecoveryCompleted", now, ct)
            .ConfigureAwait(false);
        await InsertOutboxAsync(connection, tx, "recovery-complete:" + challenge.Id.ToString("D", CultureInfo.InvariantCulture),
            accountId, "SecurityChanged", now, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return newVersion;
    }

    /// <summary>
    /// Records a manual-recovery request for owner review (platform side). The owner never chooses
    /// the director's password: approval later issues a normal short-lived Recovery challenge.
    /// Response shape is identical for unknown contacts.
    /// </summary>
    public async Task RequestManualRecoveryAsync(string? contactRaw, string? sourceKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? contact = NormalizeContact(contactRaw);
        DateTimeOffset now = Now();
        string contactKey = contact ?? ("invalid:" + (contactRaw?.Trim().ToLowerInvariant() ?? string.Empty));
        await AcquireRateLimitAsync("recovery-manual", ContactSubject(contactKey),
            _options.ManualRecoveryMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        await AcquireRateLimitAsync("recovery-manual", SourceSubject(sourceKey),
            _options.ManualRecoveryMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        if (contact is null)
        {
            return;
        }

        AccountRow? account = await LoadAccountByContactAsync(contact, ct).ConfigureAwait(false);
        if (account is null)
        {
            return;
        }

        Guid requestId = Guid.NewGuid();
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (NpgsqlCommand insert = Command(connection, tx, """
            INSERT INTO director.recovery_requests (id, director_id, contact, kind, status, created_at)
            VALUES (@p1, @p2, @p3, 'Manual', 'Pending', @p4);
            """, P("p1", requestId), P("p2", account.Id), P("p3", contact), P("p4", now)))
        {
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await InsertOutboxAsync(connection, tx, "manual-recovery:" + requestId.ToString("D", CultureInfo.InvariantCulture),
            account.Id, "ManualRecoveryRequested", now, ct).ConfigureAwait(false);
        await InsertEventAsync(connection, tx, account.Id, requestId, "ManualRecoveryRequested", now, ct)
            .ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<DirectorIdentityMeResponse> GetMeAsync(Guid directorId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(connection, null, """
            SELECT a.id, a.full_name, a.contact, a.verified_at, a.status, a.security_version, a.created_at,
                   (SELECT count(*) FROM director.director_devices d
                    WHERE d.director_id = a.id AND d.status = 'Active')
            FROM director.accounts a WHERE a.id = @p1;
            """, P("p1", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw Error("ACCOUNT_NOT_FOUND", 404, "Account not found.");
        }

        return new DirectorIdentityMeResponse(
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<string>(1),
            reader.GetFieldValue<string>(2),
            !reader.IsDBNull(3),
            reader.GetFieldValue<string>(4),
            reader.GetFieldValue<long>(5),
            reader.GetFieldValue<DateTimeOffset>(6),
            checked((int)reader.GetFieldValue<long>(7)));
    }

    public async Task<IReadOnlyList<DirectorIdentityDeviceResponse>> ListDevicesAsync(Guid directorId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var devices = new List<DirectorIdentityDeviceResponse>();
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(connection, null, """
            SELECT id, display_name, status, created_at, last_used_at
            FROM director.director_devices
            WHERE director_id = @p1
            ORDER BY created_at, id;
            """, P("p1", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            devices.Add(new DirectorIdentityDeviceResponse(
                reader.GetFieldValue<Guid>(0),
                reader.GetFieldValue<string>(1),
                reader.GetFieldValue<string>(2),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4)));
        }

        return devices;
    }

    /// <summary>Sends a fresh step-up code to the authenticated director's own contact.</summary>
    public async Task StartDeviceStepUpAsync(Guid directorId, string? sourceKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        DateTimeOffset now = Now();
        await AcquireRateLimitAsync("code-send", DirectorSubject(directorId),
            _options.CodeSendMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        await AcquireRateLimitAsync("stepup-start", SourceSubject(sourceKey),
            _options.CodeSendMaxPerHour, Hour, now, ct).ConfigureAwait(false);

        AccountRow? account = await LoadAccountByIdAsync(directorId, ct).ConfigureAwait(false);
        if (account is null)
        {
            throw Error("ACCOUNT_NOT_FOUND", 404, "Account not found.");
        }

        Guid challengeId;
        string code;
        await using (NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false))
        await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            (challengeId, code) = await IssueChallengeAsync(
                connection, tx, directorId, account.Contact, DirectorIdentityPurposes.StepUp, now, ct)
                .ConfigureAwait(false);
            await InsertOutboxAsync(connection, tx, "stepup:" + challengeId.ToString("D", CultureInfo.InvariantCulture),
                directorId, "DeviceStepUp", now, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        await DeliverOrInvalidateAsync(challengeId, account.Contact, code, DirectorIdentityPurposes.StepUp, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Registers a personal device. At most <see cref="DirectorIdentityOptions.MaxActiveDevices"/>
    /// devices may be active: registering beyond that limit requires a fresh step-up code plus the
    /// id of the device being replaced in the same operation, so the active count never exceeds the
    /// limit (V04). The raw device key is returned exactly once; only its hash is stored.
    /// </summary>
    public async Task<DirectorIdentityDeviceRegistration> RegisterDeviceAsync(
        Guid directorId, string? displayNameRaw, string? stepUpCodeRaw, Guid? revokeDeviceId,
        string? sourceKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string displayName = displayNameRaw?.Trim() ?? string.Empty;
        if (displayName.Length is 0 or > 100)
        {
            throw Error("INVALID_INPUT", 422, "A device display name is required.");
        }

        DateTimeOffset now = Now();
        await AcquireRateLimitAsync("device-register", DirectorSubject(directorId),
            _options.DeviceRegisterMaxPerHour, Hour, now, ct).ConfigureAwait(false);
        await AcquireRateLimitAsync("device-register", SourceSubject(sourceKey),
            _options.DeviceRegisterMaxPerHour, Hour, now, ct).ConfigureAwait(false);

        string rawKey = DirectorIdentityHashing.NewToken();
        string keyHash = DirectorIdentityHashing.TokenHash(rawKey);
        var deviceId = Guid.NewGuid();
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        {
            await using (NpgsqlCommand lockAccount = Command(connection, tx, """
                SELECT id FROM director.accounts WHERE id = @p1 FOR UPDATE;
                """, P("p1", directorId)))
            await using (NpgsqlDataReader lockReader = await lockAccount.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                if (!await lockReader.ReadAsync(ct).ConfigureAwait(false))
                {
                    throw Error("ACCOUNT_NOT_FOUND", 404, "Account not found.");
                }
            }

            long activeCount;
            await using (NpgsqlCommand countCommand = Command(connection, tx, """
                SELECT count(*) FROM director.director_devices
                WHERE director_id = @p1 AND status = 'Active' AND revoked_at IS NULL;
                """, P("p1", directorId)))
            {
                object? scalar = await countCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
                activeCount = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
            }

            if (activeCount >= _options.MaxActiveDevices)
            {
                if (revokeDeviceId is null)
                {
                    throw Error("DEVICE_LIMIT_REACHED", 409,
                        "The active device limit has been reached. Revoke a device or replace one with step-up verification.");
                }

                if (string.IsNullOrWhiteSpace(stepUpCodeRaw))
                {
                    throw Error("STEP_UP_REQUIRED", 409, "Step-up verification is required to replace a device.");
                }

                await EnsureActiveDeviceExistsForUpdateAsync(connection, tx, directorId, revokeDeviceId.Value, ct)
                    .ConfigureAwait(false);
                string stepUpContact = await LoadContactForUpdateAsync(connection, tx, directorId, ct)
                    .ConfigureAwait(false);
                _ = await LoadLatestStepUpChallengeAsync(
                    connection, tx, directorId, stepUpContact, now, stepUpCodeRaw.Trim(), ct).ConfigureAwait(false);
                int revoked = await RevokeDeviceRowAsync(connection, tx, directorId, revokeDeviceId.Value, now, ct)
                    .ConfigureAwait(false);
                if (revoked == 0)
                {
                    throw Error("DEVICE_NOT_FOUND", 404, "Device not found.");
                }

                await InsertEventAsync(connection, tx, directorId, revokeDeviceId.Value, "DeviceRevoked", now, ct)
                    .ConfigureAwait(false);
            }
            else if (revokeDeviceId is not null)
            {
                int revoked = await RevokeDeviceRowAsync(connection, tx, directorId, revokeDeviceId.Value, now, ct)
                    .ConfigureAwait(false);
                if (revoked == 0)
                {
                    throw Error("DEVICE_NOT_FOUND", 404, "Device not found.");
                }

                await InsertEventAsync(connection, tx, directorId, revokeDeviceId.Value, "DeviceRevoked", now, ct)
                    .ConfigureAwait(false);
            }

            await using NpgsqlCommand insert = Command(connection, tx, """
                INSERT INTO director.director_devices (id, director_id, display_name, key_hash, status, created_at)
                VALUES (@p1, @p2, @p3, @p4, 'Active', @p5);
                """, P("p1", deviceId), P("p2", directorId), P("p3", displayName), P("p4", keyHash), P("p5", now));
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await InsertEventAsync(connection, tx, directorId, deviceId, "DeviceRegistered", now, ct)
                .ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        return new DirectorIdentityDeviceRegistration(deviceId, displayName, "Active", rawKey, now);
    }

    /// <summary>
    /// Revokes one owned device. This never touches the personal account, its sessions' owner, or
    /// any entitlement/license state.
    /// </summary>
    public async Task<DirectorIdentityDeviceResponse> RevokeDeviceAsync(Guid directorId, Guid deviceId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        DateTimeOffset now = Now();
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (NpgsqlCommand lockAccount = Command(connection, tx, """
            SELECT id FROM director.accounts WHERE id = @p1 FOR UPDATE;
            """, P("p1", directorId)))
        await using (NpgsqlDataReader lockReader = await lockAccount.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await lockReader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw Error("DEVICE_NOT_FOUND", 404, "Device not found.");
            }
        }

        string status;
        DateTimeOffset createdAt;
        DateTimeOffset? lastUsedAt;
        string displayName;
        await using (NpgsqlCommand load = Command(connection, tx, """
            SELECT display_name, status, created_at, last_used_at
            FROM director.director_devices
            WHERE id = @p1 AND director_id = @p2 FOR UPDATE;
            """, P("p1", deviceId), P("p2", directorId)))
        await using (NpgsqlDataReader reader = await load.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw Error("DEVICE_NOT_FOUND", 404, "Device not found.");
            }

            displayName = reader.GetFieldValue<string>(0);
            status = reader.GetFieldValue<string>(1);
            createdAt = reader.GetFieldValue<DateTimeOffset>(2);
            lastUsedAt = reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3);
        }

        if (string.Equals(status, "Active", StringComparison.Ordinal))
        {
            _ = await RevokeDeviceRowAsync(connection, tx, directorId, deviceId, now, ct).ConfigureAwait(false);
            await InsertEventAsync(connection, tx, directorId, deviceId, "DeviceRevoked", now, ct)
                .ConfigureAwait(false);
            status = "Revoked";
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorIdentityDeviceResponse(deviceId, displayName, status, createdAt, lastUsedAt);
    }

    /// <summary>
    /// Requests account closure after fresh password proof. Closure stays pending while the director
    /// still holds an unsettled assignment; this unit never deletes the account or any school data.
    /// </summary>
    public async Task<DirectorIdentityClosureResult> RequestClosureAsync(
        Guid directorId, string? password, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(password))
        {
            throw Error("INVALID_INPUT", 400, "Password is required.");
        }

        AccountRow? account = await LoadAccountByIdAsync(directorId, ct).ConfigureAwait(false);
        if (account is null)
        {
            _ = _hasher.Verify(password, _dummyHash);
            throw InvalidCredentials();
        }

        if (!_hasher.Verify(password, account.PasswordHash))
        {
            throw InvalidCredentials();
        }

        if (string.Equals(account.Status, DirectorIdentityAccountStatuses.Closed, StringComparison.Ordinal))
        {
            throw Error("ACCOUNT_ALREADY_CLOSED", 409, "The account is already closed.");
        }

        DateTimeOffset now = Now();
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (NpgsqlCommand lockAccount = Command(connection, tx, """
            SELECT id FROM director.accounts WHERE id = @p1 FOR UPDATE;
            """, P("p1", directorId)))
        await using (NpgsqlDataReader lockReader = await lockAccount.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await lockReader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw Error("ACCOUNT_NOT_FOUND", 404, "Account not found.");
            }
        }

        DirectorIdentityClosureResult? existing = await LoadOpenClosureAsync(connection, tx, directorId, ct)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return existing;
        }

        long unsettled;
        await using (NpgsqlCommand countCommand = Command(connection, tx, """
            SELECT count(*) FROM director.assignments
            WHERE director_id = @p1 AND status NOT IN ('Ended', 'Rejected', 'Revoked', 'Completed');
            """, P("p1", directorId)))
        {
            object? scalar = await countCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
            unsettled = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }

        string status = unsettled > 0 ? "PendingAssignmentSettlement" : "ReadyToClose";
        var closureId = Guid.NewGuid();
        await using (NpgsqlCommand insert = Command(connection, tx, """
            INSERT INTO director.account_closures (id, director_id, status, requested_at)
            VALUES (@p1, @p2, @p3, @p4);
            """, P("p1", closureId), P("p2", directorId), P("p3", status), P("p4", now)))
        {
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await InsertEventAsync(connection, tx, directorId, closureId, "AccountClosureRequested", now, ct)
            .ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorIdentityClosureResult(closureId, status, now, null);
    }

    public async Task<DirectorIdentityClosureResult> GetClosureAsync(Guid directorId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(connection, null, """
            SELECT id, status, requested_at, resolved_at
            FROM director.account_closures
            WHERE director_id = @p1
            ORDER BY requested_at DESC, id DESC
            LIMIT 1;
            """, P("p1", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw Error("CLOSURE_NOT_FOUND", 404, "No closure request was found.");
        }

        return new DirectorIdentityClosureResult(
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<string>(1),
            reader.GetFieldValue<DateTimeOffset>(2),
            reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3));
    }

    public async Task RevokeSessionTokenAsync(string token, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }

        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(connection, null, """
            UPDATE director.director_sessions SET revoked_at = @p1
            WHERE token_hash = @p2 AND revoked_at IS NULL;
            """, P("p1", Now()), P("p2", DirectorIdentityHashing.TokenHash(token.Trim())));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private DateTimeOffset Now() => _clock.GetUtcNow().ToUniversalTime();

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct) =>
        await _identity.OpenConnectionAsync(ct).ConfigureAwait(false);

    private static NpgsqlCommand Command(
        NpgsqlConnection connection, NpgsqlTransaction? tx, string sql, params NpgsqlParameter[] parameters)
    {
        var command = new NpgsqlCommand(sql, connection, tx);
        command.Parameters.AddRange(parameters);
        return command;
    }

    private static NpgsqlParameter P(string name, object? value) => new(name, value ?? DBNull.Value);

    private static DirectorIdentityHttpException Error(
        string code, int status, string message, TimeSpan? retryAfter = null) => new(code, status, message, retryAfter);

    private static DirectorIdentityHttpException InvalidCredentials() =>
        Error("INVALID_CREDENTIALS", 401, "Invalid contact or password.");

    private static DirectorIdentityHttpException InvalidCode() =>
        Error("INVALID_CODE", 401, "The code is invalid or expired.");

    private static string SourceSubject(string? sourceKey) =>
        DirectorIdentityHashing.SubjectHash(
            "source:" + (string.IsNullOrWhiteSpace(sourceKey) ? "unknown" : sourceKey.Trim()));

    private static string ContactSubject(string contact) =>
        DirectorIdentityHashing.SubjectHash("contact:" + contact);

    private static string DirectorSubject(Guid directorId) =>
        DirectorIdentityHashing.SubjectHash("director:" + directorId.ToString("D", CultureInfo.InvariantCulture));

    private static DateTimeOffset WindowStart(DateTimeOffset now, TimeSpan window)
    {
        long ticks = now.UtcTicks - (now.UtcTicks % window.Ticks);
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    /// <summary>
    /// Durable fixed-window quota. The increment and its commit happen on their own connection so a
    /// failed business transaction can never roll the counter back and reopen brute-force room.
    /// </summary>
    private async Task AcquireRateLimitAsync(
        string bucket, string subjectKey, int limit, TimeSpan window, DateTimeOffset now, CancellationToken ct)
    {
        if (limit <= 0)
        {
            return;
        }

        DateTimeOffset windowStart = WindowStart(now, window);
        long count;
        await using (NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false))
        await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            await using NpgsqlCommand command = Command(connection, tx, """
                INSERT INTO director.identity_rate_limits (bucket, subject_key, window_start, attempt_count)
                VALUES (@p1, @p2, @p3, 1)
                ON CONFLICT (bucket, subject_key, window_start)
                DO UPDATE SET attempt_count = director.identity_rate_limits.attempt_count + 1
                RETURNING attempt_count;
                """, P("p1", bucket), P("p2", subjectKey), P("p3", windowStart));
            object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            count = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        if (count > limit)
        {
            TimeSpan retryAfter = windowStart.Add(window) - now;
            if (retryAfter < TimeSpan.FromSeconds(1))
            {
                retryAfter = TimeSpan.FromSeconds(1);
            }

            throw Error("RATE_LIMITED", 429, "Too many attempts. Try again later.", retryAfter);
        }
    }

    private async Task<(Guid ChallengeId, string Code)> IssueChallengeAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid? directorId, string contact,
        string purpose, DateTimeOffset now, CancellationToken ct)
    {
        await using (NpgsqlCommand invalidate = Command(connection, tx, """
            UPDATE director.contact_challenges SET consumed_at = @p1
            WHERE contact = @p2 AND purpose = @p3 AND consumed_at IS NULL;
            """, P("p1", now), P("p2", contact), P("p3", purpose)))
        {
            await invalidate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        string code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var challengeId = Guid.NewGuid();
        DateTimeOffset expiresAt = now.AddMinutes(_options.CodeLifetimeMinutes);
        await using NpgsqlCommand insert = Command(connection, tx, """
            INSERT INTO director.contact_challenges
                (id, director_id, contact, purpose, code_hash, attempts, max_attempts, created_at, expires_at)
            VALUES (@p1, @p2, @p3, @p4, @p5, 0, @p6, @p7, @p8);
            """,
            P("p1", challengeId), P("p2", directorId), P("p3", contact), P("p4", purpose),
            P("p5", DirectorIdentityHashing.CodeHash(purpose, contact, code)),
            P("p6", _options.MaxCodeAttempts), P("p7", now), P("p8", expiresAt));
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return (challengeId, code);
    }

    private static async Task InsertOutboxAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, string dedupKey, Guid recipientId,
        string kind, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, tx, """
            INSERT INTO director.outbox (id, dedup_key, recipient_id, kind, due_at, attempts)
            VALUES (@p1, @p2, @p3, @p4, @p5, 0)
            ON CONFLICT (dedup_key) DO NOTHING;
            """, P("p1", Guid.NewGuid()), P("p2", dedupKey), P("p3", recipientId), P("p4", kind), P("p5", now));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertEventAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid actorId, Guid resourceId,
        string kind, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, tx, """
            INSERT INTO director.events (id, actor_id, resource_id, kind, occurred_at)
            VALUES (@p1, @p2, @p3, @p4, @p5);
            """, P("p1", Guid.NewGuid()), P("p2", actorId), P("p3", resourceId), P("p4", kind), P("p5", now));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task DeliverOrInvalidateAsync(
        Guid challengeId, string contact, string code, string purpose, CancellationToken ct)
    {
        try
        {
            await _delivery.DeliverCodeAsync(contact, code, purpose, ct).ConfigureAwait(false);
        }
        catch (DirectorIdentityDeliveryUnavailableException)
        {
            await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
            await using NpgsqlCommand command = Command(connection, null, """
                UPDATE director.contact_challenges SET consumed_at = @p1
                WHERE id = @p2 AND consumed_at IS NULL;
                """, P("p1", Now()), P("p2", challengeId));
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    private sealed record AccountRow(
        Guid Id, string Contact, string PasswordHash, string Status, DateTimeOffset? VerifiedAt, long SecurityVersion);

    private sealed record ChallengeRow(Guid Id, Guid? DirectorId);

    private async Task<AccountRow?> LoadAccountByContactAsync(string contact, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(connection, null, """
            SELECT id, contact, password_hash, status, verified_at, security_version
            FROM director.accounts WHERE contact = @p1;
            """, P("p1", contact));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadAccount(reader) : null;
    }

    private async Task<AccountRow?> LoadAccountByIdAsync(Guid directorId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = Command(connection, null, """
            SELECT id, contact, password_hash, status, verified_at, security_version
            FROM director.accounts WHERE id = @p1;
            """, P("p1", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadAccount(reader) : null;
    }

    private static AccountRow ReadAccount(NpgsqlDataReader reader) => new(
        reader.GetFieldValue<Guid>(0),
        reader.GetFieldValue<string>(1),
        reader.GetFieldValue<string>(2),
        reader.GetFieldValue<string>(3),
        reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
        reader.GetFieldValue<long>(5));

    private static async Task<(Guid Id, string Status, bool Verified, string PasswordHash)>
        LoadAccountForRegistrationConflictAsync(
            NpgsqlConnection connection, NpgsqlTransaction tx, string contact, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, tx, """
            SELECT id, status, verified_at, password_hash FROM director.accounts
            WHERE contact = @p1 FOR UPDATE;
            """, P("p1", contact));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw InvalidCredentials();
        }

        return (
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<string>(1),
            !reader.IsDBNull(2),
            reader.GetFieldValue<string>(3));
    }

    private static async Task<(Guid Id, string Status, bool Verified)> LoadAccountForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, string contact, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, tx, """
            SELECT id, status, verified_at FROM director.accounts
            WHERE contact = @p1 FOR UPDATE;
            """, P("p1", contact));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw InvalidCode();
        }

        return (reader.GetFieldValue<Guid>(0), reader.GetFieldValue<string>(1), !reader.IsDBNull(2));
    }

    private static async Task<string> LoadContactForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, tx, """
            SELECT contact FROM director.accounts WHERE id = @p1 FOR UPDATE;
            """, P("p1", directorId));
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar as string ?? throw Error("ACCOUNT_NOT_FOUND", 404, "Account not found.");
    }

    /// <summary>
    /// Loads the latest unconsumed challenge for contact+purpose and verifies the supplied code.
    /// Mismatch/expiry/exhaustion paths commit their attempt bookkeeping before throwing the
    /// generic invalid-code error, so failed attempts are never rolled back.
    /// </summary>
    private static async Task<ChallengeRow> LoadLatestChallengeAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, string contact, string purpose,
        DateTimeOffset now, string code, CancellationToken ct)
    {
        Guid challengeId;
        Guid? directorId;
        string expectedHash;
        int attempts;
        int maxAttempts;
        DateTimeOffset expiresAt;
        await using (NpgsqlCommand command = Command(connection, tx, """
            SELECT id, director_id, code_hash, attempts, max_attempts, expires_at
            FROM director.contact_challenges
            WHERE contact = @p1 AND purpose = @p2 AND consumed_at IS NULL
            ORDER BY created_at DESC, id DESC
            LIMIT 1 FOR UPDATE;
            """, P("p1", contact), P("p2", purpose)))
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw InvalidCode();
            }

            challengeId = reader.GetFieldValue<Guid>(0);
            directorId = reader.IsDBNull(1) ? null : reader.GetFieldValue<Guid>(1);
            expectedHash = reader.GetFieldValue<string>(2);
            attempts = reader.GetFieldValue<int>(3);
            maxAttempts = reader.GetFieldValue<int>(4);
            expiresAt = reader.GetFieldValue<DateTimeOffset>(5);
        }

        if (now >= expiresAt || attempts >= maxAttempts)
        {
            await ConsumeChallengeAsync(connection, tx, challengeId, now, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            throw InvalidCode();
        }

        string suppliedHash = DirectorIdentityHashing.CodeHash(purpose, contact, code);
        bool match = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(suppliedHash), Encoding.UTF8.GetBytes(expectedHash));
        if (!match)
        {
            int nextAttempts = attempts + 1;
            await using NpgsqlCommand update = Command(connection, tx, """
                UPDATE director.contact_challenges
                SET attempts = @p1, consumed_at = CASE WHEN @p1 >= @p2 THEN @p3 ELSE consumed_at END
                WHERE id = @p4;
                """, P("p1", nextAttempts), P("p2", maxAttempts), P("p3", now), P("p4", challengeId));
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            throw InvalidCode();
        }

        return new ChallengeRow(challengeId, directorId);
    }

    private static async Task<ChallengeRow> LoadLatestStepUpChallengeAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid directorId, string contact,
        DateTimeOffset now, string code, CancellationToken ct)
    {
        Guid challengeId;
        string expectedHash;
        int attempts;
        int maxAttempts;
        DateTimeOffset expiresAt;
        await using (NpgsqlCommand command = Command(connection, tx, """
            SELECT id, code_hash, attempts, max_attempts, expires_at
            FROM director.contact_challenges
            WHERE director_id = @p1 AND purpose = 'StepUp' AND consumed_at IS NULL
            ORDER BY created_at DESC, id DESC
            LIMIT 1 FOR UPDATE;
            """, P("p1", directorId)))
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw InvalidCode();
            }

            challengeId = reader.GetFieldValue<Guid>(0);
            expectedHash = reader.GetFieldValue<string>(1);
            attempts = reader.GetFieldValue<int>(2);
            maxAttempts = reader.GetFieldValue<int>(3);
            expiresAt = reader.GetFieldValue<DateTimeOffset>(4);
        }

        if (now >= expiresAt || attempts >= maxAttempts)
        {
            await ConsumeChallengeAsync(connection, tx, challengeId, now, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            throw InvalidCode();
        }

        string suppliedHash = DirectorIdentityHashing.CodeHash(DirectorIdentityPurposes.StepUp, contact, code);
        bool match = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(suppliedHash), Encoding.UTF8.GetBytes(expectedHash));
        if (!match)
        {
            int nextAttempts = attempts + 1;
            await using NpgsqlCommand update = Command(connection, tx, """
                UPDATE director.contact_challenges
                SET attempts = @p1, consumed_at = CASE WHEN @p1 >= @p2 THEN @p3 ELSE consumed_at END
                WHERE id = @p4;
                """, P("p1", nextAttempts), P("p2", maxAttempts), P("p3", now), P("p4", challengeId));
            await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            throw InvalidCode();
        }

        await ConsumeChallengeAsync(connection, tx, challengeId, now, ct).ConfigureAwait(false);
        return new ChallengeRow(challengeId, directorId);
    }

    private static async Task ConsumeChallengeAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid challengeId, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, tx, """
            UPDATE director.contact_challenges SET consumed_at = @p1
            WHERE id = @p2 AND consumed_at IS NULL;
            """, P("p1", now), P("p2", challengeId));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task EnsureActiveDeviceExistsForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid directorId, Guid deviceId, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, tx, """
            SELECT id FROM director.director_devices
            WHERE id = @p1 AND director_id = @p2 AND status = 'Active' AND revoked_at IS NULL
            FOR UPDATE;
            """, P("p1", deviceId), P("p2", directorId));
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (scalar is not Guid)
        {
            throw Error("DEVICE_NOT_FOUND", 404, "Device not found.");
        }
    }

    private static async Task<int> RevokeDeviceRowAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid directorId, Guid deviceId,
        DateTimeOffset now, CancellationToken ct)
    {
        await using (NpgsqlCommand revokeSessions = Command(connection, tx, """
            UPDATE director.director_sessions SET revoked_at = @p1
            WHERE device_id = @p2 AND director_id = @p3 AND revoked_at IS NULL;
            """, P("p1", now), P("p2", deviceId), P("p3", directorId)))
        {
            await revokeSessions.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await RevokeSchoolSessionBindingsForDeviceAsync(connection, tx, directorId, deviceId, ct)
            .ConfigureAwait(false);

        await using NpgsqlCommand revoke = Command(connection, tx, """
            UPDATE director.director_devices
            SET status = 'Revoked', revoked_at = @p1
            WHERE id = @p2 AND director_id = @p3 AND status = 'Active';
            """, P("p1", now), P("p2", deviceId), P("p3", directorId));
        return await revoke.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task RevokeSchoolSessionBindingsForDeviceAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid directorId, Guid deviceId, CancellationToken ct)
    {
        if (!await HasSchoolSessionBindingsTableAsync(connection, tx, ct).ConfigureAwait(false))
        {
            return;
        }

        await using NpgsqlCommand deleteBindings = Command(connection, tx, """
            DELETE FROM director.school_session_bindings
            WHERE device_id = @p1 AND director_id = @p2;
            """, P("p1", deviceId), P("p2", directorId));
        await deleteBindings.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task RevokeSchoolSessionBindingsForDirectorAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid directorId, CancellationToken ct)
    {
        if (!await HasSchoolSessionBindingsTableAsync(connection, tx, ct).ConfigureAwait(false))
        {
            return;
        }

        await using NpgsqlCommand deleteBindings = Command(connection, tx, """
            DELETE FROM director.school_session_bindings
            WHERE director_id = @p1;
            """, P("p1", directorId));
        await deleteBindings.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> HasSchoolSessionBindingsTableAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using NpgsqlCommand exists = Command(connection, tx, """
            SELECT to_regclass('director.school_session_bindings') IS NOT NULL;
            """);
        return await exists.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }

    private static async Task<DirectorIdentityClosureResult?> LoadOpenClosureAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, Guid directorId, CancellationToken ct)
    {
        await using NpgsqlCommand command = Command(connection, tx, """
            SELECT id, status, requested_at, resolved_at
            FROM director.account_closures
            WHERE director_id = @p1 AND status IN ('PendingAssignmentSettlement', 'ReadyToClose')
            ORDER BY requested_at DESC, id DESC
            LIMIT 1 FOR UPDATE;
            """, P("p1", directorId));
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new DirectorIdentityClosureResult(
            reader.GetFieldValue<Guid>(0),
            reader.GetFieldValue<string>(1),
            reader.GetFieldValue<DateTimeOffset>(2),
            reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3));
    }
}
