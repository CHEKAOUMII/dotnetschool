// Owner merge-approval queue contracts: the HTTP items, the decision
// envelope, the strict decision payload and the stable error codes. The
// queue resource id is the director assignment id; its revision (the
// assignment version) is the revision the owner decision challenge binds.
using System.Text.Json;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>One merge-approval queue item. <see cref="Id"/> is the assignment id, <see cref="Revision"/> its version, <see cref="CreatedAt"/> the trial start instant.</summary>
internal sealed record DirectorMergeApprovalItemResponse(
    Guid Id,
    string FullName,
    string? SchoolName,
    string? SchoolCode,
    string Status,
    long Revision,
    Guid WorkspaceId,
    long TrialRevision,
    Guid TenantId,
    DateTimeOffset CreatedAt);

/// <summary>Merge-approval queue envelope: <c>{ "items": [...] }</c>.</summary>
internal sealed record DirectorMergeApprovalListResponse(
    IReadOnlyList<DirectorMergeApprovalItemResponse> Items);

/// <summary>
/// Owner decision body. <see cref="Payload"/> is the exact JSON string of
/// all business inputs (<c>{ "workspaceId": "...", "trialRevision": 0 }</c>)
/// and is passed verbatim to the owner-challenge consumption.
/// </summary>
internal sealed record DirectorMergeApprovalDecisionRequest(
    long? Revision,
    Guid? ChallengeId,
    string? Proof,
    string? Action,
    string? Payload);

/// <summary>Stable machine error body: the offending field name, or a conflict code.</summary>
internal sealed record DirectorMergeApprovalErrorResponse(string Error);

/// <summary>Queue item statuses derived from the destination approval rows.</summary>
internal static class DirectorMergeApprovalStatuses
{
    internal const string Pending = "Pending";
    internal const string Approved = "Approved";
}

/// <summary>Stable conflict codes returned in the error body with HTTP 409.</summary>
internal static class DirectorMergeApprovalCodes
{
    internal const string StaleRevisionOrState = "stale_revision_or_state";
    internal const string AssignmentNotValid = "assignment_not_valid";
    internal const string AccountNotVerified = "account_not_verified";
    internal const string LicenseNotValid = "license_not_valid";
    internal const string EntitlementModeNotPersonal = "entitlement_mode_not_personal";
    internal const string TrialNotApprovable = "trial_not_approvable";
    internal const string WorkspaceMismatch = "workspace_mismatch";
    internal const string TrialRevisionMismatch = "trial_revision_mismatch";
    internal const string ArchiveNotRestored = "archive_not_restored";
    internal const string DuplicateActiveApproval = "duplicate_active_approval";
    internal const string ProofFailed = "proof_failed";
}

/// <summary>Validated decision payload: the allocated trial workspace and the trial revision it was read at.</summary>
internal sealed record DirectorMergeApprovalDecisionPayload(Guid WorkspaceId, long TrialRevision);

internal static class DirectorMergeApprovalValidation
{
    internal const int MaxPayloadLength = 65_536;
    internal const int MaxProofLength = 512;
    internal const string ApproveAction = "Approve";

    /// <summary>
    /// Parses the decision payload (exact JSON string of all business
    /// inputs): an object whose only properties are the required
    /// <c>workspaceId</c> (non-empty GUID string) and <c>trialRevision</c>
    /// (non-negative integer). Anything else is a payload error naming the
    /// offending field.
    /// </summary>
    internal static bool TryParseDecisionPayload(
        string? payload, out DirectorMergeApprovalDecisionPayload? parsed, out string? errorField)
    {
        parsed = null;
        errorField = null;
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > MaxPayloadLength)
        {
            errorField = "payload";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errorField = "payload";
                return false;
            }

            Guid? workspaceId = null;
            long? trialRevision = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    errorField = property.Name;
                    return false;
                }

                switch (property.Name)
                {
                    case "workspaceId":
                        if (property.Value.ValueKind != JsonValueKind.String
                            || !Guid.TryParse(property.Value.GetString()?.Trim(), out Guid workspace)
                            || workspace == Guid.Empty)
                        {
                            errorField = "workspaceId";
                            return false;
                        }

                        workspaceId = workspace;
                        break;
                    case "trialRevision":
                        if (property.Value.ValueKind != JsonValueKind.Number
                            || !property.Value.TryGetInt64(out long revision)
                            || revision < 0)
                        {
                            errorField = "trialRevision";
                            return false;
                        }

                        trialRevision = revision;
                        break;
                    default:
                        errorField = "payload";
                        return false;
                }
            }

            if (workspaceId is null)
            {
                errorField = "workspaceId";
                return false;
            }

            if (trialRevision is null)
            {
                errorField = "trialRevision";
                return false;
            }

            parsed = new DirectorMergeApprovalDecisionPayload(workspaceId.Value, trialRevision.Value);
            return true;
        }
        catch (JsonException)
        {
            errorField = "payload";
            return false;
        }
    }
}
