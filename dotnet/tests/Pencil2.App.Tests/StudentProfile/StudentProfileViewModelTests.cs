using Pencil2.App.Common.Mvvm;
using Pencil2.App.StudentProfile;
using Pencil2.Application.Profile;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

/// <summary>M18: navigation sets the profile key fields after the view is bound.</summary>
public sealed class StudentProfileViewModelTests
{
    private sealed class EmptyProfileRepository : IProfileRepository
    {
        public IReadOnlyList<ProfileTabRow> ListTabs(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Array.Empty<ProfileTabRow>();

        public bool SaveTab(
            string studentCode, string schoolYear, string cycleCode, string tabKey,
            string sanitizedDataJson, string? updatedBy, CancellationToken ct = default) => true;

        public void SaveRiskSnapshot(
            string studentCode, string schoolYear, long? riskScore, string? riskLevel,
            string? updatedBy, CancellationToken ct = default)
        {
        }
    }

    private sealed class StubErrors : ICommandErrorSink
    {
        public void Report(Exception exception)
        {
        }
    }

    [Fact]
    public void KeyFieldsRaisePropertyChangedWhenNavigationSetsThem()
    {
        var vm = new StudentProfileViewModel(
            new ProfileTabService(new EmptyProfileRepository(), TestActorProvider.Admin()),
            new StubErrors());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.StudentCode = "S0001";
        vm.SchoolYear = "2025/2026";
        vm.CycleCode = "secondary_collegial";

        Assert.Equal(["StudentCode", "SchoolYear", "CycleCode"], changed);
        Assert.Equal("S0001", vm.StudentCode);
    }
}
