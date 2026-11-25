using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Grades;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Grades;

public sealed class GradesSheetsLookupTests
{
    [Fact]
    public async Task IncompleteScopeCannotLoadOrSave()
    {
        var store = new RecordingStore();
        GradesSheetsViewModel viewModel = Create(store);

        await viewModel.LoadAsync();
        await viewModel.SaveAsync();

        Assert.Equal(0, store.ListCalls);
        Assert.Equal(0, store.SaveCalls);
        Assert.False(viewModel.CanLoad);
        Assert.False(viewModel.CanSave);
        Assert.Contains("إكمال", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValueOutsideConstrainedLookupCannotLoadOrSave()
    {
        var store = new RecordingStore();
        GradesSheetsViewModel viewModel = CompleteScope(store);
        viewModel.SectionOptions.Clear();
        viewModel.SectionOptions.Add(new GradesLookupOption("2A", "القسم 2A", null, "2A"));
        viewModel.Filter.ClassName = "1A";

        await viewModel.LoadAsync();
        viewModel.Rows.Add(new GradeRowViewModel { StudentCode = "S1", Subject = "MATH", Grade = 15 });
        await viewModel.SaveAsync();

        Assert.Equal(0, store.ListCalls);
        Assert.Equal(0, store.SaveCalls);
        Assert.False(viewModel.CanLoad);
        Assert.False(viewModel.CanSave);
        Assert.Contains("غير صالحة", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadedEmptyCatalogCannotUseAStaleLookupValue()
    {
        var store = new RecordingStore();
        GradesSheetsViewModel viewModel = CompleteScope(store);

        await viewModel.RefreshFilterOptionsAsync();

        Assert.Empty(viewModel.SectionOptions);
        Assert.Empty(viewModel.SubjectOptions);
        Assert.False(viewModel.IsScopeValid);
        Assert.False(viewModel.CanLoad);
    }

    [Fact]
    public async Task EmptyResultsApplyOnlyToTheScopeThatWasLoaded()
    {
        GradesSheetsViewModel viewModel = CompleteScope(new RecordingStore());

        Assert.True(viewModel.IsEmpty);
        Assert.False(viewModel.HasLoadedCurrentScope);

        await viewModel.LoadAsync();

        Assert.True(viewModel.IsEmpty);
        Assert.True(viewModel.HasLoadedCurrentScope);

        viewModel.Filter.Semester = "2";

        Assert.False(viewModel.HasLoadedCurrentScope);
    }

    [Fact]
    public async Task PagerCommandsLoadTheRequestedServerPage()
    {
        var store = new RecordingStore
        {
            Page = new GradePage
            {
                Total = 45,
                Rows =
                [
                    new GradeRecord
                    {
                        Id = 1,
                        SchoolYear = "2025/2026",
                        CycleCode = CycleCodes.Collegial,
                        Section = "1A",
                        StudentCode = "S1",
                        Subject = "MATH",
                        Semester = "1",
                        Grade = 15,
                    },
                ],
            },
        };
        GradesSheetsViewModel viewModel = CompleteScope(store);

        await viewModel.LoadAsync();

        Assert.Equal(45, viewModel.Total);
        Assert.Equal(3, viewModel.TotalPages);
        Assert.Equal(1, viewModel.Page);
        Assert.True(viewModel.CanGoNext);

        await ((IAsyncRelayCommand)viewModel.NextPageCommand).ExecuteAsync(null);
        Assert.Equal(2, viewModel.Page);

        await ((IAsyncRelayCommand<int>)viewModel.GoToPageCommand).ExecuteAsync(3);
        Assert.Equal(3, viewModel.Page);
        Assert.False(viewModel.CanGoNext);
        Assert.Equal(3, store.Filters[^1].Page);
    }

    [Fact]
    public async Task FilterChangeBlocksSavingRowsFromTheLoadedScope()
    {
        var store = new RecordingStore
        {
            Page = new GradePage
            {
                Total = 1,
                Rows =
                [
                    new GradeRecord
                    {
                        SchoolYear = "2025/2026",
                        CycleCode = CycleCodes.Collegial,
                        Section = "1A",
                        StudentCode = "S1",
                        Subject = "MATH",
                        Semester = "1",
                        Grade = 10,
                    },
                ],
            },
        };
        GradesSheetsViewModel viewModel = CompleteScope(store);

        await viewModel.LoadAsync();
        viewModel.Rows[0].Grade = 12;
        viewModel.SectionOptions.Add(new GradesLookupOption("2A", "القسم 2A", null, "2A"));
        viewModel.Filter.ClassName = "2A";

        Assert.False(viewModel.CanSave);
        await viewModel.SaveAsync();
        Assert.Equal(0, store.SaveCalls);
        Assert.Contains("أعد تحميل", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OlderConcurrentLoadCannotReplaceTheLatestScope()
    {
        var first = new TaskCompletionSource<GradePage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<GradePage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new RecordingStore
        {
            ListHandler = (_, _, call) => call == 1 ? first.Task : second.Task,
        };
        GradesSheetsViewModel viewModel = CompleteScope(store);

        Task olderLoad = viewModel.LoadAsync();
        viewModel.SectionOptions.Add(new GradesLookupOption("2A", "القسم 2A", null, "2A"));
        viewModel.Filter.ClassName = "2A";
        Task latestLoad = viewModel.LoadAsync();

        second.SetResult(PageWithStudent("S2", "2A"));
        await latestLoad;
        Assert.Equal("S2", Assert.Single(viewModel.Rows).StudentCode);

        first.SetResult(PageWithStudent("S1", "1A"));
        await olderLoad;
        Assert.Equal("S2", Assert.Single(viewModel.Rows).StudentCode);
    }

    private static GradesSheetsViewModel Create(IGradeStore store)
    {
        var service = new GradeService(store, TestActorProvider.Admin());
        return new GradesSheetsViewModel(service, new RecordingErrorSink());
    }

    private static GradesSheetsViewModel CompleteScope(IGradeStore store)
    {
        GradesSheetsViewModel viewModel = Create(store);
        viewModel.Filter.SchoolYear = "2025/2026";
        viewModel.Filter.CycleCode = CycleCodes.Collegial;
        viewModel.Filter.ClassName = "1A";
        viewModel.Filter.Subject = "MATH";
        viewModel.Filter.Semester = "1";
        viewModel.SectionOptions.Add(new GradesLookupOption("1A", "القسم 1A", null, "1A"));
        viewModel.SubjectOptions.Add(new GradesLookupOption("MATH", "الرياضيات", null, "MATH"));
        return viewModel;
    }

    private static GradePage PageWithStudent(string studentCode, string section) => new()
    {
        Total = 1,
        Rows =
        [
            new GradeRecord
            {
                SchoolYear = "2025/2026",
                CycleCode = CycleCodes.Collegial,
                Section = section,
                StudentCode = studentCode,
                Subject = "MATH",
                Semester = "1",
                Grade = 10,
            },
        ],
    };

    private sealed class RecordingStore : IGradeStore
    {
        public GradePage Page { get; init; } = new();
        public Func<GradeFilter, CancellationToken, int, Task<GradePage>>? ListHandler { get; init; }
        public int ListCalls { get; private set; }
        public int SaveCalls { get; private set; }
        public List<GradeFilter> Filters { get; } = [];

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default)
        {
            ListCalls++;
            Filters.Add(new GradeFilter
            {
                SchoolYear = filter.SchoolYear,
                CycleCode = filter.CycleCode,
                ClassName = filter.ClassName,
                Subject = filter.Subject,
                Semester = filter.Semester,
                Page = filter.Page,
                PageSize = filter.PageSize,
            });
            if (ListHandler is not null)
            {
                return ListHandler(filter, ct, ListCalls);
            }

            return Task.FromResult(Page);
        }

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode,
            string schoolYear,
            string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear,
            string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task SaveAsync(
            GradeRecord record,
            string? actor,
            CancellationToken ct = default)
        {
            SaveCalls++;
            return Task.CompletedTask;
        }

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records,
            string? actor,
            CancellationToken ct = default)
        {
            SaveCalls++;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(
            int id,
            string? actor,
            string? reason,
            CancellationToken ct = default)
        {
            SaveCalls++;
            return Task.CompletedTask;
        }
    }
}
