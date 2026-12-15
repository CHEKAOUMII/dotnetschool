using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Migrator.Schools.Director;

namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>
/// One first-director activation attempt (batch 14 wiring). The invitation
/// token and the chosen password travel only in memory: the registry stores
/// the token fingerprint, the school database stores the password hash.
/// </summary>
/// <param name="TenantId">Target school (registry tenant identity).</param>
/// <param name="InvitationToken">Plaintext invitation token (256-bit, fingerprint-only at rest).</param>
/// <param name="OperationId">Stable idempotency identity reused verbatim on resume.</param>
/// <param name="UserName">Sign-in name of the first Directeur account.</param>
/// <param name="FullName">Optional display name; falls back to the username.</param>
/// <param name="Email">Optional email identifier.</param>
/// <param name="NewPassword">Password chosen by the director during activation (never logged).</param>
/// <param name="Actor">Audit actor recorded in the registry (never a secret).</param>
/// <param name="Reason">Stated reason recorded in the school audit log (never a secret).</param>
/// <param name="SchoolDatabaseVerifiedEmpty">
/// Coordinator attestation, mirroring the manual provisioner, that the school
/// database under preparation holds no school records. Required before the
/// empty-database branch may create the account.
/// </param>
public sealed record FirstDirectorActivationRequest(
    Guid TenantId,
    string InvitationToken,
    string OperationId,
    string UserName,
    string? FullName,
    string? Email,
    string NewPassword,
    string Actor,
    string Reason,
    bool SchoolDatabaseVerifiedEmpty,
    SchoolDatabaseEmptinessProof? EmptinessProof = null,
    string? DocumentSchoolName = null);

public enum FirstDirectorActivationOutcome
{
    Activated = 0,
    AlreadyActivatedBySameOperation = 1,

    /// <summary>
    /// Uniform rejection: unknown/expired/superseded/consumed/foreign
    /// invitation, conflicting operation, or a school database whose single
    /// existing account does not match this operation. The winner's password
    /// is never changed on this path.
    /// </summary>
    Rejected = 2,
}

/// <summary>Activation receipt. Carries no secret and no session token.</summary>
public sealed record FirstDirectorActivationResult(
    FirstDirectorActivationOutcome Outcome,
    Guid TenantId,
    long? UserId,
    string? UserName,
    string? AccountCreationTraceId)
{
    public static FirstDirectorActivationResult Rejected(Guid tenantId) =>
        new(FirstDirectorActivationOutcome.Rejected, tenantId, null, null, null);
}

/// <summary>
/// First-director activation wired to real databases (batch 14, feature 14):
/// atomic registry reservation → first-directeur account effect inside the
/// target school database → registry consumption + tenant activation, only
/// after the school effect matches. The manual path
/// (<see cref="SchoolDirectorProvisioner"/>) and this path converge on ONE
/// audited directeur effect: both run under the account advisory lock,
/// require the school tenant identity to match, refuse a non-empty database
/// with a different operation marker, and record the operation id in the
/// same <c>first_directeur.operation_id:{userId}</c> setting. A manual
/// account (temporary password, <c>MustChangePassword</c>) therefore blocks
/// invitation activation without being touched, just as an
/// invitation-created account (chosen password, no forced change) is the
/// resume target for the same operation and a stranger to every other.
/// </summary>
/// <remarks>
/// Interruption contract (P14-I05): if the process stops after the school
/// transaction commits but before the registry confirmation, the tenant
/// stays <c>AwaitingActivation</c> and the invitation stays
/// <c>Reserved</c>. Resuming with the same operation id re-verifies the
/// school effect by marker + trace (no second account, no password reset)
/// and completes the confirmation; a different operation id is rejected.
/// The optional <paramref name="afterSchoolEffectBeforeRegistryConfirm"/>
/// hook exists so tests can inject exactly that interruption; production
/// callers leave it null.
/// </remarks>
public sealed class FirstDirectorActivationService
{
    internal const string ActivatedReason = "first-directeur-invitation-activated";
    internal const string TracePrefix = "invitation-activation:";

    private const int MaxOperationIdLength = 128;
    private const int MaxReferenceLength = 256;
    private const int MaxReasonLength = 512;
    private const int MinPasswordLength = 8;

    private readonly RegistryInvitationStore _registry;
    private readonly IDbContextFactory<Pencil2DbContext> _schoolFactory;
    private readonly IPasswordHasher _hasher;
    private readonly TimeProvider _clock;
    private readonly SchoolDatabaseEmptinessProofAuthority _proofAuthority;
    private readonly Func<CancellationToken, Task>? _afterSchoolEffectBeforeRegistryConfirm;

