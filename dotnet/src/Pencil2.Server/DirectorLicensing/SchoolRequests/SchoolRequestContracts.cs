// Stage 06 (director-personal-license plan P06): school request create /
// owner review contracts, kinds, statuses and pure validation. HTTP mapping
// lives in SchoolRequestModule; persistence in SchoolRequestService. Kinds
// are stored canonically (NewSchool / JoinExisting / Transfer); a small set
// of client spellings is accepted and normalized so the desktop contract
// cannot drift from the stored values. Statuses are case-sensitive per
// contracts.md section 7: an approved new school waits in Approved for the
// stage-07 provisioning worker, and an approved request against an existing
// school profile waits in AwaitingHandover. Neither outcome grants a paid
// licence or any school access by itself.
using System.Text.Json;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Director create body: reviewed school identity fields only (no files).</summary>
public sealed record SchoolRequestCreateRequest(
    string? Kind,
    string? SchoolCode,
    string? SchoolName,
    string? Academy,
    string? Directorate,
    string? Commune,
    string[]? Cycles);

/// <summary>Director resubmit body for a NeedsInfo request: corrected fields plus the expected revision.</summary>
public sealed record SchoolRequestResubmitRequest(
    string? Kind,
    string? SchoolCode,
    string? SchoolName,
    string? Academy,
    string? Directorate,
    string? Commune,
    string[]? Cycles,
    long? Revision);

/// <summary>
/// Owner decision body. <see cref="Payload"/> is the exact JSON string of all
/// business inputs (here: <c>{ "message": ... }</c>) and is passed verbatim to
/// the owner-challenge consumption inside the decision transaction.
/// </summary>
public sealed record SchoolRequestDecisionRequest(
    long? Revision,
    Guid? ChallengeId,
    string? Proof,
    string? Action,
    string? Payload);

/// <summary>Create result: the request id, its initial status and revision only.</summary>
public sealed record SchoolRequestCreatedResponse(Guid Id, string Status, long Revision);

/// <summary>Director-visible school request detail (own requests only).</summary>
public sealed record SchoolRequestDetailResponse(
    Guid Id,
    Guid DirectorId,
    Guid? TenantId,
    string Kind,
    string SchoolCode,
    string SchoolName,
    string Academy,
    string Directorate,
    string Commune,
    IReadOnlyList<string> Cycles,
    string Status,
    long Revision,
    string? Message,
    DateTimeOffset CreatedAt);

/// <summary>Owner detail: the director-visible fields plus the director full name.</summary>
public sealed record SchoolRequestOwnerDetailResponse(
    Guid Id,
    Guid DirectorId,
    string FullName,
    Guid? TenantId,
    string Kind,
    string SchoolCode,
    string SchoolName,
    string Academy,
    string Directorate,
    string Commune,
    IReadOnlyList<string> Cycles,
    string Status,
    long Revision,
    string? Message,
    DateTimeOffset CreatedAt);

/// <summary>One owner-queue row (platform/school-requests list item).</summary>
public sealed record SchoolRequestListItemResponse(
    Guid Id,
    Guid DirectorId,
    string SchoolName,
    string SchoolCode,
    string FullName,
    string Kind,
    string Status,
    long Revision,
    DateTimeOffset CreatedAt);

/// <summary>Owner queue envelope.</summary>
public sealed record SchoolRequestListResponse(IReadOnlyList<SchoolRequestListItemResponse> Items);

/// <summary>Stable machine error body: the offending field name, or a conflict code.</summary>
public sealed record SchoolRequestErrorResponse(string Error);

internal static class SchoolRequestKinds
{
    internal const string NewSchool = "NewSchool";
    internal const string JoinExisting = "JoinExisting";
    internal const string Transfer = "Transfer";

