using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Pencil2.Application.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Security;

namespace Pencil2.Server.Persistence;

/// <summary>
/// Durable EF Core-backed <see cref="IOpaqueSessionStore"/> issuing 256-bit base64url opaque tokens
/// and persisting only SHA-256 hex digests, per-user login generations, and UTC ISO-8601 timestamps.
/// </summary>
public sealed class DbOpaqueSessionStore(
    IDbContextFactory<ServerOperationalDbContext> contextFactory,
    TimeProvider clock,
    IOptions<ServerOptions> options,
    AmbientDbScope? ambient = null,
    TenantOperationScope? tenant = null,
    ISchoolSessionBindingStore? assignmentBindings = null) : IOpaqueSessionStore, IUserSessionRevocation
{
    private readonly IDbContextFactory<ServerOperationalDbContext> _contextFactory =
        contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IOptions<ServerOptions> _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly AmbientDbScope? _ambient = ambient;
    private readonly ISchoolSessionBindingStore? _assignmentBindings = assignmentBindings;

    public Task<(string RawToken, OpaqueSessionRecord Session)> CreateAsync(
        long userId, string userName, string? email, string role, IReadOnlyList<string> allowedCycles,
        CancellationToken ct = default) =>
        IssueAsync(userId, userName, email, role, allowedCycles, replace: false, ct);

    public Task<(string RawToken, OpaqueSessionRecord Session)> ReplaceAllAsync(
        long userId, string userName, string? email, string role, IReadOnlyList<string> allowedCycles,
        CancellationToken ct = default) =>
        IssueAsync(userId, userName, email, role, allowedCycles, replace: true, ct);

    /// <summary>
    /// Issues a school session bound to a verified director assignment
    /// (stage 11): the ordinary opaque issuance runs inside the caller's
    /// verified tenant operation, then the token hash is durably bound to
    /// (assignment, assignment version, director, tenant, local user, access
    /// generation) so <c>ServerContextMiddleware</c> and the office-watch
    /// gate can re-check the assignment live on every request. Without a
    /// binding store this fails closed instead of minting an unbound
    /// directeur session that could bypass the assignment. If recording the
    /// binding fails, the just-issued session is revoked before the failure
    /// propagates.
    /// </summary>
    public Task<(string RawToken, OpaqueSessionRecord Session)> CreateForAssignmentAsync(long userId, string userName, string? email, string role, IReadOnlyList<string> allowedCycles, Guid assignmentId, long assignmentVersion, Guid directorId, CancellationToken ct = default) => CreateForAssignmentAsync(userId, userName, email, role, allowedCycles, assignmentId, assignmentVersion, directorId, deviceId: null, ct);

    public async Task<(string RawToken, OpaqueSessionRecord Session)> CreateForAssignmentAsync(
        long userId, string userName, string? email, string role, IReadOnlyList<string> allowedCycles,
        Guid assignmentId, long assignmentVersion, Guid directorId, Guid? deviceId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(assignmentId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(assignmentVersion);
        ArgumentOutOfRangeException.ThrowIfEqual(directorId, Guid.Empty);
        ISchoolSessionBindingStore bindings = _assignmentBindings ?? throw new InvalidOperationException(
            "Assignment-bound session issuance requires a school-session binding store; refusing to issue an unbound session.");

        (string rawToken, OpaqueSessionRecord session) = await IssueAsync(
            userId, userName, email, role, allowedCycles, replace: false, ct).ConfigureAwait(false);
        try
        {
            await bindings.RecordAsync(new SchoolSessionBindingRecord(
                session.TokenHash,
                assignmentId,
                assignmentVersion,
                directorId,
                session.TenantId ?? Guid.Empty,
                userId,
                session.AccessGeneration ?? 0,
                _clock.GetUtcNow().ToUniversalTime(), deviceId), ct).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                await RevokeAsync(rawToken, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or TimeoutException)
            {
                // Best-effort cleanup only; the original recording failure is what propagates.
            }

            throw;
        }

        return (rawToken, session);
    }

    /// <summary>
    /// Deletes every school-session binding issued for an assignment. The
    /// opaque session rows live in the tenant's own database; removing the
    /// bindings makes the live validator deny those sessions immediately
    /// (a directeur session without a binding is refused in Personal mode),
    /// which is the enforcement point stage 14 hooks into at cutoff.
    /// Returns the number of binding rows removed.
    /// </summary>
    public async Task<int> RevokeAssignmentSessionsAsync(Guid assignmentId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(assignmentId, Guid.Empty);
        if (_assignmentBindings is null)
        {
            return 0;
        }

        return await _assignmentBindings.RevokeForAssignmentAsync(assignmentId, ct).ConfigureAwait(false);
    }

    private async Task<(string RawToken, OpaqueSessionRecord Session)> IssueAsync(
        long userId,
        string userName,
        string? email,
        string role,
        IReadOnlyList<string> allowedCycles,
        bool replace,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(allowedCycles);
        ct.ThrowIfCancellationRequested();

        string resolvedRole = Roles.Normalize(role)
            ?? throw new ArgumentException("Invalid session role.", nameof(role));
        string rawToken = EncodeBase64Url(RandomNumberGenerator.GetBytes(32));
        string tokenHash = HashToken(rawToken);
        string[] cyclesSnapshot = allowedCycles
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .Select(static c => c.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        string allowedCyclesJson = JsonSerializer.Serialize(cyclesSnapshot);
        string trimmedUserName = userName.Trim();
        string? normalizedEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim();

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        ServerOptions serverOptions = _options.Value;
        DateTimeOffset absoluteExpiresAtUtc = now.AddHours(serverOptions.SessionLifetimeHours);
        DateTimeOffset slidingExpiresAtUtc = ComputeSlidingExpiry(
            now,
            serverOptions.SlidingExpirationMinutes,
            absoluteExpiresAtUtc);

        string nowText = FormatUtc(now);
        string absoluteText = FormatUtc(absoluteExpiresAtUtc);
        string slidingText = FormatUtc(slidingExpiresAtUtc);

        // Multi-school mode: bind the session to the routed tenant and the registry
        // access generation observed now. Outside a tenant operation this fails
        // closed (the tenant factory would refuse the context anyway).
        Guid? boundTenantId = null;
        long? boundAccessGeneration = null;
        if (tenant is not null)
        {
            TenantDestination destination = tenant.RequireCurrent();
            boundTenantId = destination.TenantId;
            boundAccessGeneration = destination.AccessGeneration;
        }

        bool enlisted = _ambient?.HasActiveUnit == true;
        await using ServerOperationalDbContext db = enlisted
            ? await CreateEnlistedContextAsync(ct).ConfigureAwait(false)
            : await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction? tx = enlisted
            ? null
            : await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        if (replace)
        {
            await RevokeAllInTransactionAsync(db, userId, nowText, ct).ConfigureAwait(false);
        }

        long generation = await IncrementGenerationForCreateAsync(db, userId, nowText, ct).ConfigureAwait(false);

        ServerSessionRow row = new()
        {
            TokenHash = tokenHash,
            UserId = userId,
            UserName = trimmedUserName,
            Email = normalizedEmail,
            Role = resolvedRole,
            AllowedCyclesJson = allowedCyclesJson,
            LoginGeneration = generation,
            CreatedAtUtc = nowText,
            AbsoluteExpiresAtUtc = absoluteText,
            SlidingExpiresAtUtc = slidingText,
            TenantId = boundTenantId,
            AccessGeneration = boundAccessGeneration,
        };

        db.Sessions.Add(row);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        if (tx is not null)
        {
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        OpaqueSessionRecord record = new(
            TokenHash: tokenHash,
            UserId: userId,
            UserName: trimmedUserName,
            Email: normalizedEmail,
            Role: resolvedRole,
            AllowedCycles: cyclesSnapshot,
            LoginGeneration: generation,
            CreatedAtUtc: now,
            AbsoluteExpiresAtUtc: absoluteExpiresAtUtc,
            SlidingExpiresAtUtc: slidingExpiresAtUtc)
        {
            TenantId = boundTenantId,
            AccessGeneration = boundAccessGeneration,
        };

        return (rawToken, record);
    }

    public Task<OpaqueSessionRecord?> ValidateAndTouchAsync(string rawToken, CancellationToken ct = default) =>
        ValidateAsync(rawToken, touch: true, ct);

    public Task<OpaqueSessionRecord?> ValidateWithoutTouchAsync(string rawToken, CancellationToken ct = default) =>
        ValidateAsync(rawToken, touch: false, ct);

    private async Task<OpaqueSessionRecord?> ValidateAsync(string rawToken, bool touch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return null;
        }

        string tokenHash = HashToken(rawToken);
        byte[] expectedHashBytes = Encoding.ASCII.GetBytes(tokenHash);

        await using ServerOperationalDbContext db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        ServerSessionRow? existing = await db.Sessions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TokenHash == tokenHash, ct)
            .ConfigureAwait(false);

        var currentSchool = tenant?.RequireCurrent();
        if (existing is null || existing.TenantId != currentSchool?.TenantId
            || existing.AccessGeneration != currentSchool?.AccessGeneration)
        {
            return null;
        }

        ServerUserSessionGenerationRow? generationRow = await db.UserGenerations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == existing.UserId, ct)
            .ConfigureAwait(false);

        if (generationRow is not null && existing.LoginGeneration < generationRow.MinValidGeneration)
        {
            await db.Sessions
                .Where(x => x.TokenHash == tokenHash)
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
            return null;
        }

        byte[] storedHashBytes = Encoding.ASCII.GetBytes(existing.TokenHash);
        if (!CryptographicOperations.FixedTimeEquals(storedHashBytes, expectedHashBytes))
        {
            return null;
        }

        DateTimeOffset createdAtUtc = ParseUtc(existing.CreatedAtUtc);
        DateTimeOffset absoluteExpiresAtUtc = ParseUtc(existing.AbsoluteExpiresAtUtc);
        DateTimeOffset slidingExpiresAtUtc = ParseUtc(existing.SlidingExpiresAtUtc);

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        string nowText = FormatUtc(now);
        if (now >= absoluteExpiresAtUtc || now >= slidingExpiresAtUtc)
        {
            // Conditional delete: only delete if still expired (do not clobber a concurrent valid sliding extension).
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM server_sessions WHERE token_hash = {tokenHash} AND (absolute_expires_at_utc <= {nowText} OR sliding_expires_at_utc <= {nowText});",
                ct).ConfigureAwait(false);
            return null;
        }

        DateTimeOffset effectiveSliding = slidingExpiresAtUtc;
        if (touch)
        {
            DateTimeOffset nextSliding = ComputeSlidingExpiry(
                now,
                _options.Value.SlidingExpirationMinutes,
                absoluteExpiresAtUtc);
            string nextSlidingText = FormatUtc(nextSliding);

            // Monotonic conditional touch: never regress a newer sliding expiry or touch an expired/revoked session.
            int updatedRows = await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE server_sessions SET sliding_expires_at_utc = {nextSlidingText} WHERE token_hash = {tokenHash} AND absolute_expires_at_utc > {nowText} AND sliding_expires_at_utc > {nowText} AND sliding_expires_at_utc < {nextSlidingText};",
                ct).ConfigureAwait(false);

            effectiveSliding = nextSliding;
            if (updatedRows == 0)
            {
                // Verify session still exists and wasn't revoked/expired concurrently (it may already have >= nextSliding).
                ServerSessionRow? current = await db.Sessions
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => x.TokenHash == tokenHash, ct)
                    .ConfigureAwait(false);
                if (current is null)
                {
                    return null;
                }

                DateTimeOffset currentAbsolute = ParseUtc(current.AbsoluteExpiresAtUtc);
                DateTimeOffset currentSliding = ParseUtc(current.SlidingExpiresAtUtc);
                if (now >= currentAbsolute || now >= currentSliding)
                {
                    return null;
                }

                effectiveSliding = currentSliding;
            }

        }

        string[] allowedCycles = DeserializeAllowedCycles(existing.AllowedCyclesJson);

        return new OpaqueSessionRecord(
            TokenHash: existing.TokenHash,
            UserId: existing.UserId,
            UserName: existing.UserName,
            Email: existing.Email,
            Role: existing.Role,
            AllowedCycles: allowedCycles,
            LoginGeneration: existing.LoginGeneration,
            CreatedAtUtc: createdAtUtc,
            AbsoluteExpiresAtUtc: absoluteExpiresAtUtc,
            SlidingExpiresAtUtc: effectiveSliding)
        {
            TenantId = existing.TenantId,
            AccessGeneration = existing.AccessGeneration,
        };
    }

    public async Task RevokeAsync(string rawToken, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return;
        }

        string tokenHash = HashToken(rawToken);
        await using ServerOperationalDbContext db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.Sessions
            .Where(x => x.TokenHash == tokenHash)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);

        // Best-effort assignment-binding cleanup: the session row is already
        // gone, and the validator denies unbound directeur sessions anyway,
        // so a registry hiccup here must never mask the revocation itself.
        if (_assignmentBindings is not null)
        {
            try
            {
                await _assignmentBindings.DeleteByTokenHashAsync(tokenHash, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or TimeoutException)
            {
                // Binding cleanup is opportunistic; see above.
            }
        }
    }

    public async Task RevokeAllForUserAsync(long userId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string nowText = FormatUtc(_clock.GetUtcNow().ToUniversalTime());

        await using ServerOperationalDbContext db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        await RevokeAllInTransactionAsync(db, userId, nowText, ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Revokes every session of the account inside the ambient unit of work, so an
    /// account change and its session revocation commit or roll back together.
    /// Throws when no unit is active: without one the revocation would not be atomic
    /// with the change that requires it.
    /// </summary>
    async Task IUserSessionRevocation.RevokeAllForUserAsync(long userId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string nowText = FormatUtc(_clock.GetUtcNow().ToUniversalTime());

        await using ServerOperationalDbContext db = await CreateEnlistedContextAsync(ct).ConfigureAwait(false);
        await RevokeAllInTransactionAsync(db, userId, nowText, ct).ConfigureAwait(false);
    }

    private async Task RevokeAllInTransactionAsync(
        ServerOperationalDbContext db,
        long userId,
        string updatedAtUtc,
        CancellationToken ct)
    {
        await BumpMinValidGenerationAsync(db, userId, updatedAtUtc, ct).ConfigureAwait(false);
        await db.Sessions
            .Where(x => x.UserId == userId)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);
    }

    /// <summary>Borrows the ambient unit's connection and transaction for the operational tables.</summary>
    private async Task<ServerOperationalDbContext> CreateEnlistedContextAsync(CancellationToken ct)
    {
        ServerOperationalDbContext context = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        try
        {
            if (_ambient is null || !_ambient.HasActiveUnit)
            {
                throw new InvalidOperationException(
                    "Session revocation must join an account change inside its unit of work.");
            }

            await context.JoinUnitAsync(_ambient, tenant, ct).ConfigureAwait(false);
            return context;
        }
        catch
        {
            await context.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task<long> IncrementGenerationForCreateAsync(
        ServerOperationalDbContext db,
        long userId,
        string updatedAtUtc,
        CancellationToken ct)
    {
        tenant?.Validate(db);
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            INSERT INTO server_user_session_generations (user_id, latest_generation, min_valid_generation, updated_at_utc)
            VALUES (@userId, 1, 0, @updatedAtUtc)
            ON CONFLICT (user_id) DO UPDATE SET
                latest_generation = CASE
                    WHEN server_user_session_generations.latest_generation + 1 < server_user_session_generations.min_valid_generation
                    THEN server_user_session_generations.min_valid_generation
                    ELSE server_user_session_generations.latest_generation + 1
                END,
                updated_at_utc = @updatedAtUtc
            RETURNING latest_generation;
            """;

        AddParameter(command, "@userId", DbType.Int64, userId);
        AddParameter(command, "@updatedAtUtc", DbType.String, updatedAtUtc);

        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private async Task BumpMinValidGenerationAsync(
        ServerOperationalDbContext db,
        long userId,
        string updatedAtUtc,
        CancellationToken ct)
    {
        tenant?.Validate(db);
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            INSERT INTO server_user_session_generations (user_id, latest_generation, min_valid_generation, updated_at_utc)
            VALUES (@userId, 1, 2, @updatedAtUtc)
            ON CONFLICT (user_id) DO UPDATE SET
                latest_generation = server_user_session_generations.latest_generation + 1,
                min_valid_generation = CASE
                    WHEN server_user_session_generations.min_valid_generation > server_user_session_generations.latest_generation + 2
                    THEN server_user_session_generations.min_valid_generation
                    ELSE server_user_session_generations.latest_generation + 2
                END,
                updated_at_utc = @updatedAtUtc;
            """;

        AddParameter(command, "@userId", DbType.Int64, userId);
        AddParameter(command, "@updatedAtUtc", DbType.String, updatedAtUtc);

        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void AddParameter(DbCommand command, string name, DbType dbType, object value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static DateTimeOffset ComputeSlidingExpiry(
        DateTimeOffset now,
        int slidingExpirationMinutes,
        DateTimeOffset absoluteExpiresAtUtc)
    {
        DateTimeOffset sliding = now.AddMinutes(slidingExpirationMinutes);
        return sliding > absoluteExpiresAtUtc ? absoluteExpiresAtUtc : sliding;
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static string[] DeserializeAllowedCycles(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        return JsonSerializer.Deserialize<string[]>(json) ?? [];
    }

    private static string HashToken(string rawToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(rawToken);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static string EncodeBase64Url(byte[] bytes) => Base64Url.EncodeToString(bytes);
}
