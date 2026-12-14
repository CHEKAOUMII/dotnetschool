using System.Buffers.Text;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Director;

/// <summary>
/// First-Directeur provisioning for a school database still being prepared
/// (spec 3.2 step 6). The ordinary account store requires an active Directeur
/// actor, so this monitored one-time path writes the sole account directly:
/// under the account advisory lock and one transaction, only into a database
/// whose users table is empty and whose tenant identity matches the registry
/// row. Resume with the same operation returns the existing account without
/// minting a new secret; a fresh secret requires the explicit audited
/// <see cref="ReissueAsync"/>. Secrets are hashed with the current
/// <see cref="IPasswordHasher"/>, never stored or logged in clear, and reach
/// the delegate only through the separate one-time delivery channel (D05).
/// </summary>
public sealed class SchoolDirectorProvisioner
{
    public const string CreatedReason = "first-directeur-created";
    public const string ReissuedReason = "first-directeur-reissued";
    internal const string DeliveryEntityType = "SchoolDirectorDelivery";
    internal const string DeliveryReasonPrefix = "first-directeur-delivery:";

    private const int MaxOperationIdLength = 128;
    private const int MaxReferenceLength = 256;
    private const int MaxReasonLength = 512;
    private const int TemporaryPasswordBytes = 24;

    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly IPasswordHasher _hasher;
    private readonly TimeProvider _clock;
    private readonly ISchoolDirectorDeliveryChannel _deliveryChannel;
    private readonly ISchoolDirectorPasswordChangeReferenceInvalidator _referenceInvalidator;

    public SchoolDirectorProvisioner(
        IDbContextFactory<Pencil2DbContext> factory,
        IPasswordHasher hasher,
        TimeProvider clock,
        ISchoolDirectorDeliveryChannel deliveryChannel,
        ISchoolDirectorPasswordChangeReferenceInvalidator? referenceInvalidator = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _deliveryChannel = deliveryChannel ?? throw new ArgumentNullException(nameof(deliveryChannel));
        _referenceInvalidator = referenceInvalidator
            ?? new EfSchoolDirectorPasswordChangeReferenceInvalidator();
    }

