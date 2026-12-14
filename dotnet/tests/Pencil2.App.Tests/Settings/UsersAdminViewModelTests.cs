// ADR 0004 desktop user management: the real UsersAdminViewModel drives every
// account action through IUserAdminOperations with the loaded revision, a
// searchable Arabic-labelled directory, explicit-role reactivation, cleared
// passwords and a reload prompt on stale edits.
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Settings.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Settings;

public sealed class UsersAdminViewModelTests
{
    private static UserAdminDto Account(
        long id,
        string name,
        string fullName,
        string? email,
        string role,
        bool disabled = false,
        long revision = 1) =>
        new(id, name, fullName, email, role, disabled, MustChangePassword: false, "2026-09-01T08:00:00Z", revision);

    private static UsersAdminViewModel CreateVm(
        FakeUserAdminOperations service,
        FakePrompts prompts,
        IActorProvider? actor = null,
        SessionContext? sessionContext = null,
        Func<IReadOnlyDictionary<string, string>?>? labels = null) =>
        new(service, prompts, new RecordingErrorSink(),
            messages: null,
            actor: actor,
            pilotSession: null,
            sessionContext: sessionContext,
            roleLabelsProvider: labels);

    private static async Task ExecuteAsync(System.Windows.Input.ICommand command) =>
        await ((IAsyncRelayCommand)command).ExecuteAsync(null);

    [Fact]
    public async Task DraftsGuardNavigationAndCancelOnlyResetsSelectedAccount()
    {
        FakeUserAdminOperations service = new(Account(1, "staff", "المختص", null, Roles.Specialiste));
        FakePrompts prompts = new() { ConfirmResult = false };
        var vm = CreateVm(service, prompts);
        await ExecuteAsync(vm.LoadCommand);
        vm.Selected = Assert.Single(vm.Users);
        Assert.False(vm.IsDirty);
        vm.EditFullName = "تعديل";
        Assert.True(vm.IsDirty);
        Assert.False(vm.CanBrowse);
        await ExecuteAsync(vm.LoadCommand);
        await vm.ActivateAsync();
        Assert.Equal(1, service.ListCallCount);
        Assert.Equal("تعديل", vm.EditFullName);
        vm.NewUserName = "draft";
        await ExecuteAsync(vm.CancelActionsCommand);
        Assert.True(vm.CanBrowse);
        Assert.True(vm.IsDirty);
        vm.NewUserName = "";
        Assert.False(vm.IsDirty);
        vm.SelectedRole = Roles.Censeur;
        Assert.False(vm.CanBrowse);
        vm.CancelActions();
        vm.ResetPassword = "temp";
        Assert.False(vm.CanBrowse);
        vm.CancelActions();
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task PendingRefreshBlocksOtherCommandsUntilCompletion()
    {
        FakeUserAdminOperations service = new(Account(1, "staff", "المختص", null, Roles.Specialiste));
        var vm = CreateVm(service, new FakePrompts());
        await ExecuteAsync(vm.LoadCommand);
        vm.Selected = Assert.Single(vm.Users);
        var pending = new TaskCompletionSource<IReadOnlyList<UserAdminDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.PendingList = pending.Task;
        Task refresh = ExecuteAsync(vm.LoadCommand);
        Assert.False(vm.IsIdle);
        Assert.False(vm.CreateCommand.CanExecute(null));
        Assert.False(vm.DisableCommand.CanExecute(null));
        await ExecuteAsync(vm.DisableCommand);
        Assert.Null(service.LastSetDisabled);
        pending.SetResult([vm.Selected.Account]);
        await refresh;
        Assert.True(vm.IsIdle);
        Assert.True(vm.DisableCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeclinedOrFailedConflictReloadKeepsDraftWithoutSuccessToast(bool accept)
    {
        FakeUserAdminOperations service = new(Account(1, "staff", "المختص", null, Roles.Specialiste));
        FakePrompts prompts = new() { ConfirmResult = accept };
        RecordingErrorSink errors = new();
        UsersAdminViewModel vm = new(service, prompts, errors);
        await ExecuteAsync(vm.LoadCommand);
        vm.Selected = Assert.Single(vm.Users);
        vm.EditUserName = "draft";
        service.FailNextWriteWithConflict = true;
        if (accept)
        {
            service.PendingList = Task.FromException<IReadOnlyList<UserAdminDto>>(new TimeoutException());
        }

        await ExecuteAsync(vm.SaveProfileCommand);

        Assert.Equal(accept ? 2 : 1, service.ListCallCount);
        Assert.Equal(accept ? 1 : 0, errors.Reported.Count);
        Assert.Equal("draft", vm.EditUserName);
        Assert.True(vm.IsDirty);
        Assert.Empty(prompts.Toasts);
        Assert.True(vm.IsIdle);
    }

    [Fact]
    public async Task CurrentAccountCannotBeDisabledAndLoginTimeUsesLocalClock()
    {
        FakeUserAdminOperations service = new(
            Account(1, "boss", "المدير", null, Roles.Directeur),
            Account(2, "staff", "المختص", null, Roles.Specialiste) with { LastLoginAt = null });
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "boss", null, Roles.Directeur));
        var vm = CreateVm(service, new FakePrompts(), sessionContext: session);
        await ExecuteAsync(vm.LoadCommand);
        vm.Selected = vm.Users[0];
        Assert.False(vm.CanDisable);
        Assert.False(vm.DisableCommand.CanExecute(null));
        await vm.DisableAsync();
        Assert.Null(service.LastSetDisabled);
        var local = new DateTime(2026, 9, 1, 8, 0, 0, DateTimeKind.Utc).ToLocalTime();
        Assert.Equal(local.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), vm.Selected.LastLoginAt);
        vm.Selected = vm.Users[1];
        Assert.True(vm.CanDisable);
        Assert.Equal("—", vm.Selected.LastLoginAt);
    }

