using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Pencil2.Application.Auth;
using Pencil2.Server.Security;

namespace Pencil2.Server.Persistence;

/// <summary>
/// Durable EF Core-backed <see cref="IOpaqueSessionStore"/> issuing 256-bit base64url opaque tokens
/// and persisting only SHA-256 hex digests, per-user login generations, and UTC ISO-8601 timestamps.
/// </summary>
public sealed class DbOpaqueSessionStore(
    IDbContextFactory<ServerOperationalDbContext> contextFactory,
    TimeProvider clock,
    IOptions<ServerOptions> options) : IOpaqueSessionStore
{
    private readonly IDbContextFactory<ServerOperationalDbContext> _contextFactory =
        contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IOptions<ServerOptions> _options = options ?? throw new ArgumentNullException(nameof(options));

    public async Task<(string RawToken, OpaqueSessionRecord Session)> CreateAsync(
        long userId,
        string userName,
        string? email,
        string role,
        IReadOnlyList<string> allowedCycles,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(allowedCycles);
        ct.ThrowIfCancellationRequested();

        string rawToken = EncodeBase64Url(RandomNumberGenerator.GetBytes(32));
        string tokenHash = HashToken(rawToken);
        string resolvedRole = Roles.ResolveRole(role);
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

        await using ServerOperationalDbContext db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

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
        };

        db.Sessions.Add(row);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);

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
            SlidingExpiresAtUtc: slidingExpiresAtUtc);

        return (rawToken, record);
    }

    public async Task<OpaqueSessionRecord?> ValidateAndTouchAsync(string rawToken, CancellationToken ct = default)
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

        if (existing is null)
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

        DateTimeOffset nextSliding = ComputeSlidingExpiry(
            now,
            _options.Value.SlidingExpirationMinutes,
            absoluteExpiresAtUtc);
        string nextSlidingText = FormatUtc(nextSliding);

        // Monotonic conditional touch: never regress a newer sliding expiry or touch an expired/revoked session.
        int updatedRows = await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE server_sessions SET sliding_expires_at_utc = {nextSlidingText} WHERE token_hash = {tokenHash} AND absolute_expires_at_utc > {nowText} AND sliding_expires_at_utc > {nowText} AND sliding_expires_at_utc < {nextSlidingText};",
            ct).ConfigureAwait(false);

        DateTimeOffset effectiveSliding = nextSliding;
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
            SlidingExpiresAtUtc: effectiveSliding);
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
    }

    public async Task RevokeAllForUserAsync(long userId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string nowText = FormatUtc(_clock.GetUtcNow().ToUniversalTime());

        await using ServerOperationalDbContext db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        await BumpMinValidGenerationAsync(db, userId, nowText, ct).ConfigureAwait(false);

        await db.Sessions
            .Where(x => x.UserId == userId)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static async Task<long> IncrementGenerationForCreateAsync(
        ServerOperationalDbContext db,
        long userId,
        string updatedAtUtc,
        CancellationToken ct)
    {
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

    private static async Task BumpMinValidGenerationAsync(
        ServerOperationalDbContext db,
        long userId,
        string updatedAtUtc,
        CancellationToken ct)
    {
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

    private static string EncodeBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
}
