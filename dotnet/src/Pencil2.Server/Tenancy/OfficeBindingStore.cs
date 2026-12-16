using System.Buffers.Text;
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
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;

namespace Pencil2.Server.Tenancy;

internal enum OfficeBindingValidationStatus
{
    Active,
    Invalid,
    Revoked,
}

internal sealed record OfficeBindingValidationResult(
    OfficeBindingValidationStatus Status,
    Guid BindingId = default,
    string OfficeLabel = "",
    string? SchoolDisplayName = null,
    string? LogoBase64 = null);

internal enum BindDirecteurOutcomeKind
{
    Succeeded,
    InvalidCredentials,
    LockedOut,
    PasswordChangeRequired,
    TooManyBindings,
}

internal sealed record BindDirecteurOutcome(
    BindDirecteurOutcomeKind Kind,
    OfficeBindingCredentialsResponse? Credentials = null,
    LoginResult? LoginResult = null);

internal enum RedeemEnrollmentOutcomeKind
{
    Succeeded,
    InvalidEnrollment,
    TooManyBindings,
}

internal sealed record RedeemEnrollmentOutcome(
    RedeemEnrollmentOutcomeKind Kind,
    OfficeBindingCredentialsResponse? Credentials = null);

internal enum RevokeOfficeBindingOutcomeKind
{
    Revoked,
    NotFound,
}

internal sealed record RevokeOfficeBindingOutcome(
    RevokeOfficeBindingOutcomeKind Kind,
    RevokeOfficeBindingResponse? Response = null);

internal enum ReapproveOfficeOutcomeKind
{
    Succeeded,
    NotFound,
    PreviouslyRevoked,
    NotSuspended,
    AlreadyReapproved,
    SuccessorRequired,
    TooManyBindings,
}

internal sealed record ReapproveOfficeOutcome(
    ReapproveOfficeOutcomeKind Kind,
    CreateOfficeEnrollmentResponse? Response = null);