    [Fact]
    public async Task CreateTrimsInputStoresBlankEmailAsNullAndClearsPassword()
    {
        FakeUserAdminOperations service = new();
        FakePrompts prompts = new();
        UsersAdminViewModel vm = CreateVm(service, prompts);
        vm.NewFullName = "  المختص الجديد  ";
        vm.NewUserName = "  newuser  ";
        vm.NewEmail = "   ";
        vm.NewRole = Roles.Specialiste;
        vm.NewPassword = "TempPass123!";

        await ExecuteAsync(vm.CreateCommand);

        CreateUserRequest created = Assert.Single(service.Created);
        Assert.Equal("المختص الجديد", created.FullName);
        Assert.Equal("newuser", created.Name);
        Assert.Null(created.Email);
        Assert.Equal(Roles.Specialiste, created.Role);
        Assert.Equal("TempPass123!", created.Password);
        Assert.Equal(string.Empty, vm.NewPassword);
        Assert.Equal(string.Empty, vm.NewFullName);
        Assert.Null(vm.NewRole);
        Assert.Contains("تم إنشاء المستخدم", prompts.Toasts);
    }

    [Fact]
    public async Task CreateValidationBlocksMissingRoleAndShortPasswordWithoutCallingService()
    {
        FakeUserAdminOperations service = new();
        FakePrompts prompts = new();
        UsersAdminViewModel vm = CreateVm(service, prompts);
        vm.NewFullName = "مستخدم";
        vm.NewUserName = "someuser";
        vm.NewPassword = "TempPass123!";

        // No role chosen: creation must not fall back to any default.
        await ExecuteAsync(vm.CreateCommand);
        Assert.Empty(service.Created);
        Assert.Contains("اختر دور المستخدم", prompts.Errors);

        vm.NewRole = Roles.Censeur;
        vm.NewPassword = "short";
        await ExecuteAsync(vm.CreateCommand);
        Assert.Empty(service.Created);
        Assert.Equal(string.Empty, vm.NewPassword);
    }

    [Fact]
    public async Task SearchFiltersByFullNameUsernameAndEmail()
    {
        FakeUserAdminOperations service = new(
            Account(1, "director", "المدير", "boss@school.test", Roles.Directeur),
            Account(2, "guardian", "الحارس العام", null, Roles.Surveillant),
            Account(3, "clerk", "الكاتب", "clerk@school.test", Roles.Specialiste));
        UsersAdminViewModel vm = CreateVm(service, new FakePrompts());

        await ExecuteAsync(vm.LoadCommand);
        Assert.Equal(3, vm.Users.Count);

        vm.SearchText = "الحارس";
        Assert.Equal("guardian", Assert.Single(vm.Users).Name);

        vm.SearchText = "CLERK@";
        Assert.Equal("clerk", Assert.Single(vm.Users).Name);

        vm.SearchText = "director";
        Assert.Equal("director", Assert.Single(vm.Users).Name);

        vm.SearchText = string.Empty;
        Assert.Equal(3, vm.Users.Count);
    }

