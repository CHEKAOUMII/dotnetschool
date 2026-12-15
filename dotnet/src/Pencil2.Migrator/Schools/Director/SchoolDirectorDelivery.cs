using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Director;

public enum SchoolDirectorDeliveryStatus
{
    Delivered = 0,
    Failed = 1,
    AlreadyDelivered = 2,
}

/// <summary>
/// The one payload a delivery channel may see: tenant, account, the temporary
/// password and its deadline. The secret is exposed only to the channel;
/// <see cref="ToString"/> is redacted so an accidental log line cannot leak it.
/// </summary>
public sealed class SchoolDirectorDelivery
{
    public SchoolDirectorDelivery(
        Guid tenantId,
        long userId,
        string userName,
        string operationId,
        string temporaryPassword,
        DateTimeOffset expiresAtUtc,
        string channelKind,
        string recipientReference,
        string operatorReference)
    {
        TenantId = tenantId;
        UserId = userId;
        UserName = userName;
        OperationId = operationId;
        TemporaryPassword = temporaryPassword;
        ExpiresAtUtc = expiresAtUtc;
        ChannelKind = channelKind;
        RecipientReference = recipientReference;
        OperatorReference = operatorReference;
    }

    public Guid TenantId { get; }

    public long UserId { get; }

    public string UserName { get; }

    public string OperationId { get; }

    /// <summary>The temporary password. Channel-facing only; never persist or log it.</summary>
    public string TemporaryPassword { get; }

    public DateTimeOffset ExpiresAtUtc { get; }

    public string ChannelKind { get; }

    /// <summary>D05: independently verified delegate reference that must receive the secret.</summary>
    public string RecipientReference { get; }

    public string OperatorReference { get; }

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"SchoolDirectorDelivery(Tenant={TenantId:D}, UserId={UserId}, Operation={OperationId}, Channel={ChannelKind}, ExpiresAtUtc={ExpiresAtUtc:O}, Password=<redacted>)");
}

/// <summary>Channel receipt. Contains no secret.</summary>
public sealed record SchoolDirectorDeliveryReceipt(
    Guid TenantId,
    long UserId,
    string OperationId,
    string ChannelKind,
    DateTimeOffset DeliveredAtUtc,
    SchoolDirectorDeliveryStatus Status,
    string? ErrorCode);

/// <summary>
/// Separate secure delivery channel (D05): the temporary password reaches the
/// verified delegate through this port only, exactly once per operation.
/// Implementations must not persist, return or log the secret.
/// </summary>
public interface ISchoolDirectorDeliveryChannel
{
    string ChannelKind { get; }

    Task<SchoolDirectorDeliveryReceipt> DeliverOnceAsync(
        SchoolDirectorDelivery delivery,
        CancellationToken ct = default);
}

/// <summary>
/// Synthetic one-time channel for rehearsals and tests: captures the secret in
/// memory under the operation key, hands it out once, and refuses a second
/// delivery of the same operation without overwriting the first capture.
/// Not a production channel; the coordinator supplies the real D05 channel.
/// </summary>
public sealed class SyntheticSchoolDirectorDeliveryChannel(TimeProvider? clock = null) : ISchoolDirectorDeliveryChannel
{
    public const string SyntheticChannelKind = "synthetic-one-time";

    private readonly ConcurrentDictionary<string, string> _captured = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _consumed = new(StringComparer.Ordinal);

    public string ChannelKind => SyntheticChannelKind;

    public int DeliveryCount => _consumed.Count;

    public Task<SchoolDirectorDeliveryReceipt> DeliverOnceAsync(
        SchoolDirectorDelivery delivery,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        ct.ThrowIfCancellationRequested();

        string key = Key(delivery.TenantId, delivery.UserId, delivery.OperationId);
        if (!_consumed.TryAdd(key, 0))
        {
            // One-time contract: the first capture stands; nothing is re-exposed.
            return Task.FromResult(new SchoolDirectorDeliveryReceipt(
                delivery.TenantId,
                delivery.UserId,
                delivery.OperationId,
                ChannelKind,
                (clock ?? TimeProvider.System).GetUtcNow(),
                SchoolDirectorDeliveryStatus.AlreadyDelivered,
                null));
        }

        _captured[key] = delivery.TemporaryPassword;
        return Task.FromResult(new SchoolDirectorDeliveryReceipt(
            delivery.TenantId,
            delivery.UserId,
            delivery.OperationId,
            ChannelKind,
            (clock ?? TimeProvider.System).GetUtcNow(),
            SchoolDirectorDeliveryStatus.Delivered,
            null));
    }

    /// <summary>Synthetic inspection only: the secret captured for an operation, if delivered.</summary>
    public bool TryGetCapturedSecret(
        Guid tenantId,
        long userId,
        string operationId,
        out string? secret)
    {
        ArgumentNullException.ThrowIfNull(operationId);
        return _captured.TryRemove(Key(tenantId, userId, operationId), out secret);
    }

    private static string Key(Guid tenantId, long userId, string operationId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{tenantId:N}:{userId}:{operationId}");
}

/// <summary>
/// Invalidates outstanding one-use password-change references of an account
/// inside the caller's transaction (server <c>server_password_change_references</c>).
/// Runs on the same connection/transaction as the password replacement so the
/// old secret, its references and the audit row commit or roll back together.
/// </summary>
public interface ISchoolDirectorPasswordChangeReferenceInvalidator
{
    Task<int> InvalidateAsync(
        Pencil2DbContext db,
        Guid tenantId,
        long userId,
        DateTimeOffset nowUtc,
        CancellationToken ct = default);
}

/// <summary>
/// EF/SQL implementation of <see cref="ISchoolDirectorPasswordChangeReferenceInvalidator"/>.
/// Stamps <c>consumed_at_utc</c> on every live reference bound to this tenant
/// and account; a missing table (schema before 0009) invalidates nothing.
/// The server additionally binds each reference digest to the password hash
/// and revision, so the replacement performed by the caller already makes
/// outstanding references unusable; this stamp is the explicit invalidation.
/// </summary>
public sealed class EfSchoolDirectorPasswordChangeReferenceInvalidator
    : ISchoolDirectorPasswordChangeReferenceInvalidator
{
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Fixed UPDATE text; tenant, user and timestamp are bound as EF parameters, never interpolated.")]
    public async Task<int> InvalidateAsync(
        Pencil2DbContext db,
        Guid tenantId,
        long userId,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);

        string nowText = SchoolDirectorTemporaryPasswordPolicy.FormatExpiry(nowUtc);
        if (db.Database.IsNpgsql())
        {
            List<string> tables = await db.Database
                .SqlQuery<string>($"SELECT COALESCE(to_regclass('public.server_password_change_references')::text, '') AS \"Value\"")
                .ToListAsync(ct)
                .ConfigureAwait(false);
            if (tables.Count == 0 || string.IsNullOrEmpty(tables[0]))
            {
                return 0;
            }

            return await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE public.server_password_change_references SET consumed_at_utc = {nowText} WHERE tenant_id = {tenantId} AND user_id = {userId} AND consumed_at_utc IS NULL",
                ct).ConfigureAwait(false);
        }

        // SQLite carries the same table name in tests with tenant_id as TEXT.
        List<string> names = await db.Database
            .SqlQuery<string>($"SELECT name AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name = 'server_password_change_references'")
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (names.Count == 0)
        {
            return 0;
        }

        return await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE server_password_change_references SET consumed_at_utc = {nowText} WHERE tenant_id = {tenantId.ToString("D")} AND user_id = {userId} AND consumed_at_utc IS NULL",
            ct).ConfigureAwait(false);
    }
}
