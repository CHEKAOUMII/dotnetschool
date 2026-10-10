// Card view model for each import data type (students, teachers, timetable, grades, absences).
// Implements order, prerequisites, status badges, and record counters.
using Pencil2.App.Timetable;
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
    private string? _disabledReason;
    private bool _isSelected;

    public ImportTypeCardViewModel(
        ImportKind kind,
        int order,
        string title,
        string description,
        string iconKey,
        string fileFilter)
    {
        Kind = kind;
        Order = order;
        Title = title;
        Description = description;
        IconKey = iconKey;
        FileFilter = fileFilter;
    }

    public ImportKind Kind { get; }
    public int Order { get; }
    public string Title { get; }
    public string Description { get; }
    public string IconKey { get; }
    public string FileFilter { get; }

    public ImportCardStatus Status
    {
        get => _status;
        set
        {
            if (Set(ref _status, value))
            {
                RaisePropertyChanged(nameof(StatusKey));
            }
        }
    }

    public string StatusKey => Status switch
    {
        ImportCardStatus.Imported => "Import_Status_Imported",
        ImportCardStatus.NeedsAttention => "Import_Status_NeedsAttention",
        _ => "Import_Status_NotImported"
    };

    public int RecordCount
    {
        get => _recordCount;
        set => Set(ref _recordCount, value);
    }

    public DateTime? LastImportDate
    {
        get => _lastImportDate;
        set => Set(ref _lastImportDate, value);
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => Set(ref _isEnabled, value);
    }

    public string? DisabledReason
    {
        get => _disabledReason;
        set => Set(ref _disabledReason, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }
}
