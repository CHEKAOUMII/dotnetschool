using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pencil2.App.DirectorLicensing;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.ImportCenter.SchoolProfiles;
using Xunit;

namespace Pencil2.App.Tests;

/// <summary>
/// Stage-13 desktop director journeys (synthetic data only, stubbed
/// transport): disabled-by-default opt-in, capabilities gating, account
/// register/verify/login wire shapes, bearer school + subscription calls
/// with idempotency, unauthorized-origin rejection before any send, the
/// view-model journey validation/idempotency rules, and the stage-05 file
/// merge policy (proposed values fill, conflicts stay manual).
/// </summary>
public sealed class DirectorLicenseDirectorLicensingTests
{
    private static readonly Uri ServerUri = new("https://staging.example.test/");
    private static readonly Guid RequestId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SubscriptionId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static ServerPilotOptions PilotOptions() => new(Enabled: true);

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    // ---------- options ----------

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData(" True ", true)]
    public void OptInIsDisabledUnlessExplicitlyEnabled(string? raw, bool expected) =>
        Assert.Equal(expected, DirectorLicensingOptions.IsEnabledValue(raw));

    [Fact]
    public void OptionsDefaultToDisabledAndReadEnvironmentVariable()
    {
        Assert.False(new DirectorLicensingOptions().Enabled);
        Assert.False(DirectorLicensingOptions.Disabled.Enabled);

        string? queriedName = null;
        DirectorLicensingOptions enabled = DirectorLicensingOptions.FromEnvironment(name =>
        {
            queriedName = name;
            return "1";
        });
        Assert.True(enabled.Enabled);
        Assert.Equal(DirectorLicensingOptions.EnabledEnvironmentVariable, queriedName);
        Assert.False(DirectorLicensingOptions.FromEnvironment(_ => null).Enabled);
    }

    // ---------- HTTP client wire contract ----------

    [Fact]
    public async Task RegisterSendsPostToAccountsWithExactBodyAndNoBearerOrSchoolCode()
    {
        var handler = new RecordingHandler(_ => JsonResponse(
            HttpStatusCode.Created,
            "{\"id\":\"11111111-1111-1111-1111-111111111111\",\"status\":\"Pending\"}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorAccountAcknowledgement result = await client.RegisterAccountAsync(
            ServerUri, "مدير تجريبي", "director@example.test", "correct-password");

        Assert.Equal("Pending", result.Status);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://staging.example.test/api/v1/director/accounts", request.Uri.ToString());
        Assert.Null(request.Authorization);
        Assert.Null(request.SchoolCodeHeader);
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.Equal("مدير تجريبي", body.RootElement.GetProperty("fullName").GetString());
        Assert.Equal("director@example.test", body.RootElement.GetProperty("contact").GetString());
        Assert.Equal("correct-password", body.RootElement.GetProperty("password").GetString());
    }

    [Fact]
    public async Task PersonalDeviceKeyIsProtectedAndReusedOnlyForSameAccountAndServer()
    {
        var folder = System.IO.Directory.CreateTempSubdirectory("nibras-device-");
        try
        {
            var store = new DirectorDeviceKeyStore(folder.FullName);
            const string secret = "synthetic-device-secret";
            const string contact = "director@example.test";
            var handler = new RecordingHandler(_ => JsonResponse(HttpStatusCode.OK,
                """{"token":"session","deviceKey":"synthetic-device-secret"}"""));
            var client = new DirectorLicensingHttpClient(PilotOptions(), _ =>
                new HttpClient(handler, disposeHandler: false) { BaseAddress = ServerUri }, store);
            Assert.Null((await client.LoginAsync(ServerUri, contact, "test")).DeviceKey);
            Assert.Equal(secret, store.Read(ServerUri, "DIRECTOR@example.test"));
            Assert.Null(store.Read(ServerUri, "other@example.test"));
            Assert.Null(store.Read(new Uri("https://other.example.test/"), contact));
            string path = Assert.Single(folder.GetFiles()).FullName;
            Assert.DoesNotContain(secret, Encoding.UTF8.GetString(await System.IO.File.ReadAllBytesAsync(path)), StringComparison.Ordinal);
            await client.LoginAsync(ServerUri, contact, "test");
            using var sent = JsonDocument.Parse(handler.Requests[1].Body!);
            Assert.Equal(secret, sent.RootElement.GetProperty("deviceKey").GetString());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AccountToolsUsePersonalBearerOnlyAfterLogin()
    {
        var handler = new RecordingHandler(request => request.Method == HttpMethod.Get
            ? JsonResponse(HttpStatusCode.OK, """[{"id":"11111111-1111-1111-1111-111111111111","displayName":"PC","status":"Active"}]""")
            : JsonResponse(HttpStatusCode.Accepted, "{}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ =>
            new HttpClient(handler, disposeHandler: false) { BaseAddress = ServerUri });
        await client.RequestRecoveryAsync(ServerUri, "test@example.test", false);
        await client.RequestRecoveryAsync(ServerUri, "test@example.test", true);
        await client.CompleteRecoveryAsync(ServerUri, "test@example.test", "123456", "test");
        DirectorPersonalDevice device = Assert.Single(await client.ListDevicesAsync(ServerUri, "session"));
        await client.RevokeDeviceAsync(ServerUri, "session", device.Id);
        await client.RequestClosureAsync(ServerUri, "session", "test");
        Assert.Equal(6, handler.Requests.Count);
        Assert.All(handler.Requests.Take(3), r => Assert.DoesNotContain("Authorization", r.AllHeaders, StringComparison.Ordinal));
        Assert.All(handler.Requests.Skip(3), r => Assert.Equal("Bearer session", r.Authorization));
        Assert.EndsWith($"/devices/{device.Id:D}/revoke", handler.Requests[4].Uri.AbsolutePath, StringComparison.Ordinal);
        Assert.EndsWith("/account/close", handler.Requests[5].Uri.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyAndLoginSendExactBodiesAndLoginParsesTokenAndAlias()
    {
        Func<HttpRequestMessage, HttpResponseMessage> responder = request =>
            request.RequestUri!.AbsolutePath.EndsWith("/verify", StringComparison.Ordinal)
                ? JsonResponse(HttpStatusCode.OK, "{\"verified\":true,\"status\":\"Active\"}")
                : JsonResponse(HttpStatusCode.OK, "{\"token\":\"tok-primary\",\"directorId\":\"11111111-1111-1111-1111-111111111111\",\"verified\":true,\"status\":\"Active\"}");
        var handler = new RecordingHandler(request => responder(request));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorAccountAcknowledgement verified = await client.VerifyContactAsync(
            ServerUri, "director@example.test", "123456");
        DirectorLoginResponse login = await client.LoginAsync(
            ServerUri, "director@example.test", "correct-password");

        Assert.Equal(true, verified.Verified);
        Assert.Equal("tok-primary", login.EffectiveToken);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://staging.example.test/api/v1/director/verify", handler.Requests[0].Uri.ToString());
        using JsonDocument verifyBody = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal("director@example.test", verifyBody.RootElement.GetProperty("contact").GetString());
        Assert.Equal("123456", verifyBody.RootElement.GetProperty("code").GetString());
        Assert.Equal("https://staging.example.test/api/v1/director/login", handler.Requests[1].Uri.ToString());
        using JsonDocument loginBody = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.Equal("correct-password", loginBody.RootElement.GetProperty("password").GetString());
        Assert.DoesNotContain("Authorization", handler.Requests[1].AllHeaders, StringComparison.Ordinal);

        // Servers that only emit the sessionToken alias are accepted too.
        responder = _ => JsonResponse(HttpStatusCode.OK, "{\"sessionToken\":\"tok-alias\"}");
        DirectorLoginResponse aliased = await client.LoginAsync(
            ServerUri, "director@example.test", "correct-password");
        Assert.Equal("tok-alias", aliased.EffectiveToken);
    }

    [Fact]
    public async Task CapabilitiesRequireDirectorLicensingTrue()
    {
        Func<HttpRequestMessage, HttpResponseMessage> responder =
            _ => JsonResponse(HttpStatusCode.OK, "{\"directorLicensing\":true,\"other\":1}");
        var handler = new RecordingHandler(request => responder(request));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        Assert.True((await client.GetCapabilitiesAsync(ServerUri)).DirectorLicensing);
        Assert.Equal("https://staging.example.test/api/v1/capabilities", handler.Requests[0].Uri.ToString());
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);

        responder = _ => JsonResponse(HttpStatusCode.OK, "{\"directorLicensing\":false}");
        Assert.False((await client.GetCapabilitiesAsync(ServerUri)).DirectorLicensing);

        responder = _ => JsonResponse(HttpStatusCode.NotFound, "{\"code\":\"NOT_FOUND\",\"message\":\"missing\"}");
        Assert.False((await client.GetCapabilitiesAsync(ServerUri)).DirectorLicensing);
    }

    [Fact]
    public async Task SchoolCreateSendsBearerAndReviewedFieldsOnly()
    {
        var handler = new RecordingHandler(_ => JsonResponse(
            HttpStatusCode.Created,
            "{\"id\":\"22222222-2222-2222-2222-222222222222\",\"status\":\"Pending\",\"revision\":1}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });
        var payload = new DirectorSchoolRequestCreateRequest(
            DirectorSchoolRequestKinds.NewSchool,
            "SCH-001",
            "ثانوية التجربة",
            "أكاديمية التجربة",
            "مديرية التجربة",
            "جماعة التجربة",
            [CycleCodes.Collegial]);

        DirectorSchoolRequestCreatedResponse created = await client.CreateSchoolRequestAsync(
            ServerUri, "director-token", payload);

        Assert.Equal(RequestId, created.Id);
        Assert.Equal("Pending", created.Status);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("https://staging.example.test/api/v1/director/school-requests", request.Uri.ToString());
        Assert.Equal("Bearer director-token", request.Authorization);
        Assert.Null(request.IdempotencyKey);
        using JsonDocument body = JsonDocument.Parse(request.Body!);
        Assert.Equal("NewSchool", body.RootElement.GetProperty("kind").GetString());
        Assert.Equal("SCH-001", body.RootElement.GetProperty("schoolCode").GetString());
        Assert.Equal("ثانوية التجربة", body.RootElement.GetProperty("schoolName").GetString());
        Assert.Equal("أكاديمية التجربة", body.RootElement.GetProperty("academy").GetString());
        Assert.Equal("مديرية التجربة", body.RootElement.GetProperty("directorate").GetString());
        Assert.Equal("جماعة التجربة", body.RootElement.GetProperty("commune").GetString());
        Assert.Equal(CycleCodes.Collegial, body.RootElement.GetProperty("cycles")[0].GetString());
        Assert.DoesNotContain("director-token", request.Body!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubscriptionCreateSendsIdempotencyKeyAndKindAndListParsesItems()
    {
        var handler = new RecordingHandler(request =>
            request.Method == HttpMethod.Post
                ? JsonResponse(HttpStatusCode.Created, "{\"id\":\"33333333-3333-3333-3333-333333333333\",\"kind\":\"Renewal\",\"status\":\"Pending\"}")
                : JsonResponse(HttpStatusCode.OK, "{\"items\":[{\"id\":\"33333333-3333-3333-3333-333333333333\",\"kind\":\"Renewal\",\"status\":\"Approved\",\"message\":\"أكمل مرجع التسوية\",\"createdAt\":\"2026-12-01T08:00:00Z\",\"revision\":2,\"licenseEndsAt\":\"2027-12-01T08:00:00Z\"}]}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        DirectorSubscriptionRequestCreatedResponse created = await client.CreateSubscriptionRequestAsync(
            ServerUri, "director-token", DirectorSubscriptionRequestKinds.Renewal, "idem-42");
        DirectorSubscriptionListResponse list = await client.ListSubscriptionRequestsAsync(
            ServerUri, "director-token");

        Assert.Equal(SubscriptionId, created.Id);
        RecordedRequest create = handler.Requests[0];
        Assert.Equal("https://staging.example.test/api/v1/director/subscription-requests", create.Uri.ToString());
        Assert.Equal("Bearer director-token", create.Authorization);
        Assert.Equal("idem-42", create.IdempotencyKey);
        using JsonDocument body = JsonDocument.Parse(create.Body!);
        Assert.Equal("Renewal", body.RootElement.GetProperty("kind").GetString());
        Assert.False(body.RootElement.TryGetProperty("status", out _));

        DirectorSubscriptionRequestItem item = Assert.Single(list.Items);
        Assert.Equal(SubscriptionId, item.Id);
        Assert.Equal("Renewal", item.Kind);
        Assert.Equal("Approved", item.Status);
        Assert.Equal("أكمل مرجع التسوية", item.Message);
        Assert.NotNull(item.CreatedAt);
        Assert.Equal(2, item.Revision);
        Assert.Equal(new DateTimeOffset(2027, 12, 1, 8, 0, 0, TimeSpan.Zero), item.LicenseEndsAt);
    }

    [Fact]
    public async Task UnauthorizedOriginIsRejectedBeforeAnySend()
    {
        var handler = new RecordingHandler(_ => JsonResponse(HttpStatusCode.OK, "{}"));
        var options = new ServerPilotOptions(
            Enabled: true,
            AllowedServerOrigins: ["https://staging.example.test/"]);
        var client = new DirectorLicensingHttpClient(options, _ => new HttpClient(handler) { BaseAddress = ServerUri });

        await Assert.ThrowsAsync<ArgumentException>(() => client.LoginAsync(
            new Uri("https://evil.example.test/"), "director@example.test", "correct-password"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ApiErrorSurfacesStatusAndCode()
    {
        var handler = new RecordingHandler(_ => JsonResponse(
            HttpStatusCode.UnprocessableEntity,
            "{\"code\":\"VALIDATION_FAILED\",\"message\":\"حقل ناقص\"}"));
        var client = new DirectorLicensingHttpClient(PilotOptions(), _ => new HttpClient(handler) { BaseAddress = ServerUri });

        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() => client.RegisterAccountAsync(
            ServerUri, "مدير تجريبي", "director@example.test", "correct-password"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, ex.StatusCode);
        Assert.Equal("VALIDATION_FAILED", ex.ErrorCode);
    }

    // ---------- view-model journey ----------

    private sealed class FakeDirectorClient : IDirectorLicensingClient
    {
        public bool Capabilities { get; set; } = true;

        public Pencil2ApiException? LoginException { get; set; }

        public bool FailNextSubscriptionCreate { get; set; }

        public DirectorLoginResponse LoginResult { get; set; } = new() { Token = "director-token" };

        public List<(string FullName, string Contact, string Password)> RegisterCalls { get; } = [];

        public List<(string Contact, string Code)> VerifyCalls { get; } = [];

        public List<(string? Token, DirectorSchoolRequestCreateRequest Request)> SchoolCalls { get; } = [];

        public List<(string? Token, string Kind, string IdempotencyKey)> SubscriptionCalls { get; } = [];

        public IReadOnlyList<DirectorSubscriptionRequestItem> ListItems { get; set; } =
        [
            new()
            {
                Id = SubscriptionId,
                Kind = DirectorSubscriptionRequestKinds.Purchase,
                Status = "Pending",
                CreatedAtUtc = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero),
            },
        ];

        public Task<DirectorCapabilitiesResponse> GetCapabilitiesAsync(Uri serverUri, CancellationToken ct = default) =>
            Task.FromResult(new DirectorCapabilitiesResponse { DirectorLicensing = Capabilities });

        public Task<DirectorAccountAcknowledgement> RegisterAccountAsync(
            Uri serverUri, string fullName, string contact, string password, CancellationToken ct = default)
        {
            RegisterCalls.Add((fullName, contact, password));
            return Task.FromResult(new DirectorAccountAcknowledgement { Status = "Pending" });
        }

        public Task<DirectorAccountAcknowledgement> VerifyContactAsync(
            Uri serverUri, string contact, string code, CancellationToken ct = default)
        {
            VerifyCalls.Add((contact, code));
            return Task.FromResult(new DirectorAccountAcknowledgement { Verified = true, Status = "Active" });
        }

        public Task<DirectorLoginResponse> LoginAsync(
            Uri serverUri, string contact, string password, CancellationToken ct = default) =>
            LoginException is not null
                ? Task.FromException<DirectorLoginResponse>(LoginException)
                : Task.FromResult(LoginResult);

        public Task<DirectorSchoolRequestCreatedResponse> CreateSchoolRequestAsync(
            Uri serverUri, string directorToken, DirectorSchoolRequestCreateRequest request, CancellationToken ct = default)
        {
            SchoolCalls.Add((directorToken, request));
            return Task.FromResult(new DirectorSchoolRequestCreatedResponse
            {
                Id = RequestId,
                Status = "Pending",
                Revision = 1,
            });
        }

        public Task<DirectorSubscriptionRequestCreatedResponse> CreateSubscriptionRequestAsync(
            Uri serverUri, string directorToken, string kind, string idempotencyKey, CancellationToken ct = default)
        {
            SubscriptionCalls.Add((directorToken, kind, idempotencyKey));
            if (FailNextSubscriptionCreate)
            {
                FailNextSubscriptionCreate = false;
                throw new Pencil2ApiException(
                    HttpStatusCode.ServiceUnavailable, "UNAVAILABLE", "synthetic outage");
            }

            return Task.FromResult(new DirectorSubscriptionRequestCreatedResponse
            {
                Id = SubscriptionId,
                Kind = kind,
                Status = "Pending",
            });
        }

        public Task<DirectorSubscriptionListResponse> ListSubscriptionRequestsAsync(
            Uri serverUri, string directorToken, CancellationToken ct = default) =>
            Task.FromResult(new DirectorSubscriptionListResponse { Items = ListItems });
    }

    private sealed class FakeDirectorInspector : IDirectorSchoolIdentityFileInspector
    {
        public SchoolIdentityFileProposal? Proposal { get; set; }

        public bool ThrowOnInspect { get; set; }

        public Task<SchoolIdentityFileProposal> InspectAsync(string path, CancellationToken ct = default) =>
            ThrowOnInspect || Proposal is null
                ? Task.FromException<SchoolIdentityFileProposal>(new InvalidDataException("synthetic unreadable file"))
                : Task.FromResult(Proposal);
    }

    private static DirectorLicensingViewModel NewViewModel(
        FakeDirectorClient client, FakeDirectorInspector? inspector = null) =>
        new(new RecordingErrorSink(), client, inspector ?? new FakeDirectorInspector(), serverUri: ServerUri);

    private static async Task<DirectorLicensingViewModel> SignedInViewModelAsync(FakeDirectorClient client)
    {
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        viewModel.Contact = "director@example.test";
        Assert.True(await viewModel.DirectorLoginAsync("correct-password"));
        Assert.True(viewModel.IsSignedIn);
        return viewModel;
    }

    [Fact]
    public async Task RegisterVerifyLoginThenSchoolAndSubscriptionJourney()
    {
        var client = new FakeDirectorClient();
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        viewModel.FullName = "مدير تجريبي";
        viewModel.Contact = "director@example.test";
        viewModel.VerificationCode = "123456";

        Assert.True(await viewModel.RegisterAsync("correct-password"));
        Assert.Equal(("مدير تجريبي", "director@example.test", "correct-password"), Assert.Single(client.RegisterCalls));
        Assert.True(await viewModel.VerifyContactAsync());
        Assert.Equal(("director@example.test", "123456"), Assert.Single(client.VerifyCalls));
        Assert.False(viewModel.IsSignedIn);

        Assert.True(await viewModel.DirectorLoginAsync("correct-password"));
        Assert.True(viewModel.IsSignedIn);
        Assert.True(viewModel.HasDirectorToken);

        viewModel.SchoolCode = "SCH-001";
        viewModel.SchoolName = "ثانوية التجربة";
        viewModel.CycleCollegial = true;
        Assert.True(await viewModel.CreateSchoolRequestAsync());
        (string? schoolToken, DirectorSchoolRequestCreateRequest schoolRequest) = Assert.Single(client.SchoolCalls);
        Assert.Equal("director-token", schoolToken);
        Assert.Equal(DirectorSchoolRequestKinds.NewSchool, schoolRequest.Kind);
        Assert.Equal([CycleCodes.Collegial], schoolRequest.Cycles);
        Assert.Equal(RequestId, viewModel.LastSchoolRequestId);

        viewModel.IsPurchase = false;
        Assert.True(await viewModel.CreateSubscriptionRequestAsync());
        (string? subscriptionToken, string subscriptionKind, string key) = Assert.Single(client.SubscriptionCalls);
        Assert.Equal("director-token", subscriptionToken);
        Assert.Equal(DirectorSubscriptionRequestKinds.Renewal, subscriptionKind);
        Assert.False(string.IsNullOrWhiteSpace(key));
        Assert.Single(viewModel.SubscriptionLines);
    }

    [Fact]
    public async Task SchoolCreateRequiresSignInSchoolIdentityAndCycle()
    {
        var client = new FakeDirectorClient();
        DirectorLicensingViewModel viewModel = NewViewModel(client);

        Assert.False(await viewModel.CreateSchoolRequestAsync());
        Assert.Contains("سجّل دخول المدير", viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(client.SchoolCalls);

        viewModel = await SignedInViewModelAsync(client);
        Assert.False(await viewModel.CreateSchoolRequestAsync());
        Assert.Contains("رمز المؤسسة", viewModel.ErrorMessage, StringComparison.Ordinal);

        viewModel.SchoolCode = "SCH-001";
        viewModel.SchoolName = "ثانوية التجربة";
        Assert.False(await viewModel.CreateSchoolRequestAsync());
        Assert.Contains("سلكًا تعليميًا", viewModel.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(client.SchoolCalls);
    }

    [Fact]
    public async Task SubscriptionIdempotencyKeyReusedAcrossRetryAndRotatedAfterSuccess()
    {
        var client = new FakeDirectorClient { FailNextSubscriptionCreate = true };
        DirectorLicensingViewModel viewModel = await SignedInViewModelAsync(client);

        Assert.False(await viewModel.CreateSubscriptionRequestAsync());
        Assert.True(await viewModel.CreateSubscriptionRequestAsync());
        Assert.True(await viewModel.CreateSubscriptionRequestAsync());
        Assert.Equal(3, client.SubscriptionCalls.Count);
        Assert.Equal(client.SubscriptionCalls[0].IdempotencyKey, client.SubscriptionCalls[1].IdempotencyKey);
        Assert.NotEqual(client.SubscriptionCalls[1].IdempotencyKey, client.SubscriptionCalls[2].IdempotencyKey);
    }

    [Fact]
    public async Task FailedLoginMapsToArabicAndStaysSignedOut()
    {
        var client = new FakeDirectorClient
        {
            LoginException = new Pencil2ApiException(
                HttpStatusCode.Unauthorized, "INVALID_CREDENTIALS", "bad credentials"),
        };
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        viewModel.Contact = "director@example.test";

        Assert.False(await viewModel.DirectorLoginAsync("wrong-password"));
        Assert.False(viewModel.IsSignedIn);
        Assert.False(viewModel.HasDirectorToken);
        Assert.Contains("بيانات الدخول غير صحيحة", viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity, "بعض الحقول ناقصة أو غير صالحة.")]
    [InlineData(HttpStatusCode.InternalServerError, "تعذر إتمام العملية. تحقق من الاتصال ثم أعد المحاولة.")]
    public async Task LoginShowsLocalGuidanceWithoutServerExceptionDetails(HttpStatusCode status, string expected)
    {
        var client = new FakeDirectorClient
        {
            LoginException = new Pencil2ApiException(status, "UNKNOWN", "internal server details"),
        };
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        viewModel.Contact = "director@example.test";

        Assert.False(await viewModel.DirectorLoginAsync("wrong-password"));
        Assert.Equal(expected, viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LoginWithoutTokenIsRejected()
    {
        var client = new FakeDirectorClient { LoginResult = new DirectorLoginResponse() };
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        viewModel.Contact = "director@example.test";

        Assert.False(await viewModel.DirectorLoginAsync("correct-password"));
        Assert.False(viewModel.IsSignedIn);
        Assert.Contains("رمز جلسة صالحًا", viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CapabilityProbeGatesPanel()
    {
        var client = new FakeDirectorClient { Capabilities = true };
        DirectorLicensingViewModel viewModel = NewViewModel(client);
        Assert.True(await viewModel.ProbeCapabilitiesAsync());
        Assert.True(viewModel.IsCapabilityConfirmed);

        client.Capabilities = false;
        Assert.False(await viewModel.ProbeCapabilitiesAsync());
        Assert.False(viewModel.IsCapabilityConfirmed);
        Assert.Contains("لا يدعم", viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    private static SchoolIdentityFieldProvenance Provenance(
        string field, SchoolIdentityFieldState state, string? value = null) =>
        new(field, state, value, []);

    private static SchoolIdentityFileProposal ProposalWith(
        IReadOnlyDictionary<string, SchoolIdentityFieldProvenance> provenance,
        IReadOnlyList<SchoolIdentityFieldConflict>? conflicts = null,
        IReadOnlyList<string>? cycles = null) =>
        new(
            provenance.GetValueOrDefault(SchoolIdentityFields.SchoolCode)?.Value,
            provenance.GetValueOrDefault(SchoolIdentityFields.SchoolName)?.Value,
            provenance.GetValueOrDefault(SchoolIdentityFields.Academy)?.Value,
            provenance.GetValueOrDefault(SchoolIdentityFields.Directorate)?.Value,
            provenance.GetValueOrDefault(SchoolIdentityFields.Commune)?.Value,
            cycles ?? [],
            conflicts ?? [],
            provenance,
            SchoolIdentityFileKind.ListEleveWorkbook);

    private static Dictionary<string, SchoolIdentityFieldProvenance> AllMissing() =>
        SchoolIdentityFields.All.ToDictionary(
            field => field,
            field => Provenance(field, SchoolIdentityFieldState.Missing),
            StringComparer.Ordinal);

    [Fact]
    public async Task V08SecondFileNeverOverwritesFirstSchoolOrMixesCyclesOnConflict()
    {
        var first = AllMissing();
        first[SchoolIdentityFields.SchoolCode] = Provenance(SchoolIdentityFields.SchoolCode, SchoolIdentityFieldState.Proposed, "001E");
        var inspector = new FakeDirectorInspector { Proposal = ProposalWith(first) };
        var vm = NewViewModel(new FakeDirectorClient(), inspector);
        Assert.True(await vm.InspectFileAsync("first.xml"));
        var second = AllMissing();
        second[SchoolIdentityFields.SchoolName] = Provenance(SchoolIdentityFields.SchoolName, SchoolIdentityFieldState.Proposed, "School A");
        inspector.Proposal = ProposalWith(second);
        Assert.False(await vm.InspectFileAsync("second.xlsx"));
        Assert.Equal(string.Empty, vm.SchoolName);
        Assert.True(await vm.InspectFileAsync("second.xlsx", confirmCombination: prompt =>
            prompt.Contains("001E", StringComparison.Ordinal) && prompt.Contains("School A", StringComparison.Ordinal)));
        second[SchoolIdentityFields.SchoolCode] = Provenance(SchoolIdentityFields.SchoolCode, SchoolIdentityFieldState.Proposed, "002E");
        inspector.Proposal = ProposalWith(second, cycles: ["primary"]);
        Assert.False(await vm.InspectFileAsync("foreign.xml", confirmCombination: _ => true));
        Assert.Equal("001E", vm.SchoolCode);
        Assert.Equal("School A", vm.SchoolName);
        Assert.False(vm.CyclePrimary);
        Assert.Contains("002E", vm.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InspectionFillsProposedKeepsManualOnConflictAndUnionsCycles()
    {
        Dictionary<string, SchoolIdentityFieldProvenance> provenance = AllMissing();
        provenance[SchoolIdentityFields.SchoolCode] =
            Provenance(SchoolIdentityFields.SchoolCode, SchoolIdentityFieldState.Proposed, "SCH-777");
        provenance[SchoolIdentityFields.SchoolName] =
            Provenance(SchoolIdentityFields.SchoolName, SchoolIdentityFieldState.Proposed, "ثانوية من الملف");
        provenance[SchoolIdentityFields.Academy] =
            Provenance(SchoolIdentityFields.Academy, SchoolIdentityFieldState.Conflicting);
        SchoolIdentityFileProposal proposal = ProposalWith(
            provenance,
            conflicts:
            [
                new SchoolIdentityFieldConflict(
                    SchoolIdentityFields.Academy,
                    SchoolIdentityConflictCodes.MultipleValues,
                    []),
            ],
            cycles: [CycleCodes.Collegial]);
        var inspector = new FakeDirectorInspector { Proposal = proposal };
        var client = new FakeDirectorClient();
        DirectorLicensingViewModel viewModel = NewViewModel(client, inspector);
        viewModel.Academy = "أكاديمية يدوية";
        viewModel.Directorate = "مديرية يدوية";
        viewModel.CyclePrimary = true;

        Assert.True(await viewModel.InspectFileAsync("synthetic.xlsx"));

        Assert.Equal("SCH-777", viewModel.SchoolCode);
        Assert.Equal("ثانوية من الملف", viewModel.SchoolName);
        Assert.Equal("أكاديمية يدوية", viewModel.Academy);
        Assert.Equal("مديرية يدوية", viewModel.Directorate);
        Assert.True(viewModel.CyclePrimary);
        Assert.True(viewModel.CycleCollegial);
        Assert.False(viewModel.CycleQualifiant);
        Assert.Contains("تعارضات", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(
            SchoolIdentityFields.Academy,
            DirectorSchoolIdentityMerger.FieldsRequiringManualEntry(proposal));
    }

    [Fact]
    public async Task InspectionWithAllMissingValuesPreservesManualEntry()
    {
        var inspector = new FakeDirectorInspector { Proposal = ProposalWith(AllMissing()) };
        DirectorLicensingViewModel viewModel = NewViewModel(new FakeDirectorClient(), inspector);
        viewModel.SchoolCode = "MAN-001";
        viewModel.SchoolName = "مؤسسة يدوية";

        Assert.True(await viewModel.InspectFileAsync("synthetic.xml"));

        Assert.Equal("MAN-001", viewModel.SchoolCode);
        Assert.Equal("مؤسسة يدوية", viewModel.SchoolName);
    }

    [Fact]
    public async Task UnreadableFileReportsArabicErrorAndKeepsForm()
    {
        var inspector = new FakeDirectorInspector { ThrowOnInspect = true };
        DirectorLicensingViewModel viewModel = NewViewModel(new FakeDirectorClient(), inspector);
        viewModel.SchoolCode = "MAN-001";

        Assert.False(await viewModel.InspectFileAsync("synthetic.txt"));

        Assert.Equal("MAN-001", viewModel.SchoolCode);
        Assert.Contains("تعذر قراءة الملف", viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void LoginWindowKeepsSchoolSignInAndAddsCollapsedDirectorPanel()
    {
        string xaml = File.ReadAllText(Path.Combine(
            SolutionPaths.Root, "src", "Pencil2.App", "Startup", "LoginWindow.xaml"));
        Assert.Contains("x:Name=\"LoginButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Click=\"Login_Click\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorLicensingPanel\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorLicensingEntryPanel\" Visibility=\"Collapsed\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorRegisterPasswordBox\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DirectorLoginPasswordBox\"", xaml, StringComparison.Ordinal);
        Assert.Contains("حساب المدير", xaml, StringComparison.Ordinal);
    }

    private sealed record RecordedRequest(
        Uri Uri,
        HttpMethod Method,
        string? Body,
        string? Authorization,
        string? IdempotencyKey,
        string? SchoolCodeHeader,
        string AllHeaders);

    private sealed class RecordingHandler(
        Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add(new RecordedRequest(
                request.RequestUri!,
                request.Method,
                body,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("Idempotency-Key", out IEnumerable<string>? keys)
                    ? string.Join(",", keys)
                    : null,
                request.Headers.TryGetValues("X-School-Code", out IEnumerable<string>? schools)
                    ? string.Join(",", schools)
                    : null,
                string.Join(";", request.Headers.Select(header => header.Key))));
            return respond(request);
        }
    }
}