    internal static bool TryNormalize(string? raw, out string kind)
    {
        kind = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        // Client spellings differ (create / new-school / join_existing ...);
        // compare on the separator-free key, store only the canonical kind.
        string key = raw.Trim().Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
        if (string.Equals(key, NewSchool, StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Create", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "CreateSchool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "New", StringComparison.OrdinalIgnoreCase))
        {
            kind = NewSchool;
            return true;
        }

        if (string.Equals(key, JoinExisting, StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Join", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "JoinSchool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Existing", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "ExistingSchool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Handover", StringComparison.OrdinalIgnoreCase))
        {
            kind = JoinExisting;
            return true;
        }

        if (string.Equals(key, Transfer, StringComparison.OrdinalIgnoreCase))
        {
            kind = Transfer;
            return true;
        }

        return false;
    }
}

internal static class SchoolRequestStatuses
{
    internal const string Pending = "Pending";
    internal const string NeedsInfo = "NeedsInfo";
    internal const string Approved = "Approved";
    internal const string Rejected = "Rejected";
    internal const string AwaitingHandover = "AwaitingHandover";

    /// <summary>Statuses that reserve a normalized school code against competing approvals.</summary>
    internal static readonly string[] Reserved =
    [
        Approved, AwaitingHandover, "Provisioning", "WaitingForCredential", "InvitationReady",
    ];
}

internal static class SchoolRequestActions
{
    internal const string Approve = "Approve";
    internal const string Reject = "Reject";
    internal const string NeedsInfo = "NeedsInfo";

    internal static bool IsDecisionAction(string? action) =>
        string.Equals(action, Approve, StringComparison.Ordinal)
        || string.Equals(action, Reject, StringComparison.Ordinal)
        || string.Equals(action, NeedsInfo, StringComparison.Ordinal);

    internal static bool RequiresMessage(string action) =>
        string.Equals(action, Reject, StringComparison.Ordinal)
        || string.Equals(action, NeedsInfo, StringComparison.Ordinal);
}

/// <summary>Validated, normalized identity fields ready to persist.</summary>
internal sealed record SchoolRequestValidatedInput(
    string Kind,
    string SchoolCode,
    string SchoolName,
    string Academy,
    string Directorate,
    string Commune,
    string[] Cycles);

internal static class SchoolRequestValidation
{
    private const int MaxCodeLength = 200;
    private const int MaxFieldLength = 500;
    private const int MaxCycleLength = 200;
    private const int MaxCycleCount = 32;
    internal const int MaxMessageLength = 2000;

    /// <summary>
    /// Normalized school code exactly as the central registry stores it
    /// (<c>upper(btrim(...))</c>): surrounding whitespace removed, invariant
    /// upper-case. The stored <c>school_code</c> is this normalized form so
    /// competing requests compare by plain equality.
    /// </summary>
    internal static string? NormalizeSchoolCode(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : raw.Trim().ToUpperInvariant();

    internal static bool TryValidateCreate(
        string? kind,
        string? schoolCode,
        string? schoolName,
        string? academy,
        string? directorate,
        string? commune,
        string[]? cycles,
        out SchoolRequestValidatedInput? input,
        out string? errorField)
    {
        input = null;
        errorField = null;

        if (!SchoolRequestKinds.TryNormalize(kind, out string canonicalKind))
        {
            errorField = "kind";
            return false;
        }

        string? normalizedCode = NormalizeSchoolCode(schoolCode);
        if (normalizedCode is null || normalizedCode.Length > MaxCodeLength)
        {
            errorField = "schoolCode";
            return false;
        }

        if (!TryField(schoolName, out string name))
        {
            errorField = "schoolName";
            return false;
        }

        if (!TryOptionalField(academy, out string academyValue))
        {
            errorField = "academy";
            return false;
        }

        if (!TryOptionalField(directorate, out string directorateValue))
        {
            errorField = "directorate";
            return false;
        }

        if (!TryOptionalField(commune, out string communeValue))
        {
            errorField = "commune";
            return false;
        }

        if (!TryValidateCycles(cycles, out string[] validatedCycles))
        {
            errorField = "cycles";
            return false;
        }

        input = new SchoolRequestValidatedInput(
            canonicalKind, normalizedCode, name, academyValue, directorateValue, communeValue, validatedCycles);
        return true;
    }

    internal static bool TryValidateCycles(string[]? raw, out string[] cycles)
    {
        cycles = [];
        if (raw is null)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<string>();
        foreach (string? entry in raw)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            string trimmed = entry.Trim();
            if (trimmed.Length > MaxCycleLength)
            {
                return false;
            }

            if (seen.Add(trimmed))
            {
                cleaned.Add(trimmed);
            }
        }

        if (cleaned.Count == 0 || cleaned.Count > MaxCycleCount)
        {
            return false;
        }

        cycles = cleaned.ToArray();
        return true;
    }

    /// <summary>
    /// Parses the decision payload (exact JSON string of the business inputs):
    /// an object whose optional string property <c>message</c> is the announced
    /// text shown to the director. Anything else is a payload error.
    /// </summary>
    internal static bool TryParseDecisionMessage(string payload, out string? message, out string? errorField)
    {
        message = null;
        errorField = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errorField = "payload";
                return false;
            }

            if (!root.TryGetProperty("message", out JsonElement messageElement))
            {
                return true;
            }

            if (messageElement.ValueKind == JsonValueKind.Null)
            {
                return true;
            }

            if (messageElement.ValueKind != JsonValueKind.String)
            {
                errorField = "message";
                return false;
            }

            string? text = messageElement.GetString()?.Trim();
            if (text is { Length: > MaxMessageLength })
            {
                errorField = "message";
                return false;
            }

            message = text;
            return true;
        }
        catch (JsonException)
        {
            errorField = "payload";
            return false;
        }
    }

