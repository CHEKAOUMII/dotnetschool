using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Staff;

public sealed record WorkCertificateLanguageOption(WorkCertificateLanguage Language, string Label);

public sealed partial class WorkCertificatesViewModel : PageViewModel, IPageActivation
{
    private readonly WorkCertificateService _staff;
    private readonly ISchoolYearProvider _years;
    private readonly StaffDocumentOutput _output;
    private readonly IMessageService _messages;
    private readonly IPilotWorkCertificatesGateway? _pilotGateway;
    private readonly PilotSessionState? _pilotSession;
    private IReadOnlyList<StaffEmployeeOption> _allEmployees = [];
    private int? _selectedEmployeeId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SchoolYearBadge))]
    private string _schoolYear = string.Empty;
    [ObservableProperty] private string? _writeReason;
    [ObservableProperty] private string? _loadError;
    [ObservableProperty] private IReadOnlyList<StaffEmployeeGroup> _groups = [];
    [ObservableProperty] private StaffEmployeeGroup? _selectedGroup;
    [ObservableProperty] private IReadOnlyList<StaffEmployeeOption> _employees = [];
    [ObservableProperty] private StaffEmployeeOption? _selectedEmployee;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NumberError))]
    private string _number = string.Empty;
    [ObservableProperty] private DateTime? _issueDate;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFrench))]
    private WorkCertificateLanguage _language;
    [ObservableProperty] private string? _frenchName;
    [ObservableProperty] private string? _frenchCadre;
    [ObservableProperty] private string? _frenchFunction;
    [ObservableProperty] private IReadOnlyList<WorkCertificate> _certificates = [];
    [ObservableProperty] private WorkCertificate? _selectedCertificate;

    public WorkCertificatesViewModel(
        WorkCertificateService staff, ISchoolYearProvider years, StaffDocumentOutput output,
        IMessageService messages, ICommandErrorSink errors, TimeProvider clock,
        IPilotWorkCertificatesGateway? pilotGateway = null,
        PilotSessionState? pilotSession = null)
        : base(errors)
    {
        _staff = staff;
        _years = years;
        _output = output;
        _messages = messages;
        _pilotGateway = pilotGateway;
        _pilotSession = pilotSession;
        _issueDate = clock.GetLocalNow().Date;
        RefreshCommand = GuardedCommand(LoadAsync, () => !IsBusy);
        IssueCommand = GuardedCommand(IssueAsync, () => CanWrite && SelectedEmployee is not null
            && IssueDate is not null && ParsedNumber is not null && (!IsFrench || !string.IsNullOrWhiteSpace(FrenchName)));
        SelectedOutputCommand = GuardedCommand<StaffOutputFormat>(ShowSelectedAsync, _ => Ready && SelectedCertificate is not null);
        RegisterOutputCommand = GuardedCommand<StaffOutputFormat>(ShowRegisterAsync, _ => Ready && Certificates.Count > 0);
        DeleteCommand = GuardedCommand(RemoveSelectedAsync, () => CanWrite && SelectedCertificate is not null);
        DeleteAllCommand = GuardedCommand(RemoveAllAsync, () => CanWrite && Certificates.Count > 0);
    }

    public IReadOnlyList<WorkCertificateLanguageOption> Languages { get; } =
    [
        new(WorkCertificateLanguage.Arabic, "العربية"),
        new(WorkCertificateLanguage.French, "الفرنسية"),
    ];

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand IssueCommand { get; }
    public IAsyncRelayCommand<StaffOutputFormat> SelectedOutputCommand { get; }
    public IAsyncRelayCommand<StaffOutputFormat> RegisterOutputCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }
    public IAsyncRelayCommand DeleteAllCommand { get; }

    public bool IsRegisterEmpty => Certificates.Count == 0;
    public bool ShowEmptyRegister => Ready && IsRegisterEmpty;
    public string SchoolYearBadge => SchoolYear.Length == 0 ? string.Empty : $"سنة البيانات: {SchoolYear}";
    public bool IsFrench => Language == WorkCertificateLanguage.French;
    public string? NumberError => !string.IsNullOrWhiteSpace(Number) && ParsedNumber is null ? "أدخل رقمًا صحيحًا من 1 إلى 999999999." : null;
    public bool CanWrite => Ready && WriteReason is null;
    private bool IsPilotMode => _pilotGateway is not null || _pilotSession is { IsPilotMode: true };
    private bool Ready => !IsBusy && SchoolYear.Length > 0 && LoadError is null;
    private int? ParsedNumber
    {
        get
        {
            string digits = string.Concat(Number.Select(character => character switch
            {
                >= '٠' and <= '٩' => (char)('0' + character - '٠'),
                >= '۰' and <= '۹' => (char)('0' + character - '۰'),
                _ => character,
            })).Trim();
            return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                && number is > 0 and <= WorkCertificate.MaxNumber ? number : null;
        }
    }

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
                _allEmployees = [];
                Groups = [];
                SelectedGroup = null;
                Employees = [];
                SelectedEmployee = null;
                Certificates = [];
                SelectedCertificate = null;
                Number = string.Empty;
                WriteReason = null;
            }

            if (SchoolYear.Length == 0)
            {
                LoadError = "اختر السنة الدراسية لعرض سجل الشواهد.";
                return;
            }

            AcademicWriteDecision decision;
            IReadOnlyList<Teacher> employees;
            if (IsPilotMode)
            {
                WorkCertificatesScreenData data = await RequirePilotGateway()
                    .LoadAsync(SchoolYear, lifetime.Token).ConfigureAwait(true);
                lifetime.Token.ThrowIfCancellationRequested();
                decision = data.WriteDecision;
                employees = data.Employees;
                ApplyRegister(data.Certificates, data.NextNumber, SelectedCertificate?.Id);
            }
            else
            {
                decision = _staff.GetWriteDecision(SchoolYear);
                employees = await _staff.ListEmployeesAsync(SchoolYear, lifetime.Token).ConfigureAwait(true);
                await LoadRegisterAsync(lifetime.Token).ConfigureAwait(true);
            }

            int? selected = SelectedEmployee?.Teacher.Id;
            string? group = SelectedGroup?.Name;
            _allEmployees = employees.Select(teacher => new StaffEmployeeOption(teacher)).ToArray();
            Groups = StaffEmployeeGroup.From(_allEmployees);
            StaffEmployeeGroup targetGroup = Groups.FirstOrDefault(option => option.Name == group) ?? Groups[0];
            if (!Equals(SelectedGroup, targetGroup))
            {
                SelectedGroup = targetGroup;
            }
            else
            {
                FilterEmployees();
            }
            SelectedEmployee = Employees.FirstOrDefault(option => option.Teacher.Id == selected);
            WriteReason = decision.Reason;
            LoadError = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LoadError = "تعذر تحميل بيانات الشواهد. أعد المحاولة.";
            ReportError(ex);
        }
    }

    private async Task LoadRegisterAsync(CancellationToken ct, int? selectedId = null)
    {
        selectedId ??= SelectedCertificate?.Id;
        if (IsPilotMode)
        {
            WorkCertificatesScreenData data = await RequirePilotGateway().LoadAsync(SchoolYear, ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            ApplyRegister(data.Certificates, data.NextNumber, selectedId);
            WriteReason = data.WriteDecision.Reason;
            return;
        }

        IReadOnlyList<WorkCertificate> rows = await _staff.ListCertificatesAsync(SchoolYear, ct).ConfigureAwait(true);
        int next = await _staff.NextCertificateNumberAsync(SchoolYear, ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        ApplyRegister(rows, next, selectedId);
    }

    private void ApplyRegister(IReadOnlyList<WorkCertificate> rows, int next, int? selectedId)
    {
        Certificates = rows;
        SelectedCertificate = rows.FirstOrDefault(row => row.Id == selectedId);
        Number = next.ToString(CultureInfo.InvariantCulture);
    }

    private IPilotWorkCertificatesGateway RequirePilotGateway() =>
        _pilotGateway ?? throw new BusinessRuleException(
            "بوابة شواهد العمل غير متاحة في وضع الخادم المركزي.",
            "PILOT_GATEWAY_MISSING");

    private async Task IssueAsync(CancellationToken ct)
    {
        if (SelectedEmployee is not { } employee || IssueDate is not { } date || ParsedNumber is not { } number)
        {
            return;
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        WorkCertificateFrenchDetails? details = IsFrench ? new(FrenchName, FrenchCadre, FrenchFunction) : null;
        IssueWorkCertificateRequest request = new(
            SchoolYear,
            employee.Teacher.Id,
            number,
            DateOnly.FromDateTime(date),
            Language,
            details);
        WorkCertificate issued = IsPilotMode
            ? await RequirePilotGateway().IssueAsync(request, lifetime.Token).ConfigureAwait(true)
            : await _staff.IssueCertificateAsync(request, lifetime.Token).ConfigureAwait(true);
        await LoadRegisterAsync(lifetime.Token, issued.Id).ConfigureAwait(true);
        _messages.Toast("تم تسجيل شهادة العمل.", MessageSeverity.Success);
        await _output.ShowAsync(StaffDocumentContent.Certificate(issued), StaffOutputFormat.Preview, lifetime.Token)
            .ConfigureAwait(true);
    }

    private Task ShowSelectedAsync(StaffOutputFormat format, CancellationToken ct) =>
        SelectedCertificate is { } row
            ? ShowAsync(StaffDocumentContent.Certificate(row), format, ct)
            : Task.CompletedTask;

    private Task ShowRegisterAsync(StaffOutputFormat format, CancellationToken ct) =>
        ShowAsync(StaffDocumentContent.Register(SchoolYear, Certificates), format, ct);

    private async Task ShowAsync(StaffDocumentContent document, StaffOutputFormat format, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        await _output.ShowAsync(document, format, lifetime.Token).ConfigureAwait(true);
    }

    private Task RemoveSelectedAsync(CancellationToken ct)
    {
        if (SelectedCertificate is not { } selected)
        {
            return Task.CompletedTask;
        }

        var request = new ConfirmRequest(
            "حذف شهادة العمل",
            $"حذف شهادة {selected.Reference} ({selected.Language.Label()}) من السجل؟",
            ConfirmType.Danger,
            ConfirmText: "حذف");
        return ConfirmAndRemoveAsync(SchoolYear, [selected.Id], request, "حُذفت الشهادة من السجل.", ct);
    }

    private Task RemoveAllAsync(CancellationToken ct)
    {
        if (Certificates.Count == 0)
        {
            return Task.CompletedTask;
        }

        string year = SchoolYear;
        int[] ids = Certificates.Select(row => row.Id).ToArray();
        var request = new ConfirmRequest(
            "حذف شواهد السنة",
            $"حذف {ids.Length} شهادة من سجل {year}؟",
            ConfirmType.Danger,
            ConfirmText: "حذف");
        return ConfirmAndRemoveAsync(year, ids, request, "حُذفت شواهد السنة من السجل.", ct);
    }

    private async Task ConfirmAndRemoveAsync(
        string year, int[] ids, ConfirmRequest request, string successMessage, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        if ((await _messages.ConfirmAsync(request, lifetime.Token).ConfigureAwait(true)).Confirmed)
        {
            if (IsPilotMode)
            {
                await RequirePilotGateway().RemoveAsync(year, ids, lifetime.Token).ConfigureAwait(true);
            }
            else
            {
                await _staff.RemoveCertificatesAsync(year, ids, lifetime.Token).ConfigureAwait(true);
            }

            await LoadRegisterAsync(lifetime.Token).ConfigureAwait(true);
            _messages.Toast(successMessage, MessageSeverity.Success);
        }
    }

    partial void OnSelectedGroupChanged(StaffEmployeeGroup? value) => FilterEmployees();

    partial void OnSelectedEmployeeChanged(StaffEmployeeOption? value)
    {
        int? nextId = value?.Teacher.Id;
        if (nextId == _selectedEmployeeId)
        {
            return;
        }

        _selectedEmployeeId = nextId;
        FrenchName = value?.Teacher.FullNameFr;
        FrenchCadre = value?.Teacher.Cadre;
        FrenchFunction = value?.Teacher.FunctionTitle;
    }

    private void FilterEmployees()
    {
        StaffEmployeeOption? previous = SelectedEmployee;
        Employees = StaffEmployeeGroup.Filter(_allEmployees, SelectedGroup);
        SelectedEmployee = Employees.FirstOrDefault(option => option.Teacher.Id == previous?.Teacher.Id);
    }

    partial void OnCertificatesChanged(IReadOnlyList<WorkCertificate> value)
    {
        OnPropertyChanged(nameof(IsRegisterEmpty));
        OnPropertyChanged(nameof(ShowEmptyRegister));
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case nameof(IsBusy):
            case nameof(SchoolYear):
            case nameof(WriteReason):
            case nameof(LoadError):
                OnPropertyChanged(nameof(CanWrite));
                OnPropertyChanged(nameof(ShowEmptyRegister));
                RefreshCommand.NotifyCanExecuteChanged();
                IssueCommand.NotifyCanExecuteChanged();
                SelectedOutputCommand.NotifyCanExecuteChanged();
                RegisterOutputCommand.NotifyCanExecuteChanged();
                DeleteCommand.NotifyCanExecuteChanged();
                DeleteAllCommand.NotifyCanExecuteChanged();
                break;
            case nameof(Number):
            case nameof(IssueDate):
            case nameof(SelectedEmployee):
            case nameof(IsFrench):
            case nameof(FrenchName):
                IssueCommand.NotifyCanExecuteChanged();
                break;
            case nameof(SelectedCertificate):
                SelectedOutputCommand.NotifyCanExecuteChanged();
                DeleteCommand.NotifyCanExecuteChanged();
                break;
            case nameof(Certificates):
                RegisterOutputCommand.NotifyCanExecuteChanged();
                DeleteAllCommand.NotifyCanExecuteChanged();
                break;
        }
    }
}
