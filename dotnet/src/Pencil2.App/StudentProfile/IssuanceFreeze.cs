using Pencil2.Application.Profile;
using Pencil2.Application.Students;

namespace Pencil2.App.StudentProfile;

/// <summary>
/// One immutable, deep-copied academic content snapshot captured before any await.
/// Everything rendered after the freeze — identity header, averages, subjects,
/// absences, guidance, risk — is read exclusively from this record so a later
/// mutation of the mutable request, profile DTO, or tab dictionaries cannot change
/// the evidence or the values that reach the printer.
/// </summary>
public sealed record FrozenPrintContent(
    string StudentCode,
    string? StudentCycleCode,
    int? StudentId,
    string? FullName,
    string? Section,
    string? Level,
    string? CycleLabel,
    string DocumentSchoolYear,
    string? DataSchoolYear,
    string? BirthDate,
    string? BirthPlace,
    string? Gender,
    string? Status,
    string? RegistrationType,
    double? Term1,
    double? Term2,
    double? General,
    int SubjectCount,
    IReadOnlyDictionary<string, double> SubjectAverages,
    string? PassingText,
    string? Mention,
    bool IsLegacy,
    bool Incomplete,
    string? ReferenceDateLabel,
    double JustifiedHours,
    double UnjustifiedHours,
    IReadOnlyList<(string Key, double Justified, double Unjustified)> AbsenceMonths,
    FrozenRisk? Risk,
    GuidanceResult? Guidance,
    IReadOnlyDictionary<string, string> TabsJson,
    IReadOnlySet<string> HiddenTabs,
    bool IsBlank,
    string? IssuanceKey,
    string? PreviewToken = null,
    DateTimeOffset? PreviewExpiresAtUtc = null);

public sealed record FrozenRisk(
    double Score,
    string? LevelLabel,
    string? Recommendation,
    string? TriggeringAxisLabel,
    bool Preliminary,
    IReadOnlyList<(string Label, double Score, double Weight, string Detail)> Axes,
    IReadOnlyList<string> Flags);

/// <summary>
/// Captures a trusted minimal academic content record from a mutable print request
/// before the first await. Renderers must consume only this record.
/// </summary>
public static class IssuanceFreeze
{
    public static FrozenPrintContent Capture(StudentProfilePrintRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        StudentDto? student = request.Profile?.Student;
        IReadOnlyDictionary<string, double> subjects =
            request.Profile is { } profile
                ? new Dictionary<string, double>(profile.SubjectAverages, StringComparer.Ordinal)
                : new Dictionary<string, double>(StringComparer.Ordinal);

        IReadOnlyList<(string Key, double Justified, double Unjustified)> months =
            request.Profile?.AbsenceMonths
                .Select(m => (m.Key, m.JustifiedHours, m.UnjustifiedHours))
                .ToList()
            ?? [];

        FrozenRisk? risk = null;
        if (!request.Blank && request.Risk is not null)
        {
            risk = new FrozenRisk(
                request.Risk.Score,
                request.Risk.LevelLabel,
                request.Risk.Recommendation,
                request.Risk.TriggeringAxis?.Label,
                request.Risk.Preliminary,
                request.Risk.Axes
                    .Select(a => (a.Label, a.Score, a.Weight, a.Detail))
                    .ToList(),
                request.Risk.Flags.Select(f => f.Label).ToList());
        }

        var hidden = request.HiddenTabs is { } hiddenSource
            ? new HashSet<string>(hiddenSource, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        return new FrozenPrintContent(
            StudentCode: student?.Code ?? string.Empty,
            StudentCycleCode: student?.CycleCode,
            StudentId: (int?)student?.Id,
            FullName: student?.FullName,
            Section: student?.Section,
            Level: student?.Level,
            CycleLabel: request.CycleLabel,
            DocumentSchoolYear: request.SchoolYear,
            DataSchoolYear: student?.SchoolYear,
            BirthDate: student?.BirthDate,
            BirthPlace: student?.BirthPlace,
            Gender: student?.Gender,
            Status: student?.Status,
            RegistrationType: student?.RegistrationType,
            Term1: request.Profile?.Averages?.Term1,
            Term2: request.Profile?.Averages?.Term2,
            General: request.Profile?.Averages?.General,
            SubjectCount: request.Profile?.SubjectCount ?? 0,
            SubjectAverages: subjects,
            PassingText: request.Profile?.PassingText,
            Mention: request.Profile?.Mention,
            IsLegacy: request.Profile?.Averages?.Metadata.Policy?.IsLegacy == true,
            Incomplete: !request.Blank && (request.Profile?.Averages?.Incomplete ?? true),
            ReferenceDateLabel: request.Profile?.ReferenceDateLabel,
            JustifiedHours: request.Profile?.JustifiedHours ?? 0,
            UnjustifiedHours: request.Profile?.UnjustifiedHours ?? 0,
            AbsenceMonths: months,
            Risk: risk,
            Guidance: request.Guidance,
            TabsJson: new Dictionary<string, string>(request.Tabs, StringComparer.Ordinal),
            HiddenTabs: hidden,
            IsBlank: request.Blank,
            IssuanceKey: request.IssuanceKey,
            PreviewToken: request.Profile?.CalculationPreview?.Token,
            PreviewExpiresAtUtc: request.Profile?.CalculationPreview?.ExpiresAtUtc);
    }
}
