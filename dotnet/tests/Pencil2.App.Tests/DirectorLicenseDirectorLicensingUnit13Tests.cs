using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pencil2.App.DirectorLicensing;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Infrastructure.ImportCenter.SchoolProfiles;
using Xunit;

namespace Pencil2.App.Tests;

/// <summary>
/// Unit 13 completion journeys (synthetic data only, stubbed transport):
/// invitation redemption, school-request status verification, assignment open
/// into the normal pilot sign-in (capabilities gate, stale bound-school guard,
/// open/me agreement, no token retention, no local fallback), transfer
/// request/status, and trial workspace open/review — including the documented
/// trial open returns no school session.
/// </summary>
[Trait("Category", "DirectorLicense")]
public sealed class DirectorLicenseDirectorLicensingUnit13Tests
{
    private static readonly Uri ServerUri = new("https://staging.example.test/");
    private static readonly Guid AssignmentId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid OtherAssignmentId = Guid.Parse("45454545-4545-4545-4545-454545454545");
    private static readonly Guid TenantId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid OtherTenantId = Guid.Parse("56565656-5656-5656-5656-565656565656");
    private static readonly Guid SchoolRequestId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid TransferId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid WorkspaceId = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid ReviewId = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private const string SchoolCode = "SCH-001";
    private const string OtherSchoolCode = "SCH-002";
    private const long LocalUserId = 42;

    private static ServerPilotOptions PilotOptions() => new(Enabled: true);

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string D(Guid id) => id.ToString("D");

    private static SessionInfoDto MeInfo(
        Guid tenantId,
        string loginCode,
        long accessGeneration,
        long userId = LocalUserId,
        string role = "directeur",
        bool mustChangePassword = false) =>
        new(userId, "directeur.test", "directeur@example.test", role, mustChangePassword,
            ["c3"], "2026-2027", 7)
        {
            School = new SchoolSessionIdentity(tenantId, loginCode, accessGeneration),
        };

