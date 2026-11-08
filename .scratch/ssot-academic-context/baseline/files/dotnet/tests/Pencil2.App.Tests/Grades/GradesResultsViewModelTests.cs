using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Grades;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Grades;

/// <summary>Grades results: empty-state tracking and the official-export label.</summary>
public sealed class GradesResultsViewModelTests
{
    private sealed class ResultsGradeStore : IGradeStore
    {
        public GradePage Page { get; set; } = new();

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(Page);

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Array.Empty<GradeRecord>());

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class NullRuleStore : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(null);
    }

    private sealed class ActiveRuleStore : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(new RuleSetPayload { RuleSet = new StageRuleSet() });
    }

    private static GradesResultsViewModel ViewModel(
        IGradeStore grades,
        RecordingErrorSink sink,
        IStageRuleSetStore? rules = null) =>
        new(grades, rules ?? new NullRuleStore(), sink)
        {
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Collegial,
        };

    private static GradeRecord SampleGrade() => new()
    {
        Id = 1,
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
        StudentCode = "S0001",
        Subject = "Math",
        Grade = 15,
    };

    [Fact]
    public void IsEmptyStartsTrue()
    {
        GradesResultsViewModel viewModel = ViewModel(new ResultsGradeStore(), new RecordingErrorSink());

        Assert.True(viewModel.IsEmpty);
        Assert.Equal("التصدير الرسمي: محظور", viewModel.ExportStatusLabel);
    }

    [Fact]
    public async Task ComputingAnEmptyPageWithNoRulesKeepsIsEmptyTrueAndDoesNotThrow()
    {
        ResultsGradeStore store = new();
        RecordingErrorSink sink = new();
        GradesResultsViewModel viewModel = ViewModel(store, sink);

        await ((IAsyncRelayCommand)viewModel.ComputeCommand).ExecuteAsync(null);

        Assert.True(viewModel.IsEmpty);
        Assert.Empty(viewModel.Results);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task ComputingOneRecordMakesIsEmptyFalseAndProducesOneRow()
    {
        ResultsGradeStore store = new()
        {
            Page = new GradePage { Total = 1, Rows = [SampleGrade()] },
        };
        RecordingErrorSink sink = new();
        GradesResultsViewModel viewModel = ViewModel(store, sink);

        await ((IAsyncRelayCommand)viewModel.ComputeCommand).ExecuteAsync(null);

        Assert.False(viewModel.IsEmpty);
        StudentResultRow row = Assert.Single(viewModel.Results);
        Assert.Equal("S0001", row.StudentCode);
        Assert.Empty(sink.Reported);
    }

    [Fact]
    public async Task ComputingWithRulesRaisesEmptyAndExportStatusNotifications()
    {
        ResultsGradeStore store = new()
        {
            Page = new GradePage { Total = 1, Rows = [SampleGrade()] },
        };
        RecordingErrorSink sink = new();
        GradesResultsViewModel viewModel = ViewModel(store, sink, new ActiveRuleStore());
        var raised = new List<string?>();
        bool? isEmptyWhenRaised = null;
        viewModel.PropertyChanged += (_, e) =>
        {
            raised.Add(e.PropertyName);
            if (e.PropertyName == nameof(GradesResultsViewModel.IsEmpty))
            {
                isEmptyWhenRaised = viewModel.IsEmpty;
            }
        };

        await ((IAsyncRelayCommand)viewModel.ComputeCommand).ExecuteAsync(null);

        Assert.False(viewModel.IsEmpty);
        Assert.False(isEmptyWhenRaised ?? true);
        Assert.Equal("التصدير الرسمي: متاح", viewModel.ExportStatusLabel);
        Assert.Contains(nameof(GradesResultsViewModel.IsEmpty), raised);
        Assert.Contains(nameof(GradesResultsViewModel.ExportStatusLabel), raised);
        Assert.Empty(sink.Reported);
    }
}
