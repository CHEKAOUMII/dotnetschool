using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable.Output;

public enum TimetableOutputKind
{
    Teacher,
    Class,
    Room,
    Redistribution,
}

public sealed record TimetablePrintRequest(
    string SchoolYear,
    string CycleCode,
    bool HasUnsavedChanges,
    TimetableOutputKind Kind,
    string ResourceLabel,
    TimetableDocument Document,
    IReadOnlyList<TimetableRedistributionRow> RedistributionRows)
{
    public TimetableValidationResult? Validation { get; init; }
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
    public DateTimeOffset? CapturedAt { get; init; }
}

public interface ITimetablePrintService
{
    Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct = default);

    Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return PrintAsync(
            TimetablePdfSnapshot.Capture(
                request,
                request.CapturedAt ?? TimeProvider.System.GetLocalNow()),
            ct);
    }
}
