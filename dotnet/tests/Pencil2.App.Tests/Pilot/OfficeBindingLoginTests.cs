using Pencil2.Domain.Grading;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Startup;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Common;
using Xunit;
using AppLoginRequest = Pencil2.App.Startup.LoginRequest;

namespace Pencil2.App.Tests.Pilot;

/// <summary>
/// Unit tests for desktop office binding storage (DPAPI separation from Remember Me),
/// unbound two-path enrollment (enrollment token & first-device directeur bind),
/// bound two-field sign-in, school switch ("تغيير المؤسسة"), and server revocation handling.
/// Synthetic data only; HTTP transport is stubbed locally.
/// </summary>
public sealed class OfficeBindingLoginTests : IDisposable
{
    private static readonly Uri ServerUri = new("https://staging.example.test/");
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Binding1 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly string ValidSecret = new('x', OfficeBindingToken.SecretLength);

    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "pencil2-office-binding-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private static ServerPilotOptions BoundModeOptions() =>
        new(Enabled: true)
        {
            TenantRoutingEnabled = true,
            OfficeBindingEnabled = true,
        };

    private static ServerPilotOptions LegacyRoutingOptions() =>
        new(Enabled: true)
        {
            TenantRoutingEnabled = true,
            OfficeBindingEnabled = false,
        };

    private static OfficeDeviceBindingWithSecret CreateSyntheticBinding(
        string origin = "https://staging.example.test",
        string schoolCode = "DEMO-A",
        string officeLabel = "الحراسة العامة - الشباك 1") =>
        new(
            new OfficeDeviceBinding(
                origin,
                TenantA,
                schoolCode,
                "ثانوية التجربة التأهيلية",
                "bG9nby1zZWVk",
                Binding1,
                officeLabel,
                DateTimeOffset.UtcNow),
            ValidSecret);

    private static LoginResponse CreateLoginResponse(string token, string userName, string role, string schoolCode) =>
        new(
            token,
            DateTimeOffset.UtcNow.AddHours(8),
            new SessionInfoDto(
                1,
                userName,
                null,
                role,
                false,
                [CycleCodes.Collegial],
                "2026/2027",
                1)
            {
                School = new SchoolSessionIdentity(TenantA, schoolCode, 1),
            });

    [Fact]
    public void StoreProtectsSecretAtRestAndFailsClosedOnCorruptOrMismatchedFiles()
    {
        Directory.CreateDirectory(_tempDir);
        string bindingPath = Path.Combine(_tempDir, "office-binding.json");
        var store = new OfficeDeviceBindingStore(bindingPath, new ReversibleXorProtector());

        OfficeDeviceBindingWithSecret input = CreateSyntheticBinding();
        store.Save(input);

        string rawJson = File.ReadAllText(bindingPath);
        Assert.DoesNotContain(ValidSecret, rawJson, StringComparison.Ordinal);

        OfficeDeviceBindingWithSecret? loaded = store.Load("https://staging.example.test/");
        Assert.NotNull(loaded);
        Assert.Equal(input.Binding.BindingId, loaded!.Binding.BindingId);
        Assert.Equal(ValidSecret, loaded.BindingSecret);

        // Wrong expected origin returns null (does not leak across server origins).
        Assert.Null(store.Load("https://other.example.test/"));

        // Corrupt JSON fails closed without throwing or defaulting to any school.
        File.WriteAllText(bindingPath, "{not-valid-json");
        Assert.Null(store.Load("https://staging.example.test/"));

        // Tampered cipher fails decryption and returns null.
        store.Save(input);
        var differentProtector = new OfficeDeviceBindingStore(bindingPath, new FailingProtector());
        Assert.Null(differentProtector.Load("https://staging.example.test/"));
    }

