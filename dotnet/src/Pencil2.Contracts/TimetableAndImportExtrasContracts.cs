namespace Pencil2.Contracts;

public sealed record TimetableAndImportExtrasCallScope(
    string? SessionToken,
    string? CycleCode,
    string? SchoolYear,
    string AppVersion)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}

public sealed record TimetableDataDocumentDto(
    string SchoolYear,
    string CycleCode,
    string DataJson,
    DateTime UpdatedAt,
    int Revision,
    string GenerationId,
    string? PolicyJson);

public sealed record TimetableDataUpsertRequest(
    string SchoolYear,
    string? CycleCode,
    string DataJson,
    int? ExpectedRevision,
    string? ExpectedGenerationId = null,
    string? PolicyJson = null,
    string? NewGenerationId = null);

public sealed record TimetableAuditRequest(
    string SchoolYear,
    string? CycleCode,
    int? PreviousRevision,
    int NewRevision,
    string GenerationId,
    string? ChangedLessonsSummary,
    string DocumentJson,
    bool IsNew);

public sealed record SubjectAliasDto(
    string? CycleCode,
    string RawAlias,
    string NormalizedAlias,
    string SubjectCode,
    string? Source,
    int NormalizerVersion);

public sealed record SubjectAliasUpsertRequest(
    string RawAlias,
    string SubjectCode,
    string? CycleCode = null,
    string Source = "manual:fet");

public sealed record SectionDto(
    string SectionCode,
    string RawName,
    string NormalizedName,
    string CycleCode,
    string? LevelCode,
    string? StreamCode,
    string SchoolYear,
    bool IsActive,
    int NormalizerVersion);

public sealed record SectionAliasDto(
    string CycleCode,
    string? RawAlias,
    string NormalizedAlias,
    string SectionCode,
    string? Source,
    int NormalizerVersion);

public sealed record FetSectionMappingDto(
    string SchoolYear,
    string CycleCode,
    string SourceName,
    string SectionCode);

public sealed record FetSectionMappingUpsertRequest(
    string SchoolYear,
    string? CycleCode,
    string SourceName,
    string SectionCode);
