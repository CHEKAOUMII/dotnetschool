using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Session;
using Pencil2.App.ImportCenter;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

/// <summary>
/// Dialog lifecycle of the import center modal: it opens for enabled cards
/// (roster and non-roster alike), contextual entry opens it directly, and
/// close/reopen/reset behave the same regardless of the selected import
/// source (Massar, PPR, FET). The change-confirmation guard for PPR and FET
/// previews must keep blocking the commit while the dialog is open.
/// </summary>
public sealed class ImportDialogTests
{
    [Fact]
    public void ImportDialogStartsClosedAndIncomplete()
    {
        using TestHost host = new();
        using var vm = CreateViewModel(host);

        Assert.False(vm.IsImportDialogOpen);
        Assert.False(vm.IsImportComplete);
        Assert.False(vm.IsRosterReview);
    }

    [Theory]
    [InlineData(ImportKind.PprTeachers)]
    [InlineData(ImportKind.FetTimetable)]
    public async Task SelectCardOpensImportDialogForEnabledNonRosterCard(ImportKind kind)
    {
        using TestHost host = new();
        using var vm = CreateViewModel(host);
        ImportTypeCardViewModel card = vm.Cards.Single(c => c.Kind == kind);
        Assert.True(card.IsEnabled);
        Assert.False(vm.IsImportDialogOpen);

        Assert.True(vm.SelectCardCommand.CanExecute(card));
        vm.SelectCardCommand.Execute(card);
        await AwaitFetMappingsLoadAsync(vm);

        Assert.Same(card, vm.SelectedCard);
        Assert.True(vm.IsImportDialogOpen);
        Assert.False(vm.IsRosterReview);
        Assert.False(vm.IsImportComplete);
    }

    [Theory]
    [InlineData(ImportKind.PprTeachers)]
    [InlineData(ImportKind.FetTimetable)]
    public async Task ContextualEntryOpensImportDialogForEnabledNonRosterCard(ImportKind kind)
    {
        using TestHost host = new();
        using var vm = CreateViewModel(host);

        vm.SetNavigationParameter(kind);
        await AwaitFetMappingsLoadAsync(vm);

        Assert.True(vm.IsContextualImport);
        Assert.Equal(kind, vm.SelectedCard?.Kind);
        Assert.True(vm.IsImportDialogOpen);

        // Opening the import center from the menu selects the first card
        // without opening the dialog.
        vm.SetNavigationParameter(null);
        Assert.False(vm.IsContextualImport);
        Assert.Equal(ImportKind.MassarStudents, vm.SelectedCard?.Kind);
        Assert.False(vm.IsImportDialogOpen);
    }

    [Fact]
    public void ContextualEntryForDisabledCardDoesNotOpenImportDialog()
    {
        using TestHost host = new();
        using var vm = CreateViewModel(host);
        ImportTypeCardViewModel card = vm.Cards.Single(c => c.Kind == ImportKind.Orientation);
        Assert.False(card.IsEnabled);

        vm.SetNavigationParameter(ImportKind.Orientation);

        Assert.Equal(ImportKind.Orientation, vm.SelectedCard?.Kind);
        Assert.False(vm.IsImportDialogOpen);
        Assert.False(vm.OpenImportCommand.CanExecute(null));
    }

    [Fact]
    public void SelectCardCommandRejectsDisabledCardAndKeepsImportDialogClosed()
    {
        using TestHost host = new();
        using var vm = CreateViewModel(host);
        ImportTypeCardViewModel orientationCard = vm.Cards.Single(c => c.Kind == ImportKind.Orientation);
        Assert.False(orientationCard.IsEnabled);
        Assert.False(vm.IsImportDialogOpen);

        Assert.False(vm.SelectCardCommand.CanExecute(orientationCard));
        vm.SelectCardCommand.Execute(orientationCard);

        Assert.NotSame(orientationCard, vm.SelectedCard);
        Assert.False(vm.IsImportDialogOpen);
    }

