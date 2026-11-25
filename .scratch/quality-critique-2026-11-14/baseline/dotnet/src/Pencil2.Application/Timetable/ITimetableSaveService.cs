namespace Pencil2.Application.Timetable;

/// <summary>
/// Application save boundary for revision-aware transactional timetable persistence.
/// </summary>
public interface ITimetableSaveService
{
    Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct = default);
}