    [Fact]
    public async Task DirectoryUsesServerRoleLabelsAndArabicStatus()
    {
        Dictionary<string, string> serverLabels = new()
        {
            [Roles.Directeur] = "مدير المؤسسة (خادم)",
            [Roles.Surveillant] = "الحارس العام (خادم)",
        };
        FakeUserAdminOperations service = new(
            Account(1, "boss", "المدير", null, Roles.Directeur),
            Account(2, "guard", "الحارس", null, Roles.Surveillant, disabled: true),
            Account(3, "spec", "المختص", null, Roles.Specialiste));
        UsersAdminViewModel vm = CreateVm(service, new FakePrompts(), labels: () => serverLabels);

        await ExecuteAsync(vm.LoadCommand);

        Assert.Equal("مدير المؤسسة (خادم)", vm.Users[0].RoleLabel);
        Assert.Equal("نشط", vm.Users[0].StatusLabel);
        Assert.Equal("الحارس العام (خادم)", vm.Users[1].RoleLabel);
        Assert.Equal("معطل", vm.Users[1].StatusLabel);
        // Roles the server catalog omits keep the shared Arabic labels.
        Assert.Equal("المختص", vm.Users[2].RoleLabel);
        Assert.Equal(serverLabels[Roles.Directeur], vm.RoleLabelFor(Roles.Directeur));
    }

    [Fact]
    public async Task SelectingDisabledAccountLeavesRoleUnchosenUntilExplicitChoice()
    {
        FakeUserAdminOperations service = new(
            Account(1, "boss", "المدير", null, Roles.Directeur),
            Account(2, "old", "حساب معطل", null, Roles.Specialiste, disabled: true));
        FakePrompts prompts = new();
        UsersAdminViewModel vm = CreateVm(service, prompts);
        await ExecuteAsync(vm.LoadCommand);

        vm.Selected = vm.Users.Single(row => row.Id == 2);

        Assert.Null(vm.SelectedRole);
        await ExecuteAsync(vm.ReactivateCommand);
        Assert.Null(service.LastSetDisabled);
        Assert.Contains(prompts.Errors, message => message.Contains("اختر دور الحساب", StringComparison.Ordinal));

        vm.SelectedRole = Roles.Censeur;
        // The submitted role must match the prompt even if the binding changes while it is open.
        prompts.OnConfirm = () => vm.SelectedRole = Roles.Directeur;
        await ExecuteAsync(vm.ReactivateCommand);

        Assert.NotNull(service.LastSetDisabled);
        Assert.Equal(2, service.LastSetDisabled!.Value.Id);
        Assert.False(service.LastSetDisabled.Value.Request.Disabled);
        Assert.Equal(Roles.Censeur, service.LastSetDisabled.Value.Request.Role);
        Assert.False(vm.Users.Single(row => row.Id == 2).Disabled);
    }

    [Fact]
    public async Task DisableConfirmationNamesTheSelectedAccountAndHonoursCancellation()
    {
        FakeUserAdminOperations service = new(
            Account(1, "clerk", "الكاتب الأول", null, Roles.Specialiste));
        FakePrompts prompts = new() { ConfirmResult = false };
        UsersAdminViewModel vm = CreateVm(service, prompts);
        await ExecuteAsync(vm.LoadCommand);
        vm.Selected = Assert.Single(vm.Users);

        await ExecuteAsync(vm.DisableCommand);

        Assert.Null(service.LastSetDisabled);
        Assert.Contains("الكاتب الأول", prompts.LastConfirmMessage, StringComparison.Ordinal);
        Assert.Contains("clerk", prompts.LastConfirmMessage, StringComparison.Ordinal);

        prompts.ConfirmResult = true;
        await ExecuteAsync(vm.DisableCommand);
        Assert.NotNull(service.LastSetDisabled);
        Assert.True(service.LastSetDisabled.Value.Request.Disabled);
        Assert.True(vm.Users.Single().Disabled);
    }

