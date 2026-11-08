using Pencil2.App.Common.Session;
using Pencil2.App.Timetable;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class JsonTimetableQueryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClassLookupNeverFallsBackToTheSameClassLabelInAnotherCycle(bool hasActiveTimetable)
    {
        var context = new ContextProvider();
        var rows = new List<TimetableDataRow> { Row(CycleCodes.Collegial) };
        if (hasActiveTimetable)
        {
            rows.Add(Row(CycleCodes.Qualifiant));
        }
        var reader = new JsonTimetableQuery(new ReadStore(rows), context, context);

        var classes = await reader.GetLessonsAsync(TimetableViewKind.Class, "C1");
        Assert.Equal(hasActiveTimetable ? 1 : 0, classes.Count);
        var sharedTeacher = await reader.GetLessonsAsync(TimetableViewKind.Teacher, "T1");
        Assert.Equal(rows.Count, sharedTeacher.Count);
    }

    private static TimetableDataRow Row(string cycle) => new()
    {
        SchoolYear = "2026/2027", CycleCode = cycle,
        DataJson = TimetableDocumentCodec.Encode(new TimetableDocument
        {
            Activities = [new TimetableActivity("lesson", "T1", new SubjectIdentity("MATH", "Math"), "C1",
                RoomIdentity.Create("R1"), TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1))],
        }),
    };

    private sealed class ReadStore(IReadOnlyList<TimetableDataRow> rows) : ITimetableDataStore
    {
        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct) => Task.FromResult(rows.FirstOrDefault(r => r.SchoolYear == schoolYear && r.CycleCode == cycleCode));
        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(string schoolYear, CancellationToken ct) => Task.FromResult<IReadOnlyList<TimetableDataRow>>(rows.Where(r => r.SchoolYear == schoolYear).ToArray());
        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class ContextProvider : ISchoolYearProvider, ICycleProvider
    {
        public event Action<string>? ActiveYearChanged { add { } remove { } }
        Task<string?> ISchoolYearProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>("2026/2027");
        Task<string?> ICycleProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>(CycleCodes.Qualifiant);
        Task<IReadOnlyList<string>> ISchoolYearProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        Task<IReadOnlyList<(string, string, bool, string)>> ICycleProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task SetActiveAsync(string value, CancellationToken ct) => throw new NotSupportedException();
    }
}
