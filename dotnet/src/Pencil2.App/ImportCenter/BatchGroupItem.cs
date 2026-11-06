// One (year, cycle) group of a Grades batch (design §8). The active group is the
// one matching the session; every other group gets its own switch banner.
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.App.Services;

namespace Pencil2.App.ImportCenter;

public sealed class BatchGroupItem : ObservableObject
{
    private readonly ILocalizer _localizer;
    private string _cycleLabelAr;
    private bool _isActive;
    private bool _canSwitch;
    private string _studentsNote = string.Empty;
    private string _notAllowedText = string.Empty;

    public BatchGroupItem(
        string groupKey,
        string schoolYear,
        string cycleCode,
        string cycleLabelAr,
        IReadOnlyList<BatchFileItem> files,
        ILocalizer localizer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(groupKey);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(localizer);

        GroupKey = groupKey;
        SchoolYear = schoolYear;
        CycleCode = cycleCode;
        _cycleLabelAr = cycleLabelAr;
        Files = files;
        _localizer = localizer;
    }

    public string GroupKey { get; }
    public string SchoolYear { get; }
    public string CycleCode { get; }
    public IReadOnlyList<BatchFileItem> Files { get; }

    public string CycleLabelAr
    {
        get => _cycleLabelAr;
        set
        {
            if (SetProperty(ref _cycleLabelAr, value))
            {
                OnPropertyChanged(nameof(TargetText));
                OnPropertyChanged(nameof(SwitchButtonText));
            }
        }
    }

    public int FileCount => Files.Count;

    public string FilesText => _localizer.GetString("Import_Batch_GroupFiles", FileCount);

    /// <summary>Files that can actually be imported (duplicates are already superseded).</summary>
    public int ImportableCount => Files.Count(file => file.Status != BatchFileStatus.Duplicate);

    public bool IsKnownCycle => CycleCode.Length > 0;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (SetProperty(ref _isActive, value))
            {
                OnPropertyChanged(nameof(IsBannerVisible));
                OnPropertyChanged(nameof(IsSwitchButtonVisible));
                OnPropertyChanged(nameof(IsSwitchNotAllowed));
            }
        }
    }

    public bool CanSwitch
    {
        get => _canSwitch;
        set
        {
            if (SetProperty(ref _canSwitch, value))
            {
                OnPropertyChanged(nameof(IsSwitchButtonVisible));
                OnPropertyChanged(nameof(IsSwitchNotAllowed));
            }
        }
    }

    public string StudentsNote
    {
        get => _studentsNote;
        set
        {
            if (SetProperty(ref _studentsNote, value))
            {
                OnPropertyChanged(nameof(HasStudentsNote));
            }
        }
    }

    public string NotAllowedText
    {
        get => _notAllowedText;
        set
        {
            if (SetProperty(ref _notAllowedText, value))
            {
                OnPropertyChanged(nameof(IsSwitchNotAllowed));
            }
        }
    }

    public bool HasStudentsNote => StudentsNote.Length > 0;

    public string TargetText
    {
        get
        {
            string label = string.IsNullOrWhiteSpace(CycleLabelAr) ? CycleCode : CycleLabelAr.Trim();
            return SchoolYear.Length == 0
                ? label
                : label.Length == 0
                    ? SchoolYear
                    : _localizer.GetString("Import_Switch_Target", SchoolYear, label);
        }
    }

    public string SwitchButtonText => _localizer.GetString("Import_Switch_Button", TargetText);

    public bool IsBannerVisible => !IsActive;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "WPF binding target")]
    public bool IsSwitchButtonVisible => false;

    public bool IsGuidanceVisible => IsBannerVisible && CanSwitch;

    public string HeaderGuidanceText => _localizer.GetString("Import_Switch_HeaderGuidance");

    public bool IsSwitchNotAllowed => IsBannerVisible && !CanSwitch && NotAllowedText.Length > 0;
}
