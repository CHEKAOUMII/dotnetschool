// StageRules tests over hand-written fakes with no database.
// The fakes record every read/write call and mutate their own rows, so the
// reload-after-write behaviour is observable exactly as it is in production.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.StageRules;
using Pencil2.App.StageRules.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.StageRules;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StageRulesViewModelTests
{
    // ------------------------------------------------------------------ fakes

    private sealed class FakeReferenceDataService : IReferenceDataService
    {
        public ReferenceDataCatalogs Catalogs { get; set; } = EmptyCatalogs();

        public List<CoefficientRuleView> CoefficientRows { get; } = new();

        public List<ExamCountRuleView> ExamCountRows { get; } = new();

        public List<SubjectWeightRuleView> WeightRows { get; } = new();

        public List<MissingRuleView> MissingRows { get; } = new();

        public List<LookupLabelView> LabelRows { get; } = new();

        public List<RuleChangeLogView> LogRows { get; } = new();

        public List<CoefficientWrite> CoefficientWrites { get; } = new();

        public List<ExamCountWrite> ExamCountWrites { get; } = new();

        public List<WeightWrite> WeightWrites { get; } = new();

        public List<CoefficientReset> CoefficientResets { get; } = new();

        public List<LabelWrite> LabelWrites { get; } = new();

        public List<LabelReset> LabelResets { get; } = new();

        public int CatalogCalls { get; private set; }

        private int coefficientCalls;

        public int CoefficientCalls => coefficientCalls;

        public int CoefficientEntries { get; private set; }

        public TaskCompletionSource<bool>? CoefficientGate { get; set; }

        public TaskCompletionSource<bool>? ExamCountGate { get; set; }

        public Action? OnCoefficients { get; set; }

        public Action? OnExamCounts { get; set; }

        public bool FailCoefficients { get; set; }

        public bool AppendLogOnWrite { get; set; }

        public int ExamCountCalls { get; private set; }

        public int WeightCalls { get; private set; }

        public int MissingCalls { get; private set; }

        public int LabelCalls { get; private set; }

        public int ChangeLogCalls { get; private set; }

        public int TotalCalls =>
            CatalogCalls + CoefficientCalls + ExamCountCalls + WeightCalls + MissingCalls +
            LabelCalls + ChangeLogCalls + CoefficientWrites.Count + ExamCountWrites.Count +
            WeightWrites.Count + CoefficientResets.Count + LabelWrites.Count + LabelResets.Count;

        public Task<ReferenceDataCatalogs> GetCatalogsAsync(string cycleCode, CancellationToken ct = default)
        {
            CatalogCalls++;
            return Task.FromResult(Catalogs);
        }

        public async Task<IReadOnlyList<CoefficientRuleView>> GetCoefficientsAsync(
            string schoolYear, string cycleCode, string? levelCode, string? streamCode, CancellationToken ct = default)
        {
            Interlocked.Increment(ref coefficientCalls);
            OnCoefficients?.Invoke();
            if (FailCoefficients)
            {
                throw new InvalidOperationException("coefficient read failed");
            }

            if (CoefficientGate is not null)
            {
                await CoefficientGate.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            CoefficientEntries++;
            IEnumerable<CoefficientRuleView> rows = CoefficientRows
                .Where(row => string.Equals(row.CycleCode, cycleCode, StringComparison.Ordinal));
            if (!string.IsNullOrEmpty(levelCode))
            {
                rows = rows.Where(row => string.Equals(row.LevelCode, levelCode, StringComparison.Ordinal));
            }

            if (!string.IsNullOrEmpty(streamCode))
            {
                rows = rows.Where(row => string.Equals(row.StreamCode, streamCode, StringComparison.Ordinal));
            }

            return rows.ToList();
        }

        public async Task<IReadOnlyList<ExamCountRuleView>> GetExamCountsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ExamCountCalls++;
            OnExamCounts?.Invoke();
            if (ExamCountGate is not null)
            {
                await ExamCountGate.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            return ExamCountRows.Where(row => string.Equals(row.CycleCode, cycleCode, StringComparison.Ordinal)).ToList();
        }

        public Task<IReadOnlyList<SubjectWeightRuleView>> GetWeightsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            WeightCalls++;
            return Task.FromResult<IReadOnlyList<SubjectWeightRuleView>>(
                WeightRows.Where(row => string.Equals(row.CycleCode, cycleCode, StringComparison.Ordinal)).ToList());
        }

        public Task<IReadOnlyList<MissingRuleView>> GetMissingRulesAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            MissingCalls++;
            return Task.FromResult<IReadOnlyList<MissingRuleView>>(
                MissingRows.Where(row => string.Equals(row.CycleCode, cycleCode, StringComparison.Ordinal)).ToList());
        }

        public Task<IReadOnlyList<LookupLabelView>> GetLabelsAsync(string cycleCode, CancellationToken ct = default)
        {
            LabelCalls++;
            return Task.FromResult<IReadOnlyList<LookupLabelView>>(LabelRows.ToList());
        }

        public Task<IReadOnlyList<RuleChangeLogView>> GetChangeLogAsync(int limit = 200, CancellationToken ct = default)
        {
            ChangeLogCalls++;
            return Task.FromResult<IReadOnlyList<RuleChangeLogView>>(LogRows.Take(limit).ToList());
        }

        public Task<RuleEditResult> UpsertCustomCoefficientAsync(
            string schoolYear, CoefficientEdit edit, string? reason, string? memoRef, CancellationToken ct = default)
        {
            CoefficientWrites.Add(new CoefficientWrite(edit, reason, memoRef));
            if (AppendLogOnWrite)
            {
                LogRows.Add(new RuleChangeLogView(
                    99, DateTime.UtcNow, "principal", ReferenceDataTables.Coefficients, 1,
                    "{\"subject_code\":\"MATH\"}", "upsert_custom", null, "{\"coefficient\":6}", reason, memoRef));
            }
            int index = CoefficientRows.FindIndex(row =>
                string.Equals(row.LevelCode, edit.LevelCode, StringComparison.Ordinal) &&
                string.Equals(row.StreamCode, edit.StreamCode, StringComparison.Ordinal) &&
                string.Equals(row.SubjectCode, edit.SubjectCode, StringComparison.Ordinal));
            if (index >= 0)
            {
                CoefficientRuleView current = CoefficientRows[index];
                CoefficientRows[index] = current with
                {
                    CustomCoefficient = edit.Coefficient,
                    EffectiveCoefficient = edit.Coefficient,
                    Source = RuleSourceText.Custom,
                    IsDrifted = false,
                };
            }

            return Task.FromResult(new RuleEditResult(true));
        }

        public Task<RuleEditResult> UpsertCustomExamCountAsync(
            string schoolYear, ExamCountEdit edit, string? reason, string? memoRef, CancellationToken ct = default)
        {
            ExamCountWrites.Add(new ExamCountWrite(edit, reason, memoRef));
            int index = ExamCountRows.FindIndex(row =>
                string.Equals(row.LevelCode, edit.LevelCode, StringComparison.Ordinal) &&
                string.Equals(row.SubjectCode, edit.SubjectCode, StringComparison.Ordinal));
            if (index >= 0)
            {
                ExamCountRuleView current = ExamCountRows[index];
                ExamCountRows[index] = current with
                {
                    CustomExamCount = edit.ExamCount,
                    EffectiveExamCount = edit.ExamCount,
                    Source = RuleSourceText.Custom,
                    IsDrifted = false,
                };
            }

            return Task.FromResult(new RuleEditResult(true));
        }

        public Task<RuleEditResult> UpsertCustomWeightAsync(
            string schoolYear, SubjectWeightEdit edit, string? reason, string? memoRef, CancellationToken ct = default)
        {
            WeightWrites.Add(new WeightWrite(edit, reason, memoRef));
            string targetLevel = string.IsNullOrWhiteSpace(edit.LevelCode) ? "*" : edit.LevelCode;
            int index = WeightRows.FindIndex(
                row => string.Equals(row.LevelCode, targetLevel, StringComparison.Ordinal) &&
                       string.Equals(row.SubjectCode, edit.SubjectCode, StringComparison.Ordinal));
            if (index >= 0)
            {
                SubjectWeightRuleView current = WeightRows[index];
                WeightRows[index] = current with
                {
                    CustomExamWeightBps = edit.ExamWeightBps,
                    CustomActivityWeightBps = edit.ActivityWeightBps,
                    EffectiveExamWeightBps = edit.ExamWeightBps,
                    EffectiveActivityWeightBps = edit.ActivityWeightBps,
                    Source = RuleSourceText.Custom,
                    IsDrifted = false,
                };
            }

            return Task.FromResult(new RuleEditResult(true));
        }

        public Task<RuleEditResult> ResetCoefficientToOfficialAsync(
            string schoolYear, string cycleCode, string levelCode, string streamCode, string subjectCode,
            string? reason, string? memoRef, CancellationToken ct = default)
        {
            CoefficientResets.Add(new CoefficientReset(levelCode, streamCode, subjectCode, reason));
            int index = CoefficientRows.FindIndex(row =>
                string.Equals(row.LevelCode, levelCode, StringComparison.Ordinal) &&
                string.Equals(row.StreamCode, streamCode, StringComparison.Ordinal) &&
                string.Equals(row.SubjectCode, subjectCode, StringComparison.Ordinal));
            if (index >= 0)
            {
                CoefficientRuleView current = CoefficientRows[index];
                CoefficientRows[index] = current with
                {
                    CustomCoefficient = null,
                    EffectiveCoefficient = current.OfficialCoefficient,
                    Source = current.OfficialCoefficient is null ? null : RuleSourceText.Official,
                    IsDrifted = false,
                };
            }

            return Task.FromResult(new RuleEditResult(true));
        }

        public Task<RuleEditResult> ResetExamCountToOfficialAsync(
            string schoolYear, string cycleCode, string levelCode, string subjectCode,
            string? reason, string? memoRef, CancellationToken ct = default)
        {
            int index = ExamCountRows.FindIndex(row =>
                string.Equals(row.LevelCode, levelCode, StringComparison.Ordinal) &&
                string.Equals(row.SubjectCode, subjectCode, StringComparison.Ordinal));
            if (index >= 0)
            {
                ExamCountRuleView current = ExamCountRows[index];
                ExamCountRows[index] = current with
                {
                    CustomExamCount = null,
                    EffectiveExamCount = current.OfficialExamCount,
                    Source = current.OfficialExamCount is null ? null : RuleSourceText.Official,
                    IsDrifted = false,
                };
            }

            return Task.FromResult(new RuleEditResult(true));
        }

        public Task<RuleEditResult> ResetWeightToOfficialAsync(
            string schoolYear, string cycleCode, string levelCode, string subjectCode,
            string? reason, string? memoRef, CancellationToken ct = default)
        {
            int index = WeightRows.FindIndex(
                row => string.Equals(row.LevelCode, levelCode, StringComparison.Ordinal) &&
                       string.Equals(row.SubjectCode, subjectCode, StringComparison.Ordinal));
            if (index >= 0)
            {
                SubjectWeightRuleView current = WeightRows[index];
                WeightRows[index] = current with
                {
                    CustomExamWeightBps = null,
                    CustomActivityWeightBps = null,
                    EffectiveExamWeightBps = current.OfficialExamWeightBps,
                    EffectiveActivityWeightBps = current.OfficialActivityWeightBps,
                    Source = current.OfficialExamWeightBps is null ? null : RuleSourceText.Official,
                    IsDrifted = false,
                };
            }

            return Task.FromResult(new RuleEditResult(true));
        }

        public Task<RuleEditResult> UpdateLabelAsync(
            string schoolYear, string tableName, string code, string? cycleCode, string labelAr,
            string? reason, string? memoRef, CancellationToken ct = default)
        {
            LabelWrites.Add(new LabelWrite(tableName, code, cycleCode, labelAr, reason));
            int index = LabelRows.FindIndex(row =>
                string.Equals(row.TableName, tableName, StringComparison.Ordinal) &&
                string.Equals(row.Code, code, StringComparison.Ordinal));
            if (index >= 0)
            {
                LookupLabelView current = LabelRows[index];
                LabelRows[index] = current with
                {
                    CustomLabel = labelAr,
                    EffectiveLabel = labelAr,
                    IsCustom = true,
                };
            }

            return Task.FromResult(new RuleEditResult(true));
        }

        public Task<RuleEditResult> ResetLabelAsync(
            string schoolYear, string tableName, string code, string? cycleCode,
            string? reason, string? memoRef, CancellationToken ct = default)
        {
            LabelResets.Add(new LabelReset(tableName, code, cycleCode, reason));
            int index = LabelRows.FindIndex(row =>
                string.Equals(row.TableName, tableName, StringComparison.Ordinal) &&
                string.Equals(row.Code, code, StringComparison.Ordinal));
            if (index >= 0)
            {
                LookupLabelView current = LabelRows[index];
                LabelRows[index] = current with
                {
                    CustomLabel = null,
                    EffectiveLabel = current.OfficialLabel,
                    IsCustom = false,
                };
            }

            return Task.FromResult(new RuleEditResult(true));
        }

        private static ReferenceDataCatalogs EmptyCatalogs() => new(
            Array.Empty<ReferenceDataOption>(),
            Array.Empty<ReferenceDataOption>(),
            Array.Empty<ReferenceDataOption>(),
            Array.Empty<ReferenceDataSubjectOption>());

        public sealed record CoefficientWrite(CoefficientEdit Edit, string? Reason, string? MemoRef);

        public sealed record ExamCountWrite(ExamCountEdit Edit, string? Reason, string? MemoRef);

        public sealed record WeightWrite(SubjectWeightEdit Edit, string? Reason, string? MemoRef);

        public sealed record CoefficientReset(string LevelCode, string StreamCode, string SubjectCode, string? Reason);

        public sealed record LabelWrite(string TableName, string Code, string? CycleCode, string Label, string? Reason);

        public sealed record LabelReset(string TableName, string Code, string? CycleCode, string? Reason);
    }

    private sealed class FakeSchoolYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = "2025/2026";

        public event Action<string>? ActiveYearChanged;

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCycleProvider : ICycleProvider
    {
        public string? ActiveCycle { get; set; } = CycleCodes.Qualifiant;

        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>>(
                Array.Empty<(string CycleCode, string LabelAr, bool IsActive, string Capability)>());

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveCycle);

        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default)
        {
            ActiveCycle = cycleCode;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeRuleEditAuthorizer : IRuleEditAuthorizer
    {
        public bool CanEditRules { get; set; } = true;
    }

    // ---------------------------------------------------------------- helpers

    private static StageRulesViewModel CreateViewModel(
        FakeReferenceDataService service,
        FakeSchoolYearProvider? years = null,
        FakeCycleProvider? cycles = null,
        FakeRuleEditAuthorizer? authorizer = null) =>
        new(service, authorizer ?? new FakeRuleEditAuthorizer(), years ?? new FakeSchoolYearProvider(),
            cycles ?? new FakeCycleProvider(), new RecordingErrorSink());

    private static FakeReferenceDataService ServiceWithCatalogs()
    {
        FakeReferenceDataService service = new()
        {
            Catalogs = new ReferenceDataCatalogs(
                [new ReferenceDataOption(CycleCodes.Qualifiant, "التأهيلي")],
                [new ReferenceDataOption("*", "*"), new ReferenceDataOption("TC", "الجذع المشترك")],
                [new ReferenceDataOption("*", "*"), new ReferenceDataOption("TCS", "العلوم التجريبية")],
                [new ReferenceDataSubjectOption("MATH", "الرياضيات")]),
        };
        return service;
    }

    private static CoefficientRuleView Coefficient(
        string level,
        string stream,
        string subject,
        int coefficient,
        string? source = null,
        int? custom = null,
        bool isDrifted = false) =>
        new(
            CycleCodes.Qualifiant,
            level,
            stream,
            subject,
            SubjectLabel: subject == "MATH" ? "الرياضيات" : "مادة " + subject,
            OfficialCoefficient: coefficient,
            CustomCoefficient: custom,
            EffectiveCoefficient: custom ?? coefficient,
            Source: source,
            IsDrifted: isDrifted);

    // ------------------------------------------------------------------ tests

    [Fact]
    public async Task AddCoefficientWritesANewCustomRuleWithThePickedKey()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();

        Assert.True(viewModel.AddCoefficientCommand.CanExecute(null));
        viewModel.AddCoefficientCommand.Execute(null);

        RuleEditViewModel edit = Assert.IsType<RuleEditViewModel>(viewModel.ActiveEdit);
        Assert.True(edit.IsNew);
        Assert.False(edit.CanReset);
        Assert.True(viewModel.IsNewRule);
        Assert.True(viewModel.ShowRuleLevelPicker);
        Assert.True(viewModel.ShowRuleStreamPicker);
        Assert.True(viewModel.ShowRuleSubjectPicker);
        Assert.Equal("*", edit.LevelCode);
        Assert.Equal("*", edit.StreamCode);
        Assert.Contains(viewModel.RuleLevelOptions, option => option.Code == "*");
        Assert.Contains(viewModel.RuleStreamOptions, option => option.Code == "TCS");

        edit.LevelCode = "TC";
        edit.StreamCode = "TCS";
        edit.SubjectCode = "MATH";
        edit.Value = 5;
        edit.Reason = "مذكرة جديدة";
        await viewModel.SaveEditAsync();

        FakeReferenceDataService.CoefficientWrite write = Assert.Single(service.CoefficientWrites);
        Assert.Equal("TC", write.Edit.LevelCode);
        Assert.Equal("TCS", write.Edit.StreamCode);
        Assert.Equal("MATH", write.Edit.SubjectCode);
        Assert.Equal(5, write.Edit.Coefficient);
        Assert.Null(viewModel.ActiveEdit);
    }

    [Fact]
    public async Task AddRuleWithoutASubjectIsRejectedBeforeAnyWrite()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();

        viewModel.BeginAddExamCount();
        viewModel.ActiveEdit!.Value = 2;
        viewModel.ActiveEdit.Reason = "سبب";
        await viewModel.SaveEditAsync();

        Assert.Empty(service.ExamCountWrites);
        Assert.Equal(StageRuleErrorCodes.RulesInputInvalid, viewModel.ErrorCode);
        Assert.NotNull(viewModel.ActiveEdit);
    }

    [Fact]
    public async Task NewWeightStartsAtZeroSoNoSplitIsGuessed()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();

        viewModel.BeginAddWeight(subjectCode: "MATH");

        RuleEditViewModel edit = viewModel.ActiveEdit!;
        Assert.Equal(0m, edit.ExamWeightPercent);
        Assert.Equal(0m, edit.ActivityWeightPercent);
        Assert.True(viewModel.ShowRuleLevelPicker);
        Assert.False(viewModel.ShowRuleStreamPicker);
    }

    [Fact]
    public async Task ResolvingAMissingRulePrefillsTheMatchingAddPanel()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.MissingRows.Add(new MissingRuleView(CycleCodes.Qualifiant, "2BAC", "2BACSVT", MissingRuleKinds.Coefficient));
        service.MissingRows.Add(new MissingRuleView(
            CycleCodes.Qualifiant, "TC", "TCS", MissingRuleKinds.ExamCount,
            [new ReferenceDataSubjectOption("TRANSLATION", "الترجمة")]));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.MissingRules);

        Assert.False(viewModel.ResolveMissingCommand.CanExecute(null));
        viewModel.SelectedMissingRule = viewModel.MissingRules.Single(row => row.StreamCode == "2BACSVT");
        Assert.True(viewModel.ResolveMissingCommand.CanExecute(null));
        viewModel.ResolveMissingCommand.Execute(null);
        RuleEditViewModel coefficient = viewModel.ActiveEdit!;
        Assert.Equal(RuleEditKind.Coefficient, coefficient.Kind);
        Assert.Equal("2BAC", coefficient.LevelCode);
        Assert.Equal("2BACSVT", coefficient.StreamCode);
        Assert.Null(coefficient.SubjectCode);

        MissingRuleRowViewModel examCountGap = viewModel.MissingRules.Single(row => row.Kind == MissingRuleKinds.ExamCount);
        Assert.Equal("الترجمة", examCountGap.SubjectsDisplay);
        Assert.Equal("عدد الفروض", examCountGap.KindLabel);
        viewModel.BeginResolveMissing(examCountGap);
        RuleEditViewModel examCount = viewModel.ActiveEdit!;
        Assert.Equal(RuleEditKind.ExamCount, examCount.Kind);
        Assert.Equal("TC", examCount.LevelCode);
        Assert.Equal("TRANSLATION", examCount.SubjectCode);
    }

    [Fact]
    public async Task AddCommandsAreDisabledWithoutEditRights()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        StageRulesViewModel viewModel = CreateViewModel(
            service, authorizer: new FakeRuleEditAuthorizer { CanEditRules = false });
        await viewModel.LoadAsync();

        Assert.False(viewModel.AddCoefficientCommand.CanExecute(null));
        Assert.False(viewModel.AddExamCountCommand.CanExecute(null));
        Assert.False(viewModel.AddWeightCommand.CanExecute(null));
        viewModel.BeginAddCoefficient();
        Assert.Null(viewModel.ActiveEdit);
    }

    [Fact]
    public async Task LoadPopulatesEveryTabFromTheCatalogsAndProviders()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4));
        service.ExamCountRows.Add(new ExamCountRuleView(
            CycleCodes.Qualifiant, "TC", "MATH", "الرياضيات", 3, null, 3, "official", false));
        service.WeightRows.Add(new SubjectWeightRuleView(
            CycleCodes.Qualifiant, "*", "MATH", "الرياضيات", 7500, 2500, null, null, 7500, 2500, "official", false));
        service.MissingRows.Add(new MissingRuleView(CycleCodes.Qualifiant, "2BAC", "2BACSVT", "coefficient"));
        service.LabelRows.Add(new LookupLabelView(
            ReferenceDataTables.Levels, "TC", CycleCodes.Qualifiant, "الجذع المشترك", null, "الجذع المشترك", false));
        service.LogRows.Add(Log(id: 2, changedAt: new DateTime(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc)));
        service.LogRows.Add(Log(id: 1, changedAt: new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc)));

        StageRulesViewModel viewModel = CreateViewModel(service);

        await viewModel.LoadAsync();

        Assert.Equal("2025/2026", viewModel.SchoolYear);
        Assert.Equal(CycleCodes.Qualifiant, viewModel.CycleCode);
        Assert.Equal("التأهيلي", viewModel.CycleLabel);
        Assert.True(viewModel.HasContext);
        Assert.False(viewModel.IsBusy);
        Assert.Null(viewModel.ErrorCode);
        Assert.Single(viewModel.Coefficients);
        Assert.Empty(viewModel.ExamCounts);
        Assert.Empty(viewModel.Weights);
        Assert.Empty(viewModel.MissingRules);
        Assert.Empty(viewModel.Labels);
        Assert.Empty(viewModel.ChangeLog);
        Assert.Single(viewModel.Cycles);
        Assert.Single(viewModel.Levels);
        Assert.Single(viewModel.Streams);
        Assert.Single(viewModel.Subjects);
        Assert.True(viewModel.IsInitialized);
        Assert.Equal("الرياضيات", viewModel.Coefficients[0].SubjectLabel);
        Assert.Equal(1, service.CatalogCalls);
        Assert.Equal(1, service.CoefficientCalls);
        Assert.Equal(0, service.ExamCountCalls);
        Assert.Equal(0, service.WeightCalls);
        Assert.Equal(0, service.MissingCalls);
        Assert.Equal(0, service.LabelCalls);
        Assert.Equal(0, service.ChangeLogCalls);
        Assert.Contains("1 معاملًا", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("قاعدة ناقصة", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.True(viewModel.RefreshCommand.CanExecute(null));

        await viewModel.SelectSectionAsync(StageRulesSection.ExamCounts);
        await viewModel.SelectSectionAsync(StageRulesSection.Weights);
        await viewModel.SelectSectionAsync(StageRulesSection.MissingRules);
        await viewModel.SelectSectionAsync(StageRulesSection.Labels);
        await viewModel.SelectSectionAsync(StageRulesSection.ChangeLog);

        Assert.Single(viewModel.ExamCounts);
        Assert.Single(viewModel.Weights);
        Assert.Single(viewModel.MissingRules);
        Assert.Single(viewModel.Labels);
        Assert.Equal(2, viewModel.ChangeLog.Count);
        Assert.Equal(2, viewModel.ChangeLog[0].Id);
        Assert.Equal(1, viewModel.ChangeLog[1].Id);
        Assert.Contains("1 قاعدة ناقصة", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WildcardCatalogRowsAreNeverOfferedInThePickers()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        StageRulesViewModel viewModel = CreateViewModel(service);

        await viewModel.LoadAsync();

        Assert.DoesNotContain(viewModel.Levels, option => option.Code == "*");
        Assert.DoesNotContain(viewModel.Streams, option => option.Code == "*");
        Assert.DoesNotContain(viewModel.LevelFilterOptions, option => option.Code == "*");
        Assert.DoesNotContain(viewModel.StreamFilterOptions, option => option.Code == "*");
        Assert.Contains(viewModel.LevelFilterOptions, option => option.Code == "TC");
        Assert.Contains(viewModel.LevelFilterOptions, option => option.Code.Length == 0);
    }

    [Fact]
    public async Task SelectingLevelAndStreamFiltersCoefficientsImmediately()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.Catalogs = service.Catalogs with
        {
            Levels = [.. service.Catalogs.Levels, new ReferenceDataOption("1BAC", "الأولى بكالوريا")],
            Streams = [.. service.Catalogs.Streams, new ReferenceDataOption("TCLSH", "الآداب والعلوم الإنسانية"),
                new ReferenceDataOption("1BACSM", "العلوم الرياضية")],
        };
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4));
        service.CoefficientRows.Add(Coefficient("TC", "TCLSH", "PHYSICS", 2));
        service.CoefficientRows.Add(Coefficient("1BAC", "1BACSM", "MATH", 5));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        Assert.Equal(3, viewModel.Coefficients.Count);

        viewModel.SelectedLevelCode = "TC";

        Assert.Equal(2, viewModel.Coefficients.Count);
        Assert.All(viewModel.Coefficients, row => Assert.Equal("TC", row.LevelCode));

        viewModel.SelectedStreamCode = "TCLSH";

        CoefficientRowViewModel only = Assert.Single(viewModel.Coefficients);
        Assert.Equal("TCLSH", only.StreamCode);
        viewModel.SelectedCoefficient = only;

        viewModel.SelectedLevelCode = "1BAC";
        Assert.Equal(string.Empty, viewModel.SelectedStreamCode);
        Assert.Equal("1BAC", Assert.Single(viewModel.Coefficients).LevelCode);
        Assert.Null(viewModel.SelectedCoefficient);

        viewModel.SelectedLevelCode = string.Empty;
        Assert.Equal(3, viewModel.Coefficients.Count);
        Assert.Equal(1, service.CoefficientCalls);
    }

    [Theory]
    [InlineData(StageRulesSection.Coefficients)]
    [InlineData(StageRulesSection.ExamCounts)]
    [InlineData(StageRulesSection.Weights)]
    public Task LevelPickerFiltersTheRenderedTableWithActionsAboveIt(StageRulesSection section) =>
        WpfTestApp.Run(async () =>
        {
            FakeReferenceDataService service = ServiceWithCatalogs();
            service.Catalogs = service.Catalogs with
            {
                Levels = [.. service.Catalogs.Levels, new ReferenceDataOption("1BAC", "الأولى بكالوريا")],
            };
            foreach ((string level, string stream) in new[] { ("TC", "TCS"), ("1BAC", "1BACSE") })
            {
                service.CoefficientRows.Add(Coefficient(level, stream, "MATH", 4));
                service.ExamCountRows.Add(new ExamCountRuleView(CycleCodes.Qualifiant, level,
                    "MATH", "الرياضيات", 3, null, 3, "official", false));
                service.WeightRows.Add(new SubjectWeightRuleView(CycleCodes.Qualifiant, level,
                    "MATH", "الرياضيات", 10000, 0, null, null, 10000, 0, "official", false));
            }

            using StageRulesViewModel model = CreateViewModel(service);
            var view = new StageRulesView { DataContext = model };
            await model.LoadAsync();
            view.Measure(new Size(800, 700));
            view.Arrange(new Rect(0, 0, 800, 700));
            TabControl tabs = Assert.Single(VisualChildren<TabControl>(view));
            tabs.SelectedIndex = (int)section;
            await model.SelectSectionAsync(section);
            view.UpdateLayout();

            var (editCommand, addCommand) = section switch
            {
                StageRulesSection.Coefficients => (model.EditCoefficientCommand, model.AddCoefficientCommand),
                StageRulesSection.ExamCounts => (model.EditExamCountCommand, model.AddExamCountCommand),
                _ => (model.EditWeightCommand, model.AddWeightCommand),
            };
            ComboBox levelPicker = Assert.Single(VisualChildren<ComboBox>(tabs),
                picker => ReferenceEquals(picker.ItemsSource, model.LevelFilterOptions));
            DataGrid table = Assert.Single(VisualChildren<DataGrid>(tabs));
            Button edit = Assert.Single(VisualChildren<Button>(tabs), button => button.Command == editCommand);
            Button add = Assert.Single(VisualChildren<Button>(tabs), button => button.Command == addCommand);

            double tableTop = table.TranslatePoint(new Point(0, 0), view).Y;
            Assert.True(edit.TranslatePoint(new Point(0, edit.ActualHeight), view).Y < tableTop);
            Assert.True(add.TranslatePoint(new Point(0, add.ActualHeight), view).Y < tableTop);
            Assert.Equal(2, table.Items.Count);

            const string updatedLevelLabel = "السنة الأولى بكالوريا";
            service.Catalogs = service.Catalogs with
            {
                Levels = service.Catalogs.Levels.Select(option =>
                    option.Code == "1BAC" ? option with { Label = updatedLevelLabel } : option).ToArray(),
            };

            levelPicker.SelectedValue = "1BAC";
            Assert.Single(table.Items);
            table.SelectedIndex = 0;
            Assert.True(edit.IsEnabled);
            await ((IAsyncRelayCommand)edit.Command).ExecuteAsync(null);
            Assert.Equal("1BAC", model.ActiveEdit?.LevelCode);
            model.CancelEdit();

            await ((IAsyncRelayCommand)add.Command).ExecuteAsync(null);
            Assert.Equal("1BAC", model.ActiveEdit?.LevelCode);
            model.CancelEdit();

            await model.RefreshAsync();
            Assert.Equal("1BAC", levelPicker.SelectedValue);
            Assert.Equal(updatedLevelLabel, Assert.IsType<ReferenceDataOption>(levelPicker.SelectedItem).Label);
            Assert.Single(table.Items);
            levelPicker.SelectedValue = string.Empty;
            Assert.Equal(2, table.Items.Count);
        });

    private static IEnumerable<T> VisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in VisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    [Fact]
    public async Task SavingACoefficientSendsTheEditReasonAndMemoThenReloadsTheRow()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4, source: "official"));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        CoefficientRowViewModel row = Assert.Single(viewModel.Coefficients);
        viewModel.SelectedCoefficient = row;

        Assert.True(viewModel.EditCoefficientCommand.CanExecute(null));
        viewModel.BeginEditCoefficient(row);
        RuleEditViewModel edit = viewModel.ActiveEdit
            ?? throw new InvalidOperationException("The edit panel did not open.");
        edit.Value = 6;
        edit.Reason = "تصحيح المعامل";
        edit.MemoRef = "مذكرة 12";

        await viewModel.SaveEditAsync();

        FakeReferenceDataService.CoefficientWrite write = Assert.Single(service.CoefficientWrites);
        Assert.Equal(6, write.Edit.Coefficient);
        Assert.Equal("TC", write.Edit.LevelCode);
        Assert.Equal("TCS", write.Edit.StreamCode);
        Assert.Equal("MATH", write.Edit.SubjectCode);
        Assert.Equal("تصحيح المعامل", write.Reason);
        Assert.Equal("مذكرة 12", write.MemoRef);
        Assert.Null(viewModel.ErrorCode);
        Assert.Null(viewModel.ActiveEdit);

        CoefficientRowViewModel reloaded = Assert.Single(viewModel.Coefficients);
        Assert.Equal(6, reloaded.EffectiveCoefficient);
        Assert.Equal(6, reloaded.CustomCoefficient);
        Assert.Equal(RuleSourceText.Custom, reloaded.Source);
        Assert.True(reloaded.HasCustom);
    }

    [Fact]
    public async Task ExamCountAndWeightEditsUseTheirOwnServiceCalls()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.ExamCountRows.Add(new ExamCountRuleView(
            CycleCodes.Qualifiant, "*", "MATH", "الرياضيات", 3, null, 3, "official", false));
        service.WeightRows.Add(new SubjectWeightRuleView(
            CycleCodes.Qualifiant, "*", "MATH", "الرياضيات", 7500, 2500, null, null, 7500, 2500, "official", false));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.ExamCounts);

        viewModel.BeginEditExamCount(Assert.Single(viewModel.ExamCounts));
        RuleEditViewModel edit = viewModel.ActiveEdit
            ?? throw new InvalidOperationException("The edit panel did not open.");
        edit.Value = 4;
        edit.Reason = "تعديل عدد الفروض";
        await viewModel.SaveEditAsync();

        FakeReferenceDataService.ExamCountWrite examWrite = Assert.Single(service.ExamCountWrites);
        Assert.Equal(4, examWrite.Edit.ExamCount);
        Assert.Equal("*", examWrite.Edit.LevelCode);
        Assert.Equal("MATH", examWrite.Edit.SubjectCode);
        Assert.Equal("تعديل عدد الفروض", examWrite.Reason);
        Assert.Equal(4, Assert.Single(viewModel.ExamCounts).EffectiveExamCount);

        await viewModel.SelectSectionAsync(StageRulesSection.Weights);
        viewModel.BeginEditWeight(Assert.Single(viewModel.Weights));
        edit = viewModel.ActiveEdit ?? throw new InvalidOperationException("The weight panel did not open.");
        edit.ExamWeightPercent = 60m;
        edit.ActivityWeightPercent = 40m;
        edit.Reason = "تعديل النسب";
        await viewModel.SaveEditAsync();

        FakeReferenceDataService.WeightWrite weightWrite = Assert.Single(service.WeightWrites);
        Assert.Equal(6000, weightWrite.Edit.ExamWeightBps);
        Assert.Equal(4000, weightWrite.Edit.ActivityWeightBps);
        Assert.Equal("تعديل النسب", weightWrite.Reason);
        WeightRowViewModel reloaded = Assert.Single(viewModel.Weights);
        Assert.Equal(6000, reloaded.EffectiveExamWeightBps);
        Assert.Equal(4000, reloaded.EffectiveActivityWeightBps);
        Assert.Equal(RuleSourceText.Custom, reloaded.Source);
    }

    [Fact]
    public async Task CancelDiscardsTheEditAndSendsNothing()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4, source: "official"));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        CoefficientRowViewModel row = Assert.Single(viewModel.Coefficients);

        viewModel.BeginEditCoefficient(row);
        RuleEditViewModel edit = viewModel.ActiveEdit
            ?? throw new InvalidOperationException("The edit panel did not open.");
        edit.Value = 9;
        edit.Reason = "لن يُحفظ";
        viewModel.CancelEdit();

        Assert.Null(viewModel.ActiveEdit);
        Assert.Empty(service.CoefficientWrites);
        Assert.Equal(4, Assert.Single(viewModel.Coefficients).EffectiveCoefficient);
    }

    [Fact]
    public async Task CancellingAfterAValidationErrorClearsIt()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4, source: "official"));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        CoefficientRowViewModel row = Assert.Single(viewModel.Coefficients);

        viewModel.BeginEditCoefficient(row);
        RuleEditViewModel edit = viewModel.ActiveEdit
            ?? throw new InvalidOperationException("The edit panel did not open.");
        edit.Value = 9;
        edit.Reason = string.Empty;
        await viewModel.SaveEditAsync();

        Assert.NotNull(viewModel.ErrorCode);
        Assert.NotNull(viewModel.StatusMessage);

        viewModel.CancelEdit();

        Assert.Null(viewModel.ErrorCode);
        Assert.Null(viewModel.StatusMessage);
        Assert.Empty(service.CoefficientWrites);
    }

    [Fact]
    public async Task EmptyReasonSurfacesReasonRequiredWithoutCallingTheService()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4, source: "official"));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        CoefficientRowViewModel row = Assert.Single(viewModel.Coefficients);
        viewModel.BeginEditCoefficient(row);
        RuleEditViewModel edit = viewModel.ActiveEdit
            ?? throw new InvalidOperationException("The edit panel did not open.");
        edit.Value = 6;
        edit.Reason = "   ";

        await viewModel.SaveEditAsync();

        Assert.Equal(StageRuleErrorCodes.ReasonRequired, viewModel.ErrorCode);
        Assert.Equal(StageRuleErrorCodes.GetMessage(StageRuleErrorCodes.ReasonRequired), viewModel.StatusMessage);
        Assert.Empty(service.CoefficientWrites);
        Assert.NotNull(viewModel.ActiveEdit);
    }

    [Fact]
    public async Task DriftedRowsExposeTheTextIndicatorAndCleanRowsDoNot()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4, source: "custom", custom: 5, isDrifted: true));
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "PHYSICS", 2, source: "official"));
        StageRulesViewModel viewModel = CreateViewModel(service);

        await viewModel.LoadAsync();

        CoefficientRowViewModel drifted = viewModel.Coefficients.Single(row => row.SubjectCode == "MATH");
        CoefficientRowViewModel clean = viewModel.Coefficients.Single(row => row.SubjectCode == "PHYSICS");
        Assert.True(drifted.IsDrifted);
        Assert.False(string.IsNullOrEmpty(drifted.DriftMarker));
        Assert.Contains("منحرف", drifted.DriftMarker, StringComparison.Ordinal);
        Assert.False(clean.IsDrifted);
        Assert.Equal(string.Empty, clean.DriftMarker);
    }

    [Fact]
    public async Task MissingTabExposesThe2BacsVtAndTechnologyGaps()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.MissingRows.Add(new MissingRuleView(CycleCodes.Qualifiant, "2BAC", "2BACSVT", "coefficient"));
        service.MissingRows.Add(new MissingRuleView(CycleCodes.Collegial, "3APIC", "*", "weight"));
        FakeCycleProvider cycles = new();
        StageRulesViewModel viewModel = CreateViewModel(service, cycles: cycles);

        cycles.ActiveCycle = CycleCodes.Qualifiant;
        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.MissingRules);
        Assert.Contains(
            viewModel.MissingRules,
            row => row.LevelCode == "2BAC" && row.StreamCode == "2BACSVT" && row.Kind == "coefficient");

        // The collegial weight gap is the seeded TECHNOLOGY subject without a weight row.
        cycles.ActiveCycle = CycleCodes.Collegial;
        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.MissingRules);
        Assert.Contains(
            viewModel.MissingRules,
            row => row.LevelCode == "3APIC" && row.Kind == "weight" && row.StreamDisplay == "كل المسالك");
        Assert.DoesNotContain(viewModel.MissingRules, row => row.StreamCode == "2BACSVT");
    }

    [Fact]
    public async Task ReadOnlyUserCannotOpenOrSaveAnyEdit()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4, source: "official"));
        service.LabelRows.Add(new LookupLabelView(
            ReferenceDataTables.Levels, "TC", CycleCodes.Qualifiant, "الجذع المشترك", null, "الجذع المشترك", false));
        FakeRuleEditAuthorizer authorizer = new() { CanEditRules = false };
        StageRulesViewModel viewModel = CreateViewModel(service, authorizer: authorizer);

        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.Labels);

        Assert.False(viewModel.CanEdit);
        Assert.True(viewModel.IsReadOnly);
        viewModel.SelectedCoefficient = Assert.Single(viewModel.Coefficients);
        viewModel.SelectedLabel = Assert.Single(viewModel.Labels);
        Assert.False(viewModel.EditCoefficientCommand.CanExecute(null));
        Assert.False(viewModel.EditLabelCommand.CanExecute(null));
        Assert.False(viewModel.SaveCommand.CanExecute(null));
        Assert.False(viewModel.ResetCommand.CanExecute(null));

        viewModel.BeginEditCoefficient(viewModel.SelectedCoefficient);
        Assert.Null(viewModel.ActiveEdit);
        await viewModel.SaveEditAsync();
        Assert.Empty(service.CoefficientWrites);
        Assert.Empty(service.LabelWrites);
    }

    [Fact]
    public async Task ResetCallsTheResetMethodAndRefreshesTheChangeLog()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4, source: "custom", custom: 5));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.ChangeLog);
        int logReadsBeforeReset = service.ChangeLogCalls;
        CoefficientRowViewModel row = Assert.Single(viewModel.Coefficients);
        Assert.True(row.HasCustom);

        viewModel.BeginEditCoefficient(row);
        Assert.True(viewModel.ResetCommand.CanExecute(null));
        RuleEditViewModel edit = viewModel.ActiveEdit
            ?? throw new InvalidOperationException("The edit panel did not open.");
        edit.Reason = "إرجاع إلى الرسمي";

        await viewModel.ResetEditAsync();

        FakeReferenceDataService.CoefficientReset reset = Assert.Single(service.CoefficientResets);
        Assert.Equal("TC", reset.LevelCode);
        Assert.Equal("TCS", reset.StreamCode);
        Assert.Equal("MATH", reset.SubjectCode);
        Assert.Equal("إرجاع إلى الرسمي", reset.Reason);
        Assert.Empty(service.CoefficientWrites);
        Assert.True(service.ChangeLogCalls > logReadsBeforeReset);
        Assert.Null(viewModel.ActiveEdit);

        CoefficientRowViewModel reloaded = Assert.Single(viewModel.Coefficients);
        Assert.Equal(4, reloaded.EffectiveCoefficient);
        Assert.False(reloaded.HasCustom);
    }

    [Fact]
    public async Task LabelEditAndResetUseTheLabelMethods()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.LabelRows.Add(new LookupLabelView(
            ReferenceDataTables.Levels, "TC", CycleCodes.Qualifiant, "الجذع المشترك", null, "الجذع المشترك", false));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.Labels);
        LabelRowViewModel row = Assert.Single(viewModel.Labels);

        viewModel.BeginEditLabel(row);
        RuleEditViewModel edit = viewModel.ActiveEdit
            ?? throw new InvalidOperationException("The edit panel did not open.");
        edit.LabelText = "الجذع المشترك العلمي";
        edit.Reason = "تصحيح الاسم";
        await viewModel.SaveEditAsync();

        FakeReferenceDataService.LabelWrite write = Assert.Single(service.LabelWrites);
        Assert.Equal(ReferenceDataTables.Levels, write.TableName);
        Assert.Equal("TC", write.Code);
        Assert.Equal(CycleCodes.Qualifiant, write.CycleCode);
        Assert.Equal("الجذع المشترك العلمي", write.Label);
        Assert.Equal("تصحيح الاسم", write.Reason);
        LabelRowViewModel custom = Assert.Single(viewModel.Labels);
        Assert.Equal("الجذع المشترك العلمي", custom.EffectiveLabel);
        Assert.True(custom.IsCustom);

        viewModel.BeginEditLabel(custom);
        edit = viewModel.ActiveEdit ?? throw new InvalidOperationException("The edit panel did not reopen.");
        edit.Reason = "إرجاع الاسم";
        await viewModel.ResetEditAsync();

        FakeReferenceDataService.LabelReset reset = Assert.Single(service.LabelResets);
        Assert.Equal(ReferenceDataTables.Levels, reset.TableName);
        Assert.Equal("TC", reset.Code);
        LabelRowViewModel official = Assert.Single(viewModel.Labels);
        Assert.Equal("الجذع المشترك", official.EffectiveLabel);
        Assert.False(official.IsCustom);
    }

    [Theory]
    [InlineData(null, CycleCodes.Qualifiant)]
    [InlineData("2025/2026", null)]
    public async Task MissingActiveYearOrCycleShowsAStateMessageWithoutReadingReferenceData(
        string? activeYear, string? activeCycle)
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        FakeSchoolYearProvider years = new() { ActiveYear = activeYear };
        FakeCycleProvider cycles = new() { ActiveCycle = activeCycle };
        StageRulesViewModel viewModel = CreateViewModel(service, years, cycles);

        await viewModel.LoadAsync();

        Assert.Equal(0, service.TotalCalls);
        Assert.False(viewModel.HasContext);
        Assert.False(string.IsNullOrWhiteSpace(viewModel.StatusMessage));
        Assert.Empty(viewModel.Coefficients);
        Assert.Empty(viewModel.Labels);
        Assert.Empty(viewModel.ChangeLog);
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.IsInitialized);
    }

    [Fact]
    public async Task ActiveCycleFiltersLevelsStreamsRulesAndChangeLogAcrossTabs()
    {
        FakeReferenceDataService service = new()
        {
            Catalogs = new ReferenceDataCatalogs(
                [
                    new ReferenceDataOption(CycleCodes.Collegial, "الثانوي الإعدادي"),
                    new ReferenceDataOption(CycleCodes.Qualifiant, "الثانوي التأهيلي"),
                ],
                [
                    new ReferenceDataOption("*", "*"),
                    new ReferenceDataOption("1APIC", "الأولى إعدادي"),
                    new ReferenceDataOption("TC", "الجذع المشترك"),
                    new ReferenceDataOption("2BAC", "الثانية باكالوريا"),
                    new ReferenceDataOption("TCSF", "مسلك مشتق"),
                ],
                [
                    new ReferenceDataOption("*", "*"),
                    new ReferenceDataOption("TCS", "الجذع المشترك العلمي"),
                    new ReferenceDataOption("2BACSP", "الثانية باك فيزيائية"),
                ],
                [new ReferenceDataSubjectOption("MATH", "الرياضيات")]),
        };
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4));
        service.CoefficientRows.Add(Coefficient("1APIC", "*", "MATH", 5));
        service.CoefficientRows.Add(Coefficient("TCSF", "*", "MATH", 4));
        service.ExamCountRows.Add(new ExamCountRuleView(CycleCodes.Qualifiant, "TC", "MATH", "الرياضيات", 3, null, 3, "official", false));
        service.ExamCountRows.Add(new ExamCountRuleView(CycleCodes.Qualifiant, "1APIC", "MATH", "الرياضيات", 3, null, 3, "official", false));
        service.LabelRows.Add(new LookupLabelView(ReferenceDataTables.Levels, "TC", CycleCodes.Qualifiant, "الجذع المشترك", null, "الجذع المشترك", false));
        service.LabelRows.Add(new LookupLabelView(ReferenceDataTables.Levels, "TCSF", CycleCodes.Qualifiant, "مسلك مشتق", null, "مسلك مشتق", true));
        service.LabelRows.Add(new LookupLabelView(ReferenceDataTables.Levels, "1APIC", CycleCodes.Collegial, "الأولى إعدادي", null, "الأولى إعدادي", false));
        service.LabelRows.Add(new LookupLabelView(ReferenceDataTables.Subjects, "MATH", null, "الرياضيات", null, "الرياضيات", false));
        service.MissingRows.Add(new MissingRuleView(CycleCodes.Qualifiant, "2BAC", "2BACSVT", MissingRuleKinds.Coefficient));
        service.MissingRows.Add(new MissingRuleView(CycleCodes.Qualifiant, "TCSF", "*", MissingRuleKinds.Coefficient));
        service.LogRows.Add(new RuleChangeLogView(1, new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc), "admin",
            ReferenceDataTables.Coefficients, 1, "{\"cycle_code\":\"secondary_qualifiant\",\"level_code\":\"TC\"}", "upsert_custom", null, null, "تأهيلي", null));
        service.LogRows.Add(new RuleChangeLogView(2, new DateTime(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc), "admin",
            ReferenceDataTables.Coefficients, 1, "{\"cycle_code\":\"secondary_collegial\",\"level_code\":\"1APIC\"}", "upsert_custom", null, null, "إعدادي", null));
        service.LogRows.Add(Log(id: 3, changedAt: new DateTime(2026, 1, 3, 8, 0, 0, DateTimeKind.Utc)));

        FakeCycleProvider cycles = new() { ActiveCycle = CycleCodes.Qualifiant };
        StageRulesViewModel viewModel = CreateViewModel(service, cycles: cycles);

        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.ExamCounts);
        await viewModel.SelectSectionAsync(StageRulesSection.Labels);
        await viewModel.SelectSectionAsync(StageRulesSection.MissingRules);
        await viewModel.SelectSectionAsync(StageRulesSection.ChangeLog);

        Assert.Equal(["TC", "2BAC"], viewModel.Levels.Select(option => option.Code).ToArray());
        Assert.Equal(["", "TC", "2BAC"], viewModel.LevelFilterOptions.Select(option => option.Code).ToArray());
        Assert.Equal(["*", "TC", "2BAC"], viewModel.RuleLevelOptions.Select(option => option.Code).ToArray());
        Assert.True(viewModel.HasStreams);
        Assert.Single(viewModel.Coefficients);
        Assert.Equal("TC", viewModel.Coefficients[0].LevelCode);
        Assert.Single(viewModel.ExamCounts);
        Assert.Equal("TC", viewModel.ExamCounts[0].LevelCode);
        Assert.Equal(["TC"], viewModel.Labels.Where(row => row.TableName == ReferenceDataTables.Levels).Select(row => row.Code).ToArray());
        Assert.Single(viewModel.MissingRules);
        Assert.Equal("2BAC", viewModel.MissingRules[0].LevelCode);
        Assert.Equal([3, 1], viewModel.ChangeLog.Select(row => row.Id).ToArray());
        Assert.Contains("الثانوي التأهيلي", viewModel.ContextBadge, StringComparison.Ordinal);

        // Selecting a qualifiant level narrows stream filter options to streams of that level.
        viewModel.SelectedLevelCode = "TC";
        Assert.Equal(["", "TCS"], viewModel.StreamFilterOptions.Select(option => option.Code).ToArray());

        // Switching to collegial shows only collegial levels, hides streams, and keeps only collegial/global logs.
        cycles.ActiveCycle = CycleCodes.Collegial;
        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.Labels);
        await viewModel.SelectSectionAsync(StageRulesSection.ChangeLog);

        Assert.Equal(["1APIC"], viewModel.Levels.Select(option => option.Code).ToArray());
        Assert.False(viewModel.HasStreams);
        Assert.Equal(["1APIC"], viewModel.Labels.Where(row => row.TableName == ReferenceDataTables.Levels).Select(row => row.Code).ToArray());
        Assert.Equal([3, 2], viewModel.ChangeLog.Select(row => row.Id).ToArray());
    }

    [Fact]
    public async Task SelectedExamCountAndWeightLevelCodesFilterReactively()
    {
        FakeReferenceDataService service = new()
        {
            Catalogs = new ReferenceDataCatalogs(
                [new ReferenceDataOption(CycleCodes.Qualifiant, "الثانوي التأهيلي")],
                [
                    new ReferenceDataOption("*", "*"),
                    new ReferenceDataOption("TC", "الجذع المشترك"),
                    new ReferenceDataOption("1BAC", "الأولى باكالوريا"),
                ],
                [new ReferenceDataOption("TCS", "الجذع المشترك العلمي")],
                [new ReferenceDataSubjectOption("MATH", "الرياضيات"), new ReferenceDataSubjectOption("ARABIC", "اللغة العربية")]),
        };
        service.ExamCountRows.Add(new ExamCountRuleView(CycleCodes.Qualifiant, "TC", "MATH", "الرياضيات", 3, null, 3, "official", false));
        service.ExamCountRows.Add(new ExamCountRuleView(CycleCodes.Qualifiant, "1BAC", "ARABIC", "اللغة العربية", 2, null, 2, "official", false));
        service.WeightRows.Add(new SubjectWeightRuleView(CycleCodes.Qualifiant, "TC", "MATH", "الرياضيات", 10000, 0, null, null, 10000, 0, "official", false));
        service.WeightRows.Add(new SubjectWeightRuleView(CycleCodes.Qualifiant, "1BAC", "ARABIC", "اللغة العربية", 7500, 2500, null, null, 7500, 2500, "official", false));

        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        await viewModel.SelectSectionAsync(StageRulesSection.ExamCounts);
        await viewModel.SelectSectionAsync(StageRulesSection.Weights);

        Assert.Equal(2, viewModel.ExamCounts.Count);
        Assert.Equal(2, viewModel.Weights.Count);

        viewModel.SelectedExamCountLevelCode = "TC";
        Assert.Equal(["TC"], viewModel.ExamCounts.Select(row => row.LevelCode).ToArray());
        viewModel.SelectedExamCountLevelCode = string.Empty;
        Assert.Equal(2, viewModel.ExamCounts.Count);

        viewModel.SelectedWeightLevelCode = "1BAC";
        Assert.Equal(["1BAC"], viewModel.Weights.Select(row => row.LevelCode).ToArray());
        viewModel.SelectedWeightLevelCode = string.Empty;
        Assert.Equal(2, viewModel.Weights.Count);
    }

    [Fact]
    public async Task CoefficientSumDisplayShowsSumOnlyForSingleLevelStreamContext()
    {
        FakeReferenceDataService service = new()
        {
            Catalogs = new ReferenceDataCatalogs(
                [new ReferenceDataOption(CycleCodes.Qualifiant, "الثانوي التأهيلي")],
                [
                    new ReferenceDataOption("TC", "الجذع المشترك"),
                    new ReferenceDataOption("1BAC", "الأولى باكالوريا"),
                ],
                [
                    new ReferenceDataOption("TCS", "الجذع المشترك العلمي"),
                    new ReferenceDataOption("1BACSE", "العلوم التجريبية"),
                ],
                [new ReferenceDataSubjectOption("MATH", "الرياضيات"), new ReferenceDataSubjectOption("ARABIC", "اللغة العربية")]),
        };
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4));
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "ARABIC", 2));
        service.CoefficientRows.Add(Coefficient("1BAC", "1BACSE", "MATH", 7));

        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();

        // Mixed levels/streams -> empty summary.
        Assert.Equal(string.Empty, viewModel.CoefficientSumDisplay);

        viewModel.SelectedLevelCode = "TC";
        viewModel.SelectedStreamCode = "TCS";

        Assert.Equal("مجموع المعاملات: 6", viewModel.CoefficientSumDisplay);
    }

    [Fact]
    public async Task BeginAddWeightShowsLevelPickerAndSavesSelectedLevelCode()
    {
        FakeReferenceDataService service = new()
        {
            Catalogs = new ReferenceDataCatalogs(
                [new ReferenceDataOption(CycleCodes.Qualifiant, "الثانوي التأهيلي")],
                [new ReferenceDataOption("*", "*"), new ReferenceDataOption("TC", "الجذع المشترك")],
                [],
                [new ReferenceDataSubjectOption("MATH", "الرياضيات")]),
        };

        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();

        viewModel.BeginAddWeight("TC");

        Assert.True(viewModel.IsEditing);
        Assert.True(viewModel.ShowRuleLevelPicker);
        Assert.False(viewModel.ShowRuleStreamPicker);
        Assert.Equal("TC", viewModel.ActiveEdit!.LevelCode);

        viewModel.ActiveEdit.SubjectCode = "MATH";
        viewModel.ActiveEdit.ExamWeightPercent = 80m;
        viewModel.ActiveEdit.ActivityWeightPercent = 20m;
        viewModel.ActiveEdit.Reason = "نسبة خاصة بالجذع";
        await viewModel.SaveEditAsync();

        FakeReferenceDataService.WeightWrite write = Assert.Single(service.WeightWrites);
        Assert.Equal("TC", write.Edit.LevelCode);
        Assert.Equal("MATH", write.Edit.SubjectCode);
        Assert.Equal(8000, write.Edit.ExamWeightBps);
        Assert.Equal(2000, write.Edit.ActivityWeightBps);
    }

    [Fact]
    public async Task FailedCoefficientLoadStaysRetryableAndDoesNotReadTheChangeLog()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4));
        service.FailCoefficients = true;
        StageRulesViewModel viewModel = CreateViewModel(service);

        await viewModel.LoadAsync();

        Assert.False(viewModel.IsInitialized);
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.HasSectionError);
        Assert.True(viewModel.RetrySectionCommand.CanExecute(null));
        Assert.Equal(0, service.ChangeLogCalls);
        Assert.Empty(viewModel.Coefficients);

        service.FailCoefficients = false;
        await ((IAsyncRelayCommand)viewModel.RetrySectionCommand).ExecuteAsync(null);

        Assert.True(viewModel.IsInitialized);
        Assert.False(viewModel.HasSectionError);
        Assert.Single(viewModel.Coefficients);
        Assert.Equal(0, service.ChangeLogCalls);
        Assert.Equal(0, service.ExamCountCalls);
    }

    [Fact]
    public async Task CoefficientReadDoesNotCaptureTheCallerSynchronizationContext()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        bool readWithoutContext = false;
        service.OnCoefficients = () => readWithoutContext = SynchronizationContext.Current is null;
        StageRulesViewModel viewModel = CreateViewModel(service);
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        try
        {
            await viewModel.LoadAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.True(readWithoutContext);
        Assert.True(viewModel.IsInitialized);
    }

    [Fact]
    public async Task SupersededCoefficientLoadDoesNotPublish()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4));
        service.CoefficientGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        StageRulesViewModel viewModel = CreateViewModel(service);

        TaskCompletionSource firstRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        service.OnCoefficients = () =>
        {
            TaskCompletionSource read = service.CoefficientCalls == 1 ? firstRead : secondRead;
            read.TrySetResult();
        };

        Task first = viewModel.LoadAsync();
        await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task second = viewModel.LoadAsync();
        await secondRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        service.CoefficientGate.TrySetResult(true);
        await Task.WhenAll(first, second);

        Assert.Equal(1, service.CoefficientEntries);
        Assert.True(viewModel.IsInitialized);
        Assert.Single(viewModel.Coefficients);
        Assert.Equal(0, service.ChangeLogCalls);
    }

    [Fact]
    public async Task DisposingThePageDropsAnInFlightCoefficientRead()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4));
        service.CoefficientGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        StageRulesViewModel viewModel = CreateViewModel(service);

        TaskCompletionSource readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        service.OnCoefficients = () => readStarted.TrySetResult();

        Task load = viewModel.LoadAsync();
        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        viewModel.Dispose();
        service.CoefficientGate.TrySetResult(true);
        await load;

        Assert.Equal(0, service.CoefficientEntries);
        Assert.Empty(viewModel.Coefficients);
    }

    [Fact]
    public async Task OpeningAnotherSectionDoesNotCancelThePreviousRead()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4));
        service.ExamCountRows.Add(new ExamCountRuleView(
            CycleCodes.Qualifiant, "TC", "MATH", "الرياضيات", 3, null, 3, "official", false));
        service.WeightRows.Add(new SubjectWeightRuleView(
            CycleCodes.Qualifiant, "*", "MATH", "الرياضيات", 7500, 2500, null, null, 7500, 2500, "official", false));
        service.ExamCountGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();

        TaskCompletionSource readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        service.OnExamCounts = () => readStarted.TrySetResult();

        Task examCounts = viewModel.SelectSectionAsync(StageRulesSection.ExamCounts);
        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await viewModel.SelectSectionAsync(StageRulesSection.Weights);
        service.ExamCountGate.TrySetResult(true);
        await examCounts;

        Assert.Single(viewModel.ExamCounts);
        Assert.Single(viewModel.Weights);
        Assert.Equal(0, service.ChangeLogCalls);
    }

    [Fact]
    public async Task SavingACoefficientRefreshesAVisitedChangeLogAndNotAnUnopenedOne()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.AppendLogOnWrite = true;
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4, source: "official"));
        StageRulesViewModel unopened = CreateViewModel(service);
        await unopened.LoadAsync();
        unopened.BeginEditCoefficient(Assert.Single(unopened.Coefficients));
        unopened.ActiveEdit!.Value = 6;
        unopened.ActiveEdit.Reason = "تصحيح المعامل";
        await unopened.SaveEditAsync();

        Assert.Equal(0, service.ChangeLogCalls);
        Assert.Empty(unopened.ChangeLog);
        await unopened.SelectSectionAsync(StageRulesSection.ChangeLog);
        Assert.Equal(99, Assert.Single(unopened.ChangeLog).Id);

        service.LogRows.Clear();
        service.AppendLogOnWrite = true;
        StageRulesViewModel visited = CreateViewModel(service);
        await visited.LoadAsync();
        await visited.SelectSectionAsync(StageRulesSection.ChangeLog);
        int readsBeforeSave = service.ChangeLogCalls;
        visited.BeginEditCoefficient(Assert.Single(visited.Coefficients));
        visited.ActiveEdit!.Value = 6;
        visited.ActiveEdit.Reason = "تصحيح بعد فتح السجل";
        await visited.SaveEditAsync();

        Assert.True(service.ChangeLogCalls > readsBeforeSave);
        Assert.Equal(99, Assert.Single(visited.ChangeLog).Id);
    }

    [Fact]
    public async Task UnrelatedPropertyChangesDoNotInvalidateEveryCommand()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4, source: "official"));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();

        int before = viewModel.CommandInvalidationCount;
        viewModel.SelectedStreamCode = "TCS";
        Assert.Equal(before, viewModel.CommandInvalidationCount);

        viewModel.SelectedCoefficient = Assert.Single(viewModel.Coefficients);
        Assert.Equal(before + 1, viewModel.CommandInvalidationCount);
        Assert.True(viewModel.EditCoefficientCommand.CanExecute(null));
        Assert.False(viewModel.SaveCommand.CanExecute(null));
        Assert.False(viewModel.CancelCommand.CanExecute(null));

        viewModel.BeginEditCoefficient(viewModel.SelectedCoefficient);
        Assert.True(viewModel.SaveCommand.CanExecute(null));
        Assert.True(viewModel.CancelCommand.CanExecute(null));
        Assert.True(viewModel.EditCoefficientCommand.CanExecute(null));
    }

    private static RuleChangeLogView Log(int id, DateTime changedAt) => new(
        id,
        changedAt,
        "principal",
        ReferenceDataTables.Coefficients,
        1,
        "{\"subject_code\":\"MATH\"}",
        "upsert_custom",
        null,
        "{\"coefficient\":5}",
        "سبب التعديل",
        null);
}
