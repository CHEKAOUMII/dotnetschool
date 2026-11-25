using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>Timetable and teacher data already read for one destination refresh.</summary>
public sealed record FetMappingReadData(
    string SchoolYear,
    string CycleCode,
    TimetableDataRow? Timetable,
    IReadOnlyList<Teacher> Teachers);
