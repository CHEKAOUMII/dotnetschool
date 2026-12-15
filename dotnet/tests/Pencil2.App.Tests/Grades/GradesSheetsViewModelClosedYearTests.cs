using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Grades;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Grades;

public sealed class GradesSheetsViewModelClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = CycleCodes.Collegial;

    private static readonly ActorContext Principal =
        new(10, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeErrorSink : ICommandErrorSink
    {
        public void Report(Exception exception)
        {
        }

        public UserError Describe(Exception exception) =>
            new(ErrorKind.Unexpected, exception.Message, MessageSeverity.Error, null, string.Empty);
    }

    private sealed class StubGradeStore : IGradeStore
    {
        public int SaveCalls { get; private set; }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default)
        {
            var page = new GradePage
            {
                Total = 1,
                Rows = [
                    new GradeRecord
                    {
                        Id = 1,
                        SchoolYear = filter.SchoolYear,
                        CycleCode = filter.CycleCode,
                        StudentCode = "S1",
                        Subject = "MATH",
                        Grade = 15,
                    }
                ],
            };
            return Task.FromResult(page);
        }

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default)
        {
            SaveCalls++;
            return Task.CompletedTask;
        }
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            SaveCalls++;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class StubActor : IActorProvider
    {
        public ActorContext Current => Principal;
    }

    [Fact]
    public async Task ClosedYearMakesGradesSheetReadOnlyAndRefusesSave()
    {
        var store = new StubGradeStore();
        var actor = new StubActor();
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new GradeService(store, actor, guard);
        var vm = new GradesSheetsViewModel(service, new FakeErrorSink(), guard);

        vm.Filter.SchoolYear = ClosedYear;
        vm.Filter.ClassName = "1A";
        vm.Filter.Subject = "MATH";
        vm.Filter.Semester = "1";

        await vm.LoadAsync();

        Assert.True(vm.IsReadOnly);
        Assert.Equal(AcademicWriteGuard.DefaultYearClosedReason, vm.ReadOnlyReason);
        Assert.Equal(AcademicWriteGuard.DefaultYearClosedReason, vm.StatusMessage);

        await vm.SaveAsync();
        Assert.Equal(0, store.SaveCalls);
    }

    [Fact]
    public async Task ActiveYearLeavesGradesSheetWritable()
    {
        var store = new StubGradeStore();
        var actor = new StubActor();
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new GradeService(store, actor, guard);
        var vm = new GradesSheetsViewModel(service, new FakeErrorSink(), guard);

        vm.Filter.SchoolYear = ActiveYear;
        vm.Filter.ClassName = "1A";
        vm.Filter.Subject = "MATH";
        vm.Filter.Semester = "1";

        await vm.LoadAsync();

        Assert.False(vm.IsReadOnly);
        Assert.Null(vm.ReadOnlyReason);
    }
}