    [Fact]
    public async Task ImportDialogCloseReopenPreservesPreviewAndResetReturnsToPicker()
    {
        using TestHost host = await CreateSignedInHostAsync();
        using var vm = CreateViewModel(host);
        await vm.RefreshStateAsync();

        ImportTypeCardViewModel card = vm.Cards.Single(c => c.Kind == ImportKind.PprTeachers);
        vm.SelectCardCommand.Execute(card);
        Assert.True(vm.IsImportDialogOpen);

        vm.FilePath = "teachers.xml";
        vm.SetPreviewForTesting(new ImportReviewReport(
            ImportKind.PprTeachers,
            "teachers.xml",
            1,
            1,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true), []);
        Assert.NotNull(vm.Review);
        Assert.False(vm.IsRosterReview);
        Assert.False(vm.IsImportComplete);

        // Closing only hides the dialog: the staged import preview survives
        // a reopen through OpenImportCommand.
        Assert.True(vm.CloseImportCommand.CanExecute(null));
        vm.CloseImportCommand.Execute(null);
        Assert.False(vm.IsImportDialogOpen);
        Assert.NotNull(vm.Review);

        Assert.True(vm.OpenImportCommand.CanExecute(null));
        vm.OpenImportCommand.Execute(null);
        Assert.True(vm.IsImportDialogOpen);
        Assert.Same(card, vm.SelectedCard);
        Assert.NotNull(vm.Review);

        // Reset discards the staged preview and returns to the picker state
        // while staying inside the dialog.
        Assert.True(vm.ResetImportCommand.CanExecute(null));
        vm.ResetImportCommand.Execute(null);
        Assert.Null(vm.Review);
        Assert.Equal(string.Empty, vm.FilePath);
        Assert.False(vm.ChangesConfirmed);
        Assert.False(vm.IsImportComplete);
        Assert.Null(vm.FailureMessage);
        Assert.True(vm.IsImportDialogOpen);

        vm.CloseImportCommand.Execute(null);
        Assert.False(vm.IsImportDialogOpen);
    }

    [Theory]
    [InlineData(ImportKind.PprTeachers)]
    [InlineData(ImportKind.FetTimetable)]
    public async Task ImportDialogPreviewKeepsChangeConfirmationGuard(ImportKind kind)
    {
        using TestHost host = await CreateSignedInHostAsync();
        using var vm = CreateViewModel(host);
        await vm.RefreshStateAsync();

        ImportTypeCardViewModel card = vm.Cards.Single(c => c.Kind == kind);
        Assert.True(card.IsEnabled);
        Assert.True(vm.SelectCardCommand.CanExecute(card));
        vm.SelectCardCommand.Execute(card);
        await AwaitFetMappingsLoadAsync(vm);
        Assert.True(vm.IsImportDialogOpen);

        vm.SetPreviewForTesting(ReviewRequiringConfirmation(kind), []);

        Assert.True(vm.IsSingleConfirmationVisible);
        Assert.False(vm.ChangesConfirmed);
        Assert.False(vm.CanCommit);
        Assert.True(vm.IsImportDialogOpen);
        Assert.False(vm.IsRosterReview);

        vm.ChangesConfirmed = true;

        Assert.True(vm.CanCommit);
    }

    [Fact]
    public async Task RosterCardOpensImportDialogAndIsRosterReviewOnlyForRosterPreview()
    {
        using TestHost host = await CreateSignedInHostAsync();
        using var vm = CreateViewModel(host);
        await vm.RefreshStateAsync();

        ImportTypeCardViewModel rosterCard = vm.Cards.Single(c => c.Kind == ImportKind.MassarStudents);
        vm.SelectCardCommand.Execute(rosterCard);
        Assert.True(vm.IsImportDialogOpen);
        Assert.False(vm.IsRosterReview);

        vm.SetPreviewForTesting(new ImportReviewReport(
            ImportKind.MassarStudents,
            "students.xlsx",
            1,
            1,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true), []);
        Assert.True(vm.IsRosterReview);
        Assert.True(vm.IsImportDialogOpen);

        ImportTypeCardViewModel pprCard = vm.Cards.Single(c => c.Kind == ImportKind.PprTeachers);
        vm.SelectCardCommand.Execute(pprCard);

        Assert.Equal(ImportKind.PprTeachers, vm.SelectedCard?.Kind);
        Assert.False(vm.IsRosterReview);
        Assert.True(vm.IsImportDialogOpen);
    }

