using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Xml.Linq;
using Pencil2.App.Common;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Settings;
using Pencil2.App.Settings.Views;
using Pencil2.App.Shell;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Xunit;

namespace Pencil2.App.Tests.Settings;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class OfficeDirectoryViewModelTests
{
    private const string Secret = "office-enrollment-one-time-secret";
    private static readonly Uri Server = new("https://staging.example.test/");
    private static readonly Guid BindingId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private static readonly Guid EnrollmentId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    [Fact]
    public void DirectorReachesOfficeDirectoryFromSettingsAndOtherRolesDoNot()
    {
        PageRegistry registry = new();
        Assert.True(registry.CanAccess(Roles.Directeur, OfficeDirectoryViewModel.PageId));
        Assert.False(registry.CanAccess(Roles.Censeur, OfficeDirectoryViewModel.PageId));
        Assert.False(registry.CanAccess(Roles.Surveillant, OfficeDirectoryViewModel.PageId));
        Assert.False(registry.CanAccess(Roles.Specialiste, OfficeDirectoryViewModel.PageId));
        Assert.False(registry.CanAccess("admin", OfficeDirectoryViewModel.PageId));
        Assert.Contains(OfficeDirectoryViewModel.PageId, registry.GetAllowedPages(Roles.Directeur));
        Assert.DoesNotContain(OfficeDirectoryViewModel.PageId, registry.GetAllowedPages(Roles.Censeur));

        PageDescriptor page = Assert.Single(registry.Pages, descriptor => descriptor.Id == OfficeDirectoryViewModel.PageId);
        Assert.Equal(PageCycleScope.All, page.CycleScope);
        Assert.False(page.IsContextual);
        Assert.Equal([Roles.Directeur], page.Roles.Order(StringComparer.Ordinal));

        PageViewEntry entry = Assert.IsType<PageViewEntry>(PageRegistrations.Find(OfficeDirectoryViewModel.PageId));
        Assert.Equal(typeof(OfficeDirectoryViewModel), entry.ViewModelType);
        Assert.Equal(typeof(OfficeDirectoryView), entry.ViewType);
        Assert.Contains(
            OfficeDirectoryViewModel.PageId,
            SidebarMenu.Build(registry.GetAllowedPages(Roles.Directeur)).Single(section => section.Id == "settings").PageIds);
        Assert.False(new PilotModuleAvailability(FakeModuleAvailability.AllAvailable())
            .IsPageAvailable(OfficeDirectoryViewModel.PageId));
    }

    [Theory]
    [InlineData(Roles.Directeur, true, true)]
    [InlineData(Roles.Directeur, false, false)]
    [InlineData(Roles.Censeur, true, false)]
    [InlineData(Roles.Surveillant, true, false)]
    public async Task BootstrapKeepsOfficeDirectoryOnDirecteurUserAdmin(
        string role, bool allowsUsersPage, bool expectedAccess)
    {
        await using OfficeHarness harness = await OfficeHarness.SignInAsync(role);
        harness.Handler.Bootstrap = new SettingsBootstrapResponse(
            "collegial",
            role,
            1,
            null,
            null,
            null,
            null,
            allowsUsersPage ? ["settings-users"] : ["index"],
            []);
        await harness.Session.RefreshBootstrapAsync();
        PageRegistry registry = new(new PilotPageAccessStore(harness.Session));
        await registry.LoadOverridesAsync();

        Assert.Equal(expectedAccess, registry.CanAccess(role, OfficeDirectoryViewModel.PageId));
        Assert.Equal(expectedAccess, new PilotModuleAvailability(FakeModuleAvailability.AllAvailable(), harness.Session)
            .IsPageAvailable(OfficeDirectoryViewModel.PageId));
        if (!string.Equals(role, Roles.Censeur, StringComparison.Ordinal))
        {
            Assert.False(registry.CanAccess(Roles.Censeur, OfficeDirectoryViewModel.PageId));
        }
    }

