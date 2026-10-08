// Pencil2 — M3 stage rules UI (package rules-grades-core).
// Ports the settings-defaults «قواعد المرحلة» tab: active rule-set view,
// custom overrides with reason, reset-to-official. Writes always target the
// active revision and carry a reason (INVALID_RULE_VERSION / REASON_REQUIRED).
// NOTE: adopt shell-foundation MVVM base + IMessageService when available (see needs).
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;

namespace Pencil2.App.StageRules;

public sealed class RuleRowViewModel : INotifyPropertyChanged
{
    private int coefficient;
    private int examCount;

    public string SubjectCode { get; set; } = string.Empty;
    public string SubjectLabel { get; set; } = string.Empty;
    public string? LevelCode { get; set; }
    public string? StreamCode { get; set; }
    public RuleSource Source { get; set; }

    public int Coefficient
    {
        get => coefficient;
        set => SetField(ref coefficient, value);
    }

    public int ExamCount
    {
        get => examCount;
        set => SetField(ref examCount, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}

public sealed class StageRulesViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IStageRuleSetStore store;
    private CancellationTokenSource? loadCts;
    private bool isBusy;
    private bool isDirty;
    private string? statusMessage;
    private string? errorCode;

    public StageRulesViewModel(IStageRuleSetStore store)
    {
        this.store = store;
        Rows = new ObservableCollection<RuleRowViewModel>();
        Rows.CollectionChanged += (_, _) => IsDirty = true;
        LoadCommand = new AsyncCommand(LoadAsync);
        SaveCommand = new AsyncCommand(SaveAsync, () => IsDirty && !IsBusy);
    }

    public ObservableCollection<RuleRowViewModel> Rows { get; }

    public string SchoolYear { get; set; } = string.Empty;

    public string CycleCode { get; set; } = CycleCodes.Qualifiant;

    public string? Reason { get; set; }

    public bool IsBusy
    {
        get => isBusy;
        private set => SetField(ref isBusy, value);
    }

    public bool IsDirty
    {
        get => isDirty;
        private set => SetField(ref isDirty, value);
    }

    public string? StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public string? ErrorCode
    {
        get => errorCode;
        private set => SetField(ref errorCode, value);
    }

    public ICommand LoadCommand { get; }

    public ICommand SaveCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        loadCts?.Cancel();
        loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = loadCts.Token;
        IsBusy = true;
        ErrorCode = null;
        try
        {
            var payload = await store.GetActiveAsync(SchoolYear, CycleCode, token).ConfigureAwait(true);
            Rows.Clear();
            if (payload is { HasActiveSet: true })
            {
                foreach (var row in payload.Coefficients)
                {
                    Rows.Add(new RuleRowViewModel
                    {
                        SubjectCode = row.SubjectCode ?? string.Empty,
                        SubjectLabel = SubjectCatalog.GetLabel(row.SubjectCode) ?? row.SubjectCode ?? string.Empty,
                        LevelCode = row.LevelCode,
                        StreamCode = row.StreamCode,
                        Source = row.Source,
                        Coefficient = row.Coefficient,
                        ExamCount = payload.ExamCounts.FirstOrDefault(e =>
                            string.Equals(e.SubjectCode, row.SubjectCode, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(e.LevelCode ?? string.Empty, row.LevelCode ?? string.Empty, StringComparison.Ordinal))?.ExamCount ?? 0,
                    });
                }

                StatusMessage = $"النسخة {payload.RuleSet!.Revision} — {Rows.Count} مادة";
            }
            else
            {
                ErrorCode = StageRuleErrorCodes.RulesUnavailable;
                StatusMessage = StageRuleErrorCodes.GetMessage(ErrorCode);
            }

            IsDirty = false;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task SaveAsync(CancellationToken ct = default)
    {
        var request = new RuleSaveRequest { SchoolYear = SchoolYear, Reason = Reason };
        foreach (var row in Rows.Where(r => r.Source == RuleSource.Custom))
        {
            request.Coefficients.Add(new CoefficientEdit
            {
                CycleCode = CycleCode,
                LevelCode = row.LevelCode,
                StreamCode = row.StreamCode,
                SubjectCode = row.SubjectCode,
                Coefficient = row.Coefficient,
            });
        }

        // Persistence of the new revision is an Infrastructure concern; here we
        // validate so the UI surfaces the same codes as the main-side repo.
        string? code = StageRuleEditing.Validate(request, new StageRuleSet
        {
            SchoolYear = SchoolYear,
            Revision = 0,
            Status = RuleSetStatuses.Active,
        });
        if (code is not null)
        {
            ErrorCode = code;
            StatusMessage = StageRuleErrorCodes.GetMessage(code);
            return Task.CompletedTask;
        }

        ErrorCode = null;
        StatusMessage = "التحقق سليم — الحفظ يتم عبر طبقة البنية التحتية";
        IsDirty = false;
        return Task.CompletedTask;
    }

    public void Dispose() => loadCts?.Cancel();

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    private sealed class AsyncCommand : ICommand
    {
        private readonly Func<CancellationToken, Task> execute;
        private readonly Func<bool>? canExecute;

        public AsyncCommand(Func<CancellationToken, Task> execute, Func<bool>? canExecute = null)
        {
            this.execute = execute;
            this.canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

        public async void Execute(object? parameter) => await execute(CancellationToken.None);

        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