    private static DirectorAssignmentOpenResponse OpenResponse(
        Guid? tenantId = null,
        string? schoolCode = SchoolCode,
        Guid? assignmentId = null,
        long? accessGeneration = 3,
        long? localUserId = LocalUserId,
        string? token = "school-token") =>
        new()
        {
            Token = token,
            ExpiresAtUtc = new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero),
            TenantId = tenantId ?? TenantId,
            SchoolCode = schoolCode,
            AssignmentId = assignmentId ?? AssignmentId,
            AssignmentVersion = 2,
            AccessGeneration = accessGeneration,
            LocalUserId = localUserId,
            ConfigVersion = 7,
        };

    // ---------- HTTP wire contract ----------

    [Fact]
    public async Task DiscoverAssignmentsUsesOnlyThePersonalBearer()
    {
        var handler = new RecordingHandler13(_ => JsonResponse(HttpStatusCode.OK,
            JsonSerializer.Serialize(new { items = new[] { new { id = AssignmentId, status = "Active", schoolCode = SchoolCode, schoolName = "School" } } })));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });
        var list = await client.ListAssignmentsAsync(ServerUri, "director-token");
        Assert.Equal(AssignmentId, Assert.Single(list.Items).Id);
        RecordedRequest13 request = Assert.Single(handler.Requests);
        Assert.Equal("/api/v1/director/assignments", request.Uri.AbsolutePath);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("Bearer director-token", request.Authorization);
        Assert.Null(request.SchoolCodeHeader);
    }

    [Fact]
    public async Task RedeemSendsCodeWithDirectorBearerOnlyAndParsesAssignment()
    {
        var handler = new RecordingHandler13(_ => JsonResponse(
            HttpStatusCode.OK, $"{{\"assignmentId\":\"{D(AssignmentId)}\"}}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorInvitationRedeemResponse result = await client.RedeemInvitationAsync(
            ServerUri, "director-token", "INVITE-SECRET");

        Assert.Equal(AssignmentId, result.AssignmentId);
        RecordedRequest13 request = Assert.Single(handler.Requests);
        Assert.Equal("https://staging.example.test/api/v1/director/invitations/redeem", request.Uri.ToString());
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("Bearer director-token", request.Authorization);
        Assert.Null(request.SchoolCodeHeader);
        Assert.Null(request.SessionTokenHeader);
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.Equal("INVITE-SECRET", body.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task RedeemErrorBodyErrorFieldSurfacesAsMachineCode()
    {
        var handler = new RecordingHandler13(_ => JsonResponse(
            HttpStatusCode.NotFound, "{\"error\":\"invitation-not-found\"}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() => client.RedeemInvitationAsync(
            ServerUri, "director-token", "INVITE-SECRET"));
        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("invitation-not-found", ex.ErrorCode);
    }

    [Fact]
    public async Task SchoolRequestDetailSendsBearerGetAndParsesTenantAndStatus()
    {
        var handler = new RecordingHandler13(_ => JsonResponse(
            HttpStatusCode.OK,
            $"{{\"id\":\"{D(SchoolRequestId)}\",\"tenantId\":\"{D(TenantId)}\",\"kind\":\"NewSchool\",\"schoolCode\":\"{SchoolCode}\",\"schoolName\":\"ثانوية التجربة\",\"status\":\"Completed\",\"revision\":4,\"message\":null,\"cycles\":[\"c3\"]}}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorSchoolRequestDetailResponse detail = await client.GetSchoolRequestAsync(
            ServerUri, "director-token", SchoolRequestId);

        Assert.Equal(TenantId, detail.TenantId);
        Assert.Equal("Completed", detail.Status);
        Assert.Equal(4, detail.Revision);
        RecordedRequest13 request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"https://staging.example.test/api/v1/director/school-requests/{D(SchoolRequestId)}", request.Uri.ToString());
        Assert.Equal("Bearer director-token", request.Authorization);
        Assert.Null(request.SchoolCodeHeader);
    }

    [Fact]
    public async Task AssignmentOpenSendsDirectorBearerWithoutSchoolCodeAndForwardsOfficeBindingOnly()
    {
        var handler = new RecordingHandler13(_ => JsonResponse(
            HttpStatusCode.OK,
            $"{{\"token\":\"school-token\",\"sessionToken\":\"school-token\",\"expiresAtUtc\":\"2026-12-16T08:00:00Z\",\"tenantId\":\"{D(TenantId)}\",\"schoolCode\":\"{SchoolCode}\",\"assignmentId\":\"{D(AssignmentId)}\",\"assignmentVersion\":2,\"accessGeneration\":3,\"localUserId\":42,\"configVersion\":7}}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorAssignmentOpenResponse open = await client.OpenAssignmentAsync(
            ServerUri, "director-token", AssignmentId, officeBindingHeader: "binding-id.bound-secret");

        Assert.Equal("school-token", open.EffectiveToken);
        Assert.Equal(TenantId, open.TenantId);
        Assert.Equal(3, open.AccessGeneration);
        Assert.Equal(LocalUserId, open.LocalUserId);
        RecordedRequest13 request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"https://staging.example.test/api/v1/director/assignments/{D(AssignmentId)}/open", request.Uri.ToString());
        Assert.Equal("Bearer director-token", request.Authorization);
        Assert.Null(request.SchoolCodeHeader);
        Assert.Equal("binding-id.bound-secret", request.OfficeBindingHeader);
        Assert.True(string.IsNullOrEmpty(request.Body));
    }

    [Fact]
    public async Task SchoolSessionInfoUsesSchoolTokenAndServerSchoolCodeNeverDirectorBearer()
    {
        var handler = new RecordingHandler13(_ => JsonResponse(
            HttpStatusCode.OK,
            $"{{\"userId\":42,\"userName\":\"directeur.test\",\"email\":null,\"role\":\"directeur\",\"mustChangePassword\":false,\"allowedCycles\":[\"c3\"],\"defaultSchoolYear\":\"2026-2027\",\"configVersion\":7,\"school\":{{\"tenantId\":\"{D(TenantId)}\",\"loginCode\":\"{SchoolCode}\",\"accessGeneration\":3}}}}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        SessionInfoDto info = await client.GetSchoolSessionInfoAsync(
            ServerUri, "school-token", SchoolCode, officeBindingHeader: "binding-id.bound-secret");

        Assert.Equal(LocalUserId, info.UserId);
        Assert.Equal(TenantId, info.School!.TenantId);
        RecordedRequest13 request = Assert.Single(handler.Requests);
        Assert.Equal("https://staging.example.test/api/v1/auth/me", request.Uri.ToString());
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("school-token", request.SessionTokenHeader);
        Assert.Equal(SchoolCode, request.SchoolCodeHeader);
        Assert.Equal("binding-id.bound-secret", request.OfficeBindingHeader);
        Assert.Null(request.Authorization);
    }

    [Fact]
    public async Task TransferCreateSendsAssignmentTargetAndReasonWithBearer()
    {
        var handler = new RecordingHandler13(request =>
            request.Method == HttpMethod.Post
                ? JsonResponse(HttpStatusCode.Created, $"{{\"id\":\"{D(TransferId)}\",\"status\":\"Requested\",\"revision\":1}}")
                : JsonResponse(HttpStatusCode.OK, $"{{\"id\":\"{D(TransferId)}\",\"status\":\"Requested\",\"effectiveStatus\":\"Requested\",\"revision\":1,\"sourceAssignmentId\":\"{D(AssignmentId)}\"}}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorTransferCreatedResponse created = await client.CreateTransferAsync(
            ServerUri, "director-token",
            new DirectorTransferCreateRequest(AssignmentId, TenantId, "انتقال معلن"));

        Assert.Equal(TransferId, created.Id);
        RecordedRequest13 create = handler.Requests[0];
        Assert.Equal("https://staging.example.test/api/v1/director/transfers", create.Uri.ToString());
        Assert.Equal("Bearer director-token", create.Authorization);
        Assert.Null(create.SchoolCodeHeader);
        using JsonDocument body = JsonDocument.Parse(create.Body!);
        Assert.Equal(D(AssignmentId), body.RootElement.GetProperty("assignmentId").GetString());
        Assert.Equal(D(TenantId), body.RootElement.GetProperty("targetTenantId").GetString());
        Assert.Equal("انتقال معلن", body.RootElement.GetProperty("reason").GetString());
        Assert.False(body.RootElement.TryGetProperty("cutoffUtc", out _));
    }

    [Fact]
    public async Task TrialOpenParsesStateAndTrialExpiredSurfacesMachineCode()
    {
        Func<HttpRequestMessage, HttpResponseMessage> responder = _ => JsonResponse(
            HttpStatusCode.OK,
            $"{{\"workspaceId\":\"{D(WorkspaceId)}\",\"tenantId\":\"{D(TenantId)}\",\"status\":\"TrialActive\",\"startsAt\":\"2026-12-01T08:00:00Z\",\"endsAt\":\"2026-12-31T08:00:00Z\",\"revision\":2,\"generation\":1}}");
        var handler = new RecordingHandler13(request => responder(request));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorTrialWorkspaceOpenResponse state = await client.OpenTrialWorkspaceAsync(
            ServerUri, "director-token", WorkspaceId);

        Assert.Equal("TrialActive", state.Status);
        Assert.Equal(WorkspaceId, state.WorkspaceId);
        RecordedRequest13 request = handler.Requests[0];
        Assert.Equal($"https://staging.example.test/api/v1/director/trial-workspaces/{D(WorkspaceId)}/open", request.Uri.ToString());
        Assert.Equal("Bearer director-token", request.Authorization);
        Assert.Null(request.SchoolCodeHeader);

        responder = _ => JsonResponse(
            HttpStatusCode.Conflict,
            $"{{\"code\":\"TRIAL_EXPIRED\",\"workspaceId\":\"{D(WorkspaceId)}\",\"status\":\"TrialExpired\"}}");
        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() => client.OpenTrialWorkspaceAsync(
            ServerUri, "director-token", WorkspaceId));
        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
        Assert.Equal("TRIAL_EXPIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task TrialReviewCreateAndGetParseReviewFields()
    {
        var handler = new RecordingHandler13(request =>
            request.Method == HttpMethod.Post
                ? JsonResponse(HttpStatusCode.Created, $"{{\"reviewId\":\"{D(ReviewId)}\",\"tenantId\":\"{D(TenantId)}\",\"status\":\"Pending\",\"reason\":\"تجربة سابقة محتملة\",\"revision\":1}}")
                : JsonResponse(HttpStatusCode.OK, $"{{\"reviewId\":\"{D(ReviewId)}\",\"status\":\"Eligible\",\"ownerMessage\":\"تمت الموافقة\",\"revision\":2}}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorTrialReviewResponse created = await client.CreateTrialReviewAsync(
            ServerUri, "director-token", TenantId, "تجربة سابقة محتملة");
        DirectorTrialReviewResponse fetched = await client.GetTrialReviewAsync(
            ServerUri, "director-token", ReviewId);

        Assert.Equal(ReviewId, created.EffectiveId);
        Assert.Equal("Eligible", fetched.Status);
        Assert.Equal("تمت الموافقة", fetched.OwnerMessage);
        using JsonDocument body = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal(D(TenantId), body.RootElement.GetProperty("tenantId").GetString());
        Assert.Equal($"https://staging.example.test/api/v1/director/trial-reviews/{D(ReviewId)}", handler.Requests[1].Uri.ToString());
    }

    // ---------- pure open/me agreement guard ----------

    [Fact]
    public void GuardRejectsIncompleteOpenAndMismatchedIdentity()
    {
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateOpen(
            OpenResponse(token: " "), AssignmentId, out _, out _));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateOpen(
            OpenResponse(tenantId: Guid.Empty), AssignmentId, out _, out _));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateOpen(
            OpenResponse(assignmentId: OtherAssignmentId), AssignmentId, out _, out _));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateOpen(
            OpenResponse(accessGeneration: 0), AssignmentId, out _, out _));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateOpen(
            OpenResponse(schoolCode: "not a code!"), AssignmentId, out _, out _));

        Assert.True(DirectorAssignmentSchoolSessionGuard.TryValidateOpen(
            OpenResponse(schoolCode: "sch-001"), AssignmentId, out string token, out string code));
        Assert.Equal("school-token", token);
        Assert.Equal(SchoolCode, code);

        DirectorAssignmentOpenResponse open = OpenResponse();
        Assert.True(DirectorAssignmentSchoolSessionGuard.TryValidateSessionInfo(
            open, MeInfo(TenantId, "sch-001", 3), SchoolCode));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateSessionInfo(
            open, MeInfo(OtherTenantId, SchoolCode, 3), SchoolCode));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateSessionInfo(
            open, MeInfo(TenantId, OtherSchoolCode, 3), SchoolCode));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateSessionInfo(
            open, MeInfo(TenantId, SchoolCode, 4), SchoolCode));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateSessionInfo(
            open, MeInfo(TenantId, SchoolCode, 3, userId: 7), SchoolCode));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateSessionInfo(
            open, MeInfo(TenantId, SchoolCode, 3, role: "censeur"), SchoolCode));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateSessionInfo(
            open, MeInfo(TenantId, SchoolCode, 3, mustChangePassword: true), SchoolCode));
        Assert.False(DirectorAssignmentSchoolSessionGuard.TryValidateSessionInfo(
            open, MeInfo(TenantId, SchoolCode, 3) with { School = null }, SchoolCode));
    }

    // ---------- view-model journeys ----------

    private sealed class Fake13 : IDirectorLicensingClient
    {
        public bool Capabilities { get; set; } = true;
        public DirectorAssignmentOpenResponse? TrialSession { get; set; }
        public string? RevokedToken { get; private set; }

        public Task LogoutAsync(Uri serverUri, string directorToken, CancellationToken ct = default)
        {
            RevokedToken = directorToken;
            return Task.CompletedTask;
        }

        public DirectorAssignmentOpenResponse OpenResult { get; set; } = OpenResponse();

        public SessionInfoDto MeResult { get; set; } = MeInfo(TenantId, SchoolCode, 3);

        public Pencil2ApiException? OpenException { get; set; }

        public Pencil2ApiException? RedeemException { get; set; }

        public Pencil2ApiException? TrialOpenException { get; set; }

        public List<string> RedeemCodes { get; } = [];

        public List<Guid> OpenCalls { get; } = [];

        public List<(string Token, string Code)> MeCalls { get; } = [];

        public List<DirectorTransferCreateRequest> TransferCalls { get; } = [];

        public Task<DirectorCapabilitiesResponse> GetCapabilitiesAsync(Uri serverUri, CancellationToken ct = default) =>
            Task.FromResult(new DirectorCapabilitiesResponse
            {
                DirectorLicensing = Capabilities, TrialSchoolSessions = TrialSession is not null,
            });

        public Task<DirectorAccountAcknowledgement> RegisterAccountAsync(
            Uri serverUri, string fullName, string contact, string password, CancellationToken ct = default) =>
            Task.FromResult(new DirectorAccountAcknowledgement { Status = "Pending" });

        public Task<DirectorAccountAcknowledgement> VerifyContactAsync(
            Uri serverUri, string contact, string code, CancellationToken ct = default) =>
            Task.FromResult(new DirectorAccountAcknowledgement { Verified = true, Status = "Active" });

        public Task<DirectorLoginResponse> LoginAsync(
            Uri serverUri, string contact, string password, CancellationToken ct = default) =>
            Task.FromResult(new DirectorLoginResponse { Token = "director-token" });

        public Task<DirectorSchoolRequestCreatedResponse> CreateSchoolRequestAsync(
            Uri serverUri, string directorToken, DirectorSchoolRequestCreateRequest request, CancellationToken ct = default) =>
            Task.FromResult(new DirectorSchoolRequestCreatedResponse { Id = SchoolRequestId, Status = "Pending", Revision = 1 });

        public Task<DirectorSubscriptionRequestCreatedResponse> CreateSubscriptionRequestAsync(
            Uri serverUri, string directorToken, string kind, string idempotencyKey, CancellationToken ct = default) =>
            Task.FromResult(new DirectorSubscriptionRequestCreatedResponse { Id = Guid.NewGuid(), Kind = kind, Status = "Pending" });

        public Task<DirectorSubscriptionListResponse> ListSubscriptionRequestsAsync(
            Uri serverUri, string directorToken, CancellationToken ct = default) =>
            Task.FromResult(new DirectorSubscriptionListResponse());

        public Task<DirectorInvitationRedeemResponse> RedeemInvitationAsync(
            Uri serverUri, string directorToken, string code, CancellationToken ct = default)
        {
            RedeemCodes.Add(code);
            return RedeemException is not null
                ? Task.FromException<DirectorInvitationRedeemResponse>(RedeemException)
                : Task.FromResult(new DirectorInvitationRedeemResponse { AssignmentId = AssignmentId });
        }

        public Task<DirectorSchoolRequestDetailResponse> GetSchoolRequestAsync(
            Uri serverUri, string directorToken, Guid schoolRequestId, CancellationToken ct = default) =>
            Task.FromResult(new DirectorSchoolRequestDetailResponse
            {
                Id = schoolRequestId,
                TenantId = TenantId,
                SchoolCode = SchoolCode,
                SchoolName = "ثانوية التجربة",
                Status = "Completed",
                Revision = 4,
                Cycles = ["c3"],
            });

        public Task<DirectorAssignmentOpenResponse> OpenAssignmentAsync(
            Uri serverUri, string directorToken, Guid assignmentId, string? officeBindingHeader = null, CancellationToken ct = default)
        {
            OpenCalls.Add(assignmentId);
            return OpenException is not null
                ? Task.FromException<DirectorAssignmentOpenResponse>(OpenException)
                : Task.FromResult(OpenResult);
        }

        public Task<SessionInfoDto> GetSchoolSessionInfoAsync(
            Uri serverUri, string schoolSessionToken, string schoolCode, string? officeBindingHeader = null, CancellationToken ct = default)
        {
            MeCalls.Add((schoolSessionToken, schoolCode));
            return Task.FromResult(MeResult);
        }

        public Task<DirectorTransferCreatedResponse> CreateTransferAsync(
            Uri serverUri, string directorToken, DirectorTransferCreateRequest request, CancellationToken ct = default)
        {
            TransferCalls.Add(request);
            return Task.FromResult(new DirectorTransferCreatedResponse { Id = TransferId, Status = "Requested", Revision = 1 });
        }

        public Task<DirectorTransferDetailResponse> GetTransferAsync(
            Uri serverUri, string directorToken, Guid transferId, CancellationToken ct = default) =>
            Task.FromResult(new DirectorTransferDetailResponse
            {
                Id = transferId,
                SourceAssignmentId = AssignmentId,
                SourceTenantId = TenantId,
                Status = "Requested",
                EffectiveStatus = "Requested",
                Revision = 1,
            });

        public Task<DirectorTrialWorkspaceOpenResponse> AllocateTrialAsync(
            Uri serverUri, string directorToken, Guid assignmentId, CancellationToken ct = default) =>
            Task.FromResult(new DirectorTrialWorkspaceOpenResponse
            {
                WorkspaceId = WorkspaceId, TenantId = TenantId, Status = "Ready",
            });

        public Task<DirectorTrialWorkspaceOpenResponse> OpenTrialWorkspaceAsync(
            Uri serverUri, string directorToken, Guid workspaceId, CancellationToken ct = default) =>
            TrialOpenException is not null
                ? Task.FromException<DirectorTrialWorkspaceOpenResponse>(TrialOpenException)
                : Task.FromResult(new DirectorTrialWorkspaceOpenResponse
                {
                    WorkspaceId = workspaceId,
                    Session = TrialSession,
                    TenantId = TenantId,
                    Status = "TrialActive",
                    StartsAt = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
                    EndsAt = new DateTimeOffset(2026, 12, 31, 8, 0, 0, TimeSpan.Zero),
                    Revision = 2,
                    Generation = 1,
                });

        public Task<DirectorTrialReviewResponse> CreateTrialReviewAsync(
            Uri serverUri, string directorToken, Guid? tenantId, string reason, CancellationToken ct = default) =>
            Task.FromResult(new DirectorTrialReviewResponse
            {
                ReviewId = ReviewId,
                TenantId = tenantId ?? TenantId,
                Status = "Pending",
                Reason = reason,
                Revision = 1,
            });

        public Task<DirectorTrialReviewResponse> GetTrialReviewAsync(
            Uri serverUri, string directorToken, Guid reviewId, CancellationToken ct = default) =>
            Task.FromResult(new DirectorTrialReviewResponse
            {
                ReviewId = reviewId,
                Status = "Eligible",
                OwnerMessage = "تمت الموافقة على التجربة",
                Revision = 2,
            });
    }

    private sealed class FakeInspector13 : IDirectorSchoolIdentityFileInspector
    {
        public Task<SchoolIdentityFileProposal> InspectAsync(string path, CancellationToken ct = default) =>
            Task.FromException<SchoolIdentityFileProposal>(new InvalidDataException("unused"));
    }

    private static DirectorLicensingViewModel NewViewModel(
        Fake13 client,
        Func<string?>? boundSchoolCodeProvider = null,
        Func<string?>? officeBindingHeaderProvider = null) =>
        new(new RecordingErrorSink(), client, new FakeInspector13(),
            serverUri: ServerUri,
            officeBindingHeaderProvider: officeBindingHeaderProvider,
            boundSchoolCodeProvider: boundSchoolCodeProvider);

    private static async Task<DirectorLicensingViewModel> ReadyViewModelAsync(Fake13 client)
    {
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        viewModel.Contact = "director@example.test";
        Assert.True(await viewModel.ProbeCapabilitiesAsync());
        Assert.True(await viewModel.DirectorLoginAsync("correct-password"));
        Assert.True(viewModel.IsSignedIn);
        return viewModel;
    }

    [Fact]
    public async Task NewJourneysRequireCapabilityConfirmation()
    {
        var client = new Fake13();
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        viewModel.Contact = "director@example.test";
        Assert.True(await viewModel.DirectorLoginAsync("correct-password"));

        // Signed in but capabilities were never confirmed: nothing is sent.
        Assert.False(await viewModel.RedeemInvitationAsync("INVITE-SECRET"));
        Assert.Contains("لا يدعم حساب المدير", viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(client.RedeemCodes);

        viewModel.AssignmentIdText = D(AssignmentId);
        Assert.False(await viewModel.OpenAssignmentIntoPilotAsync());
        Assert.Empty(client.OpenCalls);
        Assert.Empty(client.MeCalls);
    }

    [Fact]
    public async Task RedeemRequiresSignInAndRecordsAssignment()
    {
        var client = new Fake13();
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        Assert.True(await viewModel.ProbeCapabilitiesAsync());
        Assert.False(await viewModel.RedeemInvitationAsync("INVITE-SECRET"));
        Assert.Empty(client.RedeemCodes);

        viewModel = await ReadyViewModelAsync(client);
        Assert.False(await viewModel.RedeemInvitationAsync("  "));
        Assert.Empty(client.RedeemCodes);

        Assert.True(await viewModel.RedeemInvitationAsync("INVITE-SECRET"));
        Assert.Equal("INVITE-SECRET", Assert.Single(client.RedeemCodes));
        Assert.Equal(AssignmentId, viewModel.LastAssignmentId);
        Assert.Equal(D(AssignmentId), viewModel.AssignmentIdText);
    }

    [Fact]
    public async Task UnauthorizedRedeemClearsDirectorSession()
    {
        var client = new Fake13
        {
            RedeemException = new Pencil2ApiException(
                HttpStatusCode.Unauthorized, "UNAUTHENTICATED", "session ended"),
        };
        DirectorLicensingViewModel viewModel = await ReadyViewModelAsync(client);

        Assert.False(await viewModel.RedeemInvitationAsync("INVITE-SECRET"));
        Assert.False(viewModel.IsSignedIn);
        Assert.False(viewModel.HasDirectorToken);
    }

    [Fact]
    public async Task SchoolRequestRefreshRecordsTenantAndPrefillsTrialTenant()
    {
        var client = new Fake13();
        DirectorLicensingViewModel viewModel = await ReadyViewModelAsync(client);
        viewModel.SchoolRequestIdText = D(SchoolRequestId);

        Assert.True(await viewModel.RefreshSchoolRequestAsync());
        Assert.Equal(TenantId, viewModel.LastKnownTenantId);
        Assert.Equal(D(TenantId), viewModel.TrialTenantIdText);
        Assert.Single(viewModel.SchoolRequestLines);
        Assert.Contains("Completed", viewModel.SchoolRequestLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenAssignmentHappyPathRaisesVerifiedPilotHandoffWithoutRetainingSchoolToken()
    {
        var client = new Fake13();
        DirectorLicensingViewModel viewModel = await ReadyViewModelAsync(client);
        viewModel.AssignmentIdText = D(AssignmentId);
        DirectorAssignmentSchoolSessionReady? ready = null;
        viewModel.AssignmentSchoolSessionReady += handoff => ready = handoff;

        Assert.True(await viewModel.OpenAssignmentIntoPilotAsync());

        Assert.Equal(new[] { AssignmentId }, client.OpenCalls);
        Assert.Equal(new[] { ("school-token", SchoolCode) }, client.MeCalls);
        Assert.NotNull(ready);
        Assert.Equal(ServerUri, ready!.ServerUri);
        Assert.Equal("school-token", ready.LoginResponse.SessionToken);
        Assert.Equal(TenantId, ready.TenantId);
        Assert.Equal(SchoolCode, ready.SchoolCode);
        Assert.Equal(AssignmentId, ready.AssignmentId);
        Assert.Equal(LocalUserId, ready.LoginResponse.Session.UserId);
        // Director session is untouched by the school handoff (separate session types).
        Assert.True(viewModel.IsSignedIn);
        Assert.True(viewModel.HasDirectorToken);
        viewModel.Dispose();
        Assert.False(viewModel.HasDirectorToken);
    }

    [Fact]
    public async Task OpenAssignmentRejectsMismatchedPilotIdentityAndRaisesNothing()
    {
        var client = new Fake13 { MeResult = MeInfo(OtherTenantId, SchoolCode, 3) };
        DirectorLicensingViewModel viewModel = await ReadyViewModelAsync(client);
        viewModel.AssignmentIdText = D(AssignmentId);
        int raised = 0;
        viewModel.AssignmentSchoolSessionReady += _ => raised++;

        Assert.False(await viewModel.OpenAssignmentIntoPilotAsync());
        Assert.Equal(0, raised);
        Assert.Contains("لا تطابق", viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenAssignmentBoundSchoolMismatchAbortsBeforeAndAfterOpen()
    {
        // Known school (from a refreshed school request) vs bound school: abort pre-open.
        var client = new Fake13();
        DirectorLicensingViewModel viewModel = new(
            new RecordingErrorSink(), client, new FakeInspector13(),
            serverUri: ServerUri,
            boundSchoolCodeProvider: () => OtherSchoolCode);
        viewModel.Contact = "director@example.test";
        Assert.True(await viewModel.ProbeCapabilitiesAsync());
        Assert.True(await viewModel.DirectorLoginAsync("correct-password"));
        viewModel.SchoolRequestIdText = D(SchoolRequestId);
        Assert.True(await viewModel.RefreshSchoolRequestAsync());
        viewModel.AssignmentIdText = D(AssignmentId);

        Assert.False(await viewModel.OpenAssignmentIntoPilotAsync());
        Assert.Empty(client.OpenCalls);

        // Unknown school pre-open: the open happens, then the bound check aborts
        // before /auth/me and any handoff.
        var client2 = new Fake13();
        DirectorLicensingViewModel viewModel2 = new(
            new RecordingErrorSink(), client2, new FakeInspector13(),
            serverUri: ServerUri,
            boundSchoolCodeProvider: () => OtherSchoolCode);
        viewModel2.Contact = "director@example.test";
        Assert.True(await viewModel2.ProbeCapabilitiesAsync());
        Assert.True(await viewModel2.DirectorLoginAsync("correct-password"));
        viewModel2.AssignmentIdText = D(AssignmentId);
        int raised = 0;
        viewModel2.AssignmentSchoolSessionReady += _ => raised++;

        Assert.False(await viewModel2.OpenAssignmentIntoPilotAsync());
        Assert.Equal(new[] { AssignmentId }, client2.OpenCalls);
        Assert.Empty(client2.MeCalls);
        Assert.Equal(0, raised);
        Assert.Contains("مرتبط بمؤسسة أخرى", viewModel2.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenAssignmentTrialLicenceMapsToTrialWorkspaceMessage()
    {
        var client = new Fake13
        {
            OpenException = new Pencil2ApiException(
                HttpStatusCode.Forbidden, "LICENSE_TRIAL_WORKSPACE_REQUIRED", "trial workspace required"),
        };
        DirectorLicensingViewModel viewModel = await ReadyViewModelAsync(client);
        viewModel.AssignmentIdText = D(AssignmentId);
        int raised = 0;
        viewModel.AssignmentSchoolSessionReady += _ => raised++;

        Assert.False(await viewModel.OpenAssignmentIntoPilotAsync());
        Assert.Contains("مساحة التجربة", viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, raised);
        Assert.Empty(client.MeCalls);
    }

    [Fact]
    public async Task TransferJourneyCreatesWithOptionalTargetAndRefreshes()
    {
        var client = new Fake13();
        DirectorLicensingViewModel viewModel = await ReadyViewModelAsync(client);
        viewModel.AssignmentIdText = D(AssignmentId);
        viewModel.TargetTenantIdText = "not-a-guid";
        Assert.False(await viewModel.CreateTransferAsync());
        Assert.Empty(client.TransferCalls);

        viewModel.TargetTenantIdText = string.Empty;
        viewModel.TransferReason = "انتقال معلن";
        Assert.True(await viewModel.CreateTransferAsync());
        DirectorTransferCreateRequest sent = Assert.Single(client.TransferCalls);
        Assert.Equal(AssignmentId, sent.AssignmentId);
        Assert.Null(sent.TargetTenantId);
        Assert.Equal("انتقال معلن", sent.Reason);
        Assert.Equal(TransferId, viewModel.LastTransferId);
        Assert.Equal(D(TransferId), viewModel.TransferIdText);
        Assert.Single(viewModel.TransferLines);

        Assert.True(await viewModel.RefreshTransferAsync());
        Assert.Contains("Requested", viewModel.TransferLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TrialOpenSuccessIsDisplayOnlyAndExpiredMapsToArabic()
    {
        var client = new Fake13();
        DirectorLicensingViewModel viewModel = await ReadyViewModelAsync(client);
        viewModel.TrialWorkspaceIdText = D(WorkspaceId);

        Assert.True(await viewModel.OpenTrialWorkspaceAsync());
        Assert.Single(viewModel.TrialLines);
        Assert.Contains("TrialActive", viewModel.TrialLines[0], StringComparison.Ordinal);
        // Documented gap: no school token is issued, so no shell entry is attempted.
        Assert.Contains("لم يُرجع بعد رمز جلسة مدرسية", viewModel.StatusMessage, StringComparison.Ordinal);

        client.TrialOpenException = new Pencil2ApiException(
            HttpStatusCode.Conflict, "TRIAL_EXPIRED", "expired");
        Assert.False(await viewModel.OpenTrialWorkspaceAsync());
        Assert.Contains("انتهت فترة التجربة", viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CorrectionsPostOnlyReviewedDataAndTheExpectedRevision()
    {
        var handler = new RecordingHandler13(_ => JsonResponse(HttpStatusCode.OK, "{\"status\":\"Pending\"}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });
        var correction = new DirectorSchoolRequestCreateRequest(
            "NewSchool", "0001E", "School", "Academy", "District", "Commune", ["primary"]);
        await client.ResubmitSchoolAsync(ServerUri, "token", SchoolRequestId, 4, correction);
        await client.ResubmitSubscriptionAsync(ServerUri, "token", TransferId, 6);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal($"/api/v1/director/school-requests/{SchoolRequestId:D}/resubmit", handler.Requests[0].Uri.AbsolutePath);
        Assert.Equal($"/api/v1/director/subscription-requests/{TransferId:D}/resubmit", handler.Requests[1].Uri.AbsolutePath);
        using var first = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal("0001E", first.RootElement.GetProperty("schoolCode").GetString());
        Assert.Equal(4, first.RootElement.GetProperty("revision").GetInt32());
        using var second = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.Equal(6, second.RootElement.GetProperty("revision").GetInt32());
        Assert.Single(second.RootElement.EnumerateObject());
    }

    [Fact]
    public async Task SignOutRevokesAndForgetsThePreviousDirectorsSchool()
    {
        var client = new Fake13();
        using var model = await ReadyViewModelAsync(client);
        model.AssignmentIdText = D(AssignmentId);
        model.SchoolName = "Sample";
        model.SubscriptionLines.Add("Pending request");
        Assert.True(await model.SignOutAsync());
        Assert.Equal("director-token", client.RevokedToken);
        Assert.Empty(model.AssignmentIdText);
        Assert.Empty(model.SchoolName);
        Assert.Empty(model.SubscriptionLines);
        Assert.False(model.IsSignedIn);
        Assert.False(model.HasDirectorToken);
    }

    [Fact]
    public async Task TrialHandoffOnlyAcceptsTheIsolatedTenantAndRechecksItsIdentity()
    {
        var client = new Fake13
        {
            TrialSession = OpenResponse(TenantId, accessGeneration: 1),
            MeResult = MeInfo(WorkspaceId, SchoolCode, 1),
        };
        using var model = await ReadyViewModelAsync(client);
        model.AssignmentIdText = D(AssignmentId);
        DirectorAssignmentSchoolSessionReady? handoff = null;
        model.AssignmentSchoolSessionReady += value => handoff = value;
        Assert.False(await model.OpenTrialWorkspaceAsync());
        Assert.Null(handoff);
        Assert.Empty(client.MeCalls);
        client.TrialSession = OpenResponse(WorkspaceId, accessGeneration: 1);
        Assert.True(await model.OpenTrialWorkspaceAsync());
        Assert.NotNull(handoff);
        Assert.Single(client.MeCalls);
    }

    [Fact]
    public async Task TrialReviewJourneyCreatesAndRefreshesOwnerMessage()
    {
        var client = new Fake13();
        DirectorLicensingViewModel viewModel = await ReadyViewModelAsync(client);
        viewModel.TrialReason = "  ";
        Assert.False(await viewModel.CreateTrialReviewAsync());

        viewModel.TrialReason = "تجربة سابقة محتملة";
        Assert.True(await viewModel.CreateTrialReviewAsync());
        Assert.Equal(ReviewId, viewModel.LastTrialReviewId);
        Assert.Equal(D(ReviewId), viewModel.TrialReviewIdText);

        Assert.True(await viewModel.RefreshTrialReviewAsync());
        Assert.Contains("تمت الموافقة على التجربة", viewModel.TrialLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public void LoginWindowKeepsSchoolSignInAndAddsUnit13DirectorSections()
    {
        string xaml = File.ReadAllText(Path.Combine(
            SolutionPaths.Root, "src", "Pencil2.App", "Startup", "LoginWindow.xaml"));
        Assert.Contains("x:Name=\"LoginButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"Login_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorInvitationCodeBox\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorRedeem_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorRefreshSchoolRequest_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorOpenAssignment_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorCreateTransfer_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorRefreshTransfer_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorOpenTrial_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorCreateTrialReview_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"DirectorRefreshTrialReview_Click\"", xaml, StringComparison.Ordinal);
    }

    private sealed record RecordedRequest13(
        Uri Uri,
        HttpMethod Method,
        string? Body,
        string? Authorization,
        string? SchoolCodeHeader,
        string? SessionTokenHeader,
        string? OfficeBindingHeader);

    private sealed class RecordingHandler13(
        Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<RecordedRequest13> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add(new RecordedRequest13(
                request.RequestUri!,
                request.Method,
                body,
                request.Headers.Authorization?.ToString(),
                Header(request, "X-School-Code"),
                Header(request, "X-Session-Token"),
                Header(request, "X-Office-Binding")));
            return respond(request);
        }

        private static string? Header(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out IEnumerable<string>? values)
                ? string.Join(",", values)
                : null;
    }
}