    [Fact]
    public async Task NonDirectorNeverCallsTheOfficeApi()
    {
        await using OfficeHarness harness = await OfficeHarness.SignInAsync(Roles.Directeur);
        using OfficeDirectoryViewModel vm = harness.CreateViewModel(new Actor(Roles.Censeur));

        Assert.False(vm.IsDirector);
        Assert.False(vm.LoadCommand.CanExecute(null));
        Assert.False(vm.IssueCommand.CanExecute(null));
        await vm.ActivateAsync();
        await vm.LoadCommand.ExecuteAsync(CancellationToken.None);

        Assert.Equal(0, harness.Handler.DirectoryCalls);
        Assert.Equal(0, harness.Handler.CreateCalls);
        Assert.Equal(vm.DirecteurOnlyText, vm.StatusMessage);
        Assert.Empty(harness.Errors.Reported);
    }

    [Fact]
    public async Task IssueShowsTheTokenOnceAndDismissDisposeAndCopyDoNotStoreItInTheDirectory()
    {
        await using OfficeHarness harness = await OfficeHarness.SignInAsync(Roles.Directeur);
        using OfficeDirectoryViewModel vm = harness.CreateViewModel(new Actor(Roles.Directeur));
        vm.EnrollmentLabel = "شباك 2";

        await vm.IssueCommand.ExecuteAsync(CancellationToken.None);

        Assert.Equal(1, harness.Handler.CreateCalls);
        Assert.Equal(1, harness.Handler.DirectoryCalls);
        using var body = System.Text.Json.JsonDocument.Parse(harness.Handler.LastCreateBody!);
        Assert.Equal("شباك 2", body.RootElement.GetProperty("officeLabel").GetString());
        Assert.DoesNotContain(Secret, harness.Handler.LastCreateBody);
        Assert.Equal(Secret, vm.IssuedEnrollmentToken);
        Assert.True(vm.HasIssuedEnrollment);
        Assert.Contains("شباك 2", vm.IssuedOfficeText);
        Assert.DoesNotContain(Secret, vm.ToString());
        Assert.DoesNotContain(Secret, vm.StatusMessage);
        Assert.DoesNotContain(Secret, DirectoryText(vm));
        OfficeEnrollmentRow enrollment = Assert.Single(vm.Enrollments);
        Assert.Equal("شباك 2", enrollment.OfficeLabel);
        Assert.DoesNotContain(Secret, enrollment.Detail);

        vm.CopyIssuedCommand.Execute(null);
        Assert.Equal(Secret, vm.IssuedEnrollmentToken);
        Assert.DoesNotContain(Secret, vm.StatusMessage);
        Assert.True(vm.StatusMessage is "نُسخ الرمز. لن يُحفظ في القائمة." or "تعذر نسخ الرمز. حدده من الحقل وانسخه يدوياً.");

        vm.DismissIssuedCommand.Execute(null);
        Assert.Equal(string.Empty, vm.IssuedEnrollmentToken);
        Assert.False(vm.HasIssuedEnrollment);
        Assert.DoesNotContain(Secret, DirectoryText(vm));

        vm.EnrollmentLabel = "شباك 3";
        await vm.IssueCommand.ExecuteAsync(CancellationToken.None);
        Assert.Equal(Secret, vm.IssuedEnrollmentToken);
        vm.Dispose();
        Assert.Equal(string.Empty, vm.IssuedEnrollmentToken);
        Assert.Empty(harness.Errors.Reported);
    }

