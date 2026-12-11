using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Correspondence;
using Pencil2.App.Services;
using Pencil2.App.Correspondence.Views;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestSupport;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.UI.Controls;
using Pencil2.UI.Theming;
using Xunit;
using static Pencil2.App.Correspondence.SchoolFileCorrespondenceViewModel;

namespace Pencil2.App.Tests.Correspondence;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class SchoolFileCorrespondenceViewTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task ReissuingChangesTheSelectedVersionOnlyAfterCommit(bool dispatched, bool refuseCommit, bool renew)
    {
        const string year = "2026/2027";
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        var context = new SessionContext();
        context.SignIn(new SessionUser(1, "admin", null, "admin"));
        using var session = new AppSession(context, _ => Task.FromResult<IReadOnlyList<string>>([]), clock: clock);
        await session.InitializeAfterLoginAsync();
        await session.SetActiveSchoolYearAsync(year);
        var transfer = SampleTransfer(1, "M123", "يونس", "العماري", true, "المؤسسة الأصلية", "1APIC-5");
        var original = new SchoolFileLetter
        {
            Id = 10, TransferId = 1, BatchId = Guid.NewGuid(), Reference = "OLD",
            StudentCode = transfer.Transfer.StudentCode, StudentName = transfer.FullName, RecipientSchool = transfer.OtherSchool,
            LetterDate = new DateOnly(2026, 12, 6), DispatchedOn = dispatched ? new DateOnly(2026, 12, 7) : null,
        };
        var store = new CorrectionStore(transfer, original, refuseCommit);
        var actor = TestActorProvider.Admin();
        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var errors = new RecordingErrorSink();
        var service = new SchoolFileCorrespondenceService(store, store, store, actor, guard);
        using var vm = new RequestSchoolFileViewModel(service, session, null!, null!, null!, clock, errors);

        await vm.ActivateAsync();
        SchoolFileQueueRow row = Assert.Single(vm.Rows);
        if (renew)
        {
            vm.SetSelection([row]);
            Assert.True(vm.RenewCommand.CanExecute(null));
            Assert.False(vm.PrepareCommand.CanExecute(null));
            vm.Reference = "NEW";
            await vm.RenewCommand.ExecuteAsync(null);
        }
        else
        {
            vm.OpenTransferHistoryCommand.Execute(row);
            Assert.Equal(dispatched, vm.CorrectionActionLabel.Contains("بعد الإرسال", StringComparison.Ordinal));
            vm.BeginCorrectionCommand.Execute(null);
            vm.CorrectionReference = "NEW";
            await vm.SaveCorrectionCommand.ExecuteAsync(null);
        }

        Assert.Empty(errors.Reported);
        Assert.Equal(refuseCommit, vm.IsCorrecting);
        Assert.Equal(refuseCommit ? "OLD" : "NEW", vm.HistorySelection?.Reference);
        Assert.Equal(refuseCommit ? 1 : 2, vm.History.Count);
        Assert.Equal(refuseCommit, original.IsAuthoritative);
        Assert.Equal(dispatched ? new DateOnly(2026, 12, 7) : null, original.DispatchedOn);
        if (!refuseCommit)
        {
            Assert.Equal(renew ? SchoolFileLetterIssuanceKind.Renewal : SchoolFileLetterIssuanceKind.Correction,
                vm.HistorySelection?.IssuanceKind);
            vm.SelectedHistoryRow = Assert.Single(vm.HistoryRows, row => row.Letter.Id == original.Id);
            Assert.False(vm.PrintCommand.CanExecute(null));
            Assert.False(vm.SaveDispatchCommand.CanExecute(null));
            Assert.False(vm.SaveReceiptCommand.CanExecute(null));
        }
    }

    [Fact]
    public async Task ReviewingAmbiguousHistoryRequiresSelectingAndAdoptingTheLetter()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
        var context = new SessionContext();
        context.SignIn(new SessionUser(1, "admin", null, "admin"));
        using var session = new AppSession(context, _ => Task.FromResult<IReadOnlyList<string>>([]), clock: clock);
        await session.InitializeAfterLoginAsync();
        await session.SetActiveSchoolYearAsync("2026/2027");
        var transfer = SampleTransfer(1, "M123", "يونس", "العماري", true, "المؤسسة الأصلية", "1APIC-5");
        var letter = new SchoolFileLetter { Id = 12, TransferId = 1, Reference = "R-19", IsAuthoritative = false };
        var store = new CorrectionStore(transfer, letter, false);
        var actor = TestActorProvider.Admin();
        var service = new SchoolFileCorrespondenceService(store, store, store, actor,
            new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock));
        var errors = new RecordingErrorSink();
        using var vm = new RequestSchoolFileViewModel(service, session, null!, null!, null!, clock, errors);
        await vm.ActivateAsync();
        Assert.False(vm.AdoptVersionCommand.CanExecute(null));
        vm.OpenTransferHistoryCommand.Execute(Assert.Single(vm.Rows));
        Assert.False(letter.IsAuthoritative);
        Assert.Contains(letter.Reference, vm.AdoptVersionLabel, StringComparison.Ordinal);
        Assert.True(vm.AdoptVersionCommand.CanExecute(null));
        await vm.AdoptVersionCommand.ExecuteAsync(null);
        Assert.Empty(errors.Reported);
        Assert.True(letter.IsAuthoritative);
        Assert.False(vm.AdoptVersionCommand.CanExecute(null));
        Assert.True(vm.PrintCommand.CanExecute(null));
    }

    private sealed class CorrectionStore(StudentTransferRow transfer, SchoolFileLetter original, bool refuseCommit)
        : ISchoolFileLetterStore, IStudentTransferStore, IUnitOfWork
    {
        private SchoolFileLetter? _successor;
        public Task<bool> AdoptUnresolvedAsync(SchoolFileLetterScope scope, int letterId, DateTime expectedUpdatedAt, CancellationToken ct)
        {
            Assert.Equal(original.Id, letterId);
            original.IsAuthoritative = true;
            return Task.FromResult(true);
        }

        public Task<SchoolFileCorrectionResult> CommitCorrectionAsync(
            SchoolFileLetterScope scope, int letterId, DateTime expectedUpdatedAt, SchoolFileLetter successor, CancellationToken ct)
        {
            if (refuseCommit)
            {
                return Task.FromResult(new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.Conflict, letterId, null, null));
            }

            original.IsAuthoritative = false;
            successor.Id = original.Id + 1;
            successor.SupersedesLetterId = original.Id;
            successor.IssuanceKind = SchoolFileLetterIssuanceKind.Correction;
            _successor = successor;
            return Task.FromResult(new SchoolFileCorrectionResult(SchoolFileCorrectionStatus.Saved, successor.Id, successor.BatchId, original.Id));
        }

        public Task<IReadOnlyList<SchoolFileLetter>> ListAsync(SchoolFileLetterScope scope, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SchoolFileLetter>>(_successor is null ? [original] : [_successor, original]);
        public Task<IReadOnlyList<StudentTransferRow>> ListAsync(string year, string cycle, MovementType direction, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StudentTransferRow>>([transfer]);
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => work(ct);
        public Task InsertAsync(SchoolFileLetterScope scope, IReadOnlyList<SchoolFileLetter> letters, CancellationToken ct)
        {
            _successor = Assert.Single(letters);
            _successor.Id = original.Id + 1;
            return Task.CompletedTask;
        }
        public Task RetireAuthoritativeAsync(SchoolFileLetterScope scope, IReadOnlyList<int> letterIds, CancellationToken ct)
        {
            original.IsAuthoritative = false;
            return Task.CompletedTask;
        }
        public Task RecordDispatchAsync(SchoolFileLetterScope scope, Guid batchId, string reference, DateOnly dispatchDate, CancellationToken ct) => throw new NotSupportedException();
        public Task RecordReceiptAsync(SchoolFileLetterScope scope, int letterId, string? reference, DateOnly receiptDate, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> SaveAsync(IReadOnlyList<StudentTransfer> transfers, string year, string cycle, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> SaveDocumentsAsync(int id, string year, string cycle, StudentTransferDocuments documents, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> LinkPendingAsync(string year, string cycle, MovementType direction, CancellationToken ct) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(true, "طلب ملف مدرسي", "لائحة الوافدين")]
    [InlineData(false, "إرسال ملف مدرسي", "لائحة المغادرين")]
    public void CorrespondenceViewRendersSplitIdentityColumnsInBothThemes(
        bool isRequest, string expectedTitle, string expectedTransfersLabel) =>
        InBothThemes(() =>
        {
            var preparedLetter = new SchoolFileLetter
            {
                Id = 10,
                TransferId = 1,
                BatchId = Guid.NewGuid(),
                Reference = "55",
                LetterDate = new DateOnly(2026, 12, 6),
                RecipientSchool = "إعدادية المهدي بن بركة",
                StudentCode = "G181093016",
                StudentName = "عبدالرحيم القادري",
                Section = "",
            };
            var preparedRow = new SchoolFileQueueRow(
                SampleTransfer(1, "G181093016", "عبدالرحيم", "القادري", isRequest, "إعدادية المهدي بن بركة", ""),
                preparedLetter,
                1);
            var unpreparedRow = new SchoolFileQueueRow(
                SampleTransfer(2, "G208106133", "يونس", "العماري", isRequest, "الثانوية الإعدادية أحمد أمين", "1APIC-5"),
                null,
                0);
            var historyRow = new SchoolFileHistoryRow(new SchoolFileLetter
            {
                Id = 11,
                TransferId = 2,
                BatchId = Guid.NewGuid(),
                Reference = "56",
                LetterDate = new DateOnly(2026, 12, 6),
                DispatchedOn = new DateOnly(2026, 12, 7),
                ReceivedOn = isRequest ? new DateOnly(2026, 12, 8) : null,
                RecipientSchool = "الثانوية الإعدادية أحمد أمين",
                StudentCode = "G208106133",
                StudentName = "يونس العماري",
                Section = "1APIC-5",
            }, 3)
            {
                VersionLabel = "إصدار أول",
                AuthorityLabel = "نسخة سابقة",
            };

            var state = new CorrespondenceViewState(isRequest, [preparedRow, unpreparedRow], [historyRow]);
            var view = new SchoolFileCorrespondenceView { DataContext = state };
            var window = new Window
            {
                Content = view,
                Width = 1280,
                Height = 800,
                ShowInTaskbar = false,
                Style = (Style)global::System.Windows.Application.Current.FindResource("Ui.Window"),
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                PageScaffold scaffold = Assert.Single(FindVisualChildren<PageScaffold>(view));
                Assert.Equal(FlowDirection.RightToLeft, view.FlowDirection);
                Assert.Equal(expectedTitle, scaffold.Title);
                Assert.Equal("سنة البيانات: 2026/2027", scaffold.Badge);
                Assert.Null(scaffold.Filters);

                Assert.Contains(
                    FindVisualChildren<Button>(view),
                    button => AutomationProperties.GetName(button) == expectedTransfersLabel);

                DataGrid queueGrid = Assert.IsType<DataGrid>(view.FindName("QueueGrid"));
                Border selectionBar = Assert.IsType<Border>(view.FindName("SelectionActionBar"));
                Assert.Equal(Visibility.Collapsed, selectionBar.Visibility);
                Assert.Equal(3, queueGrid.FrozenColumnCount);
                Assert.Equal(["رمز مسار", "الاسم الكامل", "القسم", "المؤسسة", "المديرية", "الأكاديمية",
                    "الحالة", "رقم المراسلة", "تاريخ المراسلة", "السجل"],
                    queueGrid.Columns.Skip(1).Select(c => c.Header?.ToString()));
                Assert.Contains(FindVisualChildren<TextBlock>(queueGrid), tb => tb.Text == "جاهزة للإرسال");
                Assert.Contains(FindVisualChildren<TextBlock>(queueGrid), tb => tb.Text == "دون مراسلة");
                Assert.Contains(FindVisualChildren<TextBlock>(queueGrid), tb => tb.Text == "1APIC-5");
                Assert.Contains(FindVisualChildren<TextBlock>(queueGrid), tb => tb.Text == "55");
                Button openHistory = Assert.Single(FindVisualChildren<Button>(queueGrid),
                    button => button.IsVisible && new ButtonAutomationPeer(button).GetName() == state.OpenTransferHistoryLabel);
                Assert.True(openHistory.Focusable);

                state.SelectCount(3);
                window.UpdateLayout();

                Assert.Equal(Visibility.Visible, selectionBar.Visibility);
                double barBottom = selectionBar.TranslatePoint(new Point(0, selectionBar.ActualHeight), view).Y;
                double gridTop = queueGrid.TranslatePoint(new Point(), view).Y;
                Assert.True(barBottom <= gridTop + 1,
                    $"Expected SelectionActionBar bottom ({barBottom:0.#}) to appear directly above QueueGrid top ({gridTop:0.#}).");
                Assert.Contains(FindVisualChildren<TextBlock>(selectionBar), tb => tb.Text == "3 ملفات محددة");
                TextBox refBox = Assert.Single(FindVisualChildren<TextBox>(selectionBar),
                    tb => AutomationProperties.GetName(tb) == "رقم المراسلة");
                Assert.True(refBox.IsVisible);
                TextBox incomingBox = Assert.Single(FindVisualChildren<TextBox>(selectionBar),
                    tb => AutomationProperties.GetName(tb) == "رقم الطلب الوارد");
                Assert.Equal(!isRequest, incomingBox.IsVisible);
                Button renewButton = Assert.Single(FindVisualChildren<Button>(selectionBar),
                    b => AutomationProperties.GetName(b) == "تجديد الطلب");
                Assert.Equal(isRequest, renewButton.IsVisible);
                Button firstIssue = Assert.Single(FindVisualChildren<Button>(selectionBar),
                    button => AutomationProperties.GetName(button) == state.FirstIssueLabel);
                Assert.Equal(!isRequest, firstIssue.IsVisible);

                state.ShowHistory();
                window.UpdateLayout();

                DataGrid historyGrid = Assert.IsType<DataGrid>(view.FindName("HistoryGrid"));
                Assert.Equal(2, historyGrid.FrozenColumnCount);
                Assert.Equal(["رمز مسار", "الاسم الكامل", "القسم", "رقم المراسلة", "تاريخ المراسلة", "المؤسسة",
                    "المديرية", "الأكاديمية", "عدد الملفات", "نوع الإصدار", "اعتماد النسخة", "المرجع السابق",
                    "رقم الطلب الوارد", "تاريخ الطلب الوارد", "مرجع الإرسال", "تاريخ الإرسال", "مرجع التوصل",
                    "تاريخ التوصل", "الحالة"], historyGrid.Columns.Select(c => c.Header?.ToString()));
                Assert.Contains(FindVisualChildren<TextBlock>(historyGrid), tb => tb.Text == "56");
                Assert.Contains(FindVisualChildren<TextBlock>(historyGrid), tb => tb.Text == "3");
                Assert.Contains(FindVisualChildren<TextBlock>(historyGrid), tb => tb.Text == "07/12/2026");
                Assert.Contains(FindVisualChildren<TextBlock>(historyGrid), tb => tb.Text == historyRow.AuthorityLabel);
                Assert.Contains(FindVisualChildren<TextBlock>(historyGrid), tb => tb.Text == historyRow.VersionLabel && tb.IsVisible);
                Assert.Equal(isRequest, FindVisualChildren<TextBlock>(historyGrid).Any(tb => tb.IsVisible && tb.Text == "08/12/2026"));
            }
            finally
            {
                window.Close();
            }
        });

    private static StudentTransferRow SampleTransfer(
        int id, string code, string given, string family, bool isRequest, string otherSchool, string section) =>
        new(
            new StudentTransfer
            {
                Id = id,
                StudentCode = code,
                GivenName = given,
                FamilyName = family,
                Direction = isRequest ? MovementType.Arrival : MovementType.Departure,
                TransferDate = new DateOnly(2026, 9, 16),
                TransferType = "تحويل فردي",
                OriginSchool = isRequest ? otherSchool : "مؤسستنا",
                ReceivingSchool = isRequest ? "مؤسستنا" : otherSchool,
                OtherDirectorate = "إقليم: الصويرة",
                Level = "الأولى إعدادي مسار دولي",
                SchoolYear = "2026/2027",
            },
            section,
            "M");

    private static void InBothThemes(Action body)
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-corr-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(path);
                try
                {
                    foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        themes.SetTheme(theme);
                        body();
                    }
                }
                finally
                {
                    themes.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(Visual root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            if (child is Visual childVisual)
            {
                foreach (T nested in FindVisualChildren<T>(childVisual))
                {
                    yield return nested;
                }
            }
        }
    }

    private sealed class CorrespondenceViewState(
        bool isRequest,
        IReadOnlyList<SchoolFileQueueRow> rows,
        IReadOnlyList<SchoolFileHistoryRow> historyRows) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public bool IsRequest => isRequest;
        public bool IsSend => !isRequest;
        public string Title => isRequest ? "طلب ملف مدرسي" : "إرسال ملف مدرسي";
        public string Subtitle => isRequest ? "طلب ملفات التلاميذ الوافدين وتتبع التوصل بها." : "إعداد مراسلات إرسال ملفات التلاميذ المغادرين وتسجيل إرسالها.";
        public string RecipientLabel => isRequest ? "المؤسسة الأصلية" : "مؤسسة الاستقبال";
        public string TransfersLabel => isRequest ? "لائحة الوافدين" : "لائحة المغادرين";
        public string SchoolYear { get; } = "2026/2027";
        public string Search { get; set; } = "";
        public QueueState State { get; set; }
        public TransferInstitutionOption InstitutionFilter { get; set; } = TransferInstitutionOption.All;
        public IReadOnlyList<TransferInstitutionOption> Institutions { get; } = [TransferInstitutionOption.All];
        public IReadOnlyList<StateOption> StateOptions { get; } = [new(QueueState.All, "كل الحالات")];
        public int ActiveTab { get; set; }
        public IReadOnlyList<SchoolFileQueueRow> Rows => rows;
        public SchoolFileQueueRow? ActiveQueueRow { get; set; }
        public IReadOnlyList<SchoolFileHistoryRow> HistoryRows => historyRows;
        public SchoolFileHistoryRow? SelectedHistoryRow { get; set; }
        public bool AreAllRowsSelected { get; set; }
        public bool IsBusy { get; }
        public bool IsEmpty => rows.Count == 0;
        public bool IsHistoryEmpty => historyRows.Count == 0;
        public bool CanEdit { get; } = true;
        public bool HasSelection => SelectedCount > 0;
        public bool CanPrepare => !isRequest;
        public bool CanRenew => isRequest;
        public string FirstIssueLabel { get; } = "إصدار المراسلة الأولى";
        public string OpenTransferHistoryLabel { get; } = "عرض سجل النسخ";
        public bool ShowHeaderPreview => !HasSelection;
        public bool ShowComposer => CanPrepare || CanRenew;
        public bool ShowIncomingRequestFields => IsSend && ShowComposer;
        public bool HasLetter { get; }
        public bool HasActiveFilters { get; }
        public string Message { get; } = "";
        public string QueueEmptyText { get; } = "";
        public string SelectionLabel { get; } = "";
        public string ShortSelectionLabel => $"{SelectedCount} ملفات محددة";
        public string TrackingLabel { get; } = "";
        public string Reference { get; set; } = "";
        public DateTime? LetterDate { get; set; }
        public string IncomingReference { get; set; } = "";
        public DateTime? IncomingDate { get; set; }
        public int ShownCount => rows.Count;
        public int TotalCount => rows.Count;
        public int UnpreparedCount => rows.Count(r => r.Status == QueueState.Unprepared);
        public int PreparedCount => rows.Count(r => r.Status == QueueState.Prepared);
        public int SentCount => rows.Count(r => r.Status == QueueState.Sent);
        public int ReceivedCount => rows.Count(r => r.Status == QueueState.Received);
        public int SelectedCount { get; private set; }

        public void SelectCount(int count)
        {
            SelectedCount = count;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedCount)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSelection)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowHeaderPreview)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShortSelectionLabel)));
        }

        public void ShowHistory()
        {
            ActiveTab = 1;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveTab)));
        }
    }
}
