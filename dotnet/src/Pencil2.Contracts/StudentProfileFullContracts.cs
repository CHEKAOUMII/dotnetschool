using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Issuance;

namespace Pencil2.Contracts;

public sealed record StudentProfileFullCallScope(
    string? SessionToken,
    string? CycleCode,
    string SchoolYear,
    string AppVersion)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}

public sealed record StudentProfileFullResponse(
    string CycleCode,
    string SchoolYear,
    string StudentCode,
    StudentProfileDto Profile,
    string? PreviewToken = null,
    DateTimeOffset? PreviewExpiresAtUtc = null);

public sealed record StudentProfileTabsResponse(
    string CycleCode,
    string SchoolYear,
    string StudentCode,
    IReadOnlyList<ProfileTabRow> Tabs);

public sealed record StudentProfileSaveTabRequest(
    string StudentCode,
    string SchoolYear,
    string TabKey,
    string RawDataJson,
    string? UpdatedBy,
    DateTime? ExpectedUpdatedAt = null,
    ProfileWriteScope? ExpectedScope = null);

public sealed record StudentProfileSaveTabResponse(
    bool Ok,
    string? Error,
    string? Code = null,
    DateTime? UpdatedAt = null);

public sealed record StudentProfileRiskSnapshotRequest(
    string StudentCode,
    string SchoolYear,
    double? RiskScore,
    string? RiskLevel,
    string? UpdatedBy,
    ProfileWriteScope? ExpectedScope = null);

public sealed record StudentProfileStageRulesResponse(
    string CycleCode,
    string SchoolYear,
    RuleSetPayload? Rules);

/// <summary>
/// Preparation request binding a frozen calculation issuance record to the
/// server-authenticated preview token issued with the full-profile response
/// the frozen snapshot was built from.
/// </summary>
public sealed record StudentProfilePrepareIssuanceRequest(
    CalculationIssuanceRecord Record,
    string PreviewToken);

public sealed record StudentProfileIssuanceSubmittedRequest(string? Destination);

public sealed record StudentProfileIssuanceFailedRequest(string FailureReason);
