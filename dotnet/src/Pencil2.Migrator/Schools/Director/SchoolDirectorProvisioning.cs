using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Pencil2.Migrator.Schools.Director;

/// <summary>
/// Temporary-password lifetime and storage contract for the first Directeur
/// (spec section 3.2). The login service reads the same UTC column on the account.
/// </summary>
public static class SchoolDirectorTemporaryPasswordPolicy
{
    /// <summary>Initial temporary-password lifetime from spec 3.2 step 6.</summary>
    public const int TemporaryPasswordLifetimeHours = 72;

    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(TemporaryPasswordLifetimeHours);

    /// <summary>Settings key holding the provisioning operation that issued the current temporary password.</summary>
    public static string OperationIdSettingKey(long userId) =>
        string.Create(CultureInfo.InvariantCulture, $"first_directeur.operation_id:{userId}");

    public static DateTimeOffset ComputeExpiresAtUtc(DateTimeOffset issuedAtUtc) =>
        issuedAtUtc.ToUniversalTime().Add(Lifetime);

    /// <summary>The deadline instant itself is already expired.</summary>
    public static bool IsExpired(DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) =>
        nowUtc.ToUniversalTime() >= expiresAtUtc.ToUniversalTime();

    public static string FormatExpiry(DateTimeOffset expiresAtUtc) =>
        expiresAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static bool TryParseExpiry(
        string? value,
        [NotNullWhen(true)] out DateTimeOffset? expiresAtUtc)
    {
        expiresAtUtc = null;
        if (string.IsNullOrWhiteSpace(value)
            || !DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTimeOffset parsed))
        {
            return false;
        }

        expiresAtUtc = parsed.ToUniversalTime();
        return true;
    }
}

/// <summary>
/// Provisioning refusal. Messages and codes never contain a username, a
/// password, a hash or a connection value (T25 hygiene).
/// </summary>
public sealed class SchoolDirectorProvisioningException : InvalidOperationException
{
    public const string DatabaseNotEmptyCode = "first-directeur.database-not-empty";
    public const string AlreadyProvisionedCode = "first-directeur.already-provisioned";
    public const string OperationMismatchCode = "first-directeur.operation-mismatch";
    public const string TenantIdentityMismatchCode = "first-directeur.tenant-identity-mismatch";
    public const string TenantIdentityMissingCode = "first-directeur.tenant-identity-missing";
    public const string EmptyDatabaseNotVerifiedCode = "first-directeur.empty-database-not-verified";
    public const string AccountStateCode = "first-directeur.account-state";
    public const string TemporaryPasswordNotIssuedCode = "first-directeur.temporary-password-not-issued";

    public SchoolDirectorProvisioningException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>
/// One monitored provisioning attempt for the first Directeur of a school
/// database still being prepared (spec 3.2 steps 5-6). <see cref="OperationId"/>
/// is the stable idempotency identity the coordinator reuses on resume;
/// <see cref="SchoolDatabaseVerifiedEmpty"/> is the coordinator's attestation
/// that step 5 found no school records from another tenant.
/// </summary>
public sealed record SchoolDirectorProvisionRequest(
    Guid TenantId,
    string OperationId,
    string OperatorReference,
    string Reason,
    string UserName,
    string? FullName,
    string? Email,
    bool SchoolDatabaseVerifiedEmpty,
    string RecipientReference);

/// <summary>
/// Audited replacement of an undelivered or expired temporary password
/// (spec 3.2 step 6 and the failure paragraph). This is the only path that
/// mints a new secret after the first one; resume never reissues implicitly.
/// </summary>
public sealed record SchoolDirectorReissueRequest(
    Guid TenantId,
    string OperationId,
    string OperatorReference,
    string Reason,
    string UserName,
    string RecipientReference);

public enum SchoolDirectorProvisionOutcome
{
    Created = 0,
    AlreadyProvisioned = 1,
}

public enum SchoolDirectorReissueOutcome
{
    Reissued = 0,
    AlreadyReissued = 1,
}

/// <summary>
/// Provisioning result. Carries no secret: the temporary password exists only
/// inside the delivery channel call, so results are safe to log (D05).
/// </summary>
public sealed record SchoolDirectorProvisionResult(
    Guid TenantId,
    long UserId,
    string UserName,
    string OperationId,
    DateTimeOffset TemporaryPasswordExpiresAtUtc,
    SchoolDirectorProvisionOutcome Outcome,
    SchoolDirectorDeliveryReceipt? Delivery,
    bool DeliveryOutcomeRecorded);

/// <summary>Reissue result. Carries no secret; see <see cref="SchoolDirectorProvisionResult"/>.</summary>
public sealed record SchoolDirectorReissueResult(
    Guid TenantId,
    long UserId,
    string UserName,
    string OperationId,
    DateTimeOffset TemporaryPasswordExpiresAtUtc,
    SchoolDirectorReissueOutcome Outcome,
    SchoolDirectorDeliveryReceipt? Delivery,
    bool DeliveryOutcomeRecorded,
    int PasswordChangeReferencesInvalidated);

/// <summary>
/// D05 delivery documentation outcome, recorded without the secret in the
/// school audit log. <see cref="OutcomeCode"/> is one of the
/// <c>SchoolDirectorDeliveryOutcomeCodes</c> values.
/// </summary>
public sealed record SchoolDirectorDeliveryOutcome(
    Guid TenantId,
    long UserId,
    string OperationId,
    string ChannelKind,
    string RecipientReference,
    bool Delivered,
    string OutcomeCode,
    DateTimeOffset RecordedAtUtc);

public sealed record SchoolDirectorDeliveryDocumentationResult(
    bool AlreadyRecorded,
    DateTimeOffset RecordedAtUtc);

public static class SchoolDirectorDeliveryOutcomeCodes
{
    public const string Delivered = "delivered";
    public const string Failed = "failed";
    public const string AlreadyDelivered = "already-delivered";
}
