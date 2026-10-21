// Task 17 page contracts: the timetable page loads merged blocks through a
// guarded command with failure-to-sink and busy reset.
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Timetable;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableViewModelTests
{
    private sealed class FakeTimetableQuery : ITimetableQuery
    {
        public List<LessonCell> Lessons { get; } = [];
        public bool ThrowOnRead { get; set; }

        public Task<IReadOnlyList<LessonCell>> GetLessonsAsync(
            TimetableViewKind view, string key, CancellationToken ct = default) =>
            ThrowOnRead
                ? throw new InvalidOperationException("timetable store down")
                : Task.FromResult<IReadOnlyList<LessonCell>>(Lessons);
    }

    private sealed class RecordingErrorSink : ICommandErrorSink
    {
        public List<Exception> Reported { get; } = [];

        public void Report(Exception exception) => Reported.Add(exception);
    }

    [Fact]
    public async Task LoadCommandMergesLessonsIntoBlocks()
    {
        FakeTimetableQuery query = new();
        query.Lessons.Add(new LessonCell(0, DayPeriod.Morning, "H1", 1, "1AC-1", "Math", "T1", "R1"));
        query.Lessons.Add(new LessonCell(0, DayPeriod.Morning, "H2", 2, "1AC-1", "Math", "T1", "R1"));
        RecordingErrorSink sink = new();
        TimetableViewModel vm = new(query, sink)
        {
            ViewKind = TimetableViewKind.Class,
            SelectedKey = "1AC-1",
        };

        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);

        Assert.NotEmpty(vm.Blocks);
        Assert.Equal("Timetable_Loaded", vm.StatusKey);
        Assert.False(vm.IsBusy);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task LoadCommandWithNoLessonsShowsTheEmptyState()
    {
        TimetableViewModel vm = new(new FakeTimetableQuery(), new RecordingErrorSink());

        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);

        Assert.Empty(vm.Blocks);
        Assert.Equal("Timetable_EmptyState", vm.StatusKey);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task LoadCommandReportsFailuresToTheErrorSink()
    {
        FakeTimetableQuery query = new() { ThrowOnRead = true };
        RecordingErrorSink sink = new();
        TimetableViewModel vm = new(query, sink);

        await ((IAsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null);

        Assert.Single(sink.Reported);
        Assert.IsType<InvalidOperationException>(sink.Reported[0]);
        Assert.False(vm.IsBusy);
    }
}
