// Pencil2 — M4 grades UI (package rules-grades-core).
// GradesSheetsViewModel: grade entry grid (server paging 20, filters).
// GradesResultsViewModel: weighted results + mentions + export gate.
// NOTE: adopt shell-foundation MVVM base + services when available (see needs).
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Grades;

public sealed class GradeRowViewModel : INotifyPropertyChanged
{
    private double? grade;

    public int Id { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string? Semester { get; set; }

    public double? Grade
    {
        get => grade;
        set => SetField(ref grade, value);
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

public sealed class GradesSheetsViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IGradeStore store;
    private readonly ICurrentUser? currentUser;
    private CancellationTokenSource? loadCts;
    private bool isBusy;
    private int total;
    private int page = 1;
    private string? statusMessage;

    public GradesSheetsViewModel(IGradeStore store, ICurrentUser? currentUser = null)
    {
        this.store = store;
        this.currentUser = currentUser;
        Rows = new ObservableCollection<GradeRowViewModel>();
        LoadCommand = new RelayCommand(async () => await LoadAsync());
        SaveCommand = new RelayCommand(async () => await SaveAsync());
    }

    public ObservableCollection<GradeRowViewModel> Rows { get; }

    public GradeFilter Filter { get; } = new() { PageSize = 20 };

    public int Page
    {
        get => page;
        set => SetField(ref page, value);
    }

    public int Total
    {
        get => total;
        private set => SetField(ref total, value);
    }

    public bool IsBusy
    {
        get => isBusy;
        private set => SetField(ref isBusy, value);
    }

    public string? StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public ICommand LoadCommand { get; }

    public ICommand SaveCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        loadCts?.Cancel();
        loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        IsBusy = true;
        try
        {
            Filter.Page = Page;
            var result = await store.ListAsync(Filter, loadCts.Token).ConfigureAwait(true);
            Rows.Clear();
            foreach (var row in result.Rows)
            {
                Rows.Add(new GradeRowViewModel
                {
                    Id = row.Id,
                    StudentCode = row.StudentCode,
                    Subject = row.Subject,
                    Semester = row.Semester,
                    Grade = row.Grade,
                });
            }

            Total = result.Total;
            StatusMessage = Total == 0 ? "لا توجد نتائج" : $"{Total} نتيجة";
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        // M14: validate the whole sheet before writing. One invalid row must not
        // leave the rows before it persisted.
        var records = new List<GradeRecord>(Rows.Count);
        foreach (var row in Rows)
        {
            var record = new GradeRecord
            {
                Id = row.Id,
                SchoolYear = Filter.SchoolYear,
                CycleCode = Filter.CycleCode,
                StudentCode = row.StudentCode,
                Subject = row.Subject,
                Semester = row.Semester,
                Grade = row.Grade,
            };
            string? code = GradeEntryValidation.Validate(record);
            if (code is not null)
            {
                StatusMessage = StageRuleErrorCodes.GetMessage(code);
                return;
            }

            records.Add(record);
        }

        if (records.Count == 0)
        {
            StatusMessage = "لا توجد درجات للحفظ";
            return;
        }

        IsBusy = true;
        try
        {
            // One atomic batch, attributed to the signed-in user.
            await store.SaveManyAsync(records, currentUser?.UserName, ct).ConfigureAwait(true);
            StatusMessage = $"{records.Count} نتيجة محفوظة";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            StatusMessage = "تعذر حفظ النتائج؛ لم يتم حفظ أي تغيير";
        }
        finally
        {
            IsBusy = false;
        }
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

    private sealed class RelayCommand : ICommand
    {
        private readonly Func<Task> execute;

        public RelayCommand(Func<Task> execute) => this.execute = execute;

        public event EventHandler? CanExecuteChanged
        {
            add => System.Windows.Input.CommandManager.RequerySuggested += value;
            remove => System.Windows.Input.CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object? parameter) => true;

        public async void Execute(object? parameter) => await execute();
    }
}

public sealed class StudentResultRow
{
    public string StudentCode { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string Term1Text { get; set; } = GradeValues.AveragePlaceholder;
    public string Term2Text { get; set; } = GradeValues.AveragePlaceholder;
    public string GeneralText { get; set; } = GradeValues.AveragePlaceholder;
    public string? Mention { get; set; }
    public string? Comment { get; set; }
    public bool IsIncomplete { get; set; }
}

public sealed class GradesResultsViewModel : INotifyPropertyChanged
{
    private readonly IGradeStore gradeStore;
    private readonly IStageRuleSetStore ruleStore;
    private bool isBusy;
    private string? statusMessage;
    private bool officialExportBlocked = true;

    public GradesResultsViewModel(IGradeStore gradeStore, IStageRuleSetStore ruleStore)
    {
        this.gradeStore = gradeStore;
        this.ruleStore = ruleStore;
        Results = new ObservableCollection<StudentResultRow>();
        ComputeCommand = new RelayCommand(async () => await ComputeAsync());
    }

    public ObservableCollection<StudentResultRow> Results { get; }

    public string SchoolYear { get; set; } = string.Empty;

    public string CycleCode { get; set; } = CycleCodes.Qualifiant;

    public string? ClassName { get; set; }

    public bool IsBusy
    {
        get => isBusy;
        private set => SetField(ref isBusy, value);
    }

    /// <summary>True when ANY row is incomplete or mentions are unavailable: blocks official export.</summary>
    public bool OfficialExportBlocked
    {
        get => officialExportBlocked;
        private set => SetField(ref officialExportBlocked, value);
    }

    public string? StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public ICommand ComputeCommand { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task ComputeAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            var rules = await ruleStore.GetActiveAsync(SchoolYear, CycleCode, ct).ConfigureAwait(true);
            var context = new GradingContextInput
            {
                SchoolYear = SchoolYear,
                CycleCode = CycleCode,
                Section = ClassName,
                RuleSet = rules,
            };
            string? branch = BranchDetection.DetectBranch(ClassName);
            var page = await gradeStore.ListAsync(new GradeFilter
            {
                SchoolYear = SchoolYear,
                CycleCode = CycleCode,
                ClassName = ClassName,
                Page = 1,
                PageSize = int.MaxValue,
            }, ct).ConfigureAwait(true);

            Results.Clear();
            bool blocked = rules is not { HasActiveSet: true };
            foreach (var group in page.Rows.GroupBy(r => r.StudentCode))
            {
                var averages = StudentAverages.ComputeStudentAverages(group, branch, context);
                var mention = averages.General is { } g
                    ? StageThresholds.ResolveMentionBand(g, CycleCode)
                    : null;
                var comment = averages.General is { } g2
                    ? StageThresholds.ResolveGradeComment(g2, CycleCode)
                    : null;
                blocked |= averages.Incomplete || (averages.General is not null && mention?.Ok == false);

                Results.Add(new StudentResultRow
                {
                    StudentCode = group.Key,
                    Term1Text = GradeValues.FormatAverage(averages.Term1).Text,
                    Term2Text = GradeValues.FormatAverage(averages.Term2).Text,
                    GeneralText = GradeValues.FormatAverage(averages.General).Text,
                    Mention = mention?.Ok == true ? mention.Label : null,
                    Comment = comment?.Ok == true ? comment.Label : null,
                    IsIncomplete = averages.Incomplete,
                });
            }

            OfficialExportBlocked = blocked || !ExportGates.IsOfficialExportAllowed(false, blocked);
            StatusMessage = OfficialExportBlocked
                ? "التصدير الرسمي محظور: نتائج ناقصة أو قواعد غير متوفرة"
                : $"{Results.Count} نتيجة جاهزة";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    private sealed class RelayCommand : ICommand
    {
        private readonly Func<Task> execute;

        public RelayCommand(Func<Task> execute) => this.execute = execute;

        public event EventHandler? CanExecuteChanged
        {
            add => System.Windows.Input.CommandManager.RequerySuggested += value;
            remove => System.Windows.Input.CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object? parameter) => true;

        public async void Execute(object? parameter) => await execute();
    }
}
