using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Server.Security;

namespace Pencil2.Server.DirectorLicensing;

internal sealed record SuccessorOfficeApprovalDecision(
    bool IsAllowed,
    int StatusCode,
    string? ReasonCode,
    string? Message,
    Guid? CurrentAssignmentId);

/// <summary>
/// Live registry guard verifying that the caller of suspended-office listing or
/// individual office reapproval is an eligible, active successor director (never a
/// departing director, never in Frozen/unrestored archive state, and—for writes—
/// holding an active Paid/Grant personal license).
/// </summary>
internal interface ISuccessorOfficeApprovalGuard
{
    Task<SuccessorOfficeApprovalDecision> CheckAsync(
        OpaqueSessionRecord session,
        Guid tenantId,
        long accessGeneration,
        bool isWrite,
        CancellationToken ct);
}

internal sealed class DirectorSuccessorOfficeApprovalGuard(
    NpgsqlDataSource? entitlements,
    TimeProvider clock) : ISuccessorOfficeApprovalGuard
{
    private readonly NpgsqlDataSource? _entitlements = entitlements;
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public async Task<SuccessorOfficeApprovalDecision> CheckAsync(
        OpaqueSessionRecord session,
        Guid tenantId,
        long accessGeneration,
        bool isWrite,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        if (_entitlements is null)
        {
            return Fail(503, SchoolSessionReasonCodes.Unavailable, "Office approval verification is unavailable.");
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        try
        {
            await using NpgsqlConnection connection = await _entitlements.OpenConnectionAsync(ct).ConfigureAwait(false);
            string? mode = await SchoolSessionRegistryQueries.LoadModeAsync(connection, tenantId, ct)
                .ConfigureAwait(false);
            if (mode is null
                || string.Equals(mode, SchoolSessionEntitlementModes.Legacy, StringComparison.Ordinal)
                || string.Equals(mode, SchoolSessionEntitlementModes.Shadow, StringComparison.Ordinal))
            {
                return Fail(403, SchoolSessionReasonCodes.AssignmentBindingMismatch,
                    "Office reapproval requires a personal successor assignment.");
            }

            if (string.Equals(mode, SchoolSessionEntitlementModes.Frozen, StringComparison.Ordinal))
            {
                return Fail(403, SchoolSessionReasonCodes.TenantFrozen, "This school is currently frozen.");
            }

            if (!string.Equals(mode, SchoolSessionEntitlementModes.Personal, StringComparison.Ordinal))
            {
                return Fail(403, SchoolSessionReasonCodes.EntitlementModeUnknown, "Unknown entitlement mode.");
            }

            SchoolSessionBindingRecord? binding = await SchoolSessionRegistryQueries
                .LoadBindingAsync(connection, session.TokenHash, ct).ConfigureAwait(false);
            if (binding is null || binding.TenantId != tenantId || binding.LocalUserId != session.UserId)
            {
                return Fail(403, SchoolSessionReasonCodes.AssignmentSessionRequired,
                    "An assignment-bound director session is required.");
            }

            if (binding.AccessGeneration != accessGeneration)
            {
                return Fail(403, SchoolSessionReasonCodes.SessionGenerationStale,
                    "Session access generation is stale.");
            }

            SchoolSessionAssignmentSnapshot? assignment = await SchoolSessionRegistryQueries
                .LoadAssignmentAsync(connection, binding.AssignmentId, binding.DirectorId, ct).ConfigureAwait(false);
            if (assignment is null
                || assignment.Id != binding.AssignmentId
                || assignment.DirectorId != binding.DirectorId
                || assignment.TenantId != tenantId
                || assignment.LocalUserId != session.UserId)
            {
                return Fail(403, SchoolSessionReasonCodes.AssignmentBindingMismatch,
                    "Session does not match the active school assignment.");
            }

            if (assignment.Version != binding.AssignmentVersion)
            {
                return Fail(403, SchoolSessionReasonCodes.AssignmentVersionStale,
                    "Director assignment version is stale.");
            }

            if (!string.Equals(assignment.Status, SchoolSessionAssignmentStatuses.Active, StringComparison.Ordinal))
            {
                return Fail(403, SchoolSessionReasonCodes.AssignmentNotActive,
                    "Only an active successor director assignment may manage suspended offices.");
            }

            if (assignment.StartsAtUtc is { } startsAt && now < startsAt.ToUniversalTime())
            {
                return Fail(403, SchoolSessionReasonCodes.AssignmentNotStarted,
                    "Director assignment has not started.");
            }

            if (assignment.EndsAtUtc is { } endsAt && now >= endsAt.ToUniversalTime())
            {
                return Fail(403, SchoolSessionReasonCodes.AssignmentCutoffPassed,
                    "Director assignment has passed its cutoff.");
            }

            SchoolSessionAccountSnapshot? account = await SchoolSessionRegistryQueries
                .LoadAccountAsync(connection, binding.DirectorId, ct).ConfigureAwait(false);
            if (account is null
                || !account.Verified
                || !string.Equals(account.Status, "Active", StringComparison.Ordinal))
            {
                return Fail(403, SchoolSessionReasonCodes.DirectorNotVerified,
                    "Director account is not verified.");
            }

            if (!await SchoolSessionRegistryQueries.ProfileExistsAsync(connection, tenantId, ct).ConfigureAwait(false))
            {
                return Fail(403, SchoolSessionReasonCodes.SchoolProfileMissing,
                    "School profile is missing.");
            }

            SchoolSessionArchiveSnapshot? archive = await SchoolSessionRegistryQueries
                .LoadArchiveAsync(connection, tenantId, ct).ConfigureAwait(false);
            if (archive is not null
                && archive.Status is not ("Restored" or "OperationallyDeleted" or "BackupExpiryVerified"))
            {
                return Fail(403, SchoolSessionReasonCodes.SchoolArchived,
                    "School archive has not been restored.");
            }

            if (isWrite)
            {
                SchoolSessionLicenseSnapshot? license = await SchoolSessionRegistryQueries
                    .LoadLicenseAsync(connection, binding.DirectorId, ct).ConfigureAwait(false);
                if (license is null
                    || license.Kind is not (SchoolSessionLicenseKinds.Paid or SchoolSessionLicenseKinds.Grant)
                    || now < license.StartsAtUtc.ToUniversalTime()
                    || now >= license.EndsAtUtc.ToUniversalTime())
                {
                    return Fail(403, SchoolSessionReasonCodes.LicenseExpired,
                        "An active personal license is required to reapprove an office.");
                }
            }

            return Allow(assignment.Id);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            return Fail(503, SchoolSessionReasonCodes.Unavailable, "Office approval verification is unavailable.");
        }
    }

    private static SuccessorOfficeApprovalDecision Allow(Guid? assignmentId) =>
        new(IsAllowed: true, StatusCode: 200, ReasonCode: null, Message: null, CurrentAssignmentId: assignmentId);

    private static SuccessorOfficeApprovalDecision Fail(int statusCode, string code, string message) =>
        new(IsAllowed: false, StatusCode: statusCode, ReasonCode: code, Message: message, CurrentAssignmentId: null);
}