    public FirstDirectorActivationService(
        RegistryInvitationStore registry,
        IDbContextFactory<Pencil2DbContext> schoolFactory,
        IPasswordHasher hasher,
        TimeProvider clock,
        Func<CancellationToken, Task>? afterSchoolEffectBeforeRegistryConfirm = null,
        SchoolDatabaseEmptinessProofAuthority? proofAuthority = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _schoolFactory = schoolFactory ?? throw new ArgumentNullException(nameof(schoolFactory));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _proofAuthority = proofAuthority ?? SchoolDatabaseEmptinessProofAuthority.ProcessDefault;
        _afterSchoolEffectBeforeRegistryConfirm = afterSchoolEffectBeforeRegistryConfirm;
    }

    /// <summary>Account-creation trace presented to the registry at consumption time.</summary>
    internal static string TraceFor(string operationId) => TracePrefix + operationId.Trim();

    internal static string InvitationTraceSettingKey(long userId) =>
        string.Create(CultureInfo.InvariantCulture, $"first_directeur.invitation_trace:{userId}");

    /// <summary>
    /// Runs one activation attempt. Malformed input (empty identifiers or a
    /// short password) throws <see cref="ArgumentException"/> before any
    /// database contact; every invitation/account mismatch returns
    /// <see cref="FirstDirectorActivationOutcome.Rejected"/> uniformly.
    /// </summary>
    public async Task<FirstDirectorActivationResult> ActivateAsync(
        FirstDirectorActivationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfEqual(request.TenantId, Guid.Empty);
        string operationId = RequireText(request.OperationId, nameof(request.OperationId), MaxOperationIdLength);
        string actor = RequireText(request.Actor, nameof(request.Actor), MaxReferenceLength);
        string reason = RequireText(request.Reason, nameof(request.Reason), MaxReasonLength);
        string userName = NormalizeUserName(request.UserName);
        string fullName = NormalizeFullName(request.FullName, userName);
        string? email = NormalizeEmail(request.Email);
        string? documentSchoolName = NormalizeOptionalDocumentSchoolName(request.DocumentSchoolName);
        if (string.IsNullOrWhiteSpace(request.InvitationToken))
        {
            throw new ArgumentException("An invitation token is required.", nameof(request));
        }

        if (request.NewPassword is null || request.NewPassword.Length < MinPasswordLength)
        {
            throw new ArgumentException(
                $"The chosen password must be at least {MinPasswordLength} characters.",
                nameof(request));
        }

        string trace = TraceFor(operationId);
        DateTimeOffset nowUtc = _clock.GetUtcNow().ToUniversalTime();

        RegistryInvitationReserveOutcome reserve = await _registry.TryReserveAsync(
            request.TenantId, request.InvitationToken, operationId, actor, nowUtc, ct).ConfigureAwait(false);

        switch (reserve)
        {
            case RegistryInvitationReserveOutcome.Rejected:
                return FirstDirectorActivationResult.Rejected(request.TenantId);

            case RegistryInvitationReserveOutcome.AlreadyConsumedBySameOperation:
            {
                // Resume after a completed activation: verify the school
                // effect still matches without touching the password, then
                // let the registry confirmation repair/confirm idempotently.
                SchoolEffectResult existing = await VerifySchoolEffectAsync(
                    request.TenantId, userName, operationId, trace, ct).ConfigureAwait(false);
                if (!existing.Matches)
                {
                    return FirstDirectorActivationResult.Rejected(request.TenantId);
                }

                RegistryInvitationConsumeOutcome consumed = await _registry
                    .ConfirmAccountCreatedAndConsumeAsync(
                        request.TenantId, request.InvitationToken, operationId, trace, actor, nowUtc, ct)
                    .ConfigureAwait(false);
                return consumed == RegistryInvitationConsumeOutcome.Rejected
                    ? FirstDirectorActivationResult.Rejected(request.TenantId)
                    : new FirstDirectorActivationResult(
                        FirstDirectorActivationOutcome.AlreadyActivatedBySameOperation,
                        request.TenantId, existing.UserId, userName, trace);
            }

            case RegistryInvitationReserveOutcome.Reserved:
            case RegistryInvitationReserveOutcome.AlreadyReservedBySameOperation:
                break;

            default:
                return FirstDirectorActivationResult.Rejected(request.TenantId);
        }

        SchoolEffectResult effect = await ApplySchoolEffectAsync(
            request, operationId, userName, fullName, email, documentSchoolName, trace, reason, ct).ConfigureAwait(false);
        if (!effect.Matches)
        {
            // Another operation (manual provisioning or a competing
            // activation) owns the single account. The reservation stands,
            // the tenant stays AwaitingActivation, and the winner's
            // password is untouched.
            return FirstDirectorActivationResult.Rejected(request.TenantId);
        }

        if (_afterSchoolEffectBeforeRegistryConfirm is not null)
        {
            await _afterSchoolEffectBeforeRegistryConfirm(ct).ConfigureAwait(false);
        }

        RegistryInvitationConsumeOutcome confirmation = await _registry
            .ConfirmAccountCreatedAndConsumeAsync(
                request.TenantId, request.InvitationToken, operationId, trace, actor,
                _clock.GetUtcNow().ToUniversalTime(), ct)
            .ConfigureAwait(false);
        if (confirmation == RegistryInvitationConsumeOutcome.Rejected)
        {
            return FirstDirectorActivationResult.Rejected(request.TenantId);
        }

        return new FirstDirectorActivationResult(
            reserve == RegistryInvitationReserveOutcome.Reserved && effect.Created
                ? FirstDirectorActivationOutcome.Activated
                : FirstDirectorActivationOutcome.AlreadyActivatedBySameOperation,
            request.TenantId, effect.UserId, userName, trace);
    }

