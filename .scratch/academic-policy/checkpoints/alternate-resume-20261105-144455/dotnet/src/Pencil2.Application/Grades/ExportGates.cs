// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Export gating mirrors isOfficialExportAllowed + createIncompleteResultMetadata
// in the stage-rules error contract: incomplete results block official export.
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grades;

/// <summary>Official-export gates for computed results (semester reports, class reports).</summary>
public static class ExportGates
{
    public static bool IsOfficialExportAllowed(TermAverageResult? result) =>
        result is not null && !result.Incomplete && result.Metadata?.OfficialExportBlocked == false;

    public static bool IsOfficialExportAllowed(StudentAveragesResult? result) =>
        result is not null && !result.Incomplete && !result.Metadata.OfficialExportBlocked;

    public static bool IsOfficialExportAllowed(bool incomplete, bool metadataBlocked) =>
        !incomplete && !metadataBlocked;

    public static ResultMetadata IncompleteMetadata(
        IReadOnlyList<GradingContext>? missing, string code = StageRuleErrorCodes.MissingRule) =>
        new("incomplete", true, missing ?? Array.Empty<GradingContext>(), code);

    public static ResultMetadata CompleteMetadata() =>
        new("complete", false, Array.Empty<GradingContext>());
}
