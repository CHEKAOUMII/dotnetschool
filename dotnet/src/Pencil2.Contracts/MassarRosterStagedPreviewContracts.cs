using System.Text.Json.Serialization;

namespace Pencil2.Contracts;

/// <summary>
/// Request to build an import preview from one server-staged Massar roster upload.
/// Cycle, school year, user, and session come from the authenticated request.
/// Optional cycle and school year values may only confirm that authorized destination.
/// </summary>
public sealed record MassarRosterStagedPreviewRequest(
    string UploadId,
    string? InstitutionCode = null,
    string? InstitutionName = null,
    string? SchoolYear = null,
    string? CycleCode = null);

/// <summary>
/// Import preview for a Massar roster. The stage token identifies the server-owned
/// review. This response does not commit the import.
/// </summary>
public sealed record MassarRosterStagedPreviewResponse(
    string Outcome,
    string UploadId,
    string FileName,
    string? SourceSha256,
    string CycleCode,
    string SchoolYear,
    string TargetKind,
    string StageToken,
    int TotalRows,
    int AcceptedRows,
    int RejectedRows,
    int WarningCount,
    bool RejectsTruncated,
    bool WarningsTruncated,
    IReadOnlyList<MassarRosterPreviewIssue> Rejects,
    IReadOnlyList<MassarRosterPreviewIssue> Warnings,
    MassarRosterPreviewScope Scope)
{
    /// <summary>The only outcome this endpoint returns on success.</summary>
    public const string PreviewOutcome = "preview";

    /// <summary>
    /// Multi-school hosting only: official code of the tenant destination this
    /// preview was built for. Absent in single-school hosting.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DestinationSchoolCode { get; init; }

    /// <summary>
    /// Multi-school hosting only: display name of the tenant destination this
    /// preview was built for. Absent in single-school hosting.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DestinationSchoolName { get; init; }

    /// <summary>
    /// Multi-school hosting only: server destination guard verdict
    /// (<c>Allowed</c>, <c>ConfirmationRequired</c>, <c>BlockedExplicitMismatch</c>).
    /// Absent in single-school hosting.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DestinationStatus { get; init; }

    /// <summary>
    /// Multi-school hosting only: true when the destination's current document
    /// school name is provisional/temporary.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsDestinationSchoolNameProvisional { get; init; }

    /// <summary>
    /// Multi-school hosting only (Directeur): server-verified school document
    /// name suggestion extracted from a file whose official code matches the
    /// destination and whose sheets carry one consistent name. Never saved
    /// automatically during preview.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SchoolNameSuggestionDto? SchoolNameSuggestion { get; init; }
}

/// <summary>One validation or preflight finding from a Massar roster import preview.</summary>
public sealed record MassarRosterPreviewIssue(
    int RowNumber,
    string Code,
    string? Detail);

/// <summary>Destination scope of a Massar roster import preview.</summary>
public sealed record MassarRosterPreviewScope(
    int FileCodeCount,
    IReadOnlyList<string> CoveredSections,
    IReadOnlyList<MassarRosterExcludedCycle> ExcludedCycles);

/// <summary>Rows whose source evidence belongs to a different education cycle.</summary>
public sealed record MassarRosterExcludedCycle(
    string CycleCode,
    int RowCount,
    int SectionCount);