    [Fact]
    public async Task BlankOrUnsafeLabelsDoNotIssue()
    {
        await using OfficeHarness harness = await OfficeHarness.SignInAsync(Roles.Directeur);
        using OfficeDirectoryViewModel vm = harness.CreateViewModel(new Actor(Roles.Directeur));

        Assert.False(vm.IssueCommand.CanExecute(null));
        vm.EnrollmentLabel = "   ";
        Assert.False(vm.IssueCommand.CanExecute(null));
        await vm.IssueCommand.ExecuteAsync(CancellationToken.None);

        vm.EnrollmentLabel = new string('م', 121);
        Assert.True(vm.IssueCommand.CanExecute(null));
        await vm.IssueCommand.ExecuteAsync(CancellationToken.None);
        Assert.Equal(new ResxLocalizer().GetString("Offices.InvalidInput"), vm.StatusMessage);

        vm.EnrollmentLabel = "شباك\n1";
        await vm.IssueCommand.ExecuteAsync(CancellationToken.None);

        Assert.Equal(0, harness.Handler.CreateCalls);
        Assert.Equal(string.Empty, vm.IssuedEnrollmentToken);
        Assert.Empty(harness.Errors.Reported);
    }

    [Fact]
    public async Task DirectorLicenseV17ReapprovalRequiresConfirmationAndReturnsOnlyOneEnrollment()
    {
        await using OfficeHarness harness = await OfficeHarness.SignInAsync(Roles.Directeur);
        Prompt prompts = new(confirm: false);
        using OfficeDirectoryViewModel vm = harness.CreateViewModel(new Actor(Roles.Directeur), prompts);
        await vm.LoadSuspensionsCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.Suspended);
        Assert.Equal(BindingId, row.BindingId);
        await vm.ReapproveCommand.ExecuteAsync(row);
        Assert.False(vm.HasIssuedEnrollment);
        Assert.Single(vm.Suspended);
        prompts.Confirm = true;
        await vm.ReapproveCommand.ExecuteAsync(row);
        Assert.Equal(Secret, vm.IssuedEnrollmentToken);
        Assert.Empty(vm.Suspended);
        Assert.False(vm.ReapproveCommand.CanExecute(row));
        Assert.DoesNotContain(Secret, prompts.LastMessage);
        Assert.DoesNotContain(Secret, vm.StatusMessage);
    }

    [Fact]
    public async Task RevokeRequiresConfirmationThenRevokesOnlyTheSelectedOffice()
    {
        await using OfficeHarness harness = await OfficeHarness.SignInAsync(Roles.Directeur);
        Prompt prompts = new(confirm: false);
        using OfficeDirectoryViewModel vm = harness.CreateViewModel(new Actor(Roles.Directeur), prompts);
        await vm.LoadCommand.ExecuteAsync(CancellationToken.None);
        OfficeBindingRow row = Assert.Single(vm.Bindings);
        Assert.True(row.CanRevoke);

        await vm.RevokeCommand.ExecuteAsync(row);

        Assert.Equal(0, harness.Handler.RevokeCalls);
        Assert.Equal(1, prompts.Calls);
        Assert.Contains("شباك 1", prompts.LastMessage);
        Assert.DoesNotContain(Secret, prompts.LastMessage);
        Assert.Equal("سحب ربط المكتب", prompts.LastTitle);

        prompts.Confirm = true;
        await vm.RevokeCommand.ExecuteAsync(row);

        Assert.Equal(1, harness.Handler.RevokeCalls);
        Assert.False(string.IsNullOrWhiteSpace(harness.Handler.LastRevokeOperationId));
        Assert.Contains(BindingId.ToString("D"), harness.Handler.LastRevokePath);
        OfficeBindingRow updated = Assert.Single(vm.Bindings);
        Assert.False(updated.CanRevoke);
        Assert.Contains("شباك 1", vm.StatusMessage);
        Assert.Contains("2", vm.StatusMessage);
        Assert.DoesNotContain(Secret, vm.StatusMessage);
        Assert.Empty(harness.Errors.Reported);
    }

    [Fact]
    public async Task LateEnrollmentAndDirectoryResponsesAfterSessionChangeAreDiscarded()
    {
        await using OfficeHarness harness = await OfficeHarness.SignInAsync(Roles.Directeur);
        using OfficeDirectoryViewModel vm = harness.CreateViewModel(new Actor(Roles.Directeur));
        await vm.LoadCommand.ExecuteAsync(CancellationToken.None);
        Assert.Single(vm.Bindings);
        vm.EnrollmentLabel = "شباك متأخر";
        harness.Handler.ArmEnrollmentGate();

        Task issue = vm.IssueCommand.ExecuteAsync(CancellationToken.None);
        await harness.Handler.EnrollmentStarted!.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Keep the dispatcher occupied until the background session change has
        // returned. Old rows must already be gone before UI notifications run.
        WpfTestApp.Run(() =>
        {
            var worker = new Thread(harness.Session.ClearLocalSession);
            worker.Start();
            Assert.True(worker.Join(TimeSpan.FromSeconds(5)));
            Assert.Empty(vm.Bindings);
            Assert.Empty(vm.Enrollments);
        });
        harness.Handler.ReleaseEnrollment(Secret);

        await issue.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(string.Empty, vm.IssuedEnrollmentToken);
        Assert.False(vm.HasIssuedEnrollment);
        Assert.Empty(vm.Bindings);
        Assert.Empty(vm.Enrollments);
        Assert.DoesNotContain(Secret, vm.StatusMessage);
        Assert.DoesNotContain(Secret, DirectoryText(vm));
        Assert.Empty(harness.Errors.Reported);
    }

    [Fact]
    public async Task ServerErrorsStayLocalizedAndDoNotEchoSecrets()
    {
        await using OfficeHarness harness = await OfficeHarness.SignInAsync(Roles.Directeur);
        harness.Handler.CreateError = new ApiErrorResponse(
            OfficeBindingErrorCodes.DirecteurOnly,
            "leaked " + Secret);
        using OfficeDirectoryViewModel vm = harness.CreateViewModel(new Actor(Roles.Directeur));
        vm.EnrollmentLabel = "شباك 4";

        await vm.IssueCommand.ExecuteAsync(CancellationToken.None);

        Assert.Equal(vm.DirecteurOnlyText, vm.StatusMessage);
        Assert.DoesNotContain(Secret, vm.StatusMessage);
        Assert.Equal(string.Empty, vm.IssuedEnrollmentToken);
        Assert.Empty(harness.Errors.Reported);

        harness.Handler.CreateError = new ApiErrorResponse("OFFICE_UNEXPECTED", "body " + Secret);
        await vm.IssueCommand.ExecuteAsync(CancellationToken.None);
        Assert.Equal("تعذر تنفيذ طلب المكاتب.", vm.StatusMessage);
        Assert.DoesNotContain(Secret, vm.StatusMessage);
    }

    [Fact]
    public void OfficeStringsExistInArabicAndFrenchWithTheSamePlaceholders()
    {
        string resources = Path.Combine(SolutionPaths.Root, "src", "Pencil2.App", "Resources");
        Dictionary<string, string> arabic = ReadResx(Path.Combine(resources, "Strings.resx"));
        Dictionary<string, string> french = ReadResx(Path.Combine(resources, "Strings.fr.resx"));
        string[] keys =
        [
            "Nav.settings-offices",
            "Offices.Title",
            "Offices.IssuedOnce",
            "Offices.IssuedExpires",
            "Offices.IssuedOffice",
            "Offices.RevokeConfirmMessage",
            "Offices.Revoked",
            "Offices.DirecteurOnly",
            "Offices.SessionChanged",
        ];
        foreach (string key in keys)
        {
            Assert.True(arabic.ContainsKey(key), key);
            Assert.True(french.ContainsKey(key), key);
            Assert.Equal(Placeholders(arabic[key]), Placeholders(french[key]));
        }

        ResxLocalizer localizer = new() { CurrentCulture = new System.Globalization.CultureInfo("ar") };
        Assert.Equal(arabic["Nav.settings-offices"], localizer.GetString("Nav.settings-offices"));
        Assert.Equal(arabic["Offices.Title"], localizer.GetString("Offices.Title"));
        localizer.CurrentCulture = new System.Globalization.CultureInfo("fr");
        Assert.Equal(french["Nav.settings-offices"], localizer.GetString("Nav.settings-offices"));
        Assert.Equal(french["Offices.Title"], localizer.GetString("Offices.Title"));
    }

    private static string DirectoryText(OfficeDirectoryViewModel vm) =>
        string.Join("\n", vm.Bindings.Select(row => row.OfficeLabel + row.Detail)
            .Concat(vm.Enrollments.Select(row => row.OfficeLabel + row.Detail)));

    private static Dictionary<string, string> ReadResx(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(
                element => element.Attribute("name")!.Value,
                element => element.Element("value")!.Value,
                StringComparer.Ordinal);

    private static HashSet<string> Placeholders(string value) =>
        System.Text.RegularExpressions.Regex.Matches(value, @"\{(\d+)")
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

    private sealed class Actor(string role) : IActorProvider
    {
        public ActorContext Current { get; } = new(7, "collegial", new HashSet<string>(StringComparer.Ordinal) { role }, role);
    }

    private sealed class Prompt(bool confirm) : IUserPrompts
    {
        public bool Confirm { get; set; } = confirm;
        public int Calls { get; private set; }
        public string LastTitle { get; private set; } = string.Empty;
        public string LastMessage { get; private set; } = string.Empty;

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            Calls++;
            LastTitle = title;
            LastMessage = message;
            return Task.FromResult(Confirm);
        }

        public void Toast(string message, bool isError = false)
        {
        }
    }

    private sealed class OfficeHarness : IAsyncDisposable
    {
        private readonly HttpClient _http;
        public OfficeHandler Handler { get; }
        public PilotSessionState Session { get; }
        public RecordingErrorSink Errors { get; } = new();
        public ResxLocalizer Localizer { get; } = new();

        private OfficeHarness(OfficeHandler handler, HttpClient http, PilotSessionState session)
        {
            Handler = handler;
            _http = http;
            Session = session;
        }

        public static async Task<OfficeHarness> SignInAsync(string role)
        {
            OfficeHandler handler = new();
            HttpClient http = new(handler) { BaseAddress = Server };
            Pencil2HttpPilotClient client = new(http);
            PilotSessionState session = new(new ServerPilotOptions(Enabled: true)
                { TenantRoutingEnabled = true, OfficeBindingEnabled = true }, new SessionContext(), _ => client);
            OfficeHarness harness = new(handler, http, session);
            handler.LoginRole = role;
            await session.LoginAsync(Server, "directeur", "Pass123!", "DEMO-A");
            return harness;
        }

        public OfficeDirectoryViewModel CreateViewModel(IActorProvider actor, IUserPrompts? prompts = null) =>
            new(Session, Localizer, Errors, new PilotIdempotentOperationRunner(maxTransientRetries: 0), prompts: prompts, actor: actor);

        public async ValueTask DisposeAsync()
        {
            Session.Dispose();
            _http.Dispose();
            await Task.CompletedTask;
        }
    }

    private sealed class OfficeHandler : HttpMessageHandler
    {
        private static readonly DateTimeOffset CreatedAt = DateTimeOffset.Parse("2026-12-15T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        public string LoginRole { get; set; } = Roles.Directeur;
        public SettingsBootstrapResponse? Bootstrap { get; set; }
        public ApiErrorResponse? CreateError { get; set; }
        public int DirectoryCalls { get; private set; }
        public int CreateCalls { get; private set; }
        public int RevokeCalls { get; private set; }
        public string LastCreateBody { get; private set; } = string.Empty;
        public string LastRevokePath { get; private set; } = string.Empty;
        public string? LastRevokeOperationId { get; private set; }
        public TaskCompletionSource<bool>? EnrollmentStarted { get; private set; }
        private TaskCompletionSource<HttpResponseMessage>? _enrollmentGate;
        private bool _revoked;

        public void ArmEnrollmentGate()
        {
            EnrollmentStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _enrollmentGate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void ReleaseEnrollment(string secret) =>
            _enrollmentGate?.TrySetResult(Json(CreatedEnrollment(secret)));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.EndsWith("/api/v1/auth/login", StringComparison.Ordinal))
            {
                return Json(new LoginResponse(
                    "tok-offices",
                    DateTimeOffset.UtcNow.AddHours(8),
                    new SessionInfoDto(7, "directeur", null, LoginRole, false, ["collegial"], "2026/2027", 1)
                    {
                        School = new SchoolSessionIdentity(Guid.Parse("11111111-1111-1111-1111-111111111111"), "DEMO-A", 1),
                    }));
            }

            if (path.EndsWith("/api/v1/settings/bootstrap", StringComparison.Ordinal))
            {
                return Json(Bootstrap ?? throw new InvalidOperationException("No bootstrap was armed."));
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/api/v1/admin/offices/suspended", StringComparison.Ordinal))
            {
                var row = new SuspendedOfficeBindingDto(BindingId, "Office A", "Suspended", "Active", EnrollmentId,
                    2, CreatedAt, "DirectorTransferCutoff", 7, "director", true);
                return Json(new SuspendedOfficesResponse([row, row with { BindingId = EnrollmentId, PreviousStatus = "Revoked", CanReapprove = false }]));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith($"/api/v1/admin/offices/{BindingId:D}/reapprove", StringComparison.Ordinal))
            {
                return Json(CreatedEnrollment(Secret));
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/api/v1/admin/office-bindings", StringComparison.Ordinal))
            {
                DirectoryCalls++;
                return Json(Directory());
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/api/v1/admin/office-bindings/enrollments", StringComparison.Ordinal))
            {
                CreateCalls++;
                LastCreateBody = request.Content is null
                    ? string.Empty
                    : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (CreateError is not null)
                {
                    return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = JsonContent.Create(CreateError) };
                }

                if (_enrollmentGate is not null)
                {
                    EnrollmentStarted?.TrySetResult(true);
                    return await _enrollmentGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                return Json(CreatedEnrollment(Secret));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/revoke", StringComparison.Ordinal))
            {
                RevokeCalls++;
                LastRevokePath = path;
                LastRevokeOperationId = request.Headers.TryGetValues(Pencil2HttpHeaders.OperationId, out IEnumerable<string>? values)
                    ? values.Single()
                    : null;
                _revoked = true;
                return Json(new RevokeOfficeBindingResponse(BindingId, OfficeBindingStatuses.Revoked, CreatedAt, 2, 4));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private OfficeBindingDirectoryResponse Directory() => new(
            [
                new OfficeBindingSummaryDto(
                    BindingId,
                    "شباك 1",
                    _revoked ? OfficeBindingStatuses.Revoked : OfficeBindingStatuses.Active,
                    CreatedAt,
                    7,
                    "directeur",
                    null,
                    _revoked ? CreatedAt : null,
                    _revoked ? 7 : null),
            ],
            [
                new OfficeEnrollmentSummaryDto(
                    EnrollmentId,
                    "شباك 2",
                    OfficeEnrollmentStatuses.Issued,
                    CreatedAt,
                    CreatedAt.AddDays(1),
                    null,
                    null),
            ]);

        private static CreateOfficeEnrollmentResponse CreatedEnrollment(string secret) => new(
            EnrollmentId,
            "DEMO-A",
            "شباك 2",
            secret,
            CreatedAt.AddDays(1));

        private static HttpResponseMessage Json<T>(T body) => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(body),
        };
    }
}
