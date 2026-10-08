// M1 Students — shared viewmodel infrastructure + students-list viewmodel.
// Electron sources: students-list page + FilterManager + message-system contracts.
// NOTE (shell-foundation seam): F5/F6 will provide the app-wide ViewModelBase,
// dialog/message/shortcut services and IDirtyAware navigation guard. The minimal
// versions below keep this slice self-contained; the shell package should adapt
// or supersede them (see needs). No business logic lives in these viewmodels —
// role/cycle checks stay in Application services.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

/// <summary>Minimal host prompts (Confirm/Toast/Loading). Shell F6 adapts this.</summary>
public interface IUserPrompts
{
    Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default);
    void Toast(string message, bool isError = false);
}

/// <summary>Session-resolved actor for the current view. Shell implements this.</summary>
public interface IActorProvider
{
    ActorContext Current { get; }
}

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        protected set => SetProperty(ref _isBusy, value);
    }

    private bool _isDirty;
    public bool IsDirty
    {
        get => _isDirty;
        protected set => SetProperty(ref _isDirty, value);
    }

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void MarkDirty() => IsDirty = true;
    protected void MarkClean() => IsDirty = false;
}

public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<CancellationToken, Task> _execute;
    private readonly Func<bool>? _canExecute;
    private bool _running;

    public AsyncRelayCommand(Func<CancellationToken, Task> execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_running && (_canExecute?.Invoke() != false);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        _running = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await _execute(CancellationToken.None); }
        finally { _running = false; CanExecuteChanged?.Invoke(this, EventArgs.Empty); }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// students-list page: server-paged grid (20/page), search (name/class/code),
/// section filter, delete with confirm. Ordered by section, full_name (server).
/// </summary>
public sealed class StudentsListViewModel : ViewModelBase
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;

    public StudentsListViewModel(
        StudentQueryService queries, StudentCommandService commands,
        IActorProvider actor, IUserPrompts prompts)
    {
        _queries = queries;
        _commands = commands;
        _actor = actor;
        _prompts = prompts;
        LoadCommand = new AsyncRelayCommand(_ => LoadAsync(_));
        SearchCommand = new AsyncRelayCommand(_ => SearchAsync(_));
        NextPageCommand = new AsyncRelayCommand(_ => ChangePageAsync(1, _), () => Page < TotalPages);
        PrevPageCommand = new AsyncRelayCommand(_ => ChangePageAsync(-1, _), () => Page > 1);
        DeleteCommand = new AsyncRelayCommand(_ => DeleteSelectedAsync(_), () => Selected is not null);
    }

    public ICommand LoadCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand NextPageCommand { get; }
    public ICommand PrevPageCommand { get; }
    public ICommand DeleteCommand { get; }

    private string _schoolYear = string.Empty;
    public string SchoolYear { get => _schoolYear; set => SetProperty(ref _schoolYear, value); }

    private string _searchName = string.Empty;
    public string SearchName { get => _searchName; set => SetProperty(ref _searchName, value); }

    private string _searchClass = string.Empty;
    public string SearchClass { get => _searchClass; set => SetProperty(ref _searchClass, value); }

    private string _searchCode = string.Empty;
    public string SearchCode { get => _searchCode; set => SetProperty(ref _searchCode, value); }

    private IReadOnlyList<StudentDto> _rows = Array.Empty<StudentDto>();
    public IReadOnlyList<StudentDto> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    private int _total;
    public int Total { get => _total; private set => SetProperty(ref _total, value); }

    private int _page = 1;
    public int Page { get => _page; private set => SetProperty(ref _page, value); }

    private int _totalPages = 1;
    public int TotalPages { get => _totalPages; private set => SetProperty(ref _totalPages, value); }

    public int PageSize { get; set; } = StudentValidation.DefaultPageSize;

    private StudentDto? _selected;
    public StudentDto? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                ((AsyncRelayCommand)DeleteCommand).RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasActiveSearch =>
        SearchName.Trim().Length > 0 || SearchClass.Trim().Length > 0 || SearchCode.Trim().Length > 0;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            var result = await _queries.ListPagedAsync(SchoolYear, Page, PageSize, _actor.Current, ct);
            Rows = result.Rows;
            Total = result.Total;
            Page = result.Page;
            TotalPages = result.TotalPages;
            ((AsyncRelayCommand)NextPageCommand).RaiseCanExecuteChanged();
            ((AsyncRelayCommand)PrevPageCommand).RaiseCanExecuteChanged();
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task SearchAsync(CancellationToken ct = default)
    {
        if (!HasActiveSearch) { await LoadAsync(ct); return; }
        IsBusy = true;
        try
        {
            Rows = await _queries.SearchAsync(SearchName, SearchClass, SearchCode, SchoolYear, _actor.Current, ct);
            Total = Rows.Count;
            Page = 1;
            TotalPages = 1;
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    private async Task ChangePageAsync(int delta, CancellationToken ct = default)
    {
        Page = Math.Max(1, Page + delta);
        await LoadAsync(ct);
    }

    public async Task DeleteSelectedAsync(CancellationToken ct = default)
    {
        if (Selected is null)
        {
            return;
        }

        bool ok = await _prompts.ConfirmAsync("تأكيد الحذف",
            $"سيتم حذف التلميذ {Selected.FullName} ({Selected.Code}). يمكن استرجاعه لاحقاً.", ct);
        if (!ok)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var (success, error, deleted) = await _commands.DeleteAsync(Selected.Id, _actor.Current, ct);
            if (!success || deleted == 0)
            {
                _prompts.Toast(error ?? "لم يتم الحذف", isError: true);
            }
            else { _prompts.Toast("تم حذف التلميذ"); await LoadAsync(ct); }
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }
}
