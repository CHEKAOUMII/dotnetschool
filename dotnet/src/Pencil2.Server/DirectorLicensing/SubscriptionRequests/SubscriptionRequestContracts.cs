// Stage 09 (director-personal-license plan P09): subscription request
// create / owner decision contracts, kinds, statuses, actions and pure
// validation. HTTP mapping lives in SubscriptionRequestsModule; persistence
// in SubscriptionRequestService. Kinds are stored canonically (Purchase /
// Renewal); a small set of client spellings is normalized so the desktop
// contract cannot drift from the stored values. Statuses are case-sensitive
// per contracts.md section 7: the director creates a Pending request (no
// financial effect), the owner alone moves it to NeedsInfo, Approved (one
// licence ledger entry) or Rejected, and a NeedsInfo request returns to
// Pending only through the director's own resubmit with a new revision.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Director create body: the requested kind only; the server fixes owner, period and decision fields.</summary>
public sealed record SubscriptionRequestCreateRequest(string? Kind);

/// <summary>
/// Director resubmit body for a NeedsInfo request: the expected revision,
/// and optionally a corrected kind (the only director-writable field).
/// </summary>
public sealed record SubscriptionRequestResubmitRequest(long? Revision, string? Kind);

/// <summary>
/// Owner decision body. <see cref="Payload"/> is the exact JSON string of all
/// business inputs (here: <c>{ "message": ..., "paymentRef": ..., "internalNote": ... }</c>)
/// and is passed verbatim to the owner-challenge consumption inside the
/// decision transaction.
/// </summary>
public sealed record SubscriptionRequestDecisionRequest(
    long? Revision,
    Guid? ChallengeId,
    string? Proof,
    string? Action,
    string? Payload);

