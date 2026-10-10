using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.ImportCenter;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.ImportCenter;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

public sealed class ImportCenterViewModelTests
{
    [Fact]
    public void GuardAppCompositionRegistersConfiguredImportPipeline()
    {
        using TestHost host = new();
        var pipeline = host.Services.GetRequiredService<ImportPipeline>();

        Assert.NotNull(pipeline);
        Assert.NotEmpty(pipeline.Readers);
        Assert.NotEmpty(pipeline.Validators);
        Assert.NotEmpty(pipeline.Committers);

        // Verify all 3 essential format readers are present
        Assert.Contains(pipeline.Readers, r => r.CanRead("file.xlsx"));
        Assert.Contains(pipeline.Readers, r => r.CanRead("file.xls"));
        Assert.Contains(pipeline.Readers, r => r.CanRead("file.csv"));

        // Verify students validator and committer are present
        Assert.Contains(pipeline.Validators, v => v.Kind == ImportKind.MassarStudents);
        Assert.Contains(pipeline.Committers, c => c.Kind == ImportKind.MassarStudents);
    }

    [Fact]
    public void PageViewModelFactoryResolvesImportCenterViewModel()
    {
        using TestHost host = new();
        object vm = PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        Assert.NotNull(vm);
        var importVm = Assert.IsType<ImportCenterViewModel>(vm);
        Assert.Equal(7, importVm.Cards.Count);
    }

    [Fact]
    public void CardsCollectionHasExpectedOrderAndInitialStates()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        var studentsCard = vm.Cards.FirstOrDefault(c => c.Kind == ImportKind.MassarStudents);
        Assert.NotNull(studentsCard);
        Assert.Equal(1, studentsCard.Order);
        Assert.True(studentsCard.IsEnabled);

        var teachersCard = vm.Cards.FirstOrDefault(c => c.Kind == ImportKind.PprTeachers);
        Assert.NotNull(teachersCard);
        Assert.Equal(2, teachersCard.Order);
        Assert.False(teachersCard.IsEnabled);
        Assert.NotNull(teachersCard.DisabledReason);
    }

    [Fact]
    public void CardsWithoutACommitterAreDisabledWithAReason()
    {
        using TestHost host = new();
        var pipeline = host.Services.GetRequiredService<ImportPipeline>();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        foreach (var card in vm.Cards.Where(c => !pipeline.Committers.Any(x => x.Kind == c.Kind)))
        {
            Assert.False(card.IsEnabled);
            Assert.False(string.IsNullOrWhiteSpace(card.DisabledReason));
        }

        Assert.False(vm.Cards.Single(c => c.Kind == ImportKind.Grades).IsEnabled);
        Assert.False(vm.Cards.Single(c => c.Kind == ImportKind.Absences).IsEnabled);
    }

    [Fact]
    public void SelectionUpdatesCardIsSelectedFlag()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        var card1 = vm.Cards[0];
        var card2 = vm.Cards[1];

        vm.SelectedCard = card1;
        Assert.True(card1.IsSelected);
        Assert.False(card2.IsSelected);

        vm.SelectedCard = card2;
        Assert.False(card1.IsSelected);
        Assert.True(card2.IsSelected);
    }

    [Fact]
    public void StaleFileWarningRequiresAcknowledgmentBeforeCommit()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        // Initially no review, so CanCommit must be false
        Assert.False(vm.CanCommit);

        // Simulate stale file warning state
        vm.IsStaleFileWarningVisible = true;
        vm.AcknowledgeStaleFile = false;
        Assert.False(vm.CanCommit);

        vm.AcknowledgeStaleFile = true;
        // Still false because Review is null
        Assert.False(vm.CanCommit);
    }
}
