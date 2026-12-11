namespace Pencil2.Contracts;

/// <summary>Paged roster query parameters scoped to a school year.</summary>
public sealed record StudentListRequest(
    string SchoolYear,
    string? Section = null,
    string? Search = null,
    string? StatusFilter = null,
    int Page = 1,
    int PageSize = 50);

/// <summary>Student summary item aligned with <c>StudentDto</c> fields for pilot roster endpoints.</summary>
public sealed record StudentListItemDto(
    long Id,
    string Code,
    string FullName,
    string? Section,
    string? Level,
    string Status,
    string CycleCode,
    string SchoolYear,
    string? Gender = null,
    DateOnly? BirthDate = null,
    DateTime? UpdatedAt = null);

/// <summary>Paged student list response.</summary>
public sealed record StudentSectionLevelDto(string Section, string Level);

public sealed record StudentListResponse(
    IReadOnlyList<StudentListItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    IReadOnlyList<StudentSectionLevelDto>? SectionLevels = null,
    IReadOnlyDictionary<string, string>? FirstLevelBySection = null);

/// <summary>Quick student search parameters scoped to a school year.</summary>
public sealed record StudentSearchRequest(
    string SchoolYear,
    string? Query = null,
    string? Section = null);

/// <summary>Quick student search result payload.</summary>
public sealed record StudentSearchResponse(
    IReadOnlyList<StudentListItemDto> Items);