    /// <summary>
    /// Creates the first Directeur, or resumes an identical attempt. A resume
    /// (same operation, account already committed) returns
    /// <see cref="SchoolDirectorProvisionOutcome.AlreadyProvisioned"/> and
    /// delivers nothing: if the first secret never reached the delegate, the
    /// coordinator calls <see cref="ReissueAsync"/> explicitly.
    /// </summary>
    public async Task<SchoolDirectorProvisionResult> ProvisionAsync(
        SchoolDirectorProvisionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string operationId = RequireText(request.OperationId, nameof(request.OperationId), MaxOperationIdLength);
        string operatorReference = RequireText(request.OperatorReference, nameof(request.OperatorReference), MaxReferenceLength);
        string reason = RequireText(request.Reason, nameof(request.Reason), MaxReasonLength);
        string recipientReference = RequireText(request.RecipientReference, nameof(request.RecipientReference), MaxReferenceLength);
        string userName = NormalizeUserName(request.UserName);
        string fullName = NormalizeFullName(request.FullName, userName);
        string? email = NormalizeEmail(request.Email);
        ArgumentOutOfRangeException.ThrowIfEqual(request.TenantId, Guid.Empty);

        DateTimeOffset issuedAtUtc = _clock.GetUtcNow().ToUniversalTime();
        DateTimeOffset expiresAtUtc = SchoolDirectorTemporaryPasswordPolicy.ComputeExpiresAtUtc(issuedAtUtc);
        string? temporaryPassword = null;
        SchoolDirectorProvisionOutcome outcome;

        long userId;
        await using (Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            await using IDbContextTransaction tx =
                await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
            try
            {
                await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);
                await RequireTenantIdentityAsync(db, request.TenantId, ct).ConfigureAwait(false);

                List<UserAccount> users = await db.Users.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
                if (users.Count == 0)
                {
                    if (!request.SchoolDatabaseVerifiedEmpty)
                    {
                        throw new SchoolDirectorProvisioningException(
                            SchoolDirectorProvisioningException.EmptyDatabaseNotVerifiedCode,
                            "The coordinator has not verified that the school database under preparation holds no school records.");
                    }

                    temporaryPassword = GenerateTemporaryPassword();
                    var user = new UserAccount
                    {
                        Name = userName,
                        FullName = fullName,
                        Email = email,
                        Role = Roles.Directeur,
                        TemporaryPasswordExpiresAtUtc = expiresAtUtc.UtcDateTime,
                        PasswordHash = _hasher.Hash(temporaryPassword),
                        Disabled = false,
                        MustChangePassword = true,
                        Revision = 0,
                    };
                    db.Users.Add(user);
                    using (AuditSaveChangesInterceptor.WithReason(reason))
                    {
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    }

                    await UpsertSettingAsync(
                        db,
                        SchoolDirectorTemporaryPasswordPolicy.OperationIdSettingKey(user.Id),
                        operationId,
                        ct).ConfigureAwait(false);

                    using (AuditSaveChangesInterceptor.WithReason(CreatedReason))
                    {
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    }

                    userId = user.Id;
                    outcome = SchoolDirectorProvisionOutcome.Created;
                }
                else if (users.Count == 1)
                {
                    UserAccount existing = users[0];
                    RequireProvisionableAccount(existing, userName);

                    string? marker = await ReadSettingAsync(
                        db,
                        SchoolDirectorTemporaryPasswordPolicy.OperationIdSettingKey(existing.Id),
                        ct).ConfigureAwait(false);
                    if (!string.Equals(marker, operationId, StringComparison.Ordinal))
                    {
                        throw new SchoolDirectorProvisioningException(
                            SchoolDirectorProvisioningException.AlreadyProvisionedCode,
                            "The first Directeur already exists under a different provisioning operation; use the audited reissue path instead.");
                    }

                    if (existing.TemporaryPasswordExpiresAtUtc is not DateTime storedExpiry)
                    {
                        throw new SchoolDirectorProvisioningException(
                            SchoolDirectorProvisioningException.AccountStateCode,
                            "The first Directeur provisioning marker is incomplete; inspect the school database before continuing.");
                    }

                    userId = existing.Id;
                    expiresAtUtc = new DateTimeOffset(storedExpiry, TimeSpan.Zero);
                    outcome = SchoolDirectorProvisionOutcome.AlreadyProvisioned;
                }
                else
                {
                    throw new SchoolDirectorProvisioningException(
                        SchoolDirectorProvisioningException.DatabaseNotEmptyCode,
                        "The school database is not empty; first-Directeur provisioning applies only to a database under preparation with no accounts.");
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await RollbackQuietlyAsync(tx).ConfigureAwait(false);
                throw;
            }
        }

        if (outcome != SchoolDirectorProvisionOutcome.Created)
        {
            bool recorded = await DeliveryAlreadyRecordedAsync(request.TenantId, userId, operationId, ct)
                .ConfigureAwait(false);
            return new SchoolDirectorProvisionResult(
                request.TenantId,
                userId,
                userName,
                operationId,
                expiresAtUtc,
                outcome,
                Delivery: null,
                DeliveryOutcomeRecorded: recorded);
        }

        (SchoolDirectorDeliveryReceipt receipt, bool documented) = await DeliverAndRecordAsync(
            new SchoolDirectorDelivery(
                request.TenantId,
                userId,
                userName,
                operationId,
                temporaryPassword!,
                expiresAtUtc,
                _deliveryChannel.ChannelKind,
                recipientReference,
                operatorReference),
            issuedAtUtc,
            ct).ConfigureAwait(false);

        return new SchoolDirectorProvisionResult(
            request.TenantId,
            userId,
            userName,
            operationId,
            expiresAtUtc,
            outcome,
            receipt,
            documented);
    }

