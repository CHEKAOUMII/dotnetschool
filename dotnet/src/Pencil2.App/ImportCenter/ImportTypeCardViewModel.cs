// Card view model for each import data type (students, teachers, timetable, grades, absences).
// Implements order, prerequisites, status badges, and record counters.
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.App.Services;
using Pencil2.Application.ImportCenter;

namespace Pencil2.App.ImportCenter;

public enum ImportCardStatus
{
    NotImported,
    Imported,
    NeedsAttention
}

public sealed class ImportTypeCardViewModel : ObservableObject
{
    private ImportCardStatus _status = ImportCardStatus.NotImported;
    private int _recordCount;
    private DateTime? _lastImportDate;
    private bool _isEnabled = true;
    private bool _isVisible = true;
    private string? _disabledReason;
    private bool _isSelected;
    private string _recordCountLabel;
    private string? _displayText;
    private readonly ILocalizer? _localizer;

    public ImportTypeCardViewModel(
        ImportKind? kind,
        int order,
        string title,
        string description,
        string iconKey,
        string fileFilter,
        ILocalizer? localizer = null,
        string? recordCountLabel = null,
        bool showStatus = false,
        string? displayText = null,
        bool isStudentAccessCodes = false)
    {
        Kind = kind;
        Order = order;
        Title = title;
        Description = description;
        IconKey = iconKey;
        FileFilter = fileFilter;
        _localizer = localizer;
        _recordCountLabel = string.IsNullOrWhiteSpace(recordCountLabel) ? "مسجل" : recordCountLabel;
        ShowStatus = showStatus;
        _displayText = displayText;
        IsStudentAccessCodes = isStudentAccessCodes;
    }

    /// <summary>
    /// Import pipeline kind, or null for the desktop-local student access
    /// codes card, which reads Massar workbooks on this machine and hands the
    /// result to its page instead of importing into the database.
    /// </summary>
    public ImportKind? Kind { get; }

    /// <summary>True for the local-only student access codes card (no pipeline kind).</summary>
    public bool IsStudentAccessCodes { get; }
    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }

    public int Order { get; }
    public string Title { get; }
    public string Description { get; }
    public string IconKey { get; }
    public string FileFilter { get; }

    /// <summary>Unit shown next to <see cref="RecordCount"/> (e.g. marks for Grades).</summary>
    public string RecordCountLabel
    {
        get => _recordCountLabel;
        set => SetProperty(ref _recordCountLabel, value);
    }

    /// <summary>When set, overrides the numeric record count display on the card chip.</summary>
    public string? DisplayText
    {
        get => _displayText;
        set
        {
            if (SetProperty(ref _displayText, value))
            {
                OnPropertyChanged(nameof(HasDisplayText));
            }
        }
    }

    public bool HasDisplayText => !string.IsNullOrEmpty(DisplayText);

    /// <summary>R11.3 shows the status badge on the Grades card only.</summary>
    public bool ShowStatus { get; }

    public ImportCardStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusKey));
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string StatusKey => Status switch
    {
        ImportCardStatus.Imported => "Import_Status_Imported",
        ImportCardStatus.NeedsAttention => "Import_Status_NeedsAttention",
        _ => "Import_Status_NotImported"
    };

    public string StatusText => _localizer?.GetString(StatusKey) ?? StatusKey;

    public int RecordCount
    {
        get => _recordCount;
        set => SetProperty(ref _recordCount, value);
    }

    public DateTime? LastImportDate
    {
        get => _lastImportDate;
        set => SetProperty(ref _lastImportDate, value);
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }

    public string? DisabledReason
    {
        get => _disabledReason;
        set => SetProperty(ref _disabledReason, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
