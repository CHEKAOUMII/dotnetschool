using System.ComponentModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Students.Documents;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed partial class StudentAccessCodesViewModel : PageViewModel
{
    private static readonly ScopeOption AllSections = new(null, "كل الأقسام");
    private readonly IStudentAccessWorkbook _workbook;
    private readonly StudentAccessOutput _output;
    private readonly IMessageService _messages;
    private StudentAccessEntry[] _entries = [];
    private NumberedEntry[] _filtered = [];
    private Dictionary<string, byte[]> _photos = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty] private IReadOnlyList<ScopeOption> _sections = [AllSections];
    [ObservableProperty] private ScopeOption? _selectedSection = AllSections;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _studentNumber = "";
    [ObservableProperty] private CodeFilter? _selectedCodeFilter;
    [ObservableProperty] private bool _showPasswords;
    [ObservableProperty] private bool _includePasswords;
    [ObservableProperty] private bool _cardLayout;
    [ObservableProperty] private bool _includePhotos;
    [ObservableProperty] private bool _printDate;
    [ObservableProperty] private bool _pageNumbers = true;
    [ObservableProperty] private StudentAccessExportFormat _exportFormat;
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _photoStatus = "";
    [ObservableProperty] private IReadOnlyList<DisplayRow> _rows = [];

    public StudentAccessCodesViewModel(
        IStudentAccessWorkbook workbook, StudentAccessOutput output, IMessageService messages, ICommandErrorSink errors)
        : base(errors)
    {
        _workbook = workbook;
        _output = output;
        _messages = messages;
        LoadCommand = GuardedCommand(PickAndLoadAsync, () => !IsBusy);
        LoadFolderCommand = GuardedCommand(PickAndLoadFolderAsync, () => !IsBusy);
        LoadPhotosCommand = GuardedCommand(PickAndLoadPhotosAsync, () => HasWorkbook && CardLayout && !IsBusy);
        ClearCommand = GuardedSyncCommand(Clear, () => HasWorkbook && !IsBusy);
        ClearFiltersCommand = GuardedSyncCommand(ClearFilters, () => HasWorkbook && !IsBusy);
        ToggleRowPasswordCommand = GuardedSyncCommand<DisplayRow>(ToggleRowPassword, row => row is { HasPassword: true });
        PreviewCommand = GuardedCommand(PreviewAsync, CanOutput);
        PrintCommand = GuardedCommand(ct => _output.PrintAsync(Capture(), ct), CanOutput);
        ExportCommand = GuardedCommand(ExportAsync, CanOutput);
        ExportAsCommand = GuardedCommand<StudentAccessExportFormat>(ExportAsAsync, _ => CanOutput());
        SelectedCodeFilter = CodeFilters[0];
    }

    public IAsyncRelayCommand LoadCommand { get; }
    public IAsyncRelayCommand LoadFolderCommand { get; }
    public IAsyncRelayCommand LoadPhotosCommand { get; }
    public IRelayCommand ClearCommand { get; }
    public IRelayCommand ClearFiltersCommand { get; }
    public IRelayCommand<DisplayRow> ToggleRowPasswordCommand { get; }
    public IAsyncRelayCommand PreviewCommand { get; }
    public IAsyncRelayCommand PrintCommand { get; }
    public IAsyncRelayCommand ExportCommand { get; }
    public IAsyncRelayCommand<StudentAccessExportFormat> ExportAsCommand { get; }
    public IReadOnlyList<StudentAccessExportFormat> ExportFormats { get; } = Enum.GetValues<StudentAccessExportFormat>();
    public IReadOnlyList<CodeFilter> CodeFilters { get; } =
        [new(null, "الكل"), new(true, "متوفر"), new(false, "غير متوفر")];
    public bool HasWorkbook => _entries.Length > 0;
    public bool IsEmpty => _filtered.Length == 0;
    public bool HasPhotos => _photos.Count > 0;
    public int DisplayedCount => _filtered.Length;
    public int TotalCount => _entries.Length;
    public int MissingCount => _filtered.Count(r => r.Student.Password.Length == 0);
    public bool HasMissingCodes => MissingCount > 0;
    public bool IsListLayout
    {
        get => !CardLayout;
        set
        {
            if (CardLayout == value)
            {
                CardLayout = !value;
            }
        }
    }
    public string ExportButtonLabel => ExportFormat switch
    {
        StudentAccessExportFormat.Excel => "تصدير Excel",
        StudentAccessExportFormat.Word => "تصدير Word",
        _ => "تصدير نص",
    };
    public string EmptyTitle => HasWorkbook ? "لا توجد نتائج مطابقة" : "افتح ملف الرموز السرية من مسار";
    public string EmptyText => HasWorkbook
        ? "غيّر القسم أو رقم التلميذ أو عبارة البحث أو حالة الرمز."
        : "صدّر Excel من صفحة القن السري للتلاميذ في مسار، ثم افتح الملف أو استورد مجلد الملفات.";
    public string Summary => HasWorkbook
        ? $"المعروض: {_filtered.Length} من {_entries.Length}   |   بلا رمز: {MissingCount}"
        : "";

    internal Task LoadAsync(string path, CancellationToken ct) => LoadAsync([path], ct);

    internal async Task LoadAsync(string[] paths, CancellationToken ct)
    {
        Error = "";
        var entries = new Dictionary<(string SchoolYear, string Code), StudentAccessEntry>();
        int unreadable = 0;
        foreach (string path in paths.OrderBy(File.GetLastWriteTimeUtc).ThenBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (StudentAccessEntry student in await _workbook.ReadAsync(path, ct))
                {
                    entries[(student.Scope.SchoolYear, student.Code.ToUpperInvariant())] = student;
                }
            }
            catch (InvalidDataException)
            {
                Error = "تعذرت قراءة بيانات التلاميذ. اختر ملف Excel الخاص بالأقنان السرية المصدّر من مسار.";
                unreadable++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Error = "تعذر فتح الملف. تحقّق من إمكانية قراءته ثم أعد المحاولة.";
                unreadable++;
            }
        }
        ct.ThrowIfCancellationRequested();
        if (paths.Length > 1 && unreadable > 0)
        {
            Error = $"تعذر استيراد {unreadable} من {paths.Length} ملفات Excel.";
        }
        if (entries.Count == 0)
        {
            return;
        }

        _entries = entries.Values.ToArray();
        FileName = paths.Length == 1 ? Path.GetFileName(paths[0]) : $"ملفات Excel المستوردة: {paths.Length - unreadable}";
        _photos.Clear();
        IncludePhotos = false;
        PhotoStatus = "";
        ShowPasswords = false;
        IncludePasswords = false;
        Search = "";
        StudentNumber = "";
        SelectedCodeFilter = CodeFilters[0];
        Sections = [AllSections, .. _entries.Select(row => row.Scope).Distinct()
            .OrderBy(scope => scope.SchoolYear, StringComparer.Ordinal)
            .ThenBy(scope => scope.Level, StringComparer.CurrentCulture)
            .ThenBy(scope => scope.Section, StringComparer.OrdinalIgnoreCase)
            .Select(scope => new ScopeOption(scope, DescribeScope(scope)))];
        SelectedSection = Sections.Count == 2 ? Sections[1] : AllSections;
        RefreshRows();
    }

    private async Task PickAndLoadAsync(CancellationToken ct)
    {
        var dialog = new OpenFileDialog
        {
            Title = "اختيار ملف القن السري للتلاميذ",
            Filter = "Excel (*.xlsx;*.xls)|*.xlsx;*.xls",
            CheckFileExists = true,
            Multiselect = true,
        };
        if (dialog.ShowDialog() == true)
        {
            await LoadAsync(dialog.FileNames, ct);
        }
    }

    private async Task PickAndLoadFolderAsync(CancellationToken ct)
    {
        var dialog = new OpenFolderDialog { Title = "اختيار مجلد ملفات الرموز السرية من مسار" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        string[] files;
        try
        {
            files = Directory.EnumerateFiles(dialog.FolderName)
                .Where(path => !Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal)
                    && Path.GetExtension(path).ToLowerInvariant() is ".xlsx" or ".xls")
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = "تعذرت قراءة المجلد المحدد.";
            return;
        }
        if (files.Length == 0)
        {
            Error = "لا توجد ملفات Excel في المجلد المحدد.";
            return;
        }
        await LoadAsync(files, ct);
    }

    private async Task PickAndLoadPhotosAsync(CancellationToken ct)
    {
        var dialog = new OpenFolderDialog { Title = "اختيار مجلد صور التلاميذ المسماة برمز مسار" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var codes = _entries.Select(entry => entry.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var photos = await Task.Run(() => StudentAccessPhotos.Read(dialog.FolderName, codes, ct), ct);
            ct.ThrowIfCancellationRequested();
            _photos = photos;
            IncludePhotos = HasPhotos;
            OnPropertyChanged(nameof(HasPhotos));
            PhotoStatus = photos.Count > 0 ? $"صور مطابقة: {photos.Count}" : "لم تُطابق أي صورة رمز مسار.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            PhotoStatus = "تعذرت قراءة مجلد الصور.";
        }
    }

    partial void OnSelectedSectionChanged(ScopeOption? value) => RefreshRows();
    partial void OnSearchChanged(string value) => RefreshRows();
    partial void OnStudentNumberChanged(string value) => RefreshRows();
    partial void OnSelectedCodeFilterChanged(CodeFilter? value) => RefreshRows();
    partial void OnShowPasswordsChanged(bool value) => RefreshRows();
    partial void OnExportFormatChanged(StudentAccessExportFormat value) => OnPropertyChanged(nameof(ExportButtonLabel));
    partial void OnCardLayoutChanged(bool value)
    {
        OnPropertyChanged(nameof(IsListLayout));
        LoadPhotosCommand.NotifyCanExecuteChanged();
    }

    private void RefreshRows()
    {
        StudentAccessScope? scope = SelectedSection?.Scope;
        string query = Search.Trim();
        string number = StudentNumber.Trim();
        bool? hasCode = SelectedCodeFilter?.HasPassword;
        _filtered = _entries.GroupBy(entry => entry.Scope)
            .Where(group => scope is null || group.Key == scope)
            .SelectMany(group => group.Select((entry, index) => new NumberedEntry(index + 1, entry)))
            .Where(row => (hasCode is null || hasCode == (row.Student.Password.Length > 0))
                && (number.Length == 0 || row.Number.ToString(CultureInfo.InvariantCulture) == number)
                && (query.Length == 0 || Matches(row.Student, query))).ToArray();
        Rows = _filtered.Select(row => new DisplayRow(row.Number, row.Student, ShowPasswords)).ToArray();
        OnPropertyChanged(nameof(HasWorkbook));
        OnPropertyChanged(nameof(HasPhotos));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(DisplayedCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(MissingCount));
        OnPropertyChanged(nameof(HasMissingCodes));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(Summary));
        NotifyCommands();
    }

    private static bool Matches(StudentAccessEntry entry, string query) =>
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(entry.Name, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0
        || entry.Code.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Username.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.BirthDate.Contains(query, StringComparison.Ordinal);

    private static string DescribeScope(StudentAccessScope scope)
    {
        string label = string.Join(" · ", new[] { scope.Section, scope.Level, scope.SchoolYear }.Where(value => value.Length > 0));
        return label.Length > 0 ? label : "القسم غير محدد في الملف";
    }

    private bool CanOutput() => !IsBusy && !IsEmpty;

    private StudentAccessReport Capture() => new(_filtered, CardLayout, IncludePasswords, PrintDate, PageNumbers,
        IncludePhotos ? _photos : null);

    private async Task PreviewAsync(CancellationToken ct)
    {
        PreviewAdmission admission = await _output.PreviewAsync(Capture(), ct);
        DocumentPreviewFeedback.NotifyIfClosing(admission, _messages);
    }

    private async Task ExportAsync(CancellationToken ct)
    {
        if (await _output.ExportAsync(Capture(), ExportFormat, ct))
        {
            _messages.Toast("تم حفظ الملف.");
        }
    }

    private async Task ExportAsAsync(StudentAccessExportFormat format, CancellationToken ct)
    {
        ExportFormat = format;
        await ExportAsync(ct);
    }

    private static void ToggleRowPassword(DisplayRow? row)
    {
        if (row is { HasPassword: true })
        {
            row.IsPasswordVisible = !row.IsPasswordVisible;
        }
    }

    private void ClearFilters()
    {
        Search = "";
        StudentNumber = "";
        SelectedCodeFilter = CodeFilters[0];
        SelectedSection = Sections.Count == 2 ? Sections[1] : AllSections;
        RefreshRows();
    }

    private void Clear()
    {
        _entries = [];
        _photos.Clear();
        IncludePhotos = false;
        Search = "";
        StudentNumber = "";
        SelectedCodeFilter = CodeFilters[0];
        ShowPasswords = false;
        IncludePasswords = false;
        Sections = [AllSections];
        SelectedSection = AllSections;
        FileName = "";
        PhotoStatus = "";
        Error = "";
        RefreshRows();
    }

    public override void Dispose()
    {
        base.Dispose();
        // Keep no loaded rows when a navigation, context switch, or sign-out discards the page.
        Clear();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            LoadCommand.NotifyCanExecuteChanged();
            LoadFolderCommand.NotifyCanExecuteChanged();
            NotifyCommands();
        }
    }

    private void NotifyCommands()
    {
        ClearCommand.NotifyCanExecuteChanged();
        ClearFiltersCommand.NotifyCanExecuteChanged();
        LoadPhotosCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        ExportAsCommand.NotifyCanExecuteChanged();
    }

    public sealed record ScopeOption(StudentAccessScope? Scope, string Label);
    public sealed record CodeFilter(bool? HasPassword, string Label);

    public sealed class DisplayRow(int number, StudentAccessEntry entry, bool showPassword) : ObservableObject
    {
        private readonly string _rawPassword = entry.Password;
        private bool _isPasswordVisible = showPassword;

        public int Number { get; } = number;
        public string Code { get; } = entry.Code;
        public string Name { get; } = entry.Name;
        public string Gender { get; } = entry.Gender;
        public bool IsMale { get; } = entry.Gender is "ذكر" or "M" or "m";
        public bool IsFemale { get; } = entry.Gender is "أنثى" or "انثى" or "F" or "f";
        public string GenderLabel => IsMale ? "ذكر" : IsFemale ? "أنثى" : Gender;
        public string BirthDate { get; } = entry.BirthDate;
        public string Section { get; } = entry.Scope.Section;
        public string Username { get; } = entry.Username;
        public bool HasPassword => _rawPassword.Length > 0;

        public bool IsPasswordVisible
        {
            get => _isPasswordVisible;
            set
            {
                if (SetProperty(ref _isPasswordVisible, value))
                {
                    OnPropertyChanged(nameof(Password));
                    OnPropertyChanged(nameof(TogglePasswordTooltip));
                }
            }
        }

        public string Password => StudentAccessReport.PasswordText(_rawPassword, IsPasswordVisible);
        public string TogglePasswordTooltip => IsPasswordVisible ? "إخفاء كلمة المرور" : "إظهار كلمة المرور";
    }
}
