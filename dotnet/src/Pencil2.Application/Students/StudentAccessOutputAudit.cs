using System.Text.Json;
using System.Text.RegularExpressions;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Students;

/// <summary>
/// One accepted student-access output, grouped by the year and cycle known from the source.
/// The record is the audit contract: actor, time, year, cycle, count, and format.
/// It has no name, access code, document text, or file path.
/// </summary>
public sealed partial record StudentAccessOutputEvent(
    long ActorUserId,
    DateTime OccurredAtUtc,
    string? SchoolYear,
    string? CycleCode,
    int StudentCount,
    string Format)
{
    public const string PrintFormat = "print";
    public const string ExcelFormat = "xlsx";
    public const string WordFormat = "docx";
    public const string TextFormat = "txt";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
    };

    public string ToAuditJson()
    {
        EnsureSafe(this);
        return JsonSerializer.Serialize(
            new SortedDictionary<string, object?>(StringComparer.Ordinal)
            {
                ["count"] = StudentCount,
                ["cycleCode"] = CycleCode,
                ["format"] = Format,
                ["schoolYear"] = SchoolYear,
            },
            JsonOptions);
    }

    public static bool IsRecordableSchoolYear(string? schoolYear) =>
        SchoolYearPattern().IsMatch(schoolYear?.Trim() ?? string.Empty);

    public static void EnsureSafe(StudentAccessOutputEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (evt.ActorUserId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(evt), "An output event needs the acting user.");
        }

        if (evt.OccurredAtUtc == default)
        {
            throw new ArgumentException("An output event needs the acceptance time.", nameof(evt));
        }

        if (evt.StudentCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(evt), "An output event counts only included students.");
        }

        if (evt.SchoolYear is not null && !IsRecordableSchoolYear(evt.SchoolYear))
        {
            throw new ArgumentException("An output event needs a known YYYY/YYYY school year.", nameof(evt));
        }

        if (evt.CycleCode is not null && !CycleCodes.IsKnown(evt.CycleCode))
        {
            throw new ArgumentException("An output event needs a known cycle.", nameof(evt));
        }

        if (evt.Format is not (PrintFormat or ExcelFormat or WordFormat or TextFormat))
        {
            throw new ArgumentException("An output event format must be print, xlsx, docx, or txt.", nameof(evt));
        }
    }

    [GeneratedRegex("^[0-9]{4}/[0-9]{4}$")]
    private static partial Regex SchoolYearPattern();
}

/// <summary>
/// Counts every output row, retaining null for any year or cycle that cannot be established.
/// </summary>
public static class StudentAccessOutputPlanner
{
    public static IReadOnlyList<StudentAccessOutputEvent> Plan(
        IEnumerable<StudentAccessScope> scopes,
        string format,
        long actorUserId,
        DateTime occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        if (actorUserId <= 0
            || occurredAtUtc == default
            || format is not (StudentAccessOutputEvent.PrintFormat
                or StudentAccessOutputEvent.ExcelFormat
                or StudentAccessOutputEvent.WordFormat
                or StudentAccessOutputEvent.TextFormat))
        {
            return [];
        }

        var counts = new Dictionary<(string? Year, string? Cycle), int>();
        foreach (StudentAccessScope scope in scopes)
        {
            string? year = scope?.SchoolYear?.Trim();
            string? cycle = EducationCycles.InferEducationPlacement(scope?.Section, scope?.Level);
            var key = (StudentAccessOutputEvent.IsRecordableSchoolYear(year) ? year : null,
                CycleCodes.IsKnown(cycle) ? cycle : null);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        return counts
            .OrderBy(pair => pair.Key.Year, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Cycle, StringComparer.Ordinal)
            .Select(pair => new StudentAccessOutputEvent(
                actorUserId,
                occurredAtUtc,
                pair.Key.Year,
                pair.Key.Cycle,
                pair.Value,
                format))
            .ToList();
    }
}

/// <summary>
/// Writes one compact audit row per accepted output scope. Callers invoke it only
/// after a print queue accepts the job or an export file has finished writing.
/// </summary>
public interface IStudentAccessOutputAudit
{
    Task RecordAcceptedAsync(
        IReadOnlyList<StudentAccessOutputEvent> events,
        CancellationToken ct = default);
}