    /// <summary>
    /// Pure approval outcome: an existing school profile redirects the
    /// approval to the handover queue linked to that tenant; a join/transfer
    /// without an existing profile cannot be approved; a genuinely new school
    /// is Approved and waits for the stage-07 provisioning worker.
    /// </summary>
    internal static bool TryResolveApproval(
        string kind, Guid? existingTenantId, out string newStatus, out Guid? tenantIdToSet)
    {
        newStatus = SchoolRequestStatuses.Approved;
        tenantIdToSet = null;
        if (existingTenantId is not null)
        {
            newStatus = SchoolRequestStatuses.AwaitingHandover;
            tenantIdToSet = existingTenantId;
            return true;
        }

        if (string.Equals(kind, SchoolRequestKinds.JoinExisting, StringComparison.Ordinal)
            || string.Equals(kind, SchoolRequestKinds.Transfer, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private static bool TryField(string? value, out string cleaned)
    {
        cleaned = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim();
        if (trimmed.Length > MaxFieldLength)
        {
            return false;
        }

        cleaned = trimmed;
        return true;
    }

    private static bool TryOptionalField(string? value, out string cleaned)
    {
        cleaned = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        string trimmed = value.Trim();
        if (trimmed.Length > MaxFieldLength)
        {
            return false;
        }

        cleaned = trimmed;
        return true;
    }
}

internal static class SchoolRequestResponses
{
    internal static SchoolRequestDetailResponse ToDetail(SchoolRequestRecord record) =>
        new(
            record.Id,
            record.DirectorId,
            record.TenantId,
            record.Kind,
            record.SchoolCode,
            record.SchoolName,
            record.Academy,
            record.Directorate,
            record.Commune,
            record.Cycles,
            record.Status,
            record.Revision,
            record.Message,
            record.CreatedAt);

    internal static SchoolRequestOwnerDetailResponse ToOwnerDetail(SchoolRequestRecord record) =>
        new(
            record.Id,
            record.DirectorId,
            record.FullName,
            record.TenantId,
            record.Kind,
            record.SchoolCode,
            record.SchoolName,
            record.Academy,
            record.Directorate,
            record.Commune,
            record.Cycles,
            record.Status,
            record.Revision,
            record.Message,
            record.CreatedAt);

    internal static SchoolRequestListItemResponse ToListItem(SchoolRequestRecord record) =>
        new(
            record.Id,
            record.DirectorId,
            record.SchoolName,
            record.SchoolCode,
            record.FullName,
            record.Kind,
            record.Status,
            record.Revision,
            record.CreatedAt);
}
