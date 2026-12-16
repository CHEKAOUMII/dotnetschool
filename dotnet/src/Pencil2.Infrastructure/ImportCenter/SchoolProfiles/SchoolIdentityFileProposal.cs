namespace Pencil2.Infrastructure.ImportCenter.SchoolProfiles;

/// <summary>Kind of local file a school-identity proposal was read from.</summary>
public enum SchoolIdentityFileKind
{
    ListEleveWorkbook,
    RhXml,
}

/// <summary>How a field value was resolved from the inspected file.</summary>
public enum SchoolIdentityFieldState
{
    /// <summary>The file contains no usable value for the field; manual entry is required.</summary>
    Missing,

    /// <summary>All observations agree after comparison normalization; <c>Value</c> is proposed.</summary>
    Proposed,

    /// <summary>Observations disagree; no value is auto-selected and review is required.</summary>
    Conflicting,
}

/// <summary>Where one observation came from inside the inspected file.</summary>
public enum SchoolIdentitySourceKind
{
    ListEleveHeaderValue,
    ListEleveLevelHeader,
    RhActiviteSchoolCode,
    RhActiviteCycleCode,
}

/// <summary>Canonical field names used in provenance and conflicts.</summary>
public static class SchoolIdentityFields
{
    public const string SchoolCode = nameof(SchoolCode);
    public const string SchoolName = nameof(SchoolName);
    public const string Academy = nameof(Academy);
    public const string Directorate = nameof(Directorate);
    public const string Commune = nameof(Commune);
    public const string Cycles = nameof(Cycles);

    public static readonly IReadOnlyList<string> All =
    [
        SchoolCode,
        SchoolName,
        Academy,
        Directorate,
        Commune,
        Cycles,
    ];
}

/// <summary>Stable conflict codes; callers localize by code.</summary>
public static class SchoolIdentityConflictCodes
{
    /// <summary>Observations of one field disagree after comparison normalization.</summary>
    public const string MultipleValues = "school_identity_multiple_values";

    /// <summary>RH activities carry more than one distinct school code.</summary>
    public const string MultipleActivitySchoolCodes = "school_code_multiple_activity_codes";

    /// <summary>One level cell carries signals for more than one cycle.</summary>
    public const string AmbiguousLevel = "cycle_level_ambiguous";
}

/// <summary>
/// One place a candidate value was observed. Carries no person data: for RH
/// files only the activity code/cycle evidence is recorded, never person rows.
/// <c>Detail</c> is the raw header text at that source (or the activity count
/// for an RH school code).
/// </summary>
public sealed record SchoolIdentitySource(
    SchoolIdentitySourceKind Kind,
    string? SheetName,
    string? CellAddress,
    string? XmlPath,
    string? Detail = null);

/// <summary>
/// One distinct observed value of a field, with every source that stated it.
/// <see cref="Value"/> is the display text as first seen in the file;
/// <see cref="NormalizedValue"/> is the comparison key (directorate keys drop
/// the generic «إقليم» / «المديرية» tokens, school codes are upper-cased text).
/// </summary>
public sealed record SchoolIdentityCandidate(
    string Value,
    string NormalizedValue,
    IReadOnlyList<SchoolIdentitySource> Sources);

/// <summary>Resolved value, state, and evidence for one identity field.</summary>
public sealed record SchoolIdentityFieldProvenance(
    string Field,
    SchoolIdentityFieldState State,
    string? Value,
    IReadOnlyList<SchoolIdentityCandidate> Candidates);

/// <summary>A field whose observations could not be reconciled automatically.</summary>
public sealed record SchoolIdentityFieldConflict(
    string Field,
    string Code,
    IReadOnlyList<SchoolIdentityCandidate> Candidates);

/// <summary>
/// School identity proposed from one local file, for director review before a
/// school request is submitted. Scalar values are null when missing or in
/// conflict; <see cref="Cycles"/> holds canonical cycle codes (see
/// <c>Pencil2.Domain.Grading.CycleCodes</c>) collected from sheet levels or
/// from RH activities bound to the agreed school code. The file path and any
/// person records from the file are never retained here.
/// </summary>
public sealed record SchoolIdentityFileProposal(
    string? SchoolCode,
    string? SchoolName,
    string? Academy,
    string? Directorate,
    string? Commune,
    IReadOnlyList<string> Cycles,
    IReadOnlyList<SchoolIdentityFieldConflict> Conflicts,
    IReadOnlyDictionary<string, SchoolIdentityFieldProvenance> Provenance,
    SchoolIdentityFileKind FileKind)
{
    public bool HasConflicts => Conflicts.Count > 0;

    public SchoolIdentityFieldProvenance SchoolCodeProvenance =>
        Provenance[SchoolIdentityFields.SchoolCode];

    public SchoolIdentityFieldProvenance SchoolNameProvenance =>
        Provenance[SchoolIdentityFields.SchoolName];

    public SchoolIdentityFieldProvenance AcademyProvenance =>
        Provenance[SchoolIdentityFields.Academy];

    public SchoolIdentityFieldProvenance DirectorateProvenance =>
        Provenance[SchoolIdentityFields.Directorate];

    public SchoolIdentityFieldProvenance CommuneProvenance =>
        Provenance[SchoolIdentityFields.Commune];

    public SchoolIdentityFieldProvenance CyclesProvenance =>
        Provenance[SchoolIdentityFields.Cycles];
}