    [Fact]
    public async Task CopyingRememberedPilotFileGrantsZeroBindingAndEnforcesBindScreen()
    {
        Directory.CreateDirectory(_tempDir);
        string rememberedPath = Path.Combine(_tempDir, "pilot-login.json");
        string bindingPath = Path.Combine(_tempDir, "office-binding.json");

        var remembered = new RememberedPilotLogin(rememberedPath);
        remembered.Save(ServerUri.AbsoluteUri, "surv1", "DEMO-A");

        var bindingStore = new OfficeDeviceBindingStore(bindingPath, new ReversibleXorProtector());
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var session = CreateSession(handler, BoundModeOptions(), bindingStore);

        using var vm = new LoginViewModel(
            null, null, new RecordingErrorSink(), session, remembered, officeBindingStore: bindingStore);

        // Remembered schoolCode must NOT promote the device to bound status or fill SchoolCode.
        Assert.True(vm.IsOfficeBindingMode);
        Assert.False(vm.HasActiveOfficeBinding);
        Assert.True(vm.IsBindOfficePanelVisible);
        Assert.False(vm.IsLoginPanelVisible);
        Assert.False(vm.IsSchoolCodeVisible);
        Assert.Equal(string.Empty, vm.SchoolCode);
        Assert.Equal("surv1", vm.Username);

        // Even forcing LoginAsync while unbound fails closed with zero HTTP traffic.
        bool ok = await vm.LoginAsync(new AppLoginRequest("Secret123!", RememberMe: true));
        Assert.False(ok);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task BindWithEnrollmentThenTwoFieldLoginHidesSchoolCodeAndNeverSavesSchoolCodeInRemembered()
    {
        Directory.CreateDirectory(_tempDir);
        string rememberedPath = Path.Combine(_tempDir, "pilot-login.json");
        string bindingPath = Path.Combine(_tempDir, "office-binding.json");
        var remembered = new RememberedPilotLogin(rememberedPath);
        var bindingStore = new OfficeDeviceBindingStore(bindingPath, new ReversibleXorProtector());

        var handler = new RecordingHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/v1/auth/office-bindings/redeem")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new OfficeBindingCredentialsResponse(
                        TenantA,
                        "DEMO-A",
                        "ثانوية التجربة التأهيلية",
                        "bG9nby1zZWVk",
                        Binding1,
                        ValidSecret,
                        "الحراسة العامة - الشباك 1",
                        DateTimeOffset.UtcNow)),
                };
            }

            if (req.RequestUri!.AbsolutePath == "/api/v1/auth/login")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(CreateLoginResponse("tok-1", "surv1", Roles.Surveillant, "DEMO-A")),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var session = CreateSession(handler, BoundModeOptions(), bindingStore);
        using var vm = new LoginViewModel(
            null, null, new RecordingErrorSink(), session, remembered, officeBindingStore: bindingStore)
        {
            PilotOfficeBindingClientFactory = _ => new HttpClient(handler, disposeHandler: false) { BaseAddress = ServerUri },
            ServerUrl = ServerUri.AbsoluteUri,
            SchoolCode = "DEMO-A",
            OfficeLabel = "الحراسة العامة - الشباك 1",
        };

        bool bound = await vm.BindWithEnrollmentAsync("ENROLL-ONE-TIME-CODE");
        Assert.True(bound);
        Assert.True(vm.HasActiveOfficeBinding);
        Assert.True(vm.IsBoundLoginMode);
        Assert.True(vm.IsLoginPanelVisible);
        Assert.False(vm.IsBindOfficePanelVisible);
        Assert.False(vm.IsSchoolCodeVisible);
        Assert.Equal("ثانوية التجربة التأهيلية", vm.BoundSchoolDisplayName);
        Assert.Equal("الحراسة العامة - الشباك 1", vm.BoundOfficeLabel);
        Assert.Equal(string.Empty, vm.SchoolCode);

        // Two-field sign-in: user enters only Username + Password (no SchoolCode).
        vm.Username = "surv1";
        bool loggedIn = await vm.LoginAsync(new AppLoginRequest("Staff#2026", RememberMe: true));
        Assert.True(loggedIn);
        Assert.True(session.IsAuthenticated);
        Assert.Equal("DEMO-A", handler.LastSchoolCodeHeader);
        Assert.Equal(OfficeBindingToken.Format(Binding1, ValidSecret), handler.LastOfficeBindingHeader);

        // RememberedPilotLogin saves ONLY ServerUrl and Username, NEVER schoolCode or secret.
        RememberedPilotCredentials rememberedAfter = remembered.Load();
        Assert.Equal("surv1", rememberedAfter.UserName);
        Assert.Null(rememberedAfter.SchoolCode);
    }

    [Fact]
    public async Task FirstDeviceBindWithDirecteurWorksAndChangeSchoolClearsBindingAndSession()
    {
        Directory.CreateDirectory(_tempDir);
        string rememberedPath = Path.Combine(_tempDir, "pilot-login.json");
        string bindingPath = Path.Combine(_tempDir, "office-binding.json");
        var remembered = new RememberedPilotLogin(rememberedPath);
        var bindingStore = new OfficeDeviceBindingStore(bindingPath, new ReversibleXorProtector());

        var handler = new RecordingHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/v1/auth/office-bindings/bind-directeur")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new OfficeBindingCredentialsResponse(
                        TenantA,
                        "DEMO-A",
                        "ثانوية التجربة التأهيلية",
                        null,
                        Binding1,
                        ValidSecret,
                        "مكتب المدير",
                        DateTimeOffset.UtcNow)),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var session = CreateSession(handler, BoundModeOptions(), bindingStore);
        using var vm = new LoginViewModel(
            null, null, new RecordingErrorSink(), session, remembered, officeBindingStore: bindingStore)
        {
            PilotOfficeBindingClientFactory = _ => new HttpClient(handler, disposeHandler: false) { BaseAddress = ServerUri },
            ServerUrl = ServerUri.AbsoluteUri,
            SchoolCode = "DEMO-A",
            OfficeLabel = "مكتب المدير",
            UseDirecteurBinding = true,
            DirecteurUsername = "directeur",
        };

        Assert.True(await vm.BindWithDirecteurAsync(new DirecteurBindRequest("Director#2026")));
        Assert.True(vm.HasActiveOfficeBinding);
        Assert.Equal("directeur", vm.Username);
        Assert.NotNull(bindingStore.Load("https://staging.example.test/"));

        await vm.ChangeSchoolAsync();
        Assert.False(vm.HasActiveOfficeBinding);
        Assert.True(vm.IsBindOfficePanelVisible);
        Assert.Null(bindingStore.Load("https://staging.example.test/"));
        Assert.False(File.Exists(rememberedPath));
    }

    [Fact]
    public async Task RevokedBindingDuringLoginOrActiveSessionClearsStoreAndRequiresRebinding()
    {
        Directory.CreateDirectory(_tempDir);
        string bindingPath = Path.Combine(_tempDir, "office-binding.json");
        var bindingStore = new OfficeDeviceBindingStore(bindingPath, new ReversibleXorProtector());
        bindingStore.Save(CreateSyntheticBinding());

        bool revokeLogin = true;
        var handler = new RecordingHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/v1/auth/login")
            {
                if (revokeLogin)
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        Content = JsonContent.Create(new ApiErrorResponse(
                            OfficeBindingErrorCodes.OfficeBindingRevoked,
                            "تم إلغاء ربط هذا المكتب من الخادم.",
                            "Authentication",
                            "trace-1")),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(CreateLoginResponse("tok-live", "surv1", Roles.Surveillant, "DEMO-A")),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = JsonContent.Create(new ApiErrorResponse(
                    OfficeBindingErrorCodes.OfficeBindingRevoked,
                    "تم إلغاء ربط هذا المكتب من الخادم.",
                    "Authentication",
                    "trace-2")),
            };
        });

        using var session = CreateSession(handler, BoundModeOptions(), bindingStore);
        using var vm = new LoginViewModel(
            null, null, new RecordingErrorSink(), session, officeBindingStore: bindingStore)
        {
            Username = "surv1",
        };

        Assert.True(vm.HasActiveOfficeBinding);
        bool loginOk = await vm.LoginAsync(new AppLoginRequest("Staff#2026", RememberMe: false));
        Assert.False(loginOk);
        Assert.False(vm.HasActiveOfficeBinding);
        Assert.True(vm.IsBindOfficePanelVisible);
        Assert.Null(bindingStore.Load("https://staging.example.test/"));
        Assert.False(string.IsNullOrWhiteSpace(vm.ErrorMessage));

        // Now re-save binding, log in, then simulate mid-session revocation on API call.
        bindingStore.Save(CreateSyntheticBinding());
        revokeLogin = false;
        using var vm2 = new LoginViewModel(
            null, null, new RecordingErrorSink(), session, officeBindingStore: bindingStore)
        {
            Username = "surv1",
        };
        Assert.True(await vm2.LoginAsync(new AppLoginRequest("Staff#2026", RememberMe: false)));

        bool bindingInvalidated = false;
        session.OfficeBindingInvalidated += () => bindingInvalidated = true;

        await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            session.ExecuteAsync((client, ct) => client.GetMeAsync(ct)));

        Assert.True(bindingInvalidated);
        Assert.False(session.IsAuthenticated);
        Assert.Null(bindingStore.Load("https://staging.example.test/"));
        Assert.False(vm2.HasActiveOfficeBinding);
        Assert.True(vm2.IsBindOfficePanelVisible);
    }

    [Fact]
    public void LegacyThreeFieldModePreservedWhenOfficeBindingFlagIsFalse()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var session = CreateSession(handler, LegacyRoutingOptions(), bindingStore: null);
        using var vm = new LoginViewModel(null, null, new RecordingErrorSink(), session);

        Assert.False(vm.IsOfficeBindingMode);
        Assert.True(vm.IsSchoolCodeVisible);
        Assert.True(vm.IsLoginPanelVisible);
        Assert.False(vm.IsBindOfficePanelVisible);
    }

    private static PilotSessionState CreateSession(
        HttpMessageHandler handler,
        ServerPilotOptions options,
        IOfficeDeviceBindingStore? bindingStore)
    {
        var http = new HttpClient(handler) { BaseAddress = ServerUri };
        var client = new Pencil2HttpPilotClient(http);
        return new PilotSessionState(options, new SessionContext(), _ => client, officeBindingStore: bindingStore);
    }

    private sealed class ReversibleXorProtector : IOfficeSecretProtector
    {
        public byte[] Protect(byte[] plaintext, byte[] entropy)
        {
            byte[] copy = (byte[])plaintext.Clone();
            for (int i = 0; i < copy.Length; i++)
            {
                copy[i] ^= (byte)(entropy[i % entropy.Length] ^ 0x5A);
            }

            return copy;
        }

        public byte[] Unprotect(byte[] protectedData, byte[] entropy) => Protect(protectedData, entropy);
    }

    private sealed class FailingProtector : IOfficeSecretProtector
    {
        public byte[] Protect(byte[] plaintext, byte[] entropy) => (byte[])plaintext.Clone();

        public byte[] Unprotect(byte[] protectedData, byte[] entropy) =>
            throw new CryptographicException("Synthetic key mismatch.");
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public string? LastSchoolCodeHeader { get; private set; }
        public string? LastOfficeBindingHeader { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastSchoolCodeHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.SchoolCode, out IEnumerable<string>? schools)
                ? string.Join(",", schools)
                : null;
            LastOfficeBindingHeader = request.Headers.TryGetValues(Pencil2HttpHeaders.OfficeBinding, out IEnumerable<string>? bindings)
                ? string.Join(",", bindings)
                : null;
            return Task.FromResult(respond(request));
        }
    }
}
