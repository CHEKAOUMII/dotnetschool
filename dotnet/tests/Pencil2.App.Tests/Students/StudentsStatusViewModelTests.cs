using Pencil2.App.Students;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Students;

/// <summary>M15: the status grid selection must feed the bulk command.</summary>
public sealed class StudentsStatusViewModelTests
{
    private static StudentWithStatus Row(long id) => new(
        new StudentDto(
            id, "S" + id.ToString(System.Globalization.CultureInfo.InvariantCulture), "Student",
            null, null, string.Empty, null, null, string.Empty, string.Empty,
            "2025/2026", "active", string.Empty, CycleCodes.Collegial),
        null,
        null);

    private static StudentsStatusViewModel ViewModel() =>
        new(null!, null!, null!, null!, null!);

    [Fact]
    public void SetSelectedRowsPopulatesIdsAndEnablesTheBulkCommand()
    {
        StudentsStatusViewModel vm = ViewModel();
        Assert.False(vm.ApplyStatusCommand.CanExecute(null));

        vm.SetSelectedRows([Row(42), Row(7)]);

        Assert.Equal([42L, 7L], vm.SelectedIds);
        Assert.True(vm.ApplyStatusCommand.CanExecute(null));
    }

    [Fact]
    public void ClearingTheSelectionDisablesTheBulkCommand()
    {
        StudentsStatusViewModel vm = ViewModel();
        vm.SetSelectedRows([Row(42)]);

        vm.SetSelectedRows([]);

        Assert.Empty(vm.SelectedIds);
        Assert.False(vm.ApplyStatusCommand.CanExecute(null));
    }
}
