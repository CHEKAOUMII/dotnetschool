namespace Pencil2.Application.Profile;

public enum OrientationExportGroupMode
{
    FilteredList = 0,
    ByClass = 1,
    ByStream = 2,
    ByReceivingInstitution = 3,
}

public sealed record OrientationExportRequest(
    string SchoolYear,
    string CycleCode,
    string CycleLabel,
    string CurrentSchoolName,
    OrientationExportGroupMode GroupMode,
    OrientationCaseFilter ActiveFilter,
    IReadOnlyList<OrientationCaseDto> Rows,
    OrientationKpiSummary Summary,
    IReadOnlyDictionary<string, string> StreamLabels,
    DateTime ExportedAtUtc,
    string OutputPath);

/// <summary>
/// Exports filtered or grouped orientation decision lists and statistics to Excel (.xlsx).
/// Implemented in Infrastructure using ClosedXML.
/// </summary>
public interface IOrientationExcelExporter
{
    Task ExportAsync(OrientationExportRequest request, CancellationToken ct = default);
}