    [Fact]
    public async Task SaveProfileSendsLoadedRevisionAndStaleSaveReloadsWithPrompt()
    {
        FakeUserAdminOperations service = new(
            Account(1, "clerk", "الاسم القديم", "clerk@school.test", Roles.Specialiste, revision: 3));
        FakePrompts prompts = new();
        UsersAdminViewModel vm = CreateVm(service, prompts);
        await ExecuteAsync(vm.LoadCommand);
        vm.Selected = Assert.Single(vm.Users);
        vm.EditFullName = "الاسم الجديد";

        // Another Directeur changed the account first: our revision is stale.
        service.MutateStoredAccount(1, dto => dto with { FullName = "اسم أحدث", Revision = 4 });
        service.FailNextWriteWithConflict = true;
        int listCallsBefore = service.ListCallCount;

        await ExecuteAsync(vm.SaveProfileCommand);

        Assert.Equal(3, service.LastProfileRequest!.ExpectedRevision);
        Assert.True(service.ListCallCount > listCallsBefore);
        Assert.Contains(prompts.Toasts, message => message.Contains("أُعيد تحميل", StringComparison.Ordinal));
        Assert.Equal("اسم أحدث", vm.Selected!.FullName);
        Assert.Equal("اسم أحدث", vm.EditFullName);
    }

    [Fact]
    public async Task ResetPasswordClearsFieldAfterAttemptAndSendsRevision()
    {
        FakeUserAdminOperations service = new(
            Account(1, "clerk", "الكاتب", null, Roles.Specialiste, revision: 7));
        UsersAdminViewModel vm = CreateVm(service, new FakePrompts());
        await ExecuteAsync(vm.LoadCommand);
        vm.Selected = Assert.Single(vm.Users);
        vm.ResetPassword = "NewTemp123!";

        await ExecuteAsync(vm.ResetPasswordCommand);

        Assert.Equal(7, service.LastResetRequest!.ExpectedRevision);
        Assert.Equal("NewTemp123!", service.LastResetRequest.NewPassword);
        Assert.Equal(string.Empty, vm.ResetPassword);
    }

    [Theory]
    [InlineData("revoke")]
    [InlineData("reset")]
    [InlineData("demote")]
    public async Task RevokingOwnSessionsEndsTheLocalSession(string operation)
    {
        FakeUserAdminOperations service = new(
            Account(1, "boss", "المدير", null, Roles.Directeur));
        SessionContext sessionContext = new();
        sessionContext.SignIn(new SessionUser(1, "boss", null, Roles.Directeur));
        IActorProvider actor = new TestActorProvider(
            new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));
        UsersAdminViewModel vm = CreateVm(service, new FakePrompts(), actor, sessionContext);
        bool invalidated = false;
        vm.SessionInvalidated += () => invalidated = true;
        await ExecuteAsync(vm.LoadCommand);
        vm.Selected = Assert.Single(vm.Users);

        vm.ResetPassword = "NewTemp123!";
        vm.SelectedRole = Roles.Censeur;
        await ExecuteAsync(operation switch
        {
            "reset" => vm.ResetPasswordCommand,
            "demote" => vm.ChangeRoleCommand,
            _ => vm.RevokeSessionsCommand,
        });

