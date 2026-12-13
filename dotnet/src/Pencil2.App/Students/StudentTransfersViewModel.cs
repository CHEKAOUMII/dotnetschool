using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.App.Students;

public sealed class StudentArrivalsViewModel(
    IStudentTransferOperations transfers, AppSession session, ISchoolIdentityStore identity,
    StudentMovementReports reports, INavigationService navigation, ICommandErrorSink errors, PilotSessionState? pilotSession = null)
    : StudentTransfersViewModel(ImportKind.StudentArrivals, transfers, session, identity, reports, navigation, errors, pilotSession);

public sealed class StudentDeparturesViewModel(
    IStudentTransferOperations transfers, AppSession session, ISchoolIdentityStore identity,
    StudentMovementReports reports, INavigationService navigation, ICommandErrorSink errors, PilotSessionState? pilotSession = null)
    : StudentTransfersViewModel(ImportKind.StudentDepartures, transfers, session, identity, reports, navigation, errors, pilotSession);

public abstract partial class StudentTransfersViewModel : PageViewModel, IPageActivation, INavigationTarget
{
    private readonly ImportKind _kind;
    private readonly IStudentTransferOperations _transfers;
    private readonly AppSession _session;
    private readonly ISchoolIdentityStore _identity;
    private readonly StudentMovementReports _reports;
    private IReadOnlyList<StudentTransferRow> _all = [];
    private SchoolIdentity? _school;

    [ObservableProperty] private string _schoolYear = "";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _levelFilter = "";
    [ObservableProperty] private string _sectionFilter = "";
    [ObservableProperty] private TransferInstitutionOption? _schoolFilter = TransferInstitutionOption.All;
    [ObservableProperty] private bool _pendingOnly;
    [ObservableProperty] private IReadOnlyList<StudentTransferRow> _rows = [];
    [ObservableProperty] private IReadOnlyList<string> _levels = [];
    [ObservableProperty] private IReadOnlyList<string> _sections = [];
    [ObservableProperty] private IReadOnlyList<TransferInstitutionOption> _schools = [TransferInstitutionOption.All];
    [ObservableProperty] private IReadOnlyList<SchoolCount> _schoolCounts = [];
    [ObservableProperty] private StudentTransferRow? _selected;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _certificateNumber = "";
    [ObservableProperty] private DateTime? _certificateDate;
    [ObservableProperty] private string _requestNumber = "";
    [ObservableProperty] private DateTime? _requestDate;

    protected StudentTransfersViewModel(
        ImportKind kind, IStudentTransferOperations transfers, AppSession session,
        ISchoolIdentityStore identity, StudentMovementReports reports, INavigationService navigation,
        ICommandErrorSink errors, PilotSessionState? pilotSession = null)
        : base(errors)
    {
        _kind = kind;
        _transfers = transfers;
        _session = session;
        _identity = identity;
        _reports = reports;
        LoadCommand = GuardedCommand(LoadAsync, () => !IsBusy);
        OpenImportCommand = GuardedCommand(ct =>
        {
            NavigationParameter = new TransferFilters(Search, LevelFilter, SectionFilter, SchoolFilter, PendingOnly);
            return navigation.NavigateAsync("settings-imports", _kind, ct);
        }, () => CanImport && !IsBusy);
        ResetFiltersCommand = GuardedSyncCommand(ResetFilters);
        ClearSelectionCommand = GuardedSyncCommand(() => Selected = null, () => Selected is not null);
        DismissMessageCommand = GuardedSyncCommand(() => Message = "");
        LinkCommand = GuardedCommand(LinkAsync, () => CanWrite && !IsBusy && _all.Any(row => row.Transfer.MovementId is null));
        SaveDocumentsCommand = GuardedCommand(SaveDocumentsAsync, () => CanWrite && Selected is not null && !IsBusy);
        ListCommand = GuardedCommand(ct => OutputAsync(false, false, ct), CanOutput);
        StatisticsCommand = GuardedCommand(ct => OutputAsync(true, false, ct), CanOutput);
        PrintCommand = GuardedCommand(ct => OutputAsync(false, true, ct), CanOutput);
        CorrespondenceCommand = GuardedCommand(ct => navigation.NavigateAsync(
            IsDeparture ? "school-file-send" : "school-file-request", SchoolFilter?.Institution, ct),
            () => !IsBusy && SchoolFilter?.Institution is not null);
        PilotImportAccess.Observe(pilotSession, RefreshAccess, PageToken);
    }

    public IAsyncRelayCommand LoadCommand { get; }
    public IAsyncRelayCommand OpenImportCommand { get; }
    public IRelayCommand ResetFiltersCommand { get; }
    public IRelayCommand ClearSelectionCommand { get; }
    public IRelayCommand DismissMessageCommand { get; }
    public IAsyncRelayCommand LinkCommand { get; }
    public IAsyncRelayCommand SaveDocumentsCommand { get; }
    public IAsyncRelayCommand ListCommand { get; }
    public IAsyncRelayCommand StatisticsCommand { get; }
    public IAsyncRelayCommand PrintCommand { get; }
    public IAsyncRelayCommand CorrespondenceCommand { get; }

