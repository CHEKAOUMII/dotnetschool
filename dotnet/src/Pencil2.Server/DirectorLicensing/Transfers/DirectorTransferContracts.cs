// Stage 14 (director departure / transfer cutover, plan P14, cases
// V15/V17/V27/V30): contracts, statuses, owner-decision payload parsing and
// the pure cutover rules. HTTP mapping lives in DirectorTransferModule,
// request/decision persistence in DirectorTransferService, and the resumable
// cutover pipeline (outside HTTP) in DirectorTransferLifecycleService.
// A transfer request alone moves nothing: only the owner's proof-bound
// confirmation fixes the cutoff instant, and source access is closed at that
// instant whether or not the lifecycle worker has run (contracts sections
// 5-7). The personal licence is never read or written by this unit, so a
// departure preserves the director's remaining period exactly.
using System.Globalization;
using System.Text.Json;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Transfer operation statuses stored in <c>director.transfer_operations.status</c> (case-sensitive, contracts section 7).</summary>
internal static class DirectorTransferStatuses
{
    internal const string Requested = "Requested";
    internal const string Rejected = "Rejected";
    internal const string Scheduled = "Scheduled";
    internal const string CutoffEffective = "CutoffEffective";
    internal const string SourceClosed = "SourceClosed";
    internal const string AwaitingDestination = "AwaitingDestination";
    internal const string Completed = "Completed";

    /// <summary>Statuses that keep the operation open (at most one per source assignment).</summary>
    internal static readonly string[] Open =
    [
        Requested, Scheduled, CutoffEffective, SourceClosed, AwaitingDestination,
    ];

    internal static bool IsOpen(string? status) =>
        status is not null && Open.Contains(status, StringComparer.Ordinal);

    internal static bool IsTerminal(string? status) =>
        string.Equals(status, Rejected, StringComparison.Ordinal)
        || string.Equals(status, Completed, StringComparison.Ordinal);
}

/// <summary>Owner-decision actions for POST /api/v1/platform/transfers/{id}/confirm. The client spelling is passed verbatim to the challenge consumption; matching here is case-insensitive and "Schedule" is accepted as a spelling of Confirm.</summary>
internal static class DirectorTransferActions
{
    internal const string Confirm = "Confirm";
    internal const string Reject = "Reject";

    internal static bool TryNormalize(string? action, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(action))
        {
            return false;
        }

        string trimmed = action.Trim();
        if (string.Equals(trimmed, Confirm, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Schedule", StringComparison.OrdinalIgnoreCase))
        {
            normalized = Confirm;
            return true;
        }

        if (string.Equals(trimmed, Reject, StringComparison.OrdinalIgnoreCase))
        {
            normalized = Reject;
            return true;
        }

        return false;
    }
}

/// <summary>Resumable cutover steps stored in <c>director.transfer_steps.step</c>.</summary>
internal static class DirectorTransferSteps
{
    internal const string CloseSourceRegistry = "CloseSourceRegistry";
    internal const string SuspendOffices = "SuspendOffices";
    internal const string RevokeSessions = "RevokeSessions";
    internal const string StopBackgroundWork = "StopBackgroundWork";
    internal const string InsertArchive = "InsertArchive";
    internal const string EvaluateDestination = "EvaluateDestination";