    /// <summary>
    /// Explicit audited reissue for a temporary password that was not delivered
    /// or has expired. Replaces the hash (the old secret stops working),
    /// advances the revision, invalidates every outstanding password-change
    /// reference of the account and restarts the 72-hour deadline — all in one
    /// transaction under the account lock. Repeating the same operation is a
    /// no-op resume. Refused once the Directeur has changed the password.
    /// </summary>
    public async Task<SchoolDirectorReissueResult> ReissueAsync(
        SchoolDirectorReissueRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string operationId = RequireText(request.OperationId, nameof(request.OperationId), MaxOperationIdLength);
        string operatorReference = RequireText(request.OperatorReference, nameof(request.OperatorReference), MaxReferenceLength);
        string reason = RequireText(request.Reason, nameof(request.Reason), MaxReasonLength);
        string recipientReference = RequireText(request.RecipientReference, nameof(request.RecipientReference), MaxReferenceLength);
        string userName = NormalizeUserName(request.UserName);
        ArgumentOutOfRangeException.ThrowIfEqual(request.TenantId, Guid.Empty);

        DateTimeOffset issuedAtUtc = _clock.GetUtcNow().ToUniversalTime();
        DateTimeOffset expiresAtUtc = SchoolDirectorTemporaryPasswordPolicy.ComputeExpiresAtUtc(issuedAtUtc);
        string? temporaryPassword = null;
        long userId;
        int referencesInvalidated = 0;
        SchoolDirectorReissueOutcome outcome;

        await using (Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            await using IDbContextTransaction tx =
                await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
            try
            {
                await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);
                await RequireTenantIdentityAsync(db, request.TenantId, ct).ConfigureAwait(false);

                List<UserAccount> existing = await db.Users.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
                if (existing.Count != 1)
                {
                    throw new SchoolDirectorProvisioningException(
                        SchoolDirectorProvisioningException.TemporaryPasswordNotIssuedCode,
                        "There is no sole first Directeur whose temporary password can be reissued.");
                }

                long targetId = existing[0].Id;
                UserAccount user = await db.Users.FirstAsync(u => u.Id == targetId, ct).ConfigureAwait(false);
                RequireProvisionableAccount(user, userName);
                if (!user.MustChangePassword)
                {
                    throw new SchoolDirectorProvisioningException(
                        SchoolDirectorProvisioningException.TemporaryPasswordNotIssuedCode,
                        "The first Directeur has already changed the temporary password; reissue is refused.");
                }

                string? marker = await ReadSettingAsync(
                    db,
                    SchoolDirectorTemporaryPasswordPolicy.OperationIdSettingKey(user.Id),
                    ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(marker) || user.TemporaryPasswordExpiresAtUtc is null)
                {
                    throw new SchoolDirectorProvisioningException(
                        SchoolDirectorProvisioningException.TemporaryPasswordNotIssuedCode,
                        "Only a provisioned first Director can receive a replacement.");
                }
                if (string.Equals(marker, operationId, StringComparison.Ordinal))
                {
                    if (user.TemporaryPasswordExpiresAtUtc is not DateTime storedExpiry)
                    {
                        throw new SchoolDirectorProvisioningException(
                            SchoolDirectorProvisioningException.AccountStateCode,
                            "The first Directeur provisioning marker is incomplete; inspect the school database before continuing.");
                    }

                    userId = user.Id;
                    expiresAtUtc = new DateTimeOffset(storedExpiry, TimeSpan.Zero);
                    outcome = SchoolDirectorReissueOutcome.AlreadyReissued;
                }
                else
                {
                    string previousReceipt = DeliveryReasonPrefix + operationId;
                    if (await db.AuditLog.AnyAsync(a => a.EntityType == DeliveryEntityType &&
                        a.Reason == previousReceipt, ct).ConfigureAwait(false))
                    {
                        throw new SchoolDirectorProvisioningException(
                            SchoolDirectorProvisioningException.OperationMismatchCode,
                            "A superseded operation cannot issue a new credential.");
                    }
                    temporaryPassword = GenerateTemporaryPassword();
                    user.TemporaryPasswordExpiresAtUtc = expiresAtUtc.UtcDateTime;
                    user.PasswordHash = _hasher.Hash(temporaryPassword);
                    user.MustChangePassword = true;
                    user.Revision = checked(user.Revision + 1);

                    referencesInvalidated = await _referenceInvalidator
                        .InvalidateAsync(db, request.TenantId, user.Id, issuedAtUtc, ct)
                        .ConfigureAwait(false);

                    await UpsertSettingAsync(
                        db,
                        SchoolDirectorTemporaryPasswordPolicy.OperationIdSettingKey(user.Id),
                        operationId,
                        ct).ConfigureAwait(false);


                    using (AuditSaveChangesInterceptor.WithReason(reason))
                    {
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    }

                    userId = user.Id;
                    outcome = SchoolDirectorReissueOutcome.Reissued;
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await RollbackQuietlyAsync(tx).ConfigureAwait(false);
                throw;
            }
        }

        if (outcome != SchoolDirectorReissueOutcome.Reissued)
        {
            bool recorded = await DeliveryAlreadyRecordedAsync(request.TenantId, userId, operationId, ct)
                .ConfigureAwait(false);
            return new SchoolDirectorReissueResult(
                request.TenantId,
                userId,
                userName,
                operationId,
                expiresAtUtc,
                outcome,
                Delivery: null,
                DeliveryOutcomeRecorded: recorded,
                PasswordChangeReferencesInvalidated: 0);
        }

        (SchoolDirectorDeliveryReceipt receipt, bool documented) = await DeliverAndRecordAsync(
            new SchoolDirectorDelivery(
                request.TenantId,
                userId,
                userName,
                operationId,
                temporaryPassword!,
                expiresAtUtc,
                _deliveryChannel.ChannelKind,
                recipientReference,
                operatorReference),
            issuedAtUtc,
            ct).ConfigureAwait(false);

        return new SchoolDirectorReissueResult(
            request.TenantId,
            userId,
            userName,
            operationId,
            expiresAtUtc,
            outcome,
            receipt,
            documented,
            referencesInvalidated);
    }

