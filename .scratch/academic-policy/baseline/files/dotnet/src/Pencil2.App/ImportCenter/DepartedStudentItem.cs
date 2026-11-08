// Departed student item for review after student list imports (Phase C.2).
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.Domain.Students;

namespace Pencil2.App.ImportCenter;

public sealed class DepartedStudentItem : ObservableObject
{
    private string _selectedStatus = StudentStatusCodes.Dropout;
    private bool _isSelected = true;

    public DepartedStudentItem(long id, string code, string fullName, string? section)
    {
        Id = id;
        Code = code;
        FullName = fullName;
        Section = section;
    }

    public long Id { get; }
    public string Code { get; }
    public string FullName { get; }
    public string? Section { get; }

    public string SelectedStatus
    {
        get => _selectedStatus;
        set => SetProperty(ref _selectedStatus, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
