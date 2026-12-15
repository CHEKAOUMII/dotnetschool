using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Persistence;

/// <summary>
/// Durable EF Core-backed <see cref="IPasswordChangeReferenceStore"/> persisting only
/// SHA-256 hex digests of 256-bit base64url references, bound to one tenant and one
/// account with a short expiry. Consumption is a single conditional UPDATE, so it is
/// atomic under concurrency and joins the ambient unit of work when one is active.
/// </summary>
public sealed class DbPasswordChangeReferenceStore(
    IDbContextFactory<ServerOperationalDbContext> contextFactory,
    TimeProvider clock,
    AmbientDbScope? ambient = null,
    TenantOperationScope? tenant = null) : IPasswordChangeReferenceStore
{
    private const int LifetimeMinutes = 10;

    private readonly IDbContextFactory<ServerOperationalDbContext> _contextFactory =
        contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly AmbientDbScope? _ambient = ambient;

    public async Task<string> IssueAsync(long userId, Guid tenantId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ct.ThrowIfCancellationRequested();

        string rawReference = EncodeBase64Url(RandomNumberGenerator.GetBytes(32));
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        var row = new ServerPasswordChangeReferenceRow
        {
            TenantId = tenantId,
            UserId = userId,
            CreatedAtUtc = FormatUtc(now),
            ExpiresAtUtc = FormatUtc(now.AddMinutes(LifetimeMinutes)),
            ConsumedAtUtc = null,
        };

        bool enlisted = _ambient?.HasActiveUnit == true;
        if (enlisted)
        {
            await using ServerOperationalDbContext db = await CreateEnlistedContextAsync(ct).ConfigureAwait(false);
            await ReplaceAsync(db, row, rawReference, ct);
        }
        else
        {
            await using ServerOperationalDbContext db = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await ReplaceAsync(db, row, rawReference, ct);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        return rawReference;
    }

    public async Task<bool> TryConsumeAsync(string rawReference, long userId, Guid tenantId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(rawReference))
        {
            return false;
        }

        string referenceHash = rawReference;
        string nowText = FormatUtc(_clock.GetUtcNow().ToUniversalTime());
        bool enlisted = _ambient?.HasActiveUnit == true;
        if (enlisted)
        {
            await using ServerOperationalDbContext db = await CreateEnlistedContextAsync(ct).ConfigureAwait(false);
            int updated = await ConsumeAsync(db, referenceHash, userId, tenantId, nowText, ct).ConfigureAwait(false);
            return updated == 1;
        }

        await using ServerOperationalDbContext db2 = await _contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction tx = await db2.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        int updatedRows = await ConsumeAsync(db2, referenceHash, userId, tenantId, nowText, ct).ConfigureAwait(false);
        if (updatedRows == 1)
        {
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return true;
        }

        await tx.RollbackAsync(ct).ConfigureAwait(false);
        return false;
    }

    private async Task ReplaceAsync(ServerOperationalDbContext db, ServerPasswordChangeReferenceRow row,
        string rawReference, CancellationToken ct)
    {
        row.ReferenceHash = await BoundHashAsync(db, rawReference, row.UserId, row.TenantId, ct)
            ?? throw new InvalidOperationException("Password change reference issuance requires a must-change account.");
        await db.PasswordChangeReferences.Where(x => x.TenantId == row.TenantId && x.UserId == row.UserId)
            .ExecuteDeleteAsync(ct);
        db.PasswordChangeReferences.Add(row);
        await db.SaveChangesAsync(ct);
    }

    private async Task<string?> BoundHashAsync(ServerOperationalDbContext db, string raw, long userId,
        Guid tenantId, CancellationToken ct)
    {
        if (tenant is null)
        {
            return HashReference(raw);
        }
        tenant.Validate(db);
        var destination = tenant.RequireCurrent();
        if (destination.TenantId != tenantId)
        {
            throw new InvalidOperationException("Password change outside its school.");
        }

        // Lock the same account for issuance and consumption. Bind the digest to the
        // current password and revision without persisting another copy of either.
        var versions = await db.Database.SqlQuery<string>($"""
            SELECT revision::text || ':' || password_hash AS "Value" FROM users
            WHERE id = {userId} AND must_change_password AND NOT disabled FOR UPDATE
            """).ToListAsync(ct);
        string? credential = versions.SingleOrDefault();
        return credential is null
            ? null
            : HashReference(FormattableString.Invariant(
                $"{tenantId:N}:{destination.AccessGeneration}:{destination.CredentialVersion}:{userId}:{credential}:{raw}"));
    }

    private async Task<int> ConsumeAsync(
        ServerOperationalDbContext db, string referenceHash, long userId, Guid tenantId, string nowText, CancellationToken ct)
    {
        tenant?.Validate(db);
        referenceHash = await BoundHashAsync(db, referenceHash, userId, tenantId, ct) ?? string.Empty;
        if (referenceHash.Length == 0)
        {
            return 0;
        }

        return await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE server_password_change_references SET consumed_at_utc = {nowText} WHERE reference_hash = {referenceHash} AND user_id = {userId} AND tenant_id = {tenantId} AND consumed_at_utc IS NULL AND expires_at_utc > {nowText};",
            ct).ConfigureAwait(false);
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
                    "Password-change reference consumption must join the password change inside its unit of work.");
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

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string HashReference(string rawReference)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(rawReference);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static string EncodeBase64Url(byte[] bytes) => Base64Url.EncodeToString(bytes);
}