    [Fact]
    public async Task CleanPreviewFollowedByCommitRejectExportAndRejectListUseActualResult()
    {
        using TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        using var vm = CreateViewModel(host);
        await vm.RefreshStateAsync();

        vm.SelectCardCommand.Execute(vm.Cards.Single(c => c.Kind == ImportKind.MassarStudents));
        Assert.True(vm.IsImportDialogOpen);
        vm.FilePath = "students.xlsx";

        // The handed-out preview is clean. The second row has no student
        // code, so the fresh validation inside the commit transaction (and
        // the committer's own guard) rejects it at persistence time: the
        // commit result, not this preview, is authoritative for rejects.
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = "G155049846",
                ["first_name"] = "يونس",
                ["family_name"] = "الرفاعي",
                ["gender"] = "ذكر",
                ["birth_date"] = "2009-06-03",
                ["section"] = "1APIC-1",
                ["level"] = "الأولى إعدادي مسار دولي",
                ["school_name"] = "الثانوية التأهيلية تالمست",
                ["schoolYear"] = "2026/2027",
            }),
            new(2, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = " ",
                ["first_name"] = "بدون",
                ["family_name"] = "رمز",
                ["section"] = "1APIC-1",
                ["level"] = "الأولى إعدادي مسار دولي",
                ["schoolYear"] = "2026/2027",
            }),
        };
        vm.SetPreviewForTesting(new ImportReviewReport(
            ImportKind.MassarStudents,
            "students.xlsx",
            TotalRows: 2,
            ValidRows: 2,
            Rejects: [],
            UnmappableCodes: [],
            CanCommit: true), rows);

        Assert.Empty(vm.Review!.Rejects);
        Assert.Equal(0, vm.ReportRejectCount);
        Assert.False(vm.ExportReportCommand.CanExecute(null));
        Assert.True(vm.CommitCommand.CanExecute(null));

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

        Assert.Equal("Import_Committed", vm.StatusKey);
        Assert.Null(vm.FailureMessage);
        // The preview record still has no rejects; every report surface must
        // already show the actual committed reject instead.
        Assert.Empty(vm.Review!.Rejects);
        Assert.Equal(1, vm.ReportRejectCount);
        RowReject reject = Assert.Single(vm.Rejects);
        Assert.Equal(2, reject.RowNumber);
        Assert.True(vm.ExportReportCommand.CanExecute(null));
        Assert.True(vm.CopyReportCommand.CanExecute(null));

        string path = Path.Combine(host.DataDir, "actual-rejects.csv");
        vm.SaveFilePicker = () => path;
        vm.ExportReportCommand.Execute(null);
        string csv = File.ReadAllText(path);
        Assert.Contains(reject.Code, csv);
        Assert.DoesNotContain("CYCLE_MISMATCH", csv);
    }

    private static ImportCenterViewModel CreateViewModel(TestHost host) =>
        (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

    private static async Task AwaitFetMappingsLoadAsync(ImportCenterViewModel vm)
    {
        if (vm.FetMappingsLoad is { } load)
        {
            await load.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    private static ImportReviewReport ReviewRequiringConfirmation(ImportKind kind) => kind switch
    {
        ImportKind.PprTeachers => new ImportReviewReport(
            ImportKind.PprTeachers,
            "teachers.xml",
            1,
            1,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true)
        {
            Warnings =
            [
                new RowReject(0, ImportErrorCodes.InstitutionCodeMismatch, "Institution does not match.")
            ]
        },
        ImportKind.FetTimetable => new ImportReviewReport(
            ImportKind.FetTimetable,
            "solved.fet",
            1,
            1,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true)
        {
            Warnings =
            [
                new RowReject(0, FetTimetableErrorCodes.ReplacesExisting, "Existing timetable will be replaced.")
            ]
        },
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported import kind."),
    };

    private const string Password = "Adm1n-passw0rd!";

    private static async Task<TestHost> CreateSignedInHostAsync()
    {
        TestHost host = new();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await host.Services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        await host.Services.GetRequiredService<AppSession>().InitializeAfterLoginAsync();
        host.Services.GetRequiredService<DatabaseLifecycle>().MarkOpen();
        return host;
    }
}