/// <summary>
/// Durable per-school persistence for office device bindings, one-time office
/// enrollment tokens, and session-to-binding pins. Stored in the school's own
/// <c>settings</c> table (plus <c>server_sessions</c> deletion on revoke and
/// secret-free <c>audit_logs</c> entries), requiring zero schema migrations and
/// operating strictly inside the verified <see cref="TenantOperationScope"/>.
/// </summary>
internal sealed class OfficeBindingStore(
    AmbientDbScope ambientDb,
    IDbContextFactory<Pencil2DbContext> schoolFactory,
    IDbContextFactory<ServerOperationalDbContext> operationalFactory,
    IPasswordHasher passwordHasher,
    IUserCredentialStore credentialStore,
    TimeProvider clock,
    IOptions<OfficeBindingOptions> options,
    IConfigVersionService? configVersion = null,
    TenantOperationScope? tenantScope = null,
    ISchoolSessionAssignmentValidator? assignmentValidator = null)
{
    internal const string DeviceKeyPrefix = "office_binding.device.";
    internal const string EnrollmentKeyPrefix = "office_binding.enrollment.";
    // 19 prefix characters + 44 Base64 characters fit the 64-character audit entity_id.
    internal const string SessionKeyPrefix = "office_binding.pin.";
    private const int MaxOfficeLabelLength = 120;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly AmbientDbScope _ambientDb = ambientDb ?? throw new ArgumentNullException(nameof(ambientDb));
    private readonly IDbContextFactory<Pencil2DbContext> _schoolFactory = schoolFactory ?? throw new ArgumentNullException(nameof(schoolFactory));
    private readonly IDbContextFactory<ServerOperationalDbContext> _operationalFactory = operationalFactory ?? throw new ArgumentNullException(nameof(operationalFactory));
    private readonly IPasswordHasher _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));
    private readonly IUserCredentialStore _credentialStore = credentialStore ?? throw new ArgumentNullException(nameof(credentialStore));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IOptions<OfficeBindingOptions> _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly IConfigVersionService? _configVersion = configVersion;
    private readonly TenantOperationScope? _tenantScope = tenantScope;
    // Optional stage-11 seam: absent (legacy hosts) preserves today's
    // binding behaviour exactly; present, migrated tenants refuse the
    // pre-session local-password binding paths below.
    private readonly ISchoolSessionAssignmentValidator? _assignmentValidator = assignmentValidator;

    public async Task<BindDirecteurOutcome> BindWithDirecteurAsync(
        Guid tenantId,
        string schoolCode,
        string officeLabel,
        string userName,
        string password,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        string normalizedLabel = NormalizeOfficeLabel(officeLabel);
        LoginService loginService = new(_passwordHasher, _credentialStore, new SessionContext(), _clock);
        LoginResult auth = await loginService.LoginAsync(userName, password, ct).ConfigureAwait(false);

        if (auth.PasswordChangeRequired)
        {
            return new BindDirecteurOutcome(BindDirecteurOutcomeKind.PasswordChangeRequired, LoginResult: auth);
        }

        if (string.Equals(auth.ErrorCode, "LOCKED_OUT", StringComparison.Ordinal))
        {
            return new BindDirecteurOutcome(BindDirecteurOutcomeKind.LockedOut, LoginResult: auth);
        }

        // Non-directeur roles must be indistinguishable from invalid credentials
        // on this unauthenticated endpoint to avoid role/account enumeration.
        if (!auth.Succeeded
            || auth.User is null
            || !string.Equals(Roles.Normalize(auth.User.Role), Roles.Directeur, StringComparison.Ordinal))
        {
            return new BindDirecteurOutcome(BindDirecteurOutcomeKind.InvalidCredentials, LoginResult: auth);
        }

        await using DbContextLease lease = _ambientDb.Lease();
        Pencil2DbContext db = lease.Context;
        await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);

        // Stage 11: the local-password bind-directeur path must never mint an
        // office binding for a personally managed directeur, nor for any
        // local directeur of a migrated tenant. Masked as invalid
        // credentials, exactly like a non-directeur account on this endpoint.
        UserAccount? localUser = await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == auth.User.Id, ct)
            .ConfigureAwait(false);
        if (localUser?.IsPersonallyManagedDirector == true
            || await IsPersonalModeEnforcedAsync(tenantId, ct).ConfigureAwait(false))
        {
            return new BindDirecteurOutcome(BindDirecteurOutcomeKind.InvalidCredentials, LoginResult: auth);
        }

        if (await CountActiveBindingsAsync(db, tenantId, ct).ConfigureAwait(false) >= _options.Value.EffectiveMaxActiveBindingsPerSchool)
        {
            return new BindDirecteurOutcome(BindDirecteurOutcomeKind.TooManyBindings);
        }

        OfficeBindingCredentialsResponse issued = await IssueDeviceBindingAsync(
            db,
            tenantId,
            schoolCode,
            normalizedLabel,
            auth.User.Id,
            auth.User.Name,
            auditAction: "office_binding.bound_directeur",
            auditReason: "first-or-directeur-office-binding",
            ct).ConfigureAwait(false);

        return new BindDirecteurOutcome(BindDirecteurOutcomeKind.Succeeded, Credentials: issued);
    }

    public async Task<CreateOfficeEnrollmentResponse> CreateEnrollmentAsync(
        Guid tenantId,
        string schoolCode,
        long actorUserId,
        string actorUserName,
        string officeLabel,
        int? expiresInHours,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        string normalizedLabel = NormalizeOfficeLabel(officeLabel);
        int lifetimeHours = _options.Value.EffectiveEnrollmentLifetimeHours(expiresInHours);
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        DateTimeOffset expiresAt = now.AddHours(lifetimeHours);

        Guid enrollmentId = Guid.NewGuid();
        string rawToken = GenerateOpaqueSecret();
        string codeHash = OfficeBindingToken.ComputeSha256Hex(rawToken);

        Guid? sponsor = null;
        if (await IsPersonalModeEnforcedAsync(tenantId, ct).ConfigureAwait(false))
        {
            sponsor = await _assignmentValidator!.CurrentOfficeSponsorAsync(tenantId, actorUserId, ct)
                .ConfigureAwait(false) ?? throw new InvalidOperationException("Office requires a current director.");
        }

        StoredOfficeEnrollment record = new(
            EnrollmentId: enrollmentId,
            TenantId: tenantId,
            OfficeLabel: normalizedLabel,
            CodeHash: codeHash,
            Status: OfficeEnrollmentStatuses.Issued,
            CreatedAtUtc: now,
            ExpiresAtUtc: expiresAt,
            CreatedByUserId: actorUserId,
            CreatedByUserName: actorUserName.Trim(),
            ConsumedAtUtc: null,
            ConsumedBindingId: null,
            SponsorAssignmentId: sponsor);

        await using DbContextLease lease = _ambientDb.Lease();
        Pencil2DbContext db = lease.Context;
        await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);

        db.Settings.Add(new SettingRow
        {
            Key = EnrollmentKey(enrollmentId),
            Value = JsonSerializer.Serialize(record, JsonOptions),
        });
        AddAuditLog(
            db,
            actorUserId,
            AuditAction.Created,
            "OfficeEnrollment",
            enrollmentId.ToString("N"),
            new { officeLabel = normalizedLabel, expiresAtUtc = expiresAt },
            "office-enrollment-issued",
            now);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return new CreateOfficeEnrollmentResponse(
            enrollmentId,
            LoginCode.Normalize(schoolCode),
            normalizedLabel,
            rawToken,
            expiresAt);
    }

    public async Task<RedeemEnrollmentOutcome> RedeemEnrollmentAsync(
        Guid tenantId,
        string schoolCode,
        string rawEnrollmentToken,
        string officeLabel,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty || string.IsNullOrWhiteSpace(rawEnrollmentToken))
        {
            return new RedeemEnrollmentOutcome(RedeemEnrollmentOutcomeKind.InvalidEnrollment);
        }

        string candidateHash = OfficeBindingToken.ComputeSha256Hex(rawEnrollmentToken.Trim());
        byte[] candidateHashBytes = Encoding.ASCII.GetBytes(candidateHash);
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();

        await using DbContextLease lease = _ambientDb.Lease();
        Pencil2DbContext db = lease.Context;
        await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);

        List<SettingRow> rows = await db.Settings
            .Where(s => s.Key.StartsWith(EnrollmentKeyPrefix))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        SettingRow? matchedRow = null;
        StoredOfficeEnrollment? matched = null;
        foreach (SettingRow row in rows)
        {
            StoredOfficeEnrollment? candidate = Deserialize<StoredOfficeEnrollment>(row.Value);
            if (candidate is null || string.IsNullOrEmpty(candidate.CodeHash))
            {
                continue;
            }

            byte[] storedHashBytes = Encoding.ASCII.GetBytes(candidate.CodeHash);
            if (storedHashBytes.Length == candidateHashBytes.Length
                && CryptographicOperations.FixedTimeEquals(storedHashBytes, candidateHashBytes))
            {
                matchedRow = row;
                matched = candidate;
                break;
            }
        }

        if (matchedRow is null
            || matched is null
            || matched.TenantId != tenantId
            || !string.Equals(matched.Status, OfficeEnrollmentStatuses.Issued, StringComparison.Ordinal)
            || matched.ConsumedAtUtc is not null
            || now >= matched.ExpiresAtUtc)
        {
            return new RedeemEnrollmentOutcome(RedeemEnrollmentOutcomeKind.InvalidEnrollment);
        }

        // Only an invitation issued by the still-serving director can be redeemed.
        // A legacy token can never cross the cutover into personal mode.
        if ((matched.SponsorAssignmentId.HasValue || await IsPersonalModeEnforcedAsync(tenantId, ct).ConfigureAwait(false))
            && (matched.SponsorAssignmentId is not Guid assignment || _assignmentValidator is null ||
                await _assignmentValidator.CurrentOfficeSponsorAsync(tenantId, matched.CreatedByUserId, ct)
                    .ConfigureAwait(false) != assignment))
        {
            return new RedeemEnrollmentOutcome(RedeemEnrollmentOutcomeKind.InvalidEnrollment);
        }

        if (await CountActiveBindingsAsync(db, tenantId, ct).ConfigureAwait(false) >= _options.Value.EffectiveMaxActiveBindingsPerSchool)
        {
            return new RedeemEnrollmentOutcome(RedeemEnrollmentOutcomeKind.TooManyBindings);
        }

        string effectiveLabel = string.IsNullOrWhiteSpace(officeLabel)
            ? matched.OfficeLabel
            : NormalizeOfficeLabel(officeLabel);

        OfficeBindingCredentialsResponse issued = await IssueDeviceBindingAsync(
            db,
            tenantId,
            schoolCode,
            effectiveLabel,
            matched.CreatedByUserId,
            matched.CreatedByUserName,
            auditAction: "office_binding.redeemed",
            auditReason: "office-enrollment-redeemed",
            ct,
            beforeSave: _ =>
            {
                StoredOfficeEnrollment consumed = matched with
                {
                    Status = OfficeEnrollmentStatuses.Consumed,
                    ConsumedAtUtc = now,
                    ConsumedBindingId = _.BindingId,
                };
                matchedRow.Value = JsonSerializer.Serialize(consumed, JsonOptions);
            }).ConfigureAwait(false);

        return new RedeemEnrollmentOutcome(RedeemEnrollmentOutcomeKind.Succeeded, issued);
    }

    public async Task<OfficeBindingValidationResult> ValidateBindingAsync(
        Guid tenantId,
        Guid bindingId,
        string rawSecret,
        bool includeSchoolIdentity,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty || bindingId == Guid.Empty || !OfficeBindingToken.IsValidSecretShape(rawSecret))
        {
            return new OfficeBindingValidationResult(OfficeBindingValidationStatus.Invalid);
        }

        await using Pencil2DbContext db = await _schoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        SettingRow? row = await db.Settings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == DeviceKey(bindingId), ct)
            .ConfigureAwait(false);
        StoredOfficeBinding? stored = Deserialize<StoredOfficeBinding>(row?.Value);
        if (stored is null || stored.TenantId != tenantId || stored.BindingId != bindingId)
        {
            return new OfficeBindingValidationResult(OfficeBindingValidationStatus.Invalid);
        }

        string candidateHash = OfficeBindingToken.ComputeSha256Hex(rawSecret.Trim());
        byte[] candidateBytes = Encoding.ASCII.GetBytes(candidateHash);
        byte[] storedBytes = Encoding.ASCII.GetBytes(stored.SecretHash);
        if (candidateBytes.Length != storedBytes.Length
            || !CryptographicOperations.FixedTimeEquals(candidateBytes, storedBytes))
        {
            return new OfficeBindingValidationResult(OfficeBindingValidationStatus.Invalid);
        }

        if (!string.Equals(stored.Status, OfficeBindingStatuses.Active, StringComparison.Ordinal))
        {
            return new OfficeBindingValidationResult(
                OfficeBindingValidationStatus.Revoked,
                stored.BindingId,
                stored.OfficeLabel);
        }

        // Stage 11/14 separation: an assignment suspension is not a manual
        // revoke. It denies exactly like a revoked binding until the
        // successor re-approves the office and clears the suspension, and it
        // never changes the stored manual status above.
        if (stored.SuspendedByAssignmentId is not null)
        {
            return new OfficeBindingValidationResult(
                OfficeBindingValidationStatus.Revoked,
                stored.BindingId,
                stored.OfficeLabel);
        }

        string? schoolName = null;
        string? logoBase64 = null;
        if (includeSchoolIdentity)
        {
            (schoolName, logoBase64) = await ReadSchoolBannerAsync(db, ct).ConfigureAwait(false);
        }

        return new OfficeBindingValidationResult(
            OfficeBindingValidationStatus.Active,
            stored.BindingId,
            stored.OfficeLabel,
            schoolName,
            logoBase64);
    }

    public async Task<SuspendedOfficesResponse> ListSuspendedOfficesAsync(Guid tenantId, CancellationToken ct)
    {
        if (tenantId == Guid.Empty)
        {
            return new SuspendedOfficesResponse([]);
        }

        await using Pencil2DbContext db = await _schoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<SettingRow> deviceRows = await db.Settings.AsNoTracking()
            .Where(s => s.Key.StartsWith(DeviceKeyPrefix))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        Dictionary<Guid, StoredOfficeBinding> bindingsById = new();
        foreach (SettingRow row in deviceRows)
        {
            StoredOfficeBinding? binding = Deserialize<StoredOfficeBinding>(row.Value);
            if (binding is not null && binding.TenantId == tenantId)
            {
                bindingsById[binding.BindingId] = binding;
            }
        }

        Dictionary<Guid, SuspensionRow> suspensionsByBinding = await LoadLatestSuspensionsAsync(db, ct)
            .ConfigureAwait(false);

        var items = new List<SuspendedOfficeBindingDto>();
        var seenBindings = new HashSet<Guid>();

        foreach ((Guid bindingId, SuspensionRow suspension) in suspensionsByBinding)
        {
            if (!bindingsById.TryGetValue(bindingId, out StoredOfficeBinding? binding))
            {
                continue;
            }

            if (suspension.ReapprovedAtUtc is not null)
            {
                continue;
            }

            seenBindings.Add(bindingId);
            bool previouslyRevoked = string.Equals(suspension.PreviousStatus, OfficeBindingStatuses.Revoked, StringComparison.Ordinal)
                || string.Equals(binding.Status, OfficeBindingStatuses.Revoked, StringComparison.Ordinal);
            bool canReapprove = !previouslyRevoked
                && suspension.ReapprovedAtUtc is null
                && (string.Equals(binding.Status, OfficeBindingStatuses.Suspended, StringComparison.Ordinal)
                    || binding.SuspendedByAssignmentId is not null);
            items.Add(new SuspendedOfficeBindingDto(
                bindingId,
                binding.OfficeLabel,
                binding.Status,
                suspension.PreviousStatus,
                suspension.AssignmentId,
                suspension.AssignmentVersion,
                suspension.SuspendedAtUtc,
                suspension.SuspensionReason,
                binding.CreatedByUserId,
                binding.CreatedByUserName,
                canReapprove));
        }

        foreach ((Guid bindingId, StoredOfficeBinding binding) in bindingsById)
        {
            if (seenBindings.Contains(bindingId))
            {
                continue;
            }

            if (!string.Equals(binding.Status, OfficeBindingStatuses.Suspended, StringComparison.Ordinal)
                && binding.SuspendedByAssignmentId is null)
            {
                continue;
            }

            bool previouslyRevoked = string.Equals(binding.Status, OfficeBindingStatuses.Revoked, StringComparison.Ordinal);
            items.Add(new SuspendedOfficeBindingDto(
                bindingId,
                binding.OfficeLabel,
                binding.Status,
                previouslyRevoked ? OfficeBindingStatuses.Revoked : OfficeBindingStatuses.Active,
                binding.SuspendedByAssignmentId ?? Guid.Empty,
                1,
                binding.SuspendedAtUtc ?? binding.CreatedAtUtc,
                "DirectorTransferCutoff",
                binding.CreatedByUserId,
                binding.CreatedByUserName,
                !previouslyRevoked));
        }

        items.Sort((a, b) => b.SuspendedAtUtc.CompareTo(a.SuspendedAtUtc));
        return new SuspendedOfficesResponse(items);
    }

    /// <summary>
    /// Reapproves a single suspended office binding on behalf of an eligible
    /// successor director, issuing a one-time enrollment while leaving all other suspended offices and all
    /// previously disabled or revoked records untouched.
    /// </summary>
    public async Task<ReapproveOfficeOutcome> ReapproveSuspendedOfficeAsync(
        Guid tenantId,
        string schoolCode,
        Guid bindingId,
        long actorUserId,
        string actorUserName,
        Guid? currentAssignmentId,
        string? officeLabelOverride,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty || bindingId == Guid.Empty)
        {
            return new ReapproveOfficeOutcome(ReapproveOfficeOutcomeKind.NotFound);
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using DbContextLease lease = _ambientDb.Lease();
        Pencil2DbContext db = lease.Context;
        await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);

        SettingRow? deviceRow = await db.Settings
            .FirstOrDefaultAsync(s => s.Key == DeviceKey(bindingId), ct)
            .ConfigureAwait(false);
        StoredOfficeBinding? stored = Deserialize<StoredOfficeBinding>(deviceRow?.Value);
        if (deviceRow is null || stored is null || stored.TenantId != tenantId)
        {
            return new ReapproveOfficeOutcome(ReapproveOfficeOutcomeKind.NotFound);
        }

        List<SuspensionRow> suspensions = await LoadSuspensionsForBindingAsync(db, bindingId, ct)
            .ConfigureAwait(false);
        if (suspensions.Count > 0 && suspensions.All(s => s.ReapprovedAtUtc is not null))
        {
            return new ReapproveOfficeOutcome(ReapproveOfficeOutcomeKind.AlreadyReapproved);
        }

        bool anyPreviouslyRevoked = string.Equals(stored.Status, OfficeBindingStatuses.Revoked, StringComparison.Ordinal)
            || suspensions.Any(s => string.Equals(s.PreviousStatus, OfficeBindingStatuses.Revoked, StringComparison.Ordinal));
        if (anyPreviouslyRevoked)
        {
            return new ReapproveOfficeOutcome(ReapproveOfficeOutcomeKind.PreviouslyRevoked);
        }

        List<SuspensionRow> pendingSuspensions = suspensions.Where(s => s.ReapprovedAtUtc is null).ToList();
        bool isSuspendedSetting = string.Equals(stored.Status, OfficeBindingStatuses.Suspended, StringComparison.Ordinal)
            || stored.SuspendedByAssignmentId is not null;
        if (!isSuspendedSetting && pendingSuspensions.Count == 0)
        {
            return new ReapproveOfficeOutcome(suspensions.Count > 0
                ? ReapproveOfficeOutcomeKind.AlreadyReapproved
                : ReapproveOfficeOutcomeKind.NotSuspended);
        }

        if (currentAssignmentId is not { } activeAssignmentId || activeAssignmentId == Guid.Empty
            || stored.SuspendedByAssignmentId == activeAssignmentId
            || pendingSuspensions.Any(s => s.AssignmentId == activeAssignmentId)
            || _assignmentValidator is null
            || await _assignmentValidator.CurrentOfficeSponsorAsync(tenantId, actorUserId, ct).ConfigureAwait(false) != activeAssignmentId)
        {
            return new ReapproveOfficeOutcome(ReapproveOfficeOutcomeKind.SuccessorRequired);
        }

        if (await CountActiveBindingsAsync(db, tenantId, ct).ConfigureAwait(false) >= _options.Value.EffectiveMaxActiveBindingsPerSchool)
        {
            return new ReapproveOfficeOutcome(ReapproveOfficeOutcomeKind.TooManyBindings);
        }

        string effectiveLabel = string.IsNullOrWhiteSpace(officeLabelOverride)
            ? stored.OfficeLabel
            : NormalizeOfficeLabel(officeLabelOverride);
        // Retire the old credential permanently. Only the workstation that
        // redeems the short-lived enrollment may receive a new device secret.
        StoredOfficeBinding updated = stored with
        {
            Status = OfficeBindingStatuses.Revoked,
            RevokedAtUtc = now,
            RevokedByUserId = actorUserId,
            SuspendedByAssignmentId = null,
            SuspendedAtUtc = null,
        };
        deviceRow.Value = JsonSerializer.Serialize(updated, JsonOptions);

        Guid effectiveAssignmentId = activeAssignmentId;
        if (pendingSuspensions.Count > 0)
        {
            await MarkSuspensionsReapprovedAsync(
                db, bindingId, now, actorUserId, effectiveAssignmentId, ct).ConfigureAwait(false);
        }

        AddAuditLog(
            db,
            actorUserId,
            AuditAction.Updated,
            "OfficeBinding",
            bindingId.ToString("N"),
            new
            {
                officeLabel = effectiveLabel,
                status = OfficeBindingStatuses.Revoked,
                reapprovedAssignmentId = effectiveAssignmentId,
            },
            "office-binding-reapproved",
            now);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        CreateOfficeEnrollmentResponse invitation = await CreateEnrollmentAsync(
            tenantId, schoolCode, actorUserId, actorUserName, effectiveLabel, null, ct).ConfigureAwait(false);
        _configVersion?.Bump();
        return new ReapproveOfficeOutcome(ReapproveOfficeOutcomeKind.Succeeded, invitation);
    }

    public async Task<OfficeBindingDirectoryResponse> ListDirectoryAsync(Guid tenantId, CancellationToken ct)
    {
        await using Pencil2DbContext db = await _schoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<SettingRow> deviceRows = await db.Settings.AsNoTracking()
            .Where(s => s.Key.StartsWith(DeviceKeyPrefix))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        List<SettingRow> enrollmentRows = await db.Settings.AsNoTracking()
            .Where(s => s.Key.StartsWith(EnrollmentKeyPrefix))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        List<OfficeBindingSummaryDto> bindings = deviceRows
            .Select(r => Deserialize<StoredOfficeBinding>(r.Value))
            .Where(b => b is not null && b.TenantId == tenantId)
            .Select(b => new OfficeBindingSummaryDto(
                b!.BindingId,
                b.OfficeLabel,
                b.SuspendedByAssignmentId is not null && b.Status == OfficeBindingStatuses.Active
                    ? OfficeBindingStatuses.Suspended
                    : b.Status,
                b.CreatedAtUtc,
                b.CreatedByUserId,
                b.CreatedByUserName,
                b.LastUsedAtUtc,
                b.RevokedAtUtc,
                b.RevokedByUserId))
            .OrderByDescending(b => b.CreatedAtUtc)
            .ToList();

        List<OfficeEnrollmentSummaryDto> enrollments = enrollmentRows
            .Select(r => Deserialize<StoredOfficeEnrollment>(r.Value))
            .Where(e => e is not null && e.TenantId == tenantId)
            .Select(e => new OfficeEnrollmentSummaryDto(
                e!.EnrollmentId,
                e.OfficeLabel,
                e.Status,
                e.CreatedAtUtc,
                e.ExpiresAtUtc,
                e.ConsumedAtUtc,
                e.ConsumedBindingId))
            .OrderByDescending(e => e.CreatedAtUtc)
            .ToList();

        return new OfficeBindingDirectoryResponse(bindings, enrollments);
    }

    public async Task<RevokeOfficeBindingOutcome> RevokeBindingAsync(
        Guid tenantId,
        Guid bindingId,
        long actorUserId,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty || bindingId == Guid.Empty)
        {
            return new RevokeOfficeBindingOutcome(RevokeOfficeBindingOutcomeKind.NotFound);
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using DbContextLease lease = _ambientDb.Lease();
        Pencil2DbContext db = lease.Context;
        await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);

        string deviceKey = DeviceKey(bindingId);
        SettingRow? deviceRow = await db.Settings
            .FirstOrDefaultAsync(s => s.Key == deviceKey, ct)
            .ConfigureAwait(false);
        StoredOfficeBinding? stored = Deserialize<StoredOfficeBinding>(deviceRow?.Value);
        if (deviceRow is null || stored is null || stored.TenantId != tenantId)
        {
            return new RevokeOfficeBindingOutcome(RevokeOfficeBindingOutcomeKind.NotFound);
        }

        StoredOfficeBinding updated = string.Equals(stored.Status, OfficeBindingStatuses.Revoked, StringComparison.Ordinal)
            ? stored
            : stored with
            {
                Status = OfficeBindingStatuses.Revoked,
                RevokedAtUtc = now,
                RevokedByUserId = actorUserId,
            };
        deviceRow.Value = JsonSerializer.Serialize(updated, JsonOptions);

        // Find every session pinned to this office binding and physically remove both
        // its server_sessions row and its office_binding.pin.* pin inside this
        // same unit of work so the office's active sessions end immediately while
        // all other bound offices remain untouched.
        List<SettingRow> sessionPinRows = await db.Settings
            .Where(s => s.Key.StartsWith(SessionKeyPrefix))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        List<string> tokenHashesToRevoke = [];
        foreach (SettingRow pinRow in sessionPinRows)
        {
            StoredSessionBinding? pin = Deserialize<StoredSessionBinding>(pinRow.Value);
            if (pin is not null && pin.TenantId == tenantId && pin.BindingId == bindingId)
            {
                tokenHashesToRevoke.Add(Convert.ToHexString(Convert.FromBase64String(pinRow.Key[SessionKeyPrefix.Length..])));
                db.Settings.Remove(pinRow);
            }
        }

        int revokedSessions = 0;
        if (tokenHashesToRevoke.Count > 0)
        {
            await using ServerOperationalDbContext opDb = await CreateOperationalContextAsync(ct).ConfigureAwait(false);
            revokedSessions = await opDb.Sessions
                .Where(s => tokenHashesToRevoke.Contains(s.TokenHash))
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
        }

        AddAuditLog(
            db,
            actorUserId,
            AuditAction.Updated,
            "OfficeBinding",
            bindingId.ToString("N"),
            new { officeLabel = updated.OfficeLabel, status = updated.Status, revokedSessionCount = revokedSessions },
            "office-binding-revoked",
            now);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        long updatedConfigVersion = _configVersion?.Bump() ?? 0;

        return new RevokeOfficeBindingOutcome(
            RevokeOfficeBindingOutcomeKind.Revoked,
            new RevokeOfficeBindingResponse(
                bindingId,
                updated.Status,
                updated.RevokedAtUtc ?? now,
                revokedSessions,
                updatedConfigVersion));
    }

    /// <summary>
    /// Suspends one office binding because its director assignment reached
    /// cutoff (stage 11 core; stage 14 drives it per office). The manual
    /// status is preserved: a binding that was already revoked stays revoked,
    /// and clearing the suspension later never resurrects a revoked binding
    /// or an account disabled for another reason. Idempotent for the same
    /// assignment. Returns false when no binding row matches this tenant.
    /// Hooks for the parent/lifecycle worker: call at cutoff for every
    /// binding of the ended assignment, then revoke the assignment's
    /// session bindings (DbOpaqueSessionStore.RevokeAssignmentSessionsAsync).
    /// </summary>
    public async Task<bool> SuspendBindingForAssignmentAsync(
        Guid tenantId,
        Guid bindingId,
        Guid assignmentId,
        long actorUserId,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty || bindingId == Guid.Empty || assignmentId == Guid.Empty)
        {
            return false;
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using DbContextLease lease = _ambientDb.Lease();
        Pencil2DbContext db = lease.Context;
        await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);

        SettingRow? deviceRow = await db.Settings
            .FirstOrDefaultAsync(s => s.Key == DeviceKey(bindingId), ct)
            .ConfigureAwait(false);
        StoredOfficeBinding? stored = Deserialize<StoredOfficeBinding>(deviceRow?.Value);
        if (deviceRow is null || stored is null || stored.TenantId != tenantId)
        {
            return false;
        }

        if (stored.SuspendedByAssignmentId == assignmentId)
        {
            return true;
        }

        deviceRow.Value = JsonSerializer.Serialize(
            stored with { SuspendedByAssignmentId = assignmentId, SuspendedAtUtc = now }, JsonOptions);
        AddAuditLog(
            db,
            actorUserId,
            AuditAction.Updated,
            "OfficeBinding",
            bindingId.ToString("N"),
            new { officeLabel = stored.OfficeLabel, suspendedByAssignmentId = assignmentId },
            "office-binding-suspended-by-assignment",
            now);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        _configVersion?.Bump();
        return true;
    }

    /// <summary>
    /// Clears an assignment suspension after the successor re-approves this
    /// single office (stage 14). Only the matching assignment's suspension
    /// is cleared; a manually revoked binding stays revoked. Returns false
    /// when the binding is unknown, belongs to another tenant, or is not
    /// suspended by this assignment.
    /// </summary>
    public async Task<bool> ClearAssignmentSuspensionAsync(
        Guid tenantId,
        Guid bindingId,
        Guid assignmentId,
        long actorUserId,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty || bindingId == Guid.Empty || assignmentId == Guid.Empty)
        {
            return false;
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using DbContextLease lease = _ambientDb.Lease();
        Pencil2DbContext db = lease.Context;
        await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);

        SettingRow? deviceRow = await db.Settings
            .FirstOrDefaultAsync(s => s.Key == DeviceKey(bindingId), ct)
            .ConfigureAwait(false);
        StoredOfficeBinding? stored = Deserialize<StoredOfficeBinding>(deviceRow?.Value);
        if (deviceRow is null || stored is null || stored.TenantId != tenantId
            || stored.SuspendedByAssignmentId != assignmentId)
        {
            return false;
        }

        deviceRow.Value = JsonSerializer.Serialize(
            stored with
            {
                SuspendedByAssignmentId = null, SuspendedAtUtc = null,
                Status = stored.Status == "Suspended" ? OfficeBindingStatuses.Active : stored.Status,
                CreatedByUserId = actorUserId,
            }, JsonOptions);
        AddAuditLog(
            db,
            actorUserId,
            AuditAction.Updated,
            "OfficeBinding",
            bindingId.ToString("N"),
            new { officeLabel = stored.OfficeLabel, clearedAssignmentId = assignmentId },
            "office-binding-assignment-suspension-cleared",
            now);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        _configVersion?.Bump();
        return true;
    }

    /// <summary>
    /// True when the tenant's entitlement mode is enforced by stage 11
    /// (Personal/Frozen). Fail-closed: a validator that cannot answer counts
    /// as enforced so the pre-session binding paths stay closed. Absent
    /// validator (legacy host) preserves today's behaviour.
    /// </summary>
    private async Task<bool> IsPersonalModeEnforcedAsync(Guid tenantId, CancellationToken ct)
    {
        if (_assignmentValidator is null)
        {
            return false;
        }

        try
        {
            string? mode = await _assignmentValidator.GetModeAsync(tenantId, ct).ConfigureAwait(false);
            return SchoolSessionPolicy.IsEnforcedMode(mode);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or TimeoutException)
        {
            return true;
        }
    }

    public async Task PinSessionToBindingAsync(
        Guid tenantId,
        string tokenHash,
        Guid bindingId,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty || string.IsNullOrWhiteSpace(tokenHash) || bindingId == Guid.Empty)
        {
            return;
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        StoredSessionBinding pin = new(bindingId, tenantId, now);
        string key = SessionKey(tokenHash);
        string json = JsonSerializer.Serialize(pin, JsonOptions);

        await using DbContextLease lease = _ambientDb.Lease();
        Pencil2DbContext db = lease.Context;
        SettingRow? existing = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct).ConfigureAwait(false);
        if (existing is null)
        {
            db.Settings.Add(new SettingRow { Key = key, Value = json });
        }
        else
        {
            existing.Value = json;
        }

        string deviceKey = DeviceKey(bindingId);
        SettingRow? deviceRow = await db.Settings.FirstOrDefaultAsync(s => s.Key == deviceKey, ct).ConfigureAwait(false);
        if (Deserialize<StoredOfficeBinding>(deviceRow?.Value) is { } binding
            && binding.TenantId == tenantId
            && string.Equals(binding.Status, OfficeBindingStatuses.Active, StringComparison.Ordinal))
        {
            deviceRow!.Value = JsonSerializer.Serialize(binding with { LastUsedAtUtc = now }, JsonOptions);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> ValidateSessionBindingAsync(
        Guid tenantId,
        string tokenHash,
        Guid? presentedBindingId,
        bool requireBinding,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty || string.IsNullOrWhiteSpace(tokenHash))
        {
            return false;
        }

        await using Pencil2DbContext db = await _schoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        SettingRow? pinRow = await db.Settings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == SessionKey(tokenHash), ct)
            .ConfigureAwait(false);
        StoredSessionBinding? pin = Deserialize<StoredSessionBinding>(pinRow?.Value);
        if (pin is null)
        {
            // Unpinned sessions remain valid when RequireOfficeBinding is false
            // (preserving single-school mode and legacy multi-school tests).
            return !requireBinding;
        }

        if (pin.TenantId != tenantId)
        {
            return false;
        }

        if (presentedBindingId.HasValue && presentedBindingId.Value != pin.BindingId)
        {
            return false;
        }

        SettingRow? deviceRow = await db.Settings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == DeviceKey(pin.BindingId), ct)
            .ConfigureAwait(false);
        StoredOfficeBinding? device = Deserialize<StoredOfficeBinding>(deviceRow?.Value);
        return device is not null
            && device.TenantId == tenantId
            && string.Equals(device.Status, OfficeBindingStatuses.Active, StringComparison.Ordinal)
            && device.SuspendedByAssignmentId is null;
    }

    public async Task UnpinSessionAsync(string tokenHash, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tokenHash))
        {
            return;
        }

        await using DbContextLease lease = _ambientDb.Lease();
        Pencil2DbContext db = lease.Context;
        string key = SessionKey(tokenHash);
        SettingRow? row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct).ConfigureAwait(false);
        if (row is not null)
        {
            db.Settings.Remove(row);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    private async Task<OfficeBindingCredentialsResponse> IssueDeviceBindingAsync(
        Pencil2DbContext db,
        Guid tenantId,
        string schoolCode,
        string normalizedLabel,
        long createdByUserId,
        string createdByUserName,
        string auditAction,
        string auditReason,
        CancellationToken ct,
        Action<StoredOfficeBinding>? beforeSave = null)
    {
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        Guid bindingId = Guid.NewGuid();
        string rawSecret = GenerateOpaqueSecret();
        string secretHash = OfficeBindingToken.ComputeSha256Hex(rawSecret);

        StoredOfficeBinding binding = new(
            BindingId: bindingId,
            TenantId: tenantId,
            OfficeLabel: normalizedLabel,
            SecretHash: secretHash,
            Status: OfficeBindingStatuses.Active,
            CreatedAtUtc: now,
            CreatedByUserId: createdByUserId,
            CreatedByUserName: createdByUserName.Trim(),
            LastUsedAtUtc: null,
            RevokedAtUtc: null,
            RevokedByUserId: null);

        db.Settings.Add(new SettingRow
        {
            Key = DeviceKey(bindingId),
            Value = JsonSerializer.Serialize(binding, JsonOptions),
        });
        beforeSave?.Invoke(binding);

        AddAuditLog(
            db,
            createdByUserId,
            AuditAction.Created,
            "OfficeBinding",
            bindingId.ToString("N"),
            new { officeLabel = normalizedLabel, status = OfficeBindingStatuses.Active, eventName = auditAction },
            auditReason,
            now);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        (string? schoolName, string? logoBase64) = await ReadSchoolBannerAsync(db, ct).ConfigureAwait(false);
        return new OfficeBindingCredentialsResponse(
            tenantId,
            LoginCode.Normalize(schoolCode),
            schoolName,
            logoBase64,
            bindingId,
            rawSecret,
            normalizedLabel,
            now);
    }

    private static async Task<int> CountActiveBindingsAsync(Pencil2DbContext db, Guid tenantId, CancellationToken ct)
    {
        List<SettingRow> rows = await db.Settings.AsNoTracking()
            .Where(s => s.Key.StartsWith(DeviceKeyPrefix))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        int count = 0;
        foreach (SettingRow row in rows)
        {
            StoredOfficeBinding? binding = Deserialize<StoredOfficeBinding>(row.Value);
            if (binding is not null
                && binding.TenantId == tenantId
                && string.Equals(binding.Status, OfficeBindingStatuses.Active, StringComparison.Ordinal)
                && binding.SuspendedByAssignmentId is null)
            {
                count++;
            }
        }

        return count;
    }

    private sealed record SuspensionRow(
        Guid BindingId,
        Guid AssignmentId,
        long AssignmentVersion,
        DateTimeOffset SuspendedAtUtc,
        string SuspensionReason,
        string PreviousStatus,
        DateTimeOffset? ReapprovedAtUtc);

    private static async Task<Dictionary<Guid, SuspensionRow>> LoadLatestSuspensionsAsync(
        Pencil2DbContext db, CancellationToken ct)
    {
        var result = new Dictionary<Guid, SuspensionRow>();
        if (!await HasOfficeSuspensionsTableAsync(db, ct).ConfigureAwait(false))
        {
            return result;
        }

        DbConnection connection = db.Database.GetDbConnection();
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            SELECT binding_id, assignment_id, assignment_version, suspended_at_utc,
                   suspension_reason, previous_status, reapproved_at_utc
            FROM public.office_binding_suspensions
            ORDER BY suspended_at_utc DESC, assignment_version DESC, assignment_id DESC
            """;
        await using DbDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            Guid bindingId = reader.GetGuid(0);
            var row = new SuspensionRow(
                bindingId,
                reader.GetGuid(1),
                reader.GetInt64(2),
                reader.GetFieldValue<DateTimeOffset>(3).ToUniversalTime(),
                reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6).ToUniversalTime());
            result.TryAdd(bindingId, row);
        }

        return result;
    }

    private static async Task<List<SuspensionRow>> LoadSuspensionsForBindingAsync(
        Pencil2DbContext db, Guid bindingId, CancellationToken ct)
    {
        var result = new List<SuspensionRow>();
        if (!await HasOfficeSuspensionsTableAsync(db, ct).ConfigureAwait(false))
        {
            return result;
        }

        DbConnection connection = db.Database.GetDbConnection();
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            SELECT binding_id, assignment_id, assignment_version, suspended_at_utc,
                   suspension_reason, previous_status, reapproved_at_utc
            FROM public.office_binding_suspensions
            WHERE binding_id = @binding_id
            ORDER BY suspended_at_utc DESC, assignment_version DESC
            FOR UPDATE
            """;
        AddGuidParam(command, "@binding_id", bindingId);
        await using DbDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            result.Add(new SuspensionRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetInt64(2),
                reader.GetFieldValue<DateTimeOffset>(3).ToUniversalTime(),
                reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6).ToUniversalTime()));
        }

        return result;
    }

    private static async Task MarkSuspensionsReapprovedAsync(
        Pencil2DbContext db,
        Guid bindingId,
        DateTimeOffset reapprovedAtUtc,
        long actorUserId,
        Guid assignmentId,
        CancellationToken ct)
    {
        if (!await HasOfficeSuspensionsTableAsync(db, ct).ConfigureAwait(false))
        {
            return;
        }

        DbConnection connection = db.Database.GetDbConnection();
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            UPDATE public.office_binding_suspensions
            SET reapproved_at_utc = @now,
                reapproved_by_user_id = @user_id,
                reapproved_assignment_id = @assignment_id
            WHERE binding_id = @binding_id AND reapproved_at_utc IS NULL
            """;
        DbParameter nowParam = command.CreateParameter();
        nowParam.ParameterName = "@now";
        nowParam.Value = reapprovedAtUtc.ToUniversalTime();
        command.Parameters.Add(nowParam);

        DbParameter userParam = command.CreateParameter();
        userParam.ParameterName = "@user_id";
        userParam.DbType = DbType.Int64;
        userParam.Value = actorUserId;
        command.Parameters.Add(userParam);

        AddGuidParam(command, "@assignment_id", assignmentId);
        AddGuidParam(command, "@binding_id", bindingId);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> HasOfficeSuspensionsTableAsync(Pencil2DbContext db, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql())
        {
            return false;
        }

        DbConnection connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
        }

        await using DbCommand command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = "SELECT to_regclass('public.office_binding_suspensions') IS NOT NULL";
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }

    private static void AddGuidParam(DbCommand command, string name, Guid value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.Guid;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static async Task<(string? SchoolName, string? LogoBase64)> ReadSchoolBannerAsync(
        Pencil2DbContext db, CancellationToken ct)
    {
        List<SchoolIdentityRow> rows = await db.SchoolIdentity.AsNoTracking()
            .Where(r => r.Key == SchoolIdentityKeys.SchoolName || r.Key == SchoolIdentityKeys.LogoBase64)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        string? schoolName = null;
        string? logoBase64 = null;
        foreach (SchoolIdentityRow row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Value))
            {
                continue;
            }

            if (string.Equals(row.Key, SchoolIdentityKeys.SchoolName, StringComparison.Ordinal))
            {
                schoolName = row.Value.Trim();
            }
            else if (string.Equals(row.Key, SchoolIdentityKeys.LogoBase64, StringComparison.Ordinal))
            {
                logoBase64 = row.Value.Trim();
            }
        }

        return (schoolName, logoBase64);
    }

    private async Task<ServerOperationalDbContext> CreateOperationalContextAsync(CancellationToken ct)
    {
        ServerOperationalDbContext opDb = await _operationalFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        try
        {
            if (_ambientDb.HasActiveUnit)
            {
                await opDb.JoinUnitAsync(_ambientDb, _tenantScope, ct).ConfigureAwait(false);
            }

            return opDb;
        }
        catch
        {
            await opDb.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void AddAuditLog(
        Pencil2DbContext db,
        long actorUserId,
        AuditAction action,
        string entityType,
        string entityId,
        object payload,
        string reason,
        DateTimeOffset now)
    {
        db.AuditLog.Add(new AuditLogEntry
        {
            UtcAt = now.UtcDateTime,
            ActorUserId = actorUserId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            AfterJson = JsonSerializer.Serialize(payload, JsonOptions),
            Reason = reason,
        });
    }

    private static string NormalizeOfficeLabel(string officeLabel)
    {
        if (string.IsNullOrWhiteSpace(officeLabel))
        {
            throw new ArgumentException("Office label is required.", nameof(officeLabel));
        }

        string trimmed = officeLabel.Trim();
        if (trimmed.Length > MaxOfficeLabelLength || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("Office label is invalid.", nameof(officeLabel));
        }

        return trimmed;
    }

    private static string GenerateOpaqueSecret() =>
        Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static string DeviceKey(Guid bindingId) =>
        DeviceKeyPrefix + bindingId.ToString("N");

    private static string EnrollmentKey(Guid enrollmentId) =>
        EnrollmentKeyPrefix + enrollmentId.ToString("N");

    private static string SessionKey(string tokenHash) =>
        SessionKeyPrefix + Convert.ToBase64String(Convert.FromHexString(tokenHash));

    private static T? Deserialize<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal sealed record StoredOfficeBinding(
        Guid BindingId,
        Guid TenantId,
        string OfficeLabel,
        string SecretHash,
        string Status,
        DateTimeOffset CreatedAtUtc,
        long CreatedByUserId,
        string CreatedByUserName,
        DateTimeOffset? LastUsedAtUtc,
        DateTimeOffset? RevokedAtUtc,
        long? RevokedByUserId)
    {
        /// <summary>
        /// Assignment whose cutoff suspended this office (stage 11/14),
        /// kept separate from the manual <see cref="Status"/> revoke above:
        /// clearing it re-approves the office without touching a manual
        /// revoke, and rows written before this field existed deserialize
        /// as null (never suspended).
        /// </summary>
        public Guid? SuspendedByAssignmentId { get; init; }

        public DateTimeOffset? SuspendedAtUtc { get; init; }
    }

    internal sealed record StoredOfficeEnrollment(
        Guid EnrollmentId,
        Guid TenantId,
        string OfficeLabel,
        string CodeHash,
        string Status,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset ExpiresAtUtc,
        long CreatedByUserId,
        string CreatedByUserName,
        DateTimeOffset? ConsumedAtUtc,
        Guid? ConsumedBindingId,
        Guid? SponsorAssignmentId = null);

    internal sealed record StoredSessionBinding(
        Guid BindingId,
        Guid TenantId,
        DateTimeOffset IssuedAtUtc);
}
