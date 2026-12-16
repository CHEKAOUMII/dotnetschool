using Npgsql;
using Pencil2.Contracts;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Personal director session authentication for the parent host's endpoint filter.
/// Accepts the bearer token issued at login (<c>Authorization: Bearer …</c>, with the existing
/// pilot header <c>X-Session-Token</c> as a fallback) and resolves it to a director id only when
/// the stored session is unrevoked, unexpired, its security version still matches the account,
/// and the account is Active. Any doubt fails closed with <c>null</c>.
/// </summary>
internal sealed class DirectorIdentitySessions(
    NpgsqlDataSource identity,
    TimeProvider clock,
    ILogger<DirectorIdentitySessions>? logger = null) : IDirectorSessions
{
    private readonly NpgsqlDataSource _identity = identity ?? throw new ArgumentNullException(nameof(identity));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private static readonly Action<ILogger, Exception?> LogAuthFailedClosed = LoggerMessage.Define(
        LogLevel.Warning, new EventId(3102, nameof(LogAuthFailedClosed)),
        "Director session authentication failed closed.");

    private readonly ILogger<DirectorIdentitySessions>? _logger = logger;

    public async Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();
        string? token = ExtractToken(context);
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        string tokenHash = DirectorIdentityHashing.TokenHash(token);
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        try
        {
            await using NpgsqlConnection connection = await _identity.OpenConnectionAsync(ct).ConfigureAwait(false);
            Guid directorId;
            await using (NpgsqlCommand command = new(
                """
                SELECT s.director_id
                FROM director.director_sessions s
                JOIN director.accounts a ON a.id = s.director_id
                WHERE s.token_hash = @p1
                  AND s.revoked_at IS NULL
                  AND s.expires_at > @p2
                  AND a.security_version = s.security_version
                  AND a.status = 'Active'
                  AND a.verified_at IS NOT NULL;
                """, connection))
            {
                command.Parameters.AddWithValue("p1", tokenHash);
                command.Parameters.AddWithValue("p2", now);
                object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
                if (scalar is not Guid resolved)
                {
                    return null;
                }

                directorId = resolved;
            }

            // throttled last-used touch: at most one write per minute per session.
            await using NpgsqlCommand touch = new(
                """
                UPDATE director.director_sessions SET last_used_at = @p1
                WHERE token_hash = @p2 AND revoked_at IS NULL
                  AND (last_used_at IS NULL OR last_used_at < @p3);
                """, connection);
            touch.Parameters.AddWithValue("p1", now);
            touch.Parameters.AddWithValue("p2", tokenHash);
            touch.Parameters.AddWithValue("p3", now.AddMinutes(-1));
            await touch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return directorId;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Fail closed: a registry outage must never authenticate anyone. No token material is logged.
            if (_logger is not null)
            {
                LogAuthFailedClosed(_logger, ex);
            }
            return null;
        }
    }

    internal static string? ExtractToken(HttpContext context)
    {
        string? authorization = context.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(authorization)
            && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            string value = authorization["Bearer ".Length..].Trim();
            if (value.Length > 0)
            {
                return value;
            }
        }

        string? header = context.Request.Headers[Pencil2HttpHeaders.SessionToken].ToString();
        return string.IsNullOrWhiteSpace(header) ? null : header.Trim();
    }
}
