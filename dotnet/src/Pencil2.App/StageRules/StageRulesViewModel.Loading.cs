using System.Collections.ObjectModel;
using System.Windows.Threading;
using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.Application.StageRules;

namespace Pencil2.App.StageRules;

public sealed partial class StageRulesViewModel
{
    private readonly DatabaseLifecycle? databaseLifecycle;
    private readonly SectionLoad[] sectionLoads = [new(), new(), new(), new(), new(), new(), new()];
    private readonly List<CancellationTokenSource> retiredLoads = new();
    private CancellationTokenSource? contextCts;
    private int contextGeneration;
    private bool contextReady;
    private StageRulesSection selectedSection = StageRulesSection.Coefficients;
    private int commandInvalidationCount;

    /// <summary>How many times a command was told to re-query its CanExecute predicate.</summary>
    internal int CommandInvalidationCount => commandInvalidationCount;

    /// <summary>Tab index bound to the reference-data tab control. Labels are not a tab.</summary>
    public int SelectedSectionIndex
    {
        get => (int)selectedSection;
        set
        {
            if (value < 0 || value > (int)StageRulesSection.ChangeLog)
            {
                return;
            }

            var section = (StageRulesSection)value;
            if (section == selectedSection)
            {
                return;
            }

            selectedSection = section;
            OnPropertyChanged();
            RaiseSectionChrome();
            if (contextReady)
            {
                _ = EnsureSectionAsync(section, contextGeneration, force: false, CancellationToken.None);
            }
        }
    }

    public string? SectionError => sectionLoads[(int)selectedSection].Error;

    public bool HasSectionError => !string.IsNullOrEmpty(SectionError);

    public bool IsSectionLoading => sectionLoads[(int)selectedSection].Inflight is { IsCompleted: false };

    /// <summary>Loads one section for the current year and cycle, or returns the in-flight load.</summary>
    public Task SelectSectionAsync(StageRulesSection section, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(section))
        {
            throw new ArgumentOutOfRangeException(nameof(section));
        }

        if (section != StageRulesSection.Labels && section != selectedSection)
        {
            selectedSection = section;
            OnPropertyChanged(nameof(SelectedSectionIndex));
            RaiseSectionChrome();
        }

        if (!contextReady)
        {
            return Task.CompletedTask;
        }

