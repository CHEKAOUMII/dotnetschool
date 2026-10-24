using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Grades;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Grades;

/// <summary>M14: a sheet is saved as one atomic batch with audit attribution.</summary>
public sealed class GradesSheetsViewModelTests
{
    private sealed class RecordingGradeStore : IGradeStore
    {
        public List<(IReadOnlyList<GradeRecord> Records, string? Actor)> Batches { get; } = new();
        public Exception? Failure { get; init; }
        public GradePage Page { get; set; } = new();

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(Page);

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new InvalidOperationException("the sheet must save through SaveManyAsync");

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Batches.Add((records, actor));
            return Task.CompletedTask;
        }

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FixedUser(string name) : ICurrentUser
    {
        public long? UserId => 1;
        public string? UserName => name;
    }

    private static GradesSheetsViewModel ViewModel(IGradeStore store, ICurrentUser? user = null)
    {
        var viewModel = new GradesSheetsViewModel(
            new GradeService(store, TestActorProvider.Admin()), new RecordingErrorSink(), user);
        viewModel.Filter.SchoolYear = "2025/2026";
        viewModel.Filter.CycleCode = CycleCodes.Collegial;
        return viewModel;
    }

    private static GradeRowViewModel Row(int id, string code, double? grade = 15) => new()
    {
        Id = id,
        StudentCode = code,
        Subject = "Math",
        Grade = grade,
    };

    private static GradeRecord Record(int id) => new()
    {
        Id = id,
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
        StudentCode = "S0001",
        Subject = "Math",
        Grade = 15,
    };

    [Fact]
    public async Task SaveWritesOneBatchWithTheCurrentActor()
    {
        var store = new RecordingGradeStore();
        GradesSheetsViewModel viewModel = ViewModel(store, new FixedUser("director"));
        viewModel.Rows.Add(Row(1, "S0001"));
        viewModel.Rows.Add(Row(2, "S0002", 12));

        await viewModel.SaveAsync();

        var batch = Assert.Single(store.Batches);
        Assert.Equal(2, batch.Records.Count);
        Assert.Equal("director", batch.Actor);
        Assert.Equal("2 نتيجة محفوظة", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task InvalidRowPreventsAnyWrite()
    {
        var store = new RecordingGradeStore();
        GradesSheetsViewModel viewModel = ViewModel(store);
        viewModel.Rows.Add(Row(1, "S0001"));
        viewModel.Rows.Add(Row(2, "S0002", grade: 25));

        await viewModel.SaveAsync();

        Assert.Empty(store.Batches);
        Assert.NotNull(viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task StoreFailureIsReportedWithoutASuccessMessage()
    {
        var store = new RecordingGradeStore { Failure = new InvalidOperationException("db down") };
        GradesSheetsViewModel viewModel = ViewModel(store, new FixedUser("director"));
        viewModel.Rows.Add(Row(1, "S0001"));

        await viewModel.SaveAsync();

        Assert.Empty(store.Batches);
        Assert.Equal("تعذر حفظ النتائج؛ لم يتم حفظ أي تغيير", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task EmptySheetDoesNotCallTheStore()
    {
        var store = new RecordingGradeStore();
        GradesSheetsViewModel viewModel = ViewModel(store);

        await viewModel.SaveAsync();

        Assert.Empty(store.Batches);
        Assert.Equal("لا توجد درجات للحفظ", viewModel.StatusMessage);
    }

    [Fact]
    public void IsEmptyStartsTrue()
    {
        GradesSheetsViewModel viewModel = ViewModel(new RecordingGradeStore());

        Assert.True(viewModel.IsEmpty);
    }

    [Fact]
    public async Task LoadingOneRecordMakesIsEmptyFalse()
    {
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [Record(1)] },
        };
        GradesSheetsViewModel viewModel = ViewModel(store);

        await viewModel.LoadAsync();

        Assert.False(viewModel.IsEmpty);
    }

    [Fact]
    public async Task LoadingAnEmptyPageMakesIsEmptyTrueAgain()
    {
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [Record(1)] },
        };
        GradesSheetsViewModel viewModel = ViewModel(store);
        await viewModel.LoadAsync();
        Assert.False(viewModel.IsEmpty);

        store.Page = new GradePage();
        await viewModel.LoadAsync();

        Assert.True(viewModel.IsEmpty);
    }

    [Fact]
    public async Task LoadingRaisesPropertyChangedForIsEmpty()
    {
        var store = new RecordingGradeStore
        {
            Page = new GradePage { Total = 1, Rows = [Record(1)] },
        };
        GradesSheetsViewModel viewModel = ViewModel(store);
        var raised = new List<string?>();
        bool? isEmptyWhenRaised = null;
        viewModel.PropertyChanged += (_, e) =>
        {
            raised.Add(e.PropertyName);
            if (e.PropertyName == nameof(GradesSheetsViewModel.IsEmpty))
            {
                isEmptyWhenRaised = viewModel.IsEmpty;
            }
        };

        await ((IAsyncRelayCommand)viewModel.LoadCommand).ExecuteAsync(null);

        Assert.Contains(nameof(GradesSheetsViewModel.IsEmpty), raised);
        Assert.False(isEmptyWhenRaised ?? true);
    }
}