    internal static readonly string[] All =
    [
        CloseSourceRegistry, SuspendOffices, RevokeSessions, StopBackgroundWork, InsertArchive, EvaluateDestination,
    ];
}

/// <summary>Step ledger statuses stored in <c>director.transfer_steps.status</c>.</summary>
internal static class DirectorTransferStepStatuses
{
    internal const string Pending = "Pending";
    internal const string Running = "Running";
    internal const string Succeeded = "Succeeded";
    internal const string Failed = "Failed";
}

/// <summary>POST /api/v1/director/transfers body. JSON: assignmentId (optional, sole Active assignment otherwise), targetTenantId (optional destination), reason (optional note). The director identity always comes from the session.</summary>
internal sealed record DirectorTransferCreateRequest(
    Guid? AssignmentId,
    Guid? TargetTenantId,
    string? Reason);

/// <summary>POST /api/v1/platform/transfers/{id}/confirm body. JSON: revision, challengeId, proof, action, payload (payload is the exact JSON string of all business inputs).</summary>
internal sealed record DirectorTransferConfirmRequest(
    long? Revision,
    Guid? ChallengeId,
    string? Proof,
    string? Action,
    string? Payload);

/// <summary>Create result: the operation id, its initial status and revision only.</summary>
internal sealed record DirectorTransferCreatedResponse(Guid Id, string Status, long Revision);

/// <summary>
/// Transfer detail for the director (own operations) and the owner.
/// <see cref="EffectiveStatus"/> computes the time-driven cutoff the same way
/// the permission path does: a Scheduled operation whose confirmed instant
/// has been reached already reads CutoffEffective even if the lifecycle
/// worker is stopped (contracts sections 5-6).
/// </summary>
internal sealed record DirectorTransferResponse(
    Guid Id,
    Guid DirectorId,
    Guid SourceAssignmentId,
    Guid SourceTenantId,
    Guid? TargetTenantId,
    Guid? TargetAssignmentId,
    string Status,
    string EffectiveStatus,
    long Revision,
    DateTimeOffset? CutoffUtc,
    DateTimeOffset? PurgeAtUtc,
    Guid? ArchiveId,
    long? ArchiveGeneration,
    string? Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Stable machine error body: the offending field name, or a conflict code.</summary>
internal sealed record DirectorTransferErrorResponse(string Error);

/// <summary>Validated owner-decision inputs parsed from the exact payload string.</summary>
internal sealed record DirectorTransferDecisionInput(
    string Action,
    DateTimeOffset? CutoffUtc,
    string? Reason);

/// <summary>Pure cutover rules shared by the HTTP slice, the lifecycle pipeline and the tests.</summary>
internal static class DirectorTransferRules
{
    /// <summary>Archive retention: exactly 90 x 24 hours from the confirmed cutoff instant (mirrors the director.archives check).</summary>
    internal static readonly TimeSpan ArchiveRetention = TimeSpan.FromDays(90);

    internal static DateTimeOffset ComputePurgeAt(DateTimeOffset cutoffUtc) =>
        cutoffUtc.ToUniversalTime().Add(ArchiveRetention);

    /// <summary>True when a Scheduled operation's confirmed instant has been reached (the end instant itself is already closed).</summary>
    internal static bool IsDue(string? status, DateTimeOffset? cutoffUtc, DateTimeOffset nowUtc) =>
        string.Equals(status, DirectorTransferStatuses.Scheduled, StringComparison.Ordinal)
        && cutoffUtc is { } cutoff
        && nowUtc.ToUniversalTime() >= cutoff.ToUniversalTime();

    /// <summary>Stored status with the time-driven cutoff applied for display/authorization reads.</summary>
    internal static string EffectiveStatus(string status, DateTimeOffset? cutoffUtc, DateTimeOffset nowUtc) =>
        IsDue(status, cutoffUtc, nowUtc) ? DirectorTransferStatuses.CutoffEffective : status;

    /// <summary>
    /// Destination completion gate (contracts section 7, "no double access"):
    /// the source assignment must be Ended, the destination assignment must be
    /// the director's single Active assignment, and no other granting
    /// (Active/Ending) assignment may remain for the director.
    /// </summary>
    internal static bool DestinationCanComplete(
        bool sourceEnded,
        string? targetAssignmentStatus,
        long otherGrantingAssignments) =>
        sourceEnded
        && string.Equals(targetAssignmentStatus, DirectorAssignmentStatuses.Active, StringComparison.Ordinal)
        && otherGrantingAssignments == 0;
}

/// <summary>Payload parsing for the owner decision. Confirm requires a cutoffUtc at or after now (the confirmed instant may be immediate, never past); Reject requires a director-visible reason. Unknown properties are ignored; known properties of the wrong type are a field error.</summary>
internal static class DirectorTransferValidation
{
    internal const int MaxReasonLength = 2000;

    internal static bool TryParseDecisionPayload(
        string payload,
        string normalizedAction,
        DateTimeOffset nowUtc,
        out DirectorTransferDecisionInput? input,
        out string? errorField)
    {
        input = null;
        errorField = null;
        DateTimeOffset now = nowUtc.ToUniversalTime();
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errorField = "payload";
                return false;
            }

            string? reason = null;
            if (root.TryGetProperty("reason", out JsonElement reasonElement))
            {
                if (reasonElement.ValueKind == JsonValueKind.Null)
                {
                    reason = null;
                }
                else if (reasonElement.ValueKind != JsonValueKind.String)
                {
                    errorField = "reason";
                    return false;
                }
                else
                {
                    reason = reasonElement.GetString()?.Trim();
                    if (reason is { Length: > MaxReasonLength })
                    {
                        errorField = "reason";
                        return false;
                    }
                }
            }

            if (string.Equals(normalizedAction, DirectorTransferActions.Reject, StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(reason))
                {
                    errorField = "reason";
                    return false;
                }

                input = new DirectorTransferDecisionInput(normalizedAction, null, reason);
                return true;
            }

            if (!root.TryGetProperty("cutoffUtc", out JsonElement cutoffElement)
                || cutoffElement.ValueKind != JsonValueKind.String)
            {
                errorField = "cutoffUtc";
                return false;
            }

            string? cutoffText = cutoffElement.GetString();
            if (!DateTimeOffset.TryParse(
                    cutoffText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset cutoff)
                && !DateTimeOffset.TryParse(
                    cutoffText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out cutoff))
            {
                errorField = "cutoffUtc";
                return false;
            }

            cutoff = cutoff.ToUniversalTime();
            if (cutoff < now)
            {
                errorField = "cutoffUtc";
                return false;
            }

            input = new DirectorTransferDecisionInput(
                normalizedAction, cutoff, string.IsNullOrEmpty(reason) ? null : reason);
            return true;
        }
        catch (JsonException)
        {
            errorField = "payload";
            return false;
        }
    }

    internal static string? NormalizeReason(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim();
        return trimmed.Length > MaxReasonLength ? trimmed[..MaxReasonLength] : trimmed;
    }
}

/// <summary>Response mapping. The effective status is computed against the supplied instant so tests and reads agree with the permission path.</summary>
internal static class DirectorTransferResponses
{
    internal static DirectorTransferResponse ToResponse(DirectorTransferRecord record, DateTimeOffset nowUtc) =>
        new(
            record.Id,
            record.DirectorId,
            record.SourceAssignmentId,
            record.SourceTenantId,
            record.TargetTenantId,
            record.TargetAssignmentId,
            record.Status,
            DirectorTransferRules.EffectiveStatus(record.Status, record.CutoffUtc, nowUtc),
            record.Revision,
            record.CutoffUtc,
            record.PurgeAtUtc,
            record.ArchiveId,
            record.ArchiveGeneration,
            record.Reason,
            record.CreatedAt,
            record.UpdatedAt);
}