    /// <summary>
    /// Identity preview for the activation entry: delegates to the registry
    /// store. Preview reserves and consumes nothing and creates no account.
    /// </summary>
    public Task<RegistryInvitationPreviewResult> PreviewAsync(
        Guid tenantId,
        string? candidateTokenText,
        CancellationToken ct = default) =>
        _registry.TryPreviewAsync(tenantId, candidateTokenText, _clock.GetUtcNow().ToUniversalTime(), ct);

    private sealed record SchoolEffectResult(bool Matches, bool Created, long UserId);

    /// <summary>
    /// The school-side effect, under the account advisory lock in one
    /// transaction — the provisioner pattern: empty database creates the
    /// chosen-password directeur; a single account resumes only when its
    /// operation marker and invitation trace match this operation exactly.
    /// </summary>
    private async Task<SchoolEffectResult> ApplySchoolEffectAsync(
        FirstDirectorActivationRequest request,
        string operationId,
        string userName,
        string fullName,
        string? email,
        string? documentSchoolName,
        string trace,
        string reason,
        CancellationToken ct)
    {
        await using Pencil2DbContext db = await _schoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
        try
        {
            await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);
            await RequireTenantIdentityAsync(db, request.TenantId, ct).ConfigureAwait(false);

            List<UserAccount> users = await db.Users.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
            SchoolEffectResult result;
            if (users.Count == 0)
            {
                bool verifiedInTx = request.SchoolDatabaseVerifiedEmpty
                    && await SchoolDatabaseEmptinessVerifier.VerifyProofAndEmptinessInTransactionAsync(
                        db, request.TenantId, request.EmptinessProof, _proofAuthority, ct)
                        .ConfigureAwait(false);
                if (!verifiedInTx)
                {
                    await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                    return new SchoolEffectResult(false, false, 0);
                }

                var user = new UserAccount
                {
                    Name = userName,
                    FullName = fullName,
                    Email = email,
                    Role = Roles.Directeur,
                    TemporaryPasswordExpiresAtUtc = null,
                    PasswordHash = _hasher.Hash(request.NewPassword),
                    Disabled = false,
                    // The director chose this password during activation, so
                    // no second temporary-password prompt may follow (P14-I08).
                    MustChangePassword = false,
                    Revision = 0,
                };
                db.Users.Add(user);
                using (AuditSaveChangesInterceptor.WithReason(reason))
                {
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }

                await UpsertSettingAsync(
                    db, SchoolDirectorTemporaryPasswordPolicy.OperationIdSettingKey(user.Id), operationId, ct)
                    .ConfigureAwait(false);
                await UpsertSettingAsync(
                    db, InvitationTraceSettingKey(user.Id), trace, ct).ConfigureAwait(false);
                if (documentSchoolName is not null)
                {
                    await UpsertSchoolIdentityAsync(db, SchoolIdentityKeys.SchoolName, documentSchoolName, ct)
                        .ConfigureAwait(false);
                }

                using (AuditSaveChangesInterceptor.WithReason(ActivatedReason))
                {
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }

                result = new SchoolEffectResult(true, true, user.Id);
            }
            else if (users.Count == 1)
            {
                UserAccount existing = users[0];
                string? marker = await ReadSettingAsync(
                    db, SchoolDirectorTemporaryPasswordPolicy.OperationIdSettingKey(existing.Id), ct)
                    .ConfigureAwait(false);
                string? storedTrace = await ReadSettingAsync(
                    db, InvitationTraceSettingKey(existing.Id), ct).ConfigureAwait(false);
                bool matches = IsMatchingAccount(existing, userName)
                    && string.Equals(marker, operationId, StringComparison.Ordinal)
                    && string.Equals(storedTrace, trace, StringComparison.Ordinal);
                result = new SchoolEffectResult(matches, false, matches ? existing.Id : 0);
            }
            else
            {
                result = new SchoolEffectResult(false, false, 0);
            }

            if (result.Matches)
            {
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
            }

            return result;
        }
        catch
        {
            await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Read-only verification of an already-committed school effect (resume path).</summary>
    private async Task<SchoolEffectResult> VerifySchoolEffectAsync(
        Guid tenantId,
        string userName,
        string operationId,
        string trace,
        CancellationToken ct)
    {
        await using Pencil2DbContext db = await _schoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
        try
        {
            await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);
            await RequireTenantIdentityAsync(db, tenantId, ct).ConfigureAwait(false);

            List<UserAccount> users = await db.Users.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
            SchoolEffectResult result = new(false, false, 0);
            if (users.Count == 1)
            {
                UserAccount existing = users[0];
                string? marker = await ReadSettingAsync(
                    db, SchoolDirectorTemporaryPasswordPolicy.OperationIdSettingKey(existing.Id), ct)
                    .ConfigureAwait(false);
                string? storedTrace = await ReadSettingAsync(
                    db, InvitationTraceSettingKey(existing.Id), ct).ConfigureAwait(false);
                bool matches = IsMatchingAccount(existing, userName)
                    && string.Equals(marker, operationId, StringComparison.Ordinal)
                    && string.Equals(storedTrace, trace, StringComparison.Ordinal);
                result = new SchoolEffectResult(matches, false, matches ? existing.Id : 0);
            }

            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
            throw;
        }
    }