    /// <summary>
    /// Records a D05 delivery outcome (time, channel, verified recipient,
    /// result — never the secret) in the school audit log. Idempotent per
    /// operation: a second recording returns the first record's outcome.
    /// </summary>
    public async Task<SchoolDirectorDeliveryDocumentationResult> RecordDeliveryOutcomeAsync(
        SchoolDirectorDeliveryOutcome outcome,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentOutOfRangeException.ThrowIfEqual(outcome.TenantId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outcome.UserId);
        string operationId = RequireText(outcome.OperationId, nameof(outcome.OperationId), MaxOperationIdLength);
        _ = RequireText(outcome.ChannelKind, nameof(outcome.ChannelKind), 64);
        _ = RequireText(outcome.RecipientReference, nameof(outcome.RecipientReference), MaxReferenceLength);
        _ = RequireText(outcome.OutcomeCode, nameof(outcome.OutcomeCode), 64);

        string entityId = outcome.UserId.ToString(CultureInfo.InvariantCulture);
        string reason = DeliveryReasonPrefix + operationId;
        DateTimeOffset recordedAtUtc = outcome.RecordedAtUtc.ToUniversalTime();

        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction tx =
            await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
        try
        {
            await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);
            AuditLogEntry? existing = await db.AuditLog.AsNoTracking()
                .FirstOrDefaultAsync(
                    a => a.EntityType == DeliveryEntityType && a.EntityId == entityId && a.Reason == reason,
                    ct)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return new SchoolDirectorDeliveryDocumentationResult(
                    AlreadyRecorded: true,
                    new DateTimeOffset(existing.UtcAt, TimeSpan.Zero));
            }