/// <summary>Director-visible subscription request (own requests only; never carries the owner's internal note or settlement reference).</summary>
public sealed record SubscriptionRequestDirectorResponse(
    Guid Id,
    string Kind,
    string Status,
    long Revision,
    string? Message,
    DateTimeOffset? LicenseStartsAt,
    DateTimeOffset? LicenseEndsAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Director queue envelope.</summary>
public sealed record SubscriptionRequestDirectorListResponse(
    IReadOnlyList<SubscriptionRequestDirectorResponse> Items);

/// <summary>One owner-queue row (platform/subscription-requests list item).</summary>
public sealed record SubscriptionRequestOwnerListItemResponse(
    Guid Id,
    Guid DirectorId,
    string FullName,
    string? SchoolName,
    string? SchoolCode,
    string Kind,
    string Status,
    long Revision,
    DateTimeOffset CreatedAt);

/// <summary>Owner queue envelope: <c>{ "items": [...] }</c>.</summary>
public sealed record SubscriptionRequestOwnerListResponse(
    IReadOnlyList<SubscriptionRequestOwnerListItemResponse> Items);

/// <summary>
/// Owner detail: the queue fields plus the purchase inputs they must judge
/// (announced message, settlement reference and internal note are kept apart;
/// only <c>message</c> ever reaches the director), along with the current
/// personal-licence revision/period and server-computed expected start/end
/// dates on approval.
/// </summary>
public sealed record SubscriptionRequestOwnerDetailResponse(
    Guid Id,
    Guid DirectorId,
    string FullName,
    string? SchoolName,
    string? SchoolCode,
    string Kind,
    string Status,
    long Revision,
    DateTimeOffset CreatedAt,
    string? Message,
    string? PaymentRef,
    string? InternalNote,
    Guid? DecisionOperationId,
    DateTimeOffset? LicenseStartsAt,
    DateTimeOffset? LicenseEndsAt,
    Guid? DecidedBy,
    DateTimeOffset? DecidedAt,
    DateTimeOffset UpdatedAt,
    long CurrentLicenseRevision = 0,
    string? CurrentLicenseKind = null,
    DateTimeOffset? CurrentLicenseStartsAt = null,
    DateTimeOffset? CurrentLicenseEndsAt = null,
    DateTimeOffset? ExpectedLicenseStartsAt = null,
    DateTimeOffset? ExpectedLicenseEndsAt = null);

/// <summary>
/// Decision result: the request status and revision after the decision, the
/// durable decision operation id, and the licence period when an approval
/// created one. A byte-identical retry returns the stored result with
/// <c>alreadyApplied</c> set instead of applying twice.
/// </summary>
public sealed record SubscriptionRequestDecisionResponse(
    Guid Id,
    string Status,
    long Revision,
    Guid OperationId,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    bool AlreadyApplied);

/// <summary>Stable machine error body: the offending field name, or a conflict code.</summary>
public sealed record SubscriptionRequestErrorResponse(string Error);

/// <summary>Subscription request kinds stored in <c>director.subscription_requests.kind</c> (case-sensitive).</summary>
internal static class SubscriptionRequestKinds
{
    internal const string Purchase = "Purchase";
    internal const string Renewal = "Renewal";

    internal static bool TryNormalize(string? raw, out string kind)
    {
        kind = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        // Client spellings differ (purchase / new / renew ...); compare on the
        // separator-free key, store only the canonical kind.
        string key = raw.Trim().Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
        if (string.Equals(key, Purchase, StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "New", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "NewPurchase", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Initial", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Subscribe", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Subscription", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Buy", StringComparison.OrdinalIgnoreCase))
        {
            kind = Purchase;
            return true;
        }

        if (string.Equals(key, Renewal, StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Renew", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Extend", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Extension", StringComparison.OrdinalIgnoreCase))
        {
            kind = Renewal;
            return true;
        }

        return false;
    }
}

/// <summary>Subscription request statuses (case-sensitive, contracts.md section 4).</summary>
internal static class SubscriptionRequestStatuses
{
    internal const string Pending = "Pending";
    internal const string NeedsInfo = "NeedsInfo";
    internal const string Approved = "Approved";
    internal const string Rejected = "Rejected";

    /// <summary>Statuses that keep the commercial request open for its director and kind.</summary>
    internal static readonly string[] Open = [Pending, NeedsInfo];

    internal static bool IsKnown(string? status) =>
        string.Equals(status, Pending, StringComparison.Ordinal)
        || string.Equals(status, NeedsInfo, StringComparison.Ordinal)
        || string.Equals(status, Approved, StringComparison.Ordinal)
        || string.Equals(status, Rejected, StringComparison.Ordinal);
}

/// <summary>Owner decision actions (case-sensitive, sent in the decision body).</summary>
internal static class SubscriptionRequestActions
{
    internal const string Approve = "Approve";
    internal const string Reject = "Reject";
    internal const string NeedsInfo = "NeedsInfo";

    internal static bool IsDecisionAction(string? action) =>
        string.Equals(action, Approve, StringComparison.Ordinal)
        || string.Equals(action, Reject, StringComparison.Ordinal)
        || string.Equals(action, NeedsInfo, StringComparison.Ordinal);

    /// <summary>Reject and NeedsInfo must announce a reason the director can read.</summary>
    internal static bool RequiresMessage(string action) =>
        string.Equals(action, Reject, StringComparison.Ordinal)
        || string.Equals(action, NeedsInfo, StringComparison.Ordinal);

    /// <summary>Approval settles a manual payment, so it must carry its settlement reference.</summary>
    internal static bool RequiresPaymentRef(string action) =>
        string.Equals(action, Approve, StringComparison.Ordinal);

    /// <summary>The request status an action moves a Pending request to.</summary>
    internal static string ToStatus(string action) =>
        string.Equals(action, Approve, StringComparison.Ordinal) ? SubscriptionRequestStatuses.Approved
        : string.Equals(action, Reject, StringComparison.Ordinal) ? SubscriptionRequestStatuses.Rejected
        : SubscriptionRequestStatuses.NeedsInfo;
}

/// <summary>Validated decision payload: announced message, settlement reference, internal note and bound licence revision.</summary>
internal sealed record SubscriptionRequestDecisionPayload(
    string? Message,
    string? PaymentRef,
    string? InternalNote,
    long? LicenseRevision = null);

internal static class SubscriptionRequestValidation
{
    internal const int MaxIdempotencyKeyLength = 200;
    internal const int MaxMessageLength = 2000;
    internal const int MaxPaymentRefLength = 200;
    internal const int MaxInternalNoteLength = 2000;

    /// <summary>
    /// Parses the decision payload (exact JSON string of all business inputs):
    /// an object whose only properties are the optional strings
    /// <c>message</c>, <c>paymentRef</c> and <c>internalNote</c>. Values are
    /// trimmed; a blank value reads as absent. Anything else is a payload
    /// error naming the offending field.
    /// </summary>
    internal static bool TryParseDecisionPayload(
        string? payload, out SubscriptionRequestDecisionPayload? parsed, out string? errorField)
    {
        parsed = null;
        errorField = null;
        if (string.IsNullOrWhiteSpace(payload))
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

            string? message = null;
            string? paymentRef = null;
            string? internalNote = null;
            long? licenseRevision = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    errorField = property.Name;
                    return false;
                }

                if (string.Equals(property.Name, "licenseRevision", StringComparison.Ordinal))
                {
                    if (property.Value.ValueKind == JsonValueKind.Null)
                    {
                        licenseRevision = null;
                    }
                    else if (property.Value.ValueKind == JsonValueKind.Number
                             && property.Value.TryGetInt64(out long parsedRevision)
                             && parsedRevision >= 0)
                    {
                        licenseRevision = parsedRevision;
                    }
                    else
                    {
                        errorField = "licenseRevision";
                        return false;
                    }

                    continue;
                }

                string? target;
                int maxLength;
                switch (property.Name)
                {
                    case "message":
                        maxLength = MaxMessageLength;
                        break;
                    case "paymentRef":
                        maxLength = MaxPaymentRefLength;
                        break;
                    case "internalNote":
                        maxLength = MaxInternalNoteLength;
                        break;
                    default:
                        errorField = "payload";
                        return false;
                }

                if (property.Value.ValueKind == JsonValueKind.Null)
                {
                    target = null;
                }
                else if (property.Value.ValueKind == JsonValueKind.String)
                {
                    string? text = property.Value.GetString()?.Trim();
                    if (text is { Length: > 0 } && text.Length > maxLength)
                    {
                        errorField = property.Name;
                        return false;
                    }

                    target = string.IsNullOrEmpty(text) ? null : text;
                }
                else
                {
                    errorField = property.Name;
                    return false;
                }

                switch (property.Name)
                {
                    case "message":
                        message = target;
                        break;
                    case "paymentRef":
                        paymentRef = target;
                        break;
                    default:
                        internalNote = target;
                        break;
                }
            }

            parsed = new SubscriptionRequestDecisionPayload(message, paymentRef, internalNote, licenseRevision);
            return true;
        }
        catch (JsonException)
        {
            errorField = "payload";
            return false;
        }
    }

    /// <summary>Action-specific payload requirements, checked before any proof is consumed.</summary>
    internal static bool TryValidatePayloadForAction(
        string action, SubscriptionRequestDecisionPayload parsed, out string? errorField)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        errorField = null;
        if (SubscriptionRequestActions.RequiresPaymentRef(action) && string.IsNullOrEmpty(parsed.PaymentRef))
        {
            errorField = "paymentRef";
            return false;
        }

        if (string.Equals(action, SubscriptionRequestActions.Approve, StringComparison.Ordinal)
            && parsed.LicenseRevision is null or < 0)
        {
            errorField = "licenseRevision";
            return false;
        }

        if (SubscriptionRequestActions.RequiresMessage(action) && string.IsNullOrEmpty(parsed.Message))
        {
            errorField = "message";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Pure paid-period outcome (contracts.md section 4): an early renewal
    /// starts at the end of the still-valid paid balance, everything else
    /// (no balance, an expired balance, or a trial/grant balance whose days
    /// are never converted into paid time) starts at the approval instant.
    /// The end is the calendar year after the start, computed in
    /// Africa/Casablanca by the stage-08 calendar and stored in UTC.
    /// </summary>
    internal static bool TryComputePaidPeriod(
        string? existingKind,
        DateTimeOffset? existingEndsAtUtc,
        DateTimeOffset nowUtc,
        Func<DateTimeOffset, DateTimeOffset> addYear,
        out DateTimeOffset startsAtUtc,
        out DateTimeOffset endsAtUtc)
    {
        ArgumentNullException.ThrowIfNull(addYear);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        startsAtUtc = string.Equals(existingKind, "Paid", StringComparison.Ordinal)
            && existingEndsAtUtc is { } currentEnd
            && currentEnd.ToUniversalTime() > now
                ? currentEnd.ToUniversalTime()
                : now;
        endsAtUtc = addYear(startsAtUtc).ToUniversalTime();
        return endsAtUtc > startsAtUtc;
    }

    /// <summary>Fingerprint of the director-create inputs an idempotency key was first spent on.</summary>
    internal static string CreateFingerprint(string kind) =>
        HashHex("subscription-request-create\n" + kind);

    /// <summary>
    /// Fingerprint of one owner decision: action, decided-from revision and
    /// the exact payload string. A retry presenting the same fingerprint after
    /// the decision landed returns the stored result; any change conflicts.
    /// </summary>
    internal static string DecisionFingerprint(string action, long revision, string payload) =>
        HashHex(FormattableString.Invariant($"subscription-request-decision\n{action}\n{revision}\n{payload}"));

    private static string HashHex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

internal static class SubscriptionRequestResponses
{
    internal static SubscriptionRequestDirectorResponse ToDirector(SubscriptionRequestRecord record) =>
        new(
            record.Id,
            record.Kind,
            record.Status,
            record.Revision,
            record.Message,
            record.LicenseStartsAt,
            record.LicenseEndsAt,
            record.CreatedAt,
            record.UpdatedAt);

    internal static SubscriptionRequestOwnerListItemResponse ToOwnerListItem(SubscriptionRequestRecord record) =>
        new(
            record.Id,
            record.DirectorId,
            record.FullName,
            record.SchoolName,
            record.SchoolCode,
            record.Kind,
            record.Status,
            record.Revision,
            record.CreatedAt);

    internal static SubscriptionRequestOwnerDetailResponse ToOwnerDetail(SubscriptionRequestRecord record) =>
        new(
            record.Id,
            record.DirectorId,
            record.FullName,
            record.SchoolName,
            record.SchoolCode,
            record.Kind,
            record.Status,
            record.Revision,
            record.CreatedAt,
            record.Message,
            record.PaymentRef,
            record.InternalNote,
            record.DecisionOperationId,
            record.LicenseStartsAt,
            record.LicenseEndsAt,
            record.DecidedBy,
            record.DecidedAt,
            record.UpdatedAt,
            record.LicensePreview?.CurrentRevision ?? 0,
            record.LicensePreview?.CurrentKind,
            record.LicensePreview?.CurrentStartsAt,
            record.LicensePreview?.CurrentEndsAt,
            record.LicensePreview?.ExpectedStartsAt,
            record.LicensePreview?.ExpectedEndsAt);
}
