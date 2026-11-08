// Task 8: StageRulesViewModel tests over hand-written fakes (no database, no WPF).
// The fakes record every read/write call and mutate their own rows, so the
// reload-after-write behaviour is observable exactly as it is in production.
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.StageRules;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.StageRules;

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

        public int CoefficientCalls { get; private set; }

        public int ExamCountCalls { get; private set; }

        public int WeightCalls { get; private set; }

        public int MissingCalls { get; private set; }

        public int LabelCalls { get; private set; }

        public int ChangeLogCalls { get; private set; }

        public string? LastCoefficientLevel { get; private set; }

        public string? LastCoefficientStream { get; private set; }

        public int TotalCalls =>
            CatalogCalls + CoefficientCalls + ExamCountCalls + WeightCalls + MissingCalls +
            LabelCalls + ChangeLogCalls + CoefficientWrites.Count + ExamCountWrites.Count +
            WeightWrites.Count + CoefficientResets.Count + LabelWrites.Count + LabelResets.Count;

        public Task<ReferenceDataCatalogs> GetCatalogsAsync(string cycleCode, CancellationToken ct = default)
        {
            CatalogCalls++;
            return Task.FromResult(Catalogs);
        }

        public Task<IReadOnlyList<CoefficientRuleView>> GetCoefficientsAsync(
            string schoolYear, string cycleCode, string? levelCode, string? streamCode, CancellationToken ct = default)
        {
            CoefficientCalls++;
            LastCoefficientLevel = levelCode;
            LastCoefficientStream = streamCode;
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

            return Task.FromResult<IReadOnlyList<CoefficientRuleView>>(rows.ToList());
        }

        public Task<IReadOnlyList<ExamCountRuleView>> GetExamCountsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ExamCountCalls++;
            return Task.FromResult<IReadOnlyList<ExamCountRuleView>>(
                ExamCountRows.Where(row => string.Equals(row.CycleCode, cycleCode, StringComparison.Ordinal)).ToList());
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
            int index = WeightRows.FindIndex(
                row => string.Equals(row.SubjectCode, edit.SubjectCode, StringComparison.Ordinal));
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
            string schoolYear, string cycleCode, string subjectCode,
            string? reason, string? memoRef, CancellationToken ct = default)
        {
            int index = WeightRows.FindIndex(
                row => string.Equals(row.SubjectCode, subjectCode, StringComparison.Ordinal));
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

        viewModel.BeginAddWeight("MATH");

        RuleEditViewModel edit = viewModel.ActiveEdit!;
        Assert.Equal(0m, edit.ExamWeightPercent);
        Assert.Equal(0m, edit.ActivityWeightPercent);
        Assert.False(viewModel.ShowRuleLevelPicker);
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
            CycleCodes.Qualifiant, "MATH", "الرياضيات", 7500, 2500, null, null, 7500, 2500, "official", false));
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
        Assert.Single(viewModel.ExamCounts);
        Assert.Single(viewModel.Weights);
        Assert.Single(viewModel.MissingRules);
        Assert.Single(viewModel.Labels);
        Assert.Equal(2, viewModel.ChangeLog.Count);
        Assert.Equal(2, viewModel.ChangeLog[0].Id);
        Assert.Equal(1, viewModel.ChangeLog[1].Id);
        Assert.Single(viewModel.Cycles);
        Assert.Single(viewModel.Levels);
        Assert.Single(viewModel.Streams);
        Assert.Single(viewModel.Subjects);
        Assert.True(viewModel.IsInitialized);
        Assert.Equal("الرياضيات", viewModel.Coefficients[0].SubjectLabel);
        Assert.Equal(1, service.CatalogCalls);
        Assert.Equal(1, service.CoefficientCalls);
        Assert.Equal(1, service.ChangeLogCalls);
        Assert.True(viewModel.RefreshCommand.CanExecute(null));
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
    public async Task LevelAndStreamFiltersNarrowTheCoefficientRowsAndReachTheService()
    {
        FakeReferenceDataService service = ServiceWithCatalogs();
        service.CoefficientRows.Add(Coefficient("TC", "TCS", "MATH", 4));
        service.CoefficientRows.Add(Coefficient("TC", "TCLSH", "PHYSICS", 2));
        service.CoefficientRows.Add(Coefficient("1BAC", "1BACSM", "MATH", 5));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();
        Assert.Equal(3, viewModel.Coefficients.Count);

        viewModel.SelectedLevelCode = "TC";
        await viewModel.ApplyFiltersAsync();

        Assert.Equal("TC", service.LastCoefficientLevel);
        Assert.Equal(2, viewModel.Coefficients.Count);
        Assert.All(viewModel.Coefficients, row => Assert.Equal("TC", row.LevelCode));

        viewModel.SelectedStreamCode = "TCLSH";
        await viewModel.ApplyFiltersAsync();

        Assert.Equal("TCLSH", service.LastCoefficientStream);
        CoefficientRowViewModel only = Assert.Single(viewModel.Coefficients);
        Assert.Equal("TCLSH", only.StreamCode);

        viewModel.SelectedLevelCode = string.Empty;
        viewModel.SelectedStreamCode = string.Empty;
        await viewModel.ApplyFiltersAsync();
        Assert.Null(service.LastCoefficientLevel);
        Assert.Null(service.LastCoefficientStream);
        Assert.Equal(3, viewModel.Coefficients.Count);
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
            CycleCodes.Qualifiant, "MATH", "الرياضيات", 7500, 2500, null, null, 7500, 2500, "official", false));
        StageRulesViewModel viewModel = CreateViewModel(service);
        await viewModel.LoadAsync();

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
        Assert.Contains(
            viewModel.MissingRules,
            row => row.LevelCode == "2BAC" && row.StreamCode == "2BACSVT" && row.Kind == "coefficient");

        // The collegial weight gap is the seeded TECHNOLOGY subject without a weight row.
        cycles.ActiveCycle = CycleCodes.Collegial;
        await viewModel.LoadAsync();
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