            string afterJson = JsonSerializer.Serialize(new
            {
                TenantId = outcome.TenantId.ToString("D"),
                OperationId = operationId,
                ChannelKind = outcome.ChannelKind,
                RecipientReference = outcome.RecipientReference,
                Delivered = outcome.Delivered,
                OutcomeCode = outcome.OutcomeCode,
                RecordedAtUtc = SchoolDirectorTemporaryPasswordPolicy.FormatExpiry(recordedAtUtc),
            });
            db.AuditLog.Add(new AuditLogEntry
            {
                UtcAt = recordedAtUtc.UtcDateTime,
                ActorUserId = null,
                Action = AuditAction.Created,
                EntityType = DeliveryEntityType,
                EntityId = entityId,
                AfterJson = afterJson,
                Reason = reason,
            });
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new SchoolDirectorDeliveryDocumentationResult(
                AlreadyRecorded: false,
                recordedAtUtc);
        }
        catch
        {
            await RollbackQuietlyAsync(tx).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Stored temporary-password deadline for an account, or null when none was issued.</summary>
    public async Task<DateTimeOffset?> GetTemporaryPasswordExpiresAtUtcAsync(
        long userId,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        DateTime? expiry = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => u.TemporaryPasswordExpiresAtUtc).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        return expiry.HasValue ? new DateTimeOffset(expiry.Value, TimeSpan.Zero) : null;
    }

    private async Task<(SchoolDirectorDeliveryReceipt Receipt, bool Documented)> DeliverAndRecordAsync(
        SchoolDirectorDelivery delivery,
        DateTimeOffset attemptedAtUtc,
        CancellationToken ct)
    {
        SchoolDirectorDeliveryReceipt receipt;
        try
        {
            receipt = await _deliveryChannel.DeliverOnceAsync(delivery, ct).ConfigureAwait(false);
            if (receipt.TenantId != delivery.TenantId || receipt.UserId != delivery.UserId ||
                receipt.OperationId != delivery.OperationId || receipt.ChannelKind != delivery.ChannelKind ||
                receipt.DeliveredAtUtc >= delivery.ExpiresAtUtc || receipt.DeliveredAtUtc < attemptedAtUtc)
            {
                throw new InvalidOperationException("Delivery receipt does not match the issued credential.");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The secret must not ride exception text into logs: keep the type name only.
            receipt = new SchoolDirectorDeliveryReceipt(
                delivery.TenantId,
                delivery.UserId,
                delivery.OperationId,
                delivery.ChannelKind,
                attemptedAtUtc,
                SchoolDirectorDeliveryStatus.Failed,
                ex.GetType().Name);
        }

        var outcome = new SchoolDirectorDeliveryOutcome(
            delivery.TenantId,
            delivery.UserId,
            delivery.OperationId,
            receipt.ChannelKind,
            delivery.RecipientReference,
            Delivered: receipt.Status != SchoolDirectorDeliveryStatus.Failed,
            OutcomeCode: receipt.Status switch
            {
                SchoolDirectorDeliveryStatus.Delivered => SchoolDirectorDeliveryOutcomeCodes.Delivered,
                SchoolDirectorDeliveryStatus.AlreadyDelivered => SchoolDirectorDeliveryOutcomeCodes.AlreadyDelivered,
                _ => SchoolDirectorDeliveryOutcomeCodes.Failed,
            },
            RecordedAtUtc: receipt.DeliveredAtUtc);

        try
        {
            _ = await RecordDeliveryOutcomeAsync(outcome, ct).ConfigureAwait(false);
            return (receipt, true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Delivery already happened; the coordinator can retry documentation.
            return (receipt, false);
        }
    }

    private async Task<bool> DeliveryAlreadyRecordedAsync(
        Guid tenantId,
        long userId,
        string operationId,
        CancellationToken ct)
    {
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        string entityId = userId.ToString(CultureInfo.InvariantCulture);
        string reason = DeliveryReasonPrefix + operationId;
        return await db.AuditLog.AsNoTracking()
            .AnyAsync(
                a => a.EntityType == DeliveryEntityType && a.EntityId == entityId && a.Reason == reason,
                ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Fail-closed tenant check (spec 3.2 step 4 precedes step 6): on
    /// PostgreSQL the fixed <c>school_identity.identity</c> row must exist and
    /// match the registry tenant. Other providers (SQLite tests) have no such
    /// table and skip the check.
    /// </summary>
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Fixed SELECT text against the tenant identity table; no caller value is interpolated.")]
    private static async Task RequireTenantIdentityAsync(
        Pencil2DbContext db,
        Guid tenantId,
        CancellationToken ct)
    {
        if (!db.Database.IsNpgsql())
        {
            return;
        }

        List<string> present = await db.Database
            .SqlQuery<string>($"SELECT COALESCE(to_regclass('school_identity.identity')::text, '') AS \"Value\"")
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (present.Count == 0 || string.IsNullOrEmpty(present[0]))
        {
            throw new SchoolDirectorProvisioningException(
                SchoolDirectorProvisioningException.TenantIdentityMissingCode,
                "The school database tenant identity has not been fixed yet; provisioning cannot continue.");
        }

        List<Guid> rows = await db.Database
            .SqlQuery<Guid>($"SELECT tenant_id AS \"Value\" FROM school_identity.identity LIMIT 2")
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (rows.Count != 1 || rows[0] != tenantId)
        {
            throw new SchoolDirectorProvisioningException(
                SchoolDirectorProvisioningException.TenantIdentityMismatchCode,
                "The school database tenant identity does not match the registry tenant; provisioning is refused.");
        }
    }

    private static void RequireProvisionableAccount(UserAccount user, string userName)
    {
        if (user.Disabled
            || !string.Equals(Roles.Normalize(user.Role), Roles.Directeur, StringComparison.Ordinal)
            || !string.Equals(user.Name.Trim(), userName, StringComparison.OrdinalIgnoreCase))
        {
            throw new SchoolDirectorProvisioningException(
                SchoolDirectorProvisioningException.AccountStateCode,
                "The existing account is not the expected first Directeur for this operation.");
        }
    }

    private static async Task UpsertSettingAsync(
        Pencil2DbContext db,
        string key,
        string value,
        CancellationToken ct)
    {
        SettingRow? row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct).ConfigureAwait(false);
        if (row is null)
        {
            db.Settings.Add(new SettingRow { Key = key, Value = value });
        }
        else
        {
            row.Value = value;
        }
    }

    private static async Task<string?> ReadSettingAsync(
        Pencil2DbContext db,
        string key,
        CancellationToken ct)
    {
        SettingRow? row = await db.Settings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == key, ct)
            .ConfigureAwait(false);
        return row?.Value;
    }

    private static async Task RollbackQuietlyAsync(IDbContextTransaction tx)
    {
        try
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The original failure is the one to surface; disposal discards the rest.
        }
    }

    private static string GenerateTemporaryPassword()
    {
        Span<byte> bytes = stackalloc byte[TemporaryPasswordBytes];
        RandomNumberGenerator.Fill(bytes);
        return Base64Url.EncodeToString(bytes);
    }

    private static string RequireText(string? value, string paramName, int maxLength)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > maxLength || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("A non-empty value within the allowed length is required.", paramName);
        }

        return trimmed;
    }

    private static string NormalizeUserName(string? value)
    {
        string trimmed = RequireText(value, nameof(value), AccountIdentifier.MaxLength);
        return trimmed;
    }

    private static string NormalizeFullName(string? value, string userName)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return userName;
        }

        if (trimmed.Length > 512 || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("The display name exceeds the allowed length.", nameof(value));
        }

        return trimmed;
    }

    private static string? NormalizeEmail(string? value)
    {
        string? normalized = AccountIdentifier.NormalizeOptional(value);
        if (normalized is null)
        {
            return null;
        }

        if (normalized.Length > 512 || normalized.Any(char.IsControl))
        {
            throw new ArgumentException("The email exceeds the allowed length.", nameof(value));
        }

        return normalized;
    }
}
