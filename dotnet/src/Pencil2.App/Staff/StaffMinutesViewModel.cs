using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Teachers;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Staff;

public sealed partial class StaffMinutesViewModel : PageViewModel, IPageActivation
{
    private static readonly StaffMinutesType[] Types =
    [
        new(StaffMinutesKind.TeachingEntry, "محضر دخول هيئة التدريس"),
        new(StaffMinutesKind.AdministrationEntry, "محضر دخول هيئة الإدارة والخدمات"),
        new(StaffMinutesKind.TeachingExit, "محضر خروج هيئة التدريس"),
        new(StaffMinutesKind.AdministrationExit, "محضر خروج هيئة الإدارة والخدمات"),
        new(StaffMinutesKind.Joining, "محضر الالتحاق"),
    ];

    private readonly StaffMinutesService _staff;
    private readonly ISchoolYearProvider _years;
    private readonly StaffDocumentOutput _output;
    private readonly IAcademicWriteGuard _guard;
    private readonly IMessageService _messages;
    private readonly IPilotStaffMinutesGateway? _pilotGateway;
    private readonly PilotSessionState? _pilotSession;
    private IReadOnlyList<StaffEmployeeOption> _allEmployees = [];
    private IReadOnlyList<Teacher> _teachingEmployees = [];
    private IReadOnlyList<Teacher> _administrativeEmployees = [];
    private readonly Dictionary<StaffMinutesKind, StaffMinutesLayout?> _layouts = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SchoolYearBadge))]
    private string _schoolYear = string.Empty;
    [ObservableProperty] private string? _writeReason;
    [ObservableProperty] private string? _loadError;
    [ObservableProperty] private DateTime? _reportDate;
    [ObservableProperty] private StaffMinutesType? _selectedType = Types[0];
    [ObservableProperty] private IReadOnlyList<StaffEmployeeOption> _employees = [];
    [ObservableProperty] private IReadOnlyList<StaffEmployeeGroup> _groups = [];
    [ObservableProperty] private StaffEmployeeGroup? _selectedGroup;
    [ObservableProperty] private StaffEmployeeOption? _selectedEmployee;
    [ObservableProperty] private IReadOnlyList<StaffEmployeeGroup> _subjects = [];
    [ObservableProperty] private StaffEmployeeGroup? _selectedSubject;
    [ObservableProperty] private IReadOnlyList<StaffMinutesRosterRow> _rosterRows = [];
    [ObservableProperty] private bool _isEditorOpen;

    public StaffMinutesViewModel(
        StaffMinutesService staff, ISchoolYearProvider years, StaffDocumentOutput output,
        IAcademicWriteGuard guard, TeacherEditorViewModel editor, IMessageService messages,
        ICommandErrorSink errors, TimeProvider clock,
        IPilotStaffMinutesGateway? pilotGateway = null,
        PilotSessionState? pilotSession = null)
        : base(errors)
    {
        _staff = staff;
        _years = years;
        _output = output;
        _guard = guard;
        _messages = messages;
        _pilotGateway = pilotGateway;
        _pilotSession = pilotSession;
        _reportDate = clock.GetLocalNow().Date;
        LayoutEditor = new StaffMinutesLayoutEditorViewModel();
        LayoutEditor.PropertyChanged += LayoutEditorPropertyChanged;
        LayoutEditor.Modified += LayoutEditorModified;
        Editor = editor;
        Editor.Saved += EmployeeSaved;
        Editor.CloseRequested += EditorCloseRequested;
        Editor.PropertyChanged += EditorChanged;

        RefreshCommand = GuardedCommand(LoadAsync, () => !IsBusy && !IsLayoutOpen && !IsEditorOpen);
        OutputCommand = GuardedCommand<StaffOutputFormat>(ShowAsync, _ => Ready && ReportDate is not null
            && (IsJoining ? SelectedEmployee is not null : RosterRows.Count > 0));
        AddEmployeeCommand = GuardedCommand(ct => OpenEmployeeEditorAsync(null, ct), () => CanEditEmployees);
        EditEmployeeCommand = GuardedCommand(ct => OpenEmployeeEditorAsync(SelectedEmployee?.Teacher.Id, ct),
            () => CanEditEmployees && SelectedEmployee is not null);
        ConfigureLayoutCommand = GuardedSyncCommand(OpenLayout, () => Ready && IsRoster && WriteReason is null);
        SaveLayoutCommand = GuardedCommand(SaveLayoutAsync, () => !IsBusy && IsLayoutOpen && IsRoster);
        CancelLayoutCommand = GuardedSyncCommand(CloseLayout, () => !IsBusy && IsLayoutOpen);
        RestoreLayoutCommand = GuardedSyncCommand(() => LayoutEditor.Restore(DefaultLayout),
            () => !IsBusy && IsLayoutOpen);
        MoveColumnUpCommand = GuardedSyncCommand(() => LayoutEditor.Move(-1), () => LayoutEditor.CanMove(-1, IsBusy));
        MoveColumnDownCommand = GuardedSyncCommand(() => LayoutEditor.Move(1), () => LayoutEditor.CanMove(1, IsBusy));
    }

    public IReadOnlyList<StaffMinutesType> MinutesTypes { get; } = Types;
    public TeacherEditorViewModel Editor { get; }
    public StaffMinutesLayoutEditorViewModel LayoutEditor { get; }
    public ObservableCollection<StaffMinutesColumnOption> Columns => LayoutEditor.Columns;
    public bool IsLayoutOpen => LayoutEditor.IsOpen;
    public bool BlankAddresses
    {
        get => LayoutEditor.BlankAddresses;
        set => LayoutEditor.BlankAddresses = value;
    }
    public StaffMinutesColumnOption? SelectedColumn
    {
        get => LayoutEditor.SelectedColumn;
        set => LayoutEditor.SelectedColumn = value;
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand<StaffOutputFormat> OutputCommand { get; }
    public IAsyncRelayCommand AddEmployeeCommand { get; }
    public IAsyncRelayCommand EditEmployeeCommand { get; }
    public IRelayCommand ConfigureLayoutCommand { get; }
    public IAsyncRelayCommand SaveLayoutCommand { get; }
    public IRelayCommand CancelLayoutCommand { get; }
    public IRelayCommand RestoreLayoutCommand { get; }
    public IRelayCommand MoveColumnUpCommand { get; }
    public IRelayCommand MoveColumnDownCommand { get; }

    public bool IsJoining => SelectedType?.Kind == StaffMinutesKind.Joining;
    public bool IsRoster => SelectedType is not null && !IsJoining;
    public bool IsTeachingRoster => SelectedType?.IsTeaching == true;
    public string RosterTitle => SelectedType?.RosterTitle(SelectedSubject?.Name) ?? string.Empty;
    public bool IsRosterEmpty => RosterRows.Count == 0;
    public bool ShowRosterEmpty => Ready && IsRoster && IsRosterEmpty;
    public string SchoolYearBadge => SchoolYear.Length == 0 ? string.Empty : $"سنة البيانات: {SchoolYear}";
    public bool HasJoiningEmployee => IsJoining && SelectedEmployee is not null;
    public bool IsPageInteractive => !IsBusy && !IsEditorOpen;
    public bool IsFormInteractive => IsPageInteractive && !IsLayoutOpen;
    private bool IsPilotMode => _pilotGateway is not null || _pilotSession is { IsPilotMode: true };
    private bool Ready => IsFormInteractive && SchoolYear.Length > 0 && LoadError is null && SelectedType is not null;
    private bool CanEditEmployees => (!IsPilotMode || Editor.IsRemote) && Ready && IsJoining
        && _guard.Evaluate(AcademicWriteIntent.ForYear(Capability.TeachersWrite, SchoolYear)).IsAllowed;
    private StaffMinutesLayout DefaultLayout => StaffMinutesLayout.DefaultFor(SelectedType?.Kind);
    private StaffMinutesLayout CurrentLayout =>
        (SelectedType is { } type ? _layouts.GetValueOrDefault(type.Kind) : null) ?? DefaultLayout;

    public override string DirtyMessageKey => IsEditorOpen && Editor.IsDirty ? Editor.DirtyMessageKey : base.DirtyMessageKey;

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        using IDisposable _ = BeginBusy();
        try
        {
            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Activation cancellation is expected during rapid navigation.
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        try
        {
            string year = await _years.GetActiveAsync(lifetime.Token).ConfigureAwait(true) ?? string.Empty;
            lifetime.Token.ThrowIfCancellationRequested();
            if (year != SchoolYear)
            {
                SchoolYear = year;
                SetEmployees([]);
                CloseLayout();
                WriteReason = null;
            }
            if (SchoolYear.Length == 0)
            {
                LoadError = "اختر السنة الدراسية لعرض الموظفين.";
                return;
            }

            if (IsPilotMode)
            {
                StaffMinutesScreenData data = await RequirePilotGateway()
                    .LoadAsync(SchoolYear, lifetime.Token).ConfigureAwait(true);
                lifetime.Token.ThrowIfCancellationRequested();
                foreach (StaffMinutesKind kind in (StaffMinutesKind[])[
                    StaffMinutesKind.TeachingEntry,
                    StaffMinutesKind.AdministrationEntry,
                    StaffMinutesKind.TeachingExit,
                    StaffMinutesKind.AdministrationExit])
                {
                    _layouts[kind] = data.Layouts.TryGetValue(kind, out StaffMinutesLayout? layout) ? layout : null;
                }

                SetEmployees(data.Employees);
                WriteReason = data.WriteDecision.Reason;
                LoadError = null;
                return;
            }

            foreach (StaffMinutesKind kind in (StaffMinutesKind[])[
                StaffMinutesKind.TeachingEntry,
                StaffMinutesKind.AdministrationEntry,
                StaffMinutesKind.TeachingExit,
                StaffMinutesKind.AdministrationExit])
            {
                _layouts[kind] = await _staff.LoadLayoutAsync(kind, lifetime.Token).ConfigureAwait(true);
            }
            await LoadEmployeesAsync(lifetime.Token).ConfigureAwait(true);
            WriteReason = _staff.GetWriteDecision(SchoolYear).Reason;
            LoadError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LoadError = "تعذر تحميل بيانات المحاضر. أعد المحاولة.";
            ReportError(ex);
        }
    }

    private async Task LoadEmployeesAsync(CancellationToken ct)
    {
        IReadOnlyList<Teacher> roster = await _staff.ListEmployeesAsync(SchoolYear, ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        SetEmployees(roster);
    }

    private void SetEmployees(IReadOnlyList<Teacher> roster)
    {
        _allEmployees = roster.Select(teacher => new StaffEmployeeOption(teacher)).ToArray();
        var employeesByRole = roster.ToLookup(StaffClassification.IsTeachingStaff);
        _teachingEmployees = employeesByRole[true].ToArray();
        _administrativeEmployees = employeesByRole[false].ToArray();
        string? subject = SelectedSubject?.Name;
        Subjects = StaffMinutesRoster.SubjectOptions(_teachingEmployees);
        SelectedSubject = Subjects.FirstOrDefault(option => option.Name == subject)
            ?? (Subjects.Count == 0 ? null : Subjects[0]);
        string? group = SelectedGroup?.Name;
        Groups = StaffEmployeeGroup.From(_allEmployees);
        SelectedGroup = Groups.FirstOrDefault(option => option.Name == group) ?? Groups[0];
        FilterJoiningEmployees();
        UpdateRoster();
    }

    private void FilterJoiningEmployees()
    {
        int? selectedId = SelectedEmployee?.Teacher.Id;
        Employees = StaffEmployeeGroup.Filter(_allEmployees, SelectedGroup);
        SelectedEmployee = Employees.FirstOrDefault(option => option.Teacher.Id == selectedId);
    }

    private void UpdateRoster()
    {
        if (!IsRoster)
        {
            RosterRows = [];
            return;
        }

        RosterRows = IsTeachingRoster
            ? StaffMinutesRoster.BuildTeaching(_teachingEmployees, SelectedSubject?.Name)
            : StaffMinutesRoster.BuildAdministration(_administrativeEmployees);
    }

    private async Task ShowAsync(StaffOutputFormat format, CancellationToken ct)
    {
        if (SelectedType is not { } type || ReportDate is not { } date)
        {
            return;
        }

        DateOnly reportDate = DateOnly.FromDateTime(date);
        IStaffDocument? document = type.Kind == StaffMinutesKind.Joining
            ? SelectedEmployee is { } employee
                ? StaffDocumentContent.Joining(SchoolYear, reportDate, employee.Teacher)
                : null
            : StaffDocumentContent.Minutes(type, SchoolYear, reportDate, CurrentLayout, RosterRows, SelectedSubject?.Name);
        if (document is null)
        {
            return;
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        await _output.ShowAsync(document, format, lifetime.Token).ConfigureAwait(true);
    }

    private void OpenLayout() => LayoutEditor.Open(CurrentLayout);

    private async Task SaveLayoutAsync(CancellationToken ct)
    {
        if (SelectedType is not { } type)
        {
            return;
        }

        StaffMinutesLayout layout = LayoutEditor.BuildLayout();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        if (IsPilotMode)
        {
            await RequirePilotGateway().SaveLayoutAsync(SchoolYear, type.Kind, layout, lifetime.Token)
                .ConfigureAwait(true);
        }
        else
        {
            await _staff.SaveLayoutAsync(SchoolYear, type.Kind, layout, lifetime.Token).ConfigureAwait(true);
        }

        _layouts[type.Kind] = layout;
        CloseLayout();
        _messages.Toast("تم حفظ ترتيب أعمدة المحضر.", MessageSeverity.Success);
    }

    private void CloseLayout()
    {
        LayoutEditor.Close();
        MarkClean();
    }

    private async Task OpenEmployeeEditorAsync(int? id, CancellationToken ct)
    {
        if (IsPilotMode && !Editor.IsRemote)
        {
            throw new BusinessRuleException(
                "إضافة أو تعديل بيانات الموظفين غير متاح في وضع الخادم المركزي.",
                "PILOT_WRITE_NOT_SUPPORTED");
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        if (id is int teacherId)
        {
            if (!await Editor.BeginEditAsync(teacherId, lifetime.Token).ConfigureAwait(true)
                || Editor.SchoolYear != SchoolYear)
            {
                return;
            }
        }
        else
        {
            await Editor.BeginNewAsync(SchoolYear, lifetime.Token).ConfigureAwait(true);
        }
        lifetime.Token.ThrowIfCancellationRequested();
        IsEditorOpen = true;
    }

    private void EmployeeSaved(object? sender, TeacherSavedEventArgs e)
    {
        EditorCloseRequested(sender, e);
        RefreshCommand.Execute(null);
    }

    private void EditorCloseRequested(object? sender, EventArgs e)
    {
        IsEditorOpen = false;
        MarkClean();
    }

    private void EditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsEditorOpen && e.PropertyName == nameof(Editor.IsDirty))
        {
            IsDirty = Editor.IsDirty;
        }
    }

    private void LayoutEditorModified(object? sender, EventArgs e)
    {
        MarkDirty();
        NotifyLayoutCommands();
    }

    private void LayoutEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(StaffMinutesLayoutEditorViewModel.IsOpen):
                OnPropertyChanged(nameof(IsLayoutOpen));
                break;
            case nameof(StaffMinutesLayoutEditorViewModel.BlankAddresses):
                OnPropertyChanged(nameof(BlankAddresses));
                break;
            case nameof(StaffMinutesLayoutEditorViewModel.SelectedColumn):
                OnPropertyChanged(nameof(SelectedColumn));
                NotifyLayoutCommands();
                break;
        }
    }

    partial void OnSelectedGroupChanged(StaffEmployeeGroup? value) => FilterJoiningEmployees();

    partial void OnSelectedSubjectChanged(StaffEmployeeGroup? value)
    {
        UpdateRoster();
        OnPropertyChanged(nameof(RosterTitle));
    }

    partial void OnSelectedTypeChanged(StaffMinutesType? value)
    {
        UpdateRoster();
        OnPropertyChanged(nameof(IsJoining));
        OnPropertyChanged(nameof(IsRoster));
        OnPropertyChanged(nameof(IsTeachingRoster));
        OnPropertyChanged(nameof(RosterTitle));
        OnPropertyChanged(nameof(HasJoiningEmployee));
    }

    private void NotifyLayoutCommands()
    {
        MoveColumnUpCommand.NotifyCanExecuteChanged();
        MoveColumnDownCommand.NotifyCanExecuteChanged();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case nameof(IsBusy):
            case nameof(IsLayoutOpen):
            case nameof(IsEditorOpen):
            case nameof(SchoolYear):
            case nameof(LoadError):
            case nameof(WriteReason):
            case nameof(SelectedType):
                OnPropertyChanged(nameof(ShowRosterEmpty));
                OnPropertyChanged(nameof(IsPageInteractive));
                OnPropertyChanged(nameof(IsFormInteractive));
                RefreshCommand.NotifyCanExecuteChanged();
                OutputCommand.NotifyCanExecuteChanged();
                ConfigureLayoutCommand.NotifyCanExecuteChanged();
                AddEmployeeCommand.NotifyCanExecuteChanged();
                EditEmployeeCommand.NotifyCanExecuteChanged();
                SaveLayoutCommand.NotifyCanExecuteChanged();
                CancelLayoutCommand.NotifyCanExecuteChanged();
                RestoreLayoutCommand.NotifyCanExecuteChanged();
                NotifyLayoutCommands();
                break;
            case nameof(RosterRows):
                OnPropertyChanged(nameof(IsRosterEmpty));
                OnPropertyChanged(nameof(ShowRosterEmpty));
                OutputCommand.NotifyCanExecuteChanged();
                break;
            case nameof(SelectedEmployee):
                OnPropertyChanged(nameof(HasJoiningEmployee));
                OutputCommand.NotifyCanExecuteChanged();
                EditEmployeeCommand.NotifyCanExecuteChanged();
                break;
            case nameof(ReportDate):
                OutputCommand.NotifyCanExecuteChanged();
                break;
        }
    }

    private IPilotStaffMinutesGateway RequirePilotGateway() =>
        _pilotGateway ?? throw new BusinessRuleException(
            "بوابة المحاضر غير متاحة في وضع الخادم المركزي.",
            "PILOT_GATEWAY_MISSING");

    public override void Dispose()
    {
        LayoutEditor.PropertyChanged -= LayoutEditorPropertyChanged;
        LayoutEditor.Modified -= LayoutEditorModified;
        LayoutEditor.Dispose();
        Editor.Saved -= EmployeeSaved;
        Editor.CloseRequested -= EditorCloseRequested;
        Editor.PropertyChanged -= EditorChanged;
        Editor.Dispose();
        base.Dispose();
    }
}