    private sealed record TransferFilters(
        string Search, string Level, string Section, TransferInstitutionOption? School, bool PendingOnly);

    public object? NavigationParameter { get; private set; }

    public void SetNavigationParameter(object? parameter)
    {
        NavigationParameter = parameter;
        if (parameter is TransferFilters filters)
        {
            Search = filters.Search;
            LevelFilter = filters.Level;
            SectionFilter = filters.Section;
            SchoolFilter = filters.School;
            PendingOnly = filters.PendingOnly;
        }
    }

    public bool IsDeparture => _kind == ImportKind.StudentDepartures;
    public string Title => IsDeparture ? "التلاميذ المغادرون" : "التلاميذ الوافدون";
    public string OtherSchoolLabel => IsDeparture ? "مؤسسة الاستقبال" : "المؤسسة الأصلية";
    public string CorrespondenceLabel => IsDeparture ? "إرسال ملفات المؤسسة" : "طلب ملفات المؤسسة";
    public string DocumentsLabel => IsDeparture ? "بيانات شهادة المغادرة وطلب التحويل" : "بيانات شهادة المغادرة";
    public bool HasSelection => Selected is not null;
    public bool IsEmpty => Rows.Count == 0;
    public bool CanWrite => _transfers.CanWrite(SchoolYear, Capability.StudentsWrite);
    private bool CanImport => CanWrite && _transfers.CanWrite(SchoolYear, Capability.ImportWrite);
    // Header exposure: in server mode the pilot transfers adapter also requires
    // settings-imports to be supported and allowed, so this stays false (button hidden)
    // whenever ImportWrite or the import center is unavailable. Reports stay visible.
    public bool ShowImport => CanImport;
    public int ShownCount => Rows.Count;
    public int TotalCount => _all.Count;
    public int PendingCount => Rows.Count(r => r.IsPending);
    public int AllPendingCount => _all.Count(r => r.IsPending);
    public int MaleCount => Rows.Count(row => row.Gender is "M" or "m" or "ذكر");
    public int FemaleCount => Rows.Count(row => row.Gender is "F" or "f" or "أنثى" or "انثى");
    public int SameDirectorateCount => Rows.Count(row => MatchesPlace(row.Transfer.OtherDirectorate, _school?.Directorate));
    public int SameAcademyCount => Rows.Count(row => MatchesPlace(row.Transfer.OtherAcademy, _school?.Academy));
    public bool HasActiveFilters => PendingOnly
        || !string.IsNullOrWhiteSpace(Search)
        || !string.IsNullOrEmpty(LevelFilter)
        || !string.IsNullOrEmpty(SectionFilter)
        || SchoolFilter?.Institution is not null;
    public string Summary => $"المعروض: {ShownCount} من {TotalCount}   |   في انتظار المطابقة: {PendingCount}";
    public string RegionSummary =>
        $"الذكور: {MaleCount}   |   الإناث: {FemaleCount}   |   نفس المديرية: {SameDirectorateCount}   |   نفس الأكاديمية: {SameAcademyCount}";

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        using var busy = BeginBusy();
        SchoolYear = _session.ActiveSchoolYear ?? "";
        _school = await _identity.GetAsync(ct);
        await LoadAsync(ct);
    }

    private MovementType Direction => StudentTransferImportKinds.Direction(_kind);
    private bool CanOutput() => !IsEmpty && !IsBusy;

    private async Task LoadAsync(CancellationToken ct)
    {
        _all = SchoolYear.Length == 0 ? [] : await _transfers.ListAsync(SchoolYear, Direction, ct);
        Levels = Options(_all.Select(row => row.Transfer.Level));
        Sections = Options(_all.Select(row => row.Section));
        var schools = TransferInstitutionOption.From(_all);
        if (!Schools.SequenceEqual(schools))
        {
            var selected = SchoolFilter;
            Schools = schools;
            SchoolFilter = schools.FirstOrDefault(option => option == selected) ?? TransferInstitutionOption.All;
        }
        Refresh();
    }

    private async Task LinkAsync(CancellationToken ct)
    {
        int linked = await _transfers.LinkPendingAsync(SchoolYear, Direction, ct);
        Message = $"أضيف إلى سجل الحركة {linked} من التحويلات المنتظرة.";
        await LoadAsync(ct);
    }

    private async Task SaveDocumentsAsync(CancellationToken ct)
    {
        if (Selected is not { } row)
        {
            return;
        }
        static DateOnly? Date(DateTime? value) => value is DateTime date ? DateOnly.FromDateTime(date) : null;
        await _transfers.SaveDocumentsAsync(row.Transfer.Id, SchoolYear, row.Transfer.Direction,
            new StudentTransferDocuments(CertificateNumber, Date(CertificateDate), RequestNumber, Date(RequestDate)), ct);
        Message = "حُفظت بيانات الوثائق.";
        await LoadAsync(ct);
        Selected = Rows.FirstOrDefault(item => item.Transfer.Id == row.Transfer.Id);
    }

    private Task OutputAsync(bool statistics, bool print, CancellationToken ct)
    {
        string[] headers = statistics
            ? [OtherSchoolLabel, "عدد التلاميذ"]
            : ["رمز مسار", "الاسم الكامل", "القسم", "تاريخ التحويل", OtherSchoolLabel, "المديرية", "الأكاديمية", "رقم الشهادة", "تاريخ الشهادة"];
        string[][] values = statistics
            ? SchoolCounts.Select(row => new[] { row.School, row.Count.ToString(CultureInfo.InvariantCulture) }).ToArray()
            : Rows.Select(row => new[] { row.Transfer.StudentCode, row.FullName, row.Section,
                row.Transfer.TransferDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), row.OtherSchool,
                row.Transfer.OtherDirectorate, row.Transfer.OtherAcademy, row.Transfer.CertificateNumber ?? "",
                row.Transfer.CertificateDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "" }).ToArray();
        return _reports.OutputAsync(statistics ? $"إحصاء {Title} حسب المؤسسة" : Title, SchoolYear, headers, values, print, ct);
    }

    private void Refresh()
    {
        string text = ImportNormalizer.FoldArabic(Search.Trim());
        var institution = SchoolFilter?.Institution;
        Rows = _all.Where(row =>
            (!PendingOnly || row.Transfer.MovementId is null)
            && (string.IsNullOrEmpty(LevelFilter) || row.Transfer.Level == LevelFilter)
            && (string.IsNullOrEmpty(SectionFilter) || row.Section == SectionFilter)
            && (institution is null || row.OtherInstitution == institution)
            && (text.Length == 0 || ImportNormalizer.FoldArabic(row.FullName).Contains(text, StringComparison.OrdinalIgnoreCase)
                || row.Transfer.StudentCode.Contains(text, StringComparison.OrdinalIgnoreCase))).ToArray();
        SchoolCounts = Rows.GroupBy(row => row.OtherSchool, StringComparer.CurrentCulture)
            .Select(group => new SchoolCount(group.Key, group.Count())).OrderByDescending(row => row.Count)
            .ThenBy(row => row.School, StringComparer.CurrentCulture).ToArray();
        OnPropertyChanged(nameof(ShownCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(AllPendingCount));
        OnPropertyChanged(nameof(MaleCount));
        OnPropertyChanged(nameof(FemaleCount));
        OnPropertyChanged(nameof(SameDirectorateCount));
        OnPropertyChanged(nameof(SameAcademyCount));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(RegionSummary));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(ShowImport));
        NotifyCommands();
    }

    private static string[] Options(IEnumerable<string> values) =>
        ["", .. values.Where(value => value.Length > 0).Distinct().Order(StringComparer.CurrentCulture)];

    private static bool MatchesPlace(string value, string? configured) => !string.IsNullOrWhiteSpace(configured)
        && string.Equals(ImportNormalizer.FoldArabic(value), ImportNormalizer.FoldArabic(configured), StringComparison.Ordinal);

    partial void OnSchoolYearChanged(string value) => RefreshAccess();

    private void RefreshAccess()
    {
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(ShowImport));
        NotifyCommands();
    }

    partial void OnSearchChanged(string value) => Refresh();
    partial void OnLevelFilterChanged(string value) => Refresh();
    partial void OnSectionFilterChanged(string value) => Refresh();
    partial void OnSchoolFilterChanged(TransferInstitutionOption? value) => Refresh();
    partial void OnPendingOnlyChanged(bool value) => Refresh();
    partial void OnSelectedChanged(StudentTransferRow? value)
    {
        CertificateNumber = value?.Transfer.CertificateNumber ?? "";
        CertificateDate = value?.Transfer.CertificateDate?.ToDateTime(TimeOnly.MinValue);
        RequestNumber = value?.Transfer.RequestNumber ?? "";
        RequestDate = value?.Transfer.RequestDate?.ToDateTime(TimeOnly.MinValue);
        OnPropertyChanged(nameof(HasSelection));
        ClearSelectionCommand.NotifyCanExecuteChanged();
        SaveDocumentsCommand.NotifyCanExecuteChanged();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            LoadCommand.NotifyCanExecuteChanged();
            NotifyCommands();
        }
    }

    private void NotifyCommands()
    {
        OpenImportCommand.NotifyCanExecuteChanged();
        SaveDocumentsCommand.NotifyCanExecuteChanged();
        LinkCommand.NotifyCanExecuteChanged();
        ListCommand.NotifyCanExecuteChanged();
        StatisticsCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        CorrespondenceCommand.NotifyCanExecuteChanged();
    }

    private void ResetFilters()
    {
        Search = "";
        LevelFilter = "";
        SectionFilter = "";
        SchoolFilter = TransferInstitutionOption.All;
        PendingOnly = false;
    }

    public sealed record SchoolCount(string School, int Count);
}