        return EnsureSectionAsync(section, contextGeneration, force: false, ct);
    }

    private void NotifyCommands(string? propertyName)
    {
        bool all = string.IsNullOrEmpty(propertyName);
        if (all)
        {
            Notify(loadCommand);
            Notify(refreshCommand);
            Notify(editCoefficientCommand);
            Notify(editExamCountCommand);
            Notify(editWeightCommand);
            Notify(editLabelCommand);
            Notify(saveCommand);
            Notify(cancelCommand);
            Notify(resetCommand);
            Notify(addCoefficientCommand);
            Notify(addExamCountCommand);
            Notify(addWeightCommand);
            Notify(resolveMissingCommand);
            Notify(retrySectionCommand);
            return;
        }

        if (propertyName == nameof(IsBusy))
        {
            Notify(loadCommand);
            Notify(refreshCommand);
            Notify(editCoefficientCommand);
            Notify(editExamCountCommand);
            Notify(editWeightCommand);
            Notify(editLabelCommand);
            Notify(saveCommand);
            Notify(resetCommand);
            Notify(addCoefficientCommand);
            Notify(addExamCountCommand);
            Notify(addWeightCommand);
            Notify(resolveMissingCommand);
            Notify(retrySectionCommand);
        }

        if (propertyName is nameof(HasContext) or nameof(SchoolYear) or nameof(CycleCode))
        {
            Notify(refreshCommand);
            Notify(addCoefficientCommand);
            Notify(addExamCountCommand);
            Notify(addWeightCommand);
            Notify(resolveMissingCommand);
        }

        if (propertyName is nameof(CanEdit) or nameof(IsReadOnly))
        {
            Notify(editCoefficientCommand);
            Notify(editExamCountCommand);
            Notify(editWeightCommand);
            Notify(editLabelCommand);
            Notify(saveCommand);
            Notify(resetCommand);
            Notify(addCoefficientCommand);
            Notify(addExamCountCommand);
            Notify(addWeightCommand);
            Notify(resolveMissingCommand);
        }

        switch (propertyName)
        {
            case nameof(SelectedCoefficient):
                Notify(editCoefficientCommand);
                break;
            case nameof(SelectedExamCount):
                Notify(editExamCountCommand);
                break;
            case nameof(SelectedWeight):
                Notify(editWeightCommand);
                break;
            case nameof(SelectedLabel):
                Notify(editLabelCommand);
                break;
            case nameof(SelectedMissingRule):
                Notify(resolveMissingCommand);
                break;
            case nameof(ActiveEdit):
                Notify(saveCommand);
                Notify(cancelCommand);
                Notify(resetCommand);
                break;
            case nameof(HasSectionError) or nameof(IsSectionLoading) or nameof(SectionError):
                Notify(retrySectionCommand);
                break;
        }
    }

    private void Notify(CommunityToolkit.Mvvm.Input.IRelayCommand command)
    {
        commandInvalidationCount++;
        command.NotifyCanExecuteChanged();
    }

    private async Task LoadCoreAsync(CancellationToken ct)
    {
        int generation = ++contextGeneration;
        CancellationToken token = ReplaceContextToken(ct);
        contextReady = false;
        InvalidateSections();
        using IDisposable busy = BeginBusy();
        ErrorCode = null;
        try
        {
            string? year = await schoolYears.GetActiveAsync(token).ConfigureAwait(true);
            string? cycle = await cycles.GetActiveAsync(token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            if (contextGeneration != generation)
            {
                return;
            }

            string nextYear = (year ?? string.Empty).Trim();
            string nextCycle = (cycle ?? string.Empty).Trim();
            bool cycleChanged = !string.Equals(cycleCode, nextCycle, StringComparison.Ordinal);
            schoolYear = nextYear;
            cycleCode = nextCycle;
            OnPropertyChanged(nameof(SchoolYear));
            OnPropertyChanged(nameof(CycleCode));
            OnPropertyChanged(nameof(ContextBadge));
            OnPropertyChanged(nameof(HasContext));
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(SaveActionText));
            OnPropertyChanged(nameof(IsReadOnly));

            if (PackagePanel is not null)
            {
                await PackagePanel.SetContextAsync(schoolYear, cycleCode, token).ConfigureAwait(true);
            }

            if (!IsCurrent(generation, schoolYear, cycleCode, token))
            {
                return;
            }

            CancelEdit();
            ClearRows();
            AgePolicy?.Clear();
            if (cycleChanged || !HasContext)
            {
                ResetCatalogs();
                SetProperty(ref selectedLevelCode, string.Empty, nameof(SelectedLevelCode));
                SetProperty(ref selectedStreamCode, string.Empty, nameof(SelectedStreamCode));
                SetProperty(ref selectedExamCountLevelCode, string.Empty, nameof(SelectedExamCountLevelCode));
                SetProperty(ref selectedWeightLevelCode, string.Empty, nameof(SelectedWeightLevelCode));
            }

            if (!HasContext)
            {
                StatusMessage = NoActiveContextMessage;
                MarkClean();
                IsInitialized = true;
                return;
            }

            await LoadCatalogsAsync(generation, token).ConfigureAwait(true);
            if (!IsCurrent(generation, schoolYear, cycleCode, token))
            {
                return;
            }

            contextReady = true;
            await EnsureSectionAsync(StageRulesSection.Coefficients, generation, force: true, token)
                .ConfigureAwait(true);
            if (!IsCurrent(generation, schoolYear, cycleCode, token))
            {
                return;
            }

            if (!sectionLoads[(int)StageRulesSection.Coefficients].Succeeded)
            {
                return;
            }

            if (selectedSection != StageRulesSection.Coefficients)
            {
                await EnsureSectionAsync(selectedSection, generation, force: false, token).ConfigureAwait(true);
                if (!IsCurrent(generation, schoolYear, cycleCode, token))
                {
                    return;
                }
            }

            MarkClean();
            if (sectionLoads[(int)selectedSection].Succeeded)
            {
                PublishContextStatus();
                IsInitialized = true;
            }
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            if (IsCurrent(generation, schoolYear, cycleCode, token))
            {
                RememberSectionFailure(selectedSection, ex);
            }
        }
    }

    private async Task RefreshCoreAsync(CancellationToken ct)
    {
        if (!HasContext)
        {
            StatusMessage = NoActiveContextMessage;
            return;
        }

        int generation = contextGeneration;
        CancellationToken token = contextCts?.Token ?? ct;
        using IDisposable busy = BeginBusy();
        ErrorCode = null;
        try
        {
            CancelEdit();
            await LoadCatalogsAsync(generation, token).ConfigureAwait(true);
            if (!IsCurrent(generation, schoolYear, cycleCode, token))
            {
                return;
            }

            foreach (SectionLoad state in sectionLoads)
            {
                state.Succeeded = false;
            }

            foreach (StageRulesSection section in Enum.GetValues<StageRulesSection>())
            {
                SectionLoad state = sectionLoads[(int)section];
                if (!state.Visited && section != selectedSection)
                {
                    continue;
                }

                await EnsureSectionAsync(section, generation, force: true, token).ConfigureAwait(true);
                if (!IsCurrent(generation, schoolYear, cycleCode, token))
                {
                    return;
                }
            }

            MarkClean();
            StatusMessage = "تم تحديث المعطيات المرجعية.";
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            if (IsCurrent(generation, schoolYear, cycleCode, token))
            {
                RememberSectionFailure(selectedSection, ex);
            }
        }
    }

    private async Task ReloadEditedAndDependentsAsync(RuleEditKind kind, CancellationToken ct)
    {
        StageRulesSection edited = kind switch
        {
            RuleEditKind.ExamCount => StageRulesSection.ExamCounts,
            RuleEditKind.Weight => StageRulesSection.Weights,
            RuleEditKind.Label => StageRulesSection.Labels,
            _ => StageRulesSection.Coefficients,
        };

        int generation = contextGeneration;
        CancellationToken token = contextCts?.Token ?? ct;
        sectionLoads[(int)edited].Succeeded = false;
        await EnsureSectionAsync(edited, generation, force: true, token).ConfigureAwait(true);
        if (!IsCurrent(generation, schoolYear, cycleCode, token))
        {
            return;
        }

        // Missing rules and the change log depend on a saved rule or a published package.
        // Reload them only when this visit already opened them, so a later return shows
        // the write without reading them on the coefficient tab.
        await RefreshVisitedAsync(StageRulesSection.MissingRules, generation, token).ConfigureAwait(true);
        await RefreshVisitedAsync(StageRulesSection.ChangeLog, generation, token).ConfigureAwait(true);
    }

    private async Task RefreshVisitedAsync(StageRulesSection section, int generation, CancellationToken token)
    {
        SectionLoad state = sectionLoads[(int)section];
        if (!state.Visited && selectedSection != section)
        {
            state.Succeeded = false;
            return;
        }

        state.Succeeded = false;
        await EnsureSectionAsync(section, generation, force: true, token).ConfigureAwait(true);
    }

    private Task RetrySelectedSectionAsync(CancellationToken ct)
    {
        if (!IsInitialized || !sectionLoads[(int)StageRulesSection.Coefficients].Succeeded)
        {
            return LoadCoreAsync(ct);
        }

        return EnsureSectionAsync(selectedSection, contextGeneration, force: true, ct);
    }

    private Task EnsureSectionAsync(StageRulesSection section, int generation, bool force, CancellationToken ct)
    {
        SectionLoad state = sectionLoads[(int)section];
        if (!force && state.Succeeded)
        {
            return Task.CompletedTask;
        }

        if (!force && state.Inflight is { IsCompleted: false } inflight)
        {
            return inflight;
        }

        Retire(state.Cancel);
        CancellationTokenSource linked = contextCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken)
            : CancellationTokenSource.CreateLinkedTokenSource(contextCts.Token, ct);
        state.Cancel = linked;
        state.Visited = true;
        state.Error = null;
        if (section == selectedSection)
        {
            RaiseSectionChrome();
        }

        Task load = LoadSectionAsync(section, generation, schoolYear, cycleCode, linked);
        state.Inflight = load;
        if (section == selectedSection)
        {
            OnPropertyChanged(nameof(IsSectionLoading));
        }

        return load;
    }

    private async Task LoadSectionAsync(
        StageRulesSection section, int generation, string year, string cycle, CancellationTokenSource source)
    {
        CancellationToken token = source.Token;
        SectionLoad state = sectionLoads[(int)section];
        try
        {
            switch (section)
            {
                case StageRulesSection.Coefficients:
                    await LoadCoefficientsAsync(generation, year, cycle, token).ConfigureAwait(true);
                    break;
                case StageRulesSection.ExamCounts:
                    await LoadExamCountsAsync(generation, year, cycle, token).ConfigureAwait(true);
                    break;
                case StageRulesSection.Weights:
                    await LoadWeightsAsync(generation, year, cycle, token).ConfigureAwait(true);
                    break;
                case StageRulesSection.MissingRules:
                    await LoadMissingRulesAsync(generation, year, cycle, token).ConfigureAwait(true);
                    break;
                case StageRulesSection.Labels:
                    await LoadLabelsAsync(generation, year, cycle, token).ConfigureAwait(true);
                    break;
                case StageRulesSection.ChangeLog:
                    await LoadChangeLogAsync(generation, year, cycle, token).ConfigureAwait(true);
                    break;
                case StageRulesSection.AgePolicy:
                    await LoadAgePolicyAsync(generation, year, cycle, token).ConfigureAwait(true);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(section), section, "Unknown reference-data section.");
            }

            if (!IsCurrent(generation, year, cycle, token))
            {
                return;
            }

            state.Succeeded = true;
            state.Error = null;
            if (section == StageRulesSection.MissingRules)
            {
                await OnUiAsync(UpdateContextStatusIfStillCounting, token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            if (IsCurrent(generation, year, cycle, token))
            {
                RememberSectionFailure(section, ex);
            }
        }
        finally
        {
            if (ReferenceEquals(state.Cancel, source))
            {
                state.Inflight = null;
                if (section == selectedSection)
                {
                    await OnUiAsync(() => OnPropertyChanged(nameof(IsSectionLoading)), CancellationToken.None)
                        .ConfigureAwait(true);
                }
            }
        }
    }

    private async Task LoadCatalogsAsync(int generation, CancellationToken token)
    {
        string cycle = cycleCode;
        ReferenceDataCatalogs catalogs = await ReadOffUiAsync(
            ct => referenceReads.GetCatalogsAsync(cycle, ct), token).ConfigureAwait(true);
        if (!IsCurrent(generation, schoolYear, cycle, token))
        {
            return;
        }

        await OnUiAsync(() => ApplyCatalogs(catalogs), token).ConfigureAwait(true);
    }

    private async Task LoadCoefficientsAsync(int generation, string year, string cycle, CancellationToken token)
    {
        List<CoefficientRowViewModel> rows = await ReadOffUiAsync(async ct =>
        {
            IReadOnlyList<CoefficientRuleView> views = await referenceReads
                .GetCoefficientsAsync(year, cycle, levelCode: null, streamCode: null, ct: ct).ConfigureAwait(false);
            var projected = new List<CoefficientRowViewModel>(views.Count);
            foreach (CoefficientRuleView view in views)
            {
                if (!string.Equals(view.CycleCode, cycle, StringComparison.Ordinal)
                    || !ReferenceDataCycleLevels.BelongsToCycle(cycle, view.LevelCode, allowWildcard: true))
                {
                    continue;
                }

                projected.Add(new CoefficientRowViewModel(view));
            }

            return projected;
        }, token).ConfigureAwait(true);

        await OnUiAsync(() =>
        {
            if (!IsCurrent(generation, year, cycle, token))
            {
                return;
            }

            allCoefficients = rows;
            RebuildFilteredCoefficients();
        }, token).ConfigureAwait(true);
    }

    private async Task LoadExamCountsAsync(int generation, string year, string cycle, CancellationToken token)
    {
        Dictionary<string, string> levelLabels = BuildLevelLabelsMap();
        List<ExamCountRowViewModel> rows = await ReadOffUiAsync(async ct =>
        {
            IReadOnlyList<ExamCountRuleView> views = await referenceReads
                .GetExamCountsAsync(year, cycle, ct).ConfigureAwait(false);
            var projected = new List<ExamCountRowViewModel>(views.Count);
            foreach (ExamCountRuleView view in views)
            {
                if (!string.Equals(view.CycleCode, cycle, StringComparison.Ordinal)
                    || !ReferenceDataCycleLevels.BelongsToCycle(cycle, view.LevelCode, allowWildcard: true))
                {
                    continue;
                }

                levelLabels.TryGetValue(view.LevelCode, out string? label);
                projected.Add(new ExamCountRowViewModel(view, label));
            }

            return projected;
        }, token).ConfigureAwait(true);

        await OnUiAsync(() =>
        {
            if (!IsCurrent(generation, year, cycle, token))
            {
                return;
            }

            allExamCounts.Clear();
            allExamCounts.AddRange(rows);
            RebuildFilteredExamCounts();
        }, token).ConfigureAwait(true);
    }

    private async Task LoadWeightsAsync(int generation, string year, string cycle, CancellationToken token)
    {
        Dictionary<string, string> levelLabels = BuildLevelLabelsMap();
        List<WeightRowViewModel> rows = await ReadOffUiAsync(async ct =>
        {
            IReadOnlyList<SubjectWeightRuleView> views = await referenceReads
                .GetWeightsAsync(year, cycle, ct).ConfigureAwait(false);
            var projected = new List<WeightRowViewModel>(views.Count);
            foreach (SubjectWeightRuleView view in views)
            {
                if (!string.Equals(view.CycleCode, cycle, StringComparison.Ordinal)
                    || !ReferenceDataCycleLevels.BelongsToCycle(cycle, view.LevelCode, allowWildcard: true))
                {
                    continue;
                }

                levelLabels.TryGetValue(view.LevelCode, out string? label);
                projected.Add(new WeightRowViewModel(view, label));
            }

            return projected;
        }, token).ConfigureAwait(true);

        await OnUiAsync(() =>
        {
            if (!IsCurrent(generation, year, cycle, token))
            {
                return;
            }

            allWeights.Clear();
            allWeights.AddRange(rows);
            RebuildFilteredWeights();
        }, token).ConfigureAwait(true);
    }

    private async Task LoadMissingRulesAsync(int generation, string year, string cycle, CancellationToken token)
    {
        List<MissingRuleRowViewModel> rows = await ReadOffUiAsync(async ct =>
        {
            IReadOnlyList<MissingRuleView> views = await referenceReads
                .GetMissingRulesAsync(year, cycle, ct).ConfigureAwait(false);
            var projected = new List<MissingRuleRowViewModel>(views.Count);
            foreach (MissingRuleView view in views)
            {
                if (!string.Equals(view.CycleCode, cycle, StringComparison.Ordinal)
                    || !ReferenceDataCycleLevels.BelongsToCycle(cycle, view.LevelCode, allowWildcard: true))
                {
                    continue;
                }

                projected.Add(new MissingRuleRowViewModel(view));
            }

            return projected;
        }, token).ConfigureAwait(true);

        await OnUiAsync(() =>
        {
            if (!IsCurrent(generation, year, cycle, token))
            {
                return;
            }

            string? level = SelectedMissingRule?.LevelCode;
            string? stream = SelectedMissingRule?.StreamCode;
            string? kind = SelectedMissingRule?.Kind;
            ReplaceAll(MissingRules, rows);
            if (kind is not null)
            {
                SelectedMissingRule = MissingRules.FirstOrDefault(row =>
                    string.Equals(row.LevelCode, level, StringComparison.Ordinal)
                    && string.Equals(row.StreamCode, stream, StringComparison.Ordinal)
                    && string.Equals(row.Kind, kind, StringComparison.Ordinal));
            }
        }, token).ConfigureAwait(true);
    }

    private async Task LoadLabelsAsync(int generation, string year, string cycle, CancellationToken token)
    {
        List<LabelRowViewModel> rows = await ReadOffUiAsync(async ct =>
        {
            IReadOnlyList<LookupLabelView> views = await referenceReads
                .GetLabelsAsync(cycle, ct).ConfigureAwait(false);
            var projected = new List<LabelRowViewModel>(views.Count);
            foreach (LookupLabelView view in views)
            {
                if (MatchesCycleLabel(view, cycle))
                {
                    projected.Add(new LabelRowViewModel(view));
                }
            }

            return projected;
        }, token).ConfigureAwait(true);

        await OnUiAsync(() =>
        {
            if (!IsCurrent(generation, year, cycle, token))
            {
                return;
            }

            string? table = SelectedLabel?.TableName;
            string? code = SelectedLabel?.Code;
            ReplaceAll(Labels, rows);
            if (code is not null)
            {
                SelectedLabel = Labels.FirstOrDefault(row =>
                    string.Equals(row.TableName, table, StringComparison.Ordinal)
                    && string.Equals(row.Code, code, StringComparison.Ordinal));
            }
        }, token).ConfigureAwait(true);
    }

    private async Task LoadChangeLogAsync(int generation, string year, string cycle, CancellationToken token)
    {
        List<ChangeLogRowViewModel> rows = await ReadOffUiAsync(async ct =>
        {
            IReadOnlyList<RuleChangeLogView> views = await referenceReads
                .GetChangeLogAsync(HistoryLimit, ct).ConfigureAwait(false);
            return views
                .Where(row => MatchesCycleChangeLog(row.EntityKey, cycle))
                .OrderByDescending(row => row.ChangedAt)
                .ThenByDescending(row => row.Id)
                .Select(view => new ChangeLogRowViewModel(view))
                .ToList();
        }, token).ConfigureAwait(true);

        await OnUiAsync(() =>
        {
            if (!IsCurrent(generation, year, cycle, token))
            {
                return;
            }

            ReplaceAll(ChangeLog, rows);
        }, token).ConfigureAwait(true);
    }

    private async Task LoadAgePolicyAsync(int generation, string year, string cycle, CancellationToken token)
    {
        if (AgePolicy is null)
        {
            return;
        }

        await OnUiAsync(async () =>
        {
            if (!IsCurrent(generation, year, cycle, token))
            {
                return;
            }

            await AgePolicy.LoadAsync(cycle,
                (requestedCycle, ct) => ReadOffUiAsync(
                    readToken => AgePolicy.ReadPolicyAsync(requestedCycle, readToken), ct), token)
                .ConfigureAwait(true);
        }, token).ConfigureAwait(true);
    }

    private async Task<T> ReadOffUiAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct)
    {
        if (databaseLifecycle is not null)
        {
            return await databaseLifecycle.RunSharedAsync(
                token => RunOffUiAsync(read, token), ct).ConfigureAwait(false);
        }

        return await RunOffUiAsync(read, ct).ConfigureAwait(false);
    }

    private static async Task<T> RunOffUiAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct)
    {
        Task<T> pending;
        using (ExecutionContext.SuppressFlow())
        {
            pending = Task.Run(() => read(ct), ct);
        }

        return await pending.ConfigureAwait(false);
    }

    private static Task OnUiAsync(Action publish, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.CheckAccess())
        {
            publish();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(publish, DispatcherPriority.DataBind, ct).Task;
    }

    private static async Task OnUiAsync(Func<Task> publish, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.CheckAccess())
        {
            await publish().ConfigureAwait(false);
            return;
        }

        await dispatcher.InvokeAsync(publish, DispatcherPriority.DataBind, ct).Task.Unwrap().ConfigureAwait(false);
    }

    private void PublishContextStatus()
    {
        string text = $"السنة الدراسية {schoolYear} — {CycleLabel} — {Coefficients.Count} معاملًا";
        if (sectionLoads[(int)StageRulesSection.MissingRules].Succeeded)
        {
            text += $"، {MissingRules.Count} قاعدة ناقصة";
        }

        StatusMessage = text + ".";
    }

    private void UpdateContextStatusIfStillCounting()
    {
        if (StatusMessage is not null
            && StatusMessage.StartsWith("السنة الدراسية ", StringComparison.Ordinal)
            && StatusMessage.Contains("معاملًا", StringComparison.Ordinal))
        {
            PublishContextStatus();
        }
    }

    private void RememberSectionFailure(StageRulesSection section, Exception exception)
    {
        UserError error = DescribeError(exception);
        if (error.Kind == ErrorKind.Cancelled)
        {
            return;
        }

        sectionLoads[(int)section].Succeeded = false;
        sectionLoads[(int)section].Error = error.Message;
        StatusMessage = error.Message;
        if (section == selectedSection)
        {
            RaiseSectionChrome();
        }
    }

    private void RaiseSectionChrome()
    {
        OnPropertyChanged(nameof(SectionError));
        OnPropertyChanged(nameof(HasSectionError));
        OnPropertyChanged(nameof(IsSectionLoading));
    }

    private void InvalidateSections()
    {
        foreach (SectionLoad state in sectionLoads)
        {
            state.Succeeded = false;
            state.Visited = false;
            state.Error = null;
            state.Inflight = null;
        }

        RaiseSectionChrome();
    }

    private CancellationToken ReplaceContextToken(CancellationToken ct)
    {
        Retire(contextCts);
        contextCts = null;
        foreach (SectionLoad state in sectionLoads)
        {
            Retire(state.Cancel);
            state.Cancel = null;
            state.Inflight = null;
        }

        contextCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        return contextCts.Token;
    }

    private void CancelContextLoads()
    {
        Retire(contextCts);
        contextCts = null;
        foreach (SectionLoad state in sectionLoads)
        {
            Retire(state.Cancel);
            state.Cancel = null;
        }

        foreach (CancellationTokenSource retired in retiredLoads)
        {
            retired.Dispose();
        }

        retiredLoads.Clear();
    }

    private void Retire(CancellationTokenSource? source)
    {
        if (source is null)
        {
            return;
        }

        source.Cancel();
        retiredLoads.Add(source);
    }

    private bool IsCurrent(int generation, string year, string cycle, CancellationToken ct) =>
        generation == contextGeneration
        && string.Equals(year, schoolYear, StringComparison.Ordinal)
        && string.Equals(cycle, cycleCode, StringComparison.Ordinal)
        && !ct.IsCancellationRequested;

    private static void ReplaceAll<T>(ObservableCollection<T> target, IReadOnlyList<T> items)
    {
        if (target is BatchObservableCollection<T> batch)
        {
            batch.ReplaceAll(items);
            return;
        }

        target.Clear();
        foreach (T item in items)
        {
            target.Add(item);
        }
    }

    private sealed class SectionLoad
    {
        public bool Succeeded { get; set; }

        public bool Visited { get; set; }

        public string? Error { get; set; }

        public CancellationTokenSource? Cancel { get; set; }

        public Task? Inflight { get; set; }
    }
}