        if (operation == "revoke")
        {
            Assert.Equal(1, service.RevokedUserId);
        }
        Assert.True(invalidated);
        Assert.Null(sessionContext.Current);
    }

    [Fact]
    public async Task HistoryLoadsFirstPageAndAppendsMore()
    {
        FakeUserAdminOperations service = new(
            Account(1, "clerk", "الكاتب", null, Roles.Specialiste));
        UsersAdminViewModel vm = CreateVm(service, new FakePrompts());
        await ExecuteAsync(vm.LoadCommand);
        vm.Selected = Assert.Single(vm.Users);

        await ExecuteAsync(vm.LoadHistoryCommand);
        Assert.Single(vm.HistoryEntries);
        Assert.True(vm.HistoryHasMore);

        await ExecuteAsync(vm.LoadMoreHistoryCommand);
        Assert.Equal(2, vm.HistoryEntries.Count);
        Assert.False(vm.HistoryHasMore);
        Assert.Contains("الدور من المختص إلى الناظر", vm.HistoryEntries[0].Changes, StringComparison.Ordinal);
    }

    [Collection(WpfUiCollectionDefinition.Name)]
    public sealed class UsersAdminViewFormTests
    {
        [Fact]
        public async Task DirectoryLocksWhileEditingAndOnlyOtherAccountsShowDisable()
        {
            await WpfTestApp.Run(async () =>
            {
                FakeUserAdminOperations service = new(
                    Account(1, "boss", "المدير", null, Roles.Directeur),
                    Account(2, "staff", "المختص", null, Roles.Specialiste));
                SessionContext session = new();
                session.SignIn(new SessionUser(1, "boss", null, Roles.Directeur));
                var vm = CreateVm(service, new FakePrompts(), sessionContext: session);
                await ExecuteAsync(vm.LoadCommand);
                var view = new UsersAdminView { DataContext = vm };
                view.Measure(new Size(1100, 800));
                view.Arrange(new Rect(0, 0, 1100, 800));
                view.UpdateLayout();
                var directory = Assert.Single(Descendants(view).OfType<DataGrid>(),
                    grid => AutomationProperties.GetName(grid) == "جدول المستخدمين");
                directory.SelectedIndex = 0;
                view.UpdateLayout();
                var disable = Assert.Single(Descendants(view).OfType<Button>(),
                    button => AutomationProperties.GetName(button) == "تعطيل الحساب");
                Assert.Equal(Visibility.Collapsed, disable.Visibility);
                Assert.True(directory.IsEnabled);
                directory.SelectedIndex = 1;
                Assert.Equal(Visibility.Visible, disable.Visibility);
                vm.EditFullName = "اسم آخر";
                Assert.False(directory.IsEnabled);
                await ExecuteAsync(vm.CancelActionsCommand);
                Assert.True(directory.IsEnabled);
                Assert.Equal("المختص", vm.EditFullName);
                vm.EditFullName = "اسم جديد";
                await ExecuteAsync(vm.SaveProfileCommand);
                Assert.True(directory.IsEnabled);
                Assert.False(vm.IsDirty);
                Assert.Equal("اسم جديد", vm.Selected?.FullName);
            });
        }

        [Fact]
        public async Task RealFormPasswordBoxFeedsCreateAndIsClearedAfterSubmit()
        {
            await WpfTestApp.Run(async () =>
            {
                FakeUserAdminOperations service = new();
                UsersAdminViewModel vm = CreateVm(service, new FakePrompts());
                var view = new UsersAdminView { DataContext = vm };
                view.Measure(new Size(1100, 800));
                view.Arrange(new Rect(0, 0, 1100, 800));
                view.UpdateLayout();

                var passwordBox = Assert.Single(
                    Descendants(view).OfType<PasswordBox>(),
                    box => box.Name == "NewPasswordBox");
                passwordBox.Password = "TempPass123!";
                Assert.Equal("TempPass123!", vm.NewPassword);

                vm.NewFullName = "مستخدم النموذج";
                vm.NewUserName = "formuser";
                vm.NewRole = Roles.Specialiste;

                Button create = Assert.Single(
                    Descendants(view).OfType<Button>(),
                    button => AutomationProperties.GetName(button) == "إضافة مستخدم");
                create.Command.Execute(null);
                await ((IAsyncRelayCommand)create.Command).ExecutionTask!;

                CreateUserRequest created = Assert.Single(service.Created);
                Assert.Equal("formuser", created.Name);
                Assert.Equal(string.Empty, vm.NewPassword);
                Assert.Equal(string.Empty, passwordBox.Password);
            });
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (DependencyObject nested in Descendants(child))
                {
                    yield return nested;
                }
            }
        }
    }

    private sealed class FakePrompts : IUserPrompts
    {
        public Action? OnConfirm { get; set; }
        public bool ConfirmResult { get; set; } = true;
        public string LastConfirmMessage { get; private set; } = string.Empty;
        public List<string> Toasts { get; } = [];
        public List<string> Errors { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            LastConfirmMessage = message;
            OnConfirm?.Invoke();
            return Task.FromResult(ConfirmResult);
        }

        public void Toast(string message, bool isError = false)
        {
            Toasts.Add(message);
            if (isError)
            {
                Errors.Add(message);
            }
        }
    }

    private sealed class FakeUserAdminOperations : IUserAdminOperations
    {
        private readonly List<UserAdminDto> _accounts;

        public FakeUserAdminOperations(params UserAdminDto[] accounts) =>
            _accounts = [.. accounts];

        public List<CreateUserRequest> Created { get; } = [];
        public UpdateUserProfileRequest? LastProfileRequest { get; private set; }
        public (long Id, SetUserDisabledRequest Request)? LastSetDisabled { get; private set; }
        public ResetUserPasswordRequest? LastResetRequest { get; private set; }
        public long? RevokedUserId { get; private set; }
        public Task<IReadOnlyList<UserAdminDto>>? PendingList { get; set; }
        public int ListCallCount { get; private set; }
        public bool FailNextWriteWithConflict { get; set; }

        public void MutateStoredAccount(long id, Func<UserAdminDto, UserAdminDto> change)
        {
            int index = _accounts.FindIndex(account => account.Id == id);
            _accounts[index] = change(_accounts[index]);
        }

        private void ThrowIfConflictArmed()
        {
            if (FailNextWriteWithConflict)
            {
                FailNextWriteWithConflict = false;
                throw new UserAdminException(
                    UserAdminException.RevisionConflictCode, "stale revision");
            }
        }

        public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default)
        {
            ListCallCount++;
            return PendingList ?? Task.FromResult<IReadOnlyList<UserAdminDto>>(_accounts.ToArray());
        }

        public Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default) =>
            Task.FromResult(_accounts.FirstOrDefault(account => account.Id == id));

        public Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default)
        {
            ThrowIfConflictArmed();
            Created.Add(request);
            long id = _accounts.Count == 0 ? 1 : _accounts.Max(account => account.Id) + 1;
            _accounts.Add(new UserAdminDto(
                id, request.Name, request.FullName, request.Email, request.Role,
                Disabled: false, MustChangePassword: true, LastLoginAt: null, Revision: 1));
            return Task.FromResult(id);
        }

        public Task<UserAdminDto> UpdateProfileAsync(
            long id, UpdateUserProfileRequest request, CancellationToken ct = default)
        {
            LastProfileRequest = request;
            ThrowIfConflictArmed();
            MutateStoredAccount(id, dto => dto with
            {
                FullName = request.FullName,
                Name = request.Name,
                Email = request.Email,
                Revision = request.ExpectedRevision + 1,
            });
            return Task.FromResult(_accounts.Single(account => account.Id == id));
        }

        public Task<UserAdminDto> SetRoleAsync(long id, ChangeUserRoleRequest request, CancellationToken ct = default)
        {
            ThrowIfConflictArmed();
            MutateStoredAccount(id, dto => dto with
            {
                Role = request.Role,
                Revision = request.ExpectedRevision + 1,
            });
            return Task.FromResult(_accounts.Single(account => account.Id == id));
        }

        public Task<UserAdminDto> SetDisabledAsync(long id, SetUserDisabledRequest request, CancellationToken ct = default)
        {
            ThrowIfConflictArmed();
            LastSetDisabled = (id, request);
            MutateStoredAccount(id, dto => dto with
            {
                Disabled = request.Disabled,
                Role = request.Role ?? dto.Role,
                Revision = request.ExpectedRevision + 1,
            });
            return Task.FromResult(_accounts.Single(account => account.Id == id));
        }

        public Task<PasswordResetResult> ResetPasswordAsync(
            long id, ResetUserPasswordRequest request, CancellationToken ct = default)
        {
            ThrowIfConflictArmed();
            LastResetRequest = request;
            MutateStoredAccount(id, dto => dto with
            {
                MustChangePassword = true,
                Revision = request.ExpectedRevision + 1,
            });
            return Task.FromResult(new PasswordResetResult(false, false));
        }

        public Task RevokeSessionsAsync(long id, CancellationToken ct = default)
        {
            RevokedUserId = id;
            return Task.CompletedTask;
        }

        public Task<UserAccountHistoryPage> GetHistoryAsync(
            long id, int page = 1, int pageSize = UserAdminService.DefaultHistoryPageSize, CancellationToken ct = default)
        {
            UserAccountHistoryEntry[] entries =
            [
                new(1, new DateTime(2026, 9, 2, 10, 0, 0, DateTimeKind.Utc), 99,
                    AuditAction.Updated, "role-changed",
                    [new UserAccountChange("role", Roles.Censeur, Roles.Specialiste)]),
                new(2, new DateTime(2026, 9, 1, 9, 0, 0, DateTimeKind.Utc), 99,
                    AuditAction.Created, "account-created", []),
            ];
            bool hasMore = page == 1;
            return Task.FromResult(new UserAccountHistoryPage(
                id, page, pageSize, hasMore ? entries[..1] : entries[1..], hasMore));
        }
    }
}
