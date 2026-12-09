using Pencil2.Contracts;

namespace Pencil2.App.Timetable;

/// <summary>
/// Opt-in server-backed read source for scoped timetable activities in Pilot mode.
/// When <see cref="IsRemote"/> is false, the desktop preserves local SQLite mode.
/// </summary>
public interface ITimetableReadSliceSource
{
    bool IsRemote { get; }

    bool CanReadRoomScope => false;

    Task<TimetableReadScreenResponse> LoadScreenAsync(
        string schoolYear,
        string cycleCode,
        string viewKind,
        string? key,
        bool autoSelectDefault = false,
        CancellationToken ct = default);
}