    private static bool IsMatchingAccount(UserAccount user, string userName) =>
        !user.Disabled
        && string.Equals(Roles.Normalize(user.Role), Roles.Directeur, StringComparison.Ordinal)
        && string.Equals(user.Name.Trim(), userName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Fail-closed tenant check (same pattern as the manual provisioner): on
    /// PostgreSQL the fixed <c>school_identity.identity</c> row must exist
    /// and match the registry tenant. Other providers (SQLite tests) skip it.
    /// A mismatch throws — a misdirected destination is an operator/host
    /// fault, not a uniformly-rejectable invitation outcome.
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
                "The school database tenant identity has not been fixed yet; activation cannot continue.");
        }

        List<Guid> rows = await db.Database
            .SqlQuery<Guid>($"SELECT tenant_id AS \"Value\" FROM school_identity.identity LIMIT 2")
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (rows.Count != 1 || rows[0] != tenantId)
        {
            throw new SchoolDirectorProvisioningException(
                SchoolDirectorProvisioningException.TenantIdentityMismatchCode,
                "The school database tenant identity does not match the registry tenant; activation is refused.");
        }
    }

    private static async Task UpsertSchoolIdentityAsync(
        Pencil2DbContext db,
        string key,
        string value,
        CancellationToken ct)
    {
        SchoolIdentityRow? row = await db.SchoolIdentity.FirstOrDefaultAsync(s => s.Key == key, ct)
            .ConfigureAwait(false);
        if (row is null)
        {
            db.SchoolIdentity.Add(new SchoolIdentityRow { Key = key, Value = value });
        }
        else
        {
            row.Value = value;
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
            // The original outcome is the one to surface; disposal discards the rest.
        }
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

    private static string NormalizeUserName(string? value) =>
        RequireText(value, nameof(value), AccountIdentifier.MaxLength);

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

    private static string? NormalizeOptionalDocumentSchoolName(string? value)
    {
        string? normalized = InvitationConstants.NormalizeOptionalDocumentSchoolName(value);
        if (normalized is null)
        {
            return null;
        }

        if (normalized.Length > 512 || normalized.Any(char.IsControl))
        {
            throw new ArgumentException("The document school name exceeds the allowed length.", nameof(value));
        }

        return normalized;
    }
}
