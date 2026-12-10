using System.Formats.Asn1;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Security;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Startup;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.UI.Theming;
using Xunit;
using AppLoginRequest = Pencil2.App.Startup.LoginRequest;
using ContractsLoginRequest = Pencil2.Contracts.LoginRequest;

namespace Pencil2.App.Tests.Pilot;

public sealed class ServerTransportSecurityTests
{
    private static readonly string[] UrlErrorKeys =
    [
        "Pilot.ServerUrlNotAuthorized", "Pilot.ServerUrlHttpsRequired", "Pilot.ServerUrlInvalid",
    ];

    private static ServerPilotOptions OptionsWithAllowlist(string? baseUrl = null) => new(
        Enabled: true,
        BaseUrl: baseUrl,
        AllowedServerOrigins: ["https://staging.example.test", "https://backup.example.test:8443"]);

    [Theory]
    [InlineData("https://staging.example.test", true)]
    [InlineData("https://staging.example.test/", true)]
    [InlineData("https://staging.example.test/pencil2/", true)]
    [InlineData("https://backup.example.test:8443/pencil2", true)]
    [InlineData("https://evil.example.test", false)]
    [InlineData("https://staging.example.test.evil.example", false)]
    [InlineData("https://staging.example.test:9443", false)]
    [InlineData("http://staging.example.test", false)]
    [InlineData("https://user:password@staging.example.test/", false)]
    public void TryValidateAuthorizedBaseUrlEnforcesExactAuthorizedOrigin(string rawUrl, bool expectedValid)
    {
        bool ok = ServerPilotOptions.TryValidateAuthorizedBaseUrl(
            rawUrl, OptionsWithAllowlist(), out Uri? parsed, out string errorKey);

        Assert.Equal(expectedValid, ok);
        if (expectedValid)
        {
            Assert.NotNull(parsed);
        }
        else
        {
            Assert.Null(parsed);
            Assert.Contains(errorKey, UrlErrorKeys);
        }
    }

    [Fact]
    public void TryValidateAuthorizedBaseUrlWithoutAllowlistKeepsDevelopmentFlexibility()
    {
        ServerPilotOptions options = new(Enabled: true);

        Assert.True(ServerPilotOptions.TryValidateAuthorizedBaseUrl(
            "https://anything.example.test/", options, out _, out _));
        Assert.False(ServerPilotOptions.TryValidateAuthorizedBaseUrl(
            "http://anything.example.test/", options, out _, out string errorKey));
        Assert.Equal("Pilot.ServerUrlHttpsRequired", errorKey);
    }

    [Fact]
    public void MalformedAllowlistRejectsAddresses()
    {
        ServerPilotOptions options = new(Enabled: true, AllowedServerOrigins: ["https://staging.example.test/path"]);

        Assert.False(ServerPilotOptions.TryValidateAuthorizedBaseUrl(
            "https://staging.example.test", options, out _, out string errorKey));
        Assert.Equal("Pilot.ServerUrlNotAuthorized", errorKey);
    }

    [Fact]
    public void FromConfigurationParsesAllowlistPinsAndClampsIdleLock()
    {
        // The test binary is built without compiled-in production values.
        Assert.Empty(ProductionServerTransportSettings.AllowedServerOrigins);

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ServerPilot:Enabled"] = "true",
                ["ServerPilot:BaseUrl"] = "https://staging.example.test",
                ["ServerPilot:AllowedOrigins:0"] = "https://staging.example.test",
                ["ServerPilot:AllowedOrigins:1"] = "https://backup.example.test:8443",
                ["ServerPilot:CertificateSpkiPinsSha256Base64:0"] = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
                ["ServerPilot:IdleLockMinutes"] = "9999",
                ["ServerPilot:AllowInsecureLoopbackHttp"] = "true",
            })
            .Build();

        ServerPilotOptions options = ServerPilotOptions.FromConfiguration(configuration);

        Assert.Equal(
            ["https://staging.example.test", "https://backup.example.test:8443"],
            options.EffectiveAllowedServerOrigins);
        Assert.Equal(["AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="], options.EffectiveCertificateSpkiPinsSha256Base64);
        Assert.Equal(120, options.EffectiveIdleLockMinutes);
#if DEBUG
        Assert.True(options.EffectiveAllowInsecureLoopbackHttp);
#else
        Assert.False(options.EffectiveAllowInsecureLoopbackHttp);
#endif
    }

    [Fact]
    public void EncryptionDowngradeIsIgnoredInRelease()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DbPath"] = Path.Combine(Path.GetTempPath(), "pencil2-enc-probe.db"),
                ["Encryption:Enabled"] = "false",
            })
            .Build();

        Pencil2Options options = Pencil2Options.FromConfiguration(configuration);

#if DEBUG
        Assert.False(options.EncryptionEnabled);
#else
        Assert.True(options.EncryptionEnabled);
#endif
    }

    [Fact]
    public void ProductionMetadataParsingSplitsPipeSeparatedValues()
    {
        (IReadOnlyList<string> origins, IReadOnlyList<string> pins) =
            ProductionServerTransportSettings.FromMetadata(
            [
                new AssemblyMetadataAttribute("Pencil2.AllowedServerOrigins", "https://a.example.test|https://b.example.test:8443"),
                new AssemblyMetadataAttribute("Pencil2.CertificateSpkiPinsSha256Base64", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="),
                new AssemblyMetadataAttribute("Unrelated.Key", "ignored"),
            ]);

        Assert.Equal(["https://a.example.test", "https://b.example.test:8443"], origins);
        Assert.Equal(["AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="], pins);
    }

    [Fact]
    public async Task PilotLoginRejectsUnauthorizedOriginBeforeCreatingClientOrSendingCredentials()
    {
        StubPilotClient stub = new();
        int factoryCalls = 0;
        PilotSessionState session = new(
            OptionsWithAllowlist(),
            new SessionContext(),
            _ =>
            {
                factoryCalls++;
                return stub;
            });

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            session.LoginAsync(new Uri("https://evil.example.test/"), "admin", "Secret123!"));

        Assert.Equal("Pilot.ServerUrlNotAuthorized", ex.Code);
        Assert.Equal(0, factoryCalls);
        Assert.Equal(0, stub.LoginCallCount);
        Assert.False(session.IsAuthenticated);
    }

    [Fact]
    public async Task PilotLoginRejectsMustChangePasswordOnSuccessResponse()
    {
        StubPilotClient stub = new() { MustChangePassword = true };
        SessionContext context = new();
        PilotSessionState session = new(OptionsWithAllowlist(), context, _ => stub);

        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            session.LoginAsync(new Uri("https://staging.example.test/"), "admin", "TempPass123!"));

        Assert.Equal(LoginService.PasswordChangeRequiredCode, ex.ErrorCode);
        Assert.Null(stub.SessionToken);
        Assert.False(session.IsAuthenticated);
        Assert.Null(context.Current);
    }

    [Fact]
    public void PilotSessionDropsUnauthorizedConfiguredBaseUrl()
    {
        PilotSessionState session = new(
            OptionsWithAllowlist(baseUrl: "https://evil.example.test"),
            new SessionContext(),
            _ => new StubPilotClient());

        Assert.Null(session.ServerBaseUri);
    }

    [Fact]
    public async Task LoginViewModelDiscardsUnauthorizedRememberedUrlAndLocksField()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "pencil2-remembered-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string rememberedPath = Path.Combine(tempDir, "pilot-login.json");
            new RememberedPilotLogin(rememberedPath).Save("https://evil.example.test/", "admin");

            StubPilotClient stub = new();
            PilotSessionState pilotState = new(
                new ServerPilotOptions(
                    Enabled: true,
                    BaseUrl: "https://evil.example.test",
                    AllowedServerOrigins: ["https://staging.example.test"]),
                new SessionContext(),
                _ => stub);
            ResxLocalizer localizer = new();
            LoginViewModel vm = new(
                login: null,
                remembered: null,
                errors: new RecordingErrorSink(),
                pilotSession: pilotState,
                rememberedPilot: new RememberedPilotLogin(rememberedPath),
                localizer: localizer);

            // Unauthorized persisted/configured values are discarded; the single
            // authorized origin is prefilled and the field is locked.
            Assert.Equal("https://staging.example.test", vm.ServerUrl);
            Assert.Equal(string.Empty, vm.Username);
            Assert.True(vm.IsServerUrlLocked);

            vm.ServerUrl = "https://evil.example.test";
            vm.Username = "admin";
            bool ok = await vm.LoginAsync(new AppLoginRequest("Secret123!", RememberMe: false));

            Assert.False(ok);
            Assert.Equal(localizer.GetString("Pilot.ServerUrlNotAuthorized"), vm.ErrorMessage);
            Assert.Equal(0, stub.LoginCallCount);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SpkiPinMatchesGeneratedCertificateAndRejectsWrongPinOrTlsErrors()
    {
        using RSA rsa = RSA.Create(2048);
        CertificateRequest request = new(
            "CN=staging.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        string expectedPin = ComputeExpectedSpkiPin(certificate);
        Assert.Equal(expectedPin, PilotTransport.ComputeSpkiPinSha256Base64(certificate));

        string otherPin = Convert.ToBase64String(SHA256.HashData("other"u8));
        ServerPilotOptions pinned = new(
            Enabled: true,
            CertificateSpkiPinsSha256Base64: [otherPin, expectedPin]);

        Assert.True(PilotTransport.ValidateServerCertificate(pinned, certificate, SslPolicyErrors.None));
        Assert.False(PilotTransport.ValidateServerCertificate(
            new ServerPilotOptions(Enabled: true, CertificateSpkiPinsSha256Base64: [otherPin]),
            certificate,
            SslPolicyErrors.None));
        Assert.False(PilotTransport.ValidateServerCertificate(
            pinned, certificate, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(PilotTransport.ValidateServerCertificate(
            new ServerPilotOptions(Enabled: true), certificate, SslPolicyErrors.None));
        Assert.False(PilotTransport.ValidateServerCertificate(
            new ServerPilotOptions(Enabled: true, CertificateSpkiPinsSha256Base64: ["not-base64!!"]),
            certificate,
            SslPolicyErrors.None));
        Assert.False(PilotTransport.ValidateServerCertificate(pinned, null, SslPolicyErrors.None));
    }

    [Fact]
    public void PilotTransportHandlerDisablesRedirectsAndCookies()
    {
        using HttpClientHandler handler = PilotTransport.CreateHandler(new ServerPilotOptions(Enabled: true));

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
    }

    [Fact]
    public async Task IdleLockClearsSessionOnceAfterBudgetAndTouchResetsIt()
    {
        DateTimeOffset start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start);
        StubPilotClient stub = new() { ExpiresAt = start.AddHours(8) };
        PilotSessionState session = new(
            new ServerPilotOptions(Enabled: true, IdleLockMinutes: 15),
            new SessionContext(),
            _ => stub,
            clock);
        await session.LoginAsync(new Uri("https://staging.example.test/"), "admin", "Secret123!");
        int expiredNotifications = 0;
        session.SessionExpired += () => expiredNotifications++;

        clock.Advance(TimeSpan.FromMinutes(10));
        session.TouchActivity();
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(session.CheckIdleLockAndExpiry());
        Assert.True(session.IsAuthenticated);

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.True(session.CheckIdleLockAndExpiry());
        Assert.False(session.IsAuthenticated);
        Assert.Null(stub.SessionToken);
        Assert.Equal(1, expiredNotifications);

        Assert.False(session.CheckIdleLockAndExpiry());
        Assert.Equal(1, expiredNotifications);
    }

    [Fact]
    public async Task IdleLockAsyncRevokesCapturedTokenOnServer()
    {
        DateTimeOffset start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start);
        string? revokedToken = null;
        Pencil2HttpPilotClient? client = null;
        using HttpClient http = new(new StubHttpHandler(request =>
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/auth/login")
            {
                SessionInfoDto info = new(1, "admin", null, Roles.Admin, false, [CycleCodes.Collegial], "2026/2027", 1);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new LoginResponse("idle-token", start.AddHours(8), info)),
                };
            }

            Assert.Equal("/api/v1/auth/logout", request.RequestUri?.AbsolutePath);
            Assert.Null(client!.SessionToken);
            revokedToken = Assert.Single(request.Headers.GetValues(Pencil2HttpHeaders.SessionToken));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        })) { BaseAddress = new Uri("https://staging.example.test/") };
        client = new Pencil2HttpPilotClient(http);
        using PilotSessionState session = new(
            new ServerPilotOptions(Enabled: true, IdleLockMinutes: 15),
            new SessionContext(),
            _ => client,
            clock);
        await session.LoginAsync(new Uri("https://staging.example.test/"), "admin", "Secret123!");

        clock.Advance(TimeSpan.FromMinutes(16));

        Assert.True(await session.LockSessionIfIdleOrExpiredAsync());
        Assert.Equal("idle-token", revokedToken);
        Assert.Null(client.SessionToken);
        Assert.False(session.IsAuthenticated);
    }

    [Fact]
    public async Task AbsoluteExpiryLocksSessionEvenWithIdleLockDisabled()
    {
        DateTimeOffset start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start);
        StubPilotClient stub = new() { ExpiresAt = start.AddHours(1) };
        PilotSessionState session = new(
            new ServerPilotOptions(Enabled: true, IdleLockMinutes: 0),
            new SessionContext(),
            _ => stub,
            clock);
        await session.LoginAsync(new Uri("https://staging.example.test/"), "admin", "Secret123!");

        clock.Advance(TimeSpan.FromMinutes(61));

        Assert.Throws<AuthorizationException>(() => session.RequireClient());
        Assert.False(session.IsAuthenticated);
    }

    [Fact]
    public async Task PasswordChangeResponseEndsTheExistingDesktopSession()
    {
        StubPilotClient stub = new();
        using PilotSessionState session = new(new ServerPilotOptions(Enabled: true), new SessionContext(), _ => stub);
        int notifications = 0;
        session.SessionExpired += () => notifications++;
        await session.LoginAsync(new Uri("https://staging.example.test/"), "admin", "ExamplePassword");

        Pencil2ApiException error = new(HttpStatusCode.Forbidden, LoginService.PasswordChangeRequiredCode, "Change required");
        await Assert.ThrowsAsync<Pencil2ApiException>(() => session.ExecuteAsync((_, _) => Task.FromException(error)));

        Assert.Null(stub.SessionToken);
        Assert.False(session.IsAuthenticated);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public void LogRedactionScrubsSecretsBearerTokensAndWindowsPaths()
    {
        string scrubbed = AppLogging.RedactSensitiveText(
            "login failed password=Secret123! token: abc.def Authorization: Bearer xyz987 at C:\\Users\\Example User\\pilot-login.json");

        Assert.DoesNotContain("Secret123!", scrubbed);
        Assert.DoesNotContain("abc.def", scrubbed);
        Assert.DoesNotContain("xyz987", scrubbed);
        Assert.DoesNotContain("C:\\Users", scrubbed);
        Assert.DoesNotContain("pilot-login.json", scrubbed);
        Assert.Contains("password=***", scrubbed);
        Assert.Contains("<path>", scrubbed);
    }

    [Fact]
    public void FileLogSinkWritesRedactedEventText()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-logredact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string logPath = Path.Combine(dir, "pencil2-.log");
            var configuration = new Serilog.LoggerConfiguration();
            AppLogging.ConfigureFileSink(configuration, logPath);
            using (var logger = configuration.CreateLogger())
            {
                logger.Error(
                    new InvalidOperationException("disk failed password=Secret123! at C:\\data\\secret.txt"),
                    "flush {UserName}",
                    "admin");
            }

            Serilog.Log.CloseAndFlush();
            string[] files = Directory.GetFiles(dir, "*.log");
            Assert.NotEmpty(files);
            string text = string.Join("\n", files.Select(File.ReadAllText));
            Assert.DoesNotContain("Secret123!", text);
            Assert.DoesNotContain("C:\\data", text);
            Assert.Contains("***", text);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LocalDataAclRemovesEveryoneAndProtectsDirectory()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "pencil2-acl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            DirectoryInfo info = new(dir);
            DirectorySecurity permissive = info.GetAccessControl();
            permissive.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier("S-1-1-0"),
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            info.SetAccessControl(permissive);

            Assert.True(LocalDataDirectoryAcl.TryEnsureCurrentUserOnly(dir));

            DirectorySecurity secured = info.GetAccessControl();
            Assert.True(secured.AreAccessRulesProtected);
            var sids = secured.GetAccessRules(true, false, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Select(rule => ((SecurityIdentifier)rule.IdentityReference).Value)
                .ToHashSet();
            Assert.DoesNotContain("S-1-1-0", sids);

            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            Assert.Contains(identity.User!.Value, sids);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LoginWindowClearsPasswordBoxImmediatelyOnSubmit()
    {
        StubPilotClient stub = new()
        {
            LoginExceptionFactory = () => new Pencil2ApiException(
                HttpStatusCode.Unauthorized, "UNAUTHENTICATED", "bad credentials"),
        };
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test"),
            new SessionContext(),
            _ => stub);

        WpfTestApp.Run(() =>
        {
            string themePath = Path.Combine(
                Path.GetTempPath(), "pencil2-login-test-" + Guid.NewGuid().ToString("N") + ".json");
            var themes = new ThemeManager(themePath);
            themes.SetTheme(AppTheme.Light);

            using LoginWindow window = new(
                login: null,
                errors: new RecordingErrorSink(),
                remembered: null,
                pilotSession: pilotState);

            PasswordBox passwordBox = (PasswordBox)window.FindName("PasswordBox")!;
            PasswordBox passwordBox2 = passwordBox;
            ((TextBox)window.FindName("UserBox")!).Text = "admin";
            ((TextBox)window.FindName("ServerUrlBox")!).Text = "https://staging.example.test";
            passwordBox2.Password = "Secret123!";

            MethodInfo click = typeof(LoginWindow).GetMethod(
                "Login_Click", BindingFlags.Instance | BindingFlags.NonPublic)!;
            click.Invoke(window, [window, new RoutedEventArgs()]);

            Assert.Equal(string.Empty, passwordBox.Password);

            Dispatcher.CurrentDispatcher.Invoke(
                () => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(1, stub.LoginCallCount);
            Assert.Equal(string.Empty, passwordBox.Password);
            window.Close();
        });
    }

    [Fact]
    public void PackagingScriptSupportsProductionTransportAndPreinstalledSigning()
    {
        string script = File.ReadAllText(PackagingScriptPath());

        Assert.Contains("AllowedServerOrigins", script);
        Assert.Contains("CertificateSpkiPinsSha256Base64", script);
        Assert.Contains("RequireProductionTransport", script);
        Assert.Contains("Pencil2AllowedServerOrigins", script);
        Assert.Contains("CodeSigningCertificateThumbprint", script);
        Assert.Contains("signtool", script);
        Assert.Contains("Get-AuthenticodeSignature", script);
        Assert.DoesNotContain("Import-PfxCertificate", script);
        Assert.DoesNotContain("Export-PfxCertificate", script);
    }

    private static string ComputeExpectedSpkiPin(X509Certificate2 certificate)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(certificate.PublicKey.Oid.Value!);
                writer.WriteEncodedValue(certificate.PublicKey.EncodedParameters!.RawData);
            }

            writer.WriteBitString(certificate.GetPublicKey()!);
        }

        return Convert.ToBase64String(SHA256.HashData(writer.Encode().ToArray()));
    }

    private static string PackagingScriptPath([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(path)!, "..", "..", "..", "package-win-x64.ps1"));

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class StubPilotClient : IPencil2PilotClient
    {
        public string? SessionToken { get; set; }

        public string? ActiveCycleCode { get; set; }

        public string? SelectedSchoolYear { get; set; }

        public string AppVersion { get; set; } = "0.1.0";

        public long LastObservedConfigVersion => 1;

        public event Action<long>? ConfigVersionChanged
        {
            add { }
            remove { }
        }

        public int LoginCallCount { get; private set; }

        public bool MustChangePassword { get; set; }

        public DateTimeOffset? ExpiresAt { get; set; }

        public Func<Exception>? LoginExceptionFactory { get; set; }

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<LoginResponse> LoginAsync(ContractsLoginRequest request, CancellationToken ct = default)
        {
            LoginCallCount++;
            if (LoginExceptionFactory is not null)
            {
                throw LoginExceptionFactory();
            }

            SessionToken = "token-1";
            SessionInfoDto session = new(
                1,
                request.UserName,
                null,
                Roles.Admin,
                MustChangePassword,
                [CycleCodes.Collegial],
                "2026/2027",
                ConfigVersion: 1);
            return Task.FromResult(new LoginResponse(
                SessionToken,
                ExpiresAt ?? DateTimeOffset.UtcNow.AddHours(8),
                session));
        }

        public Task LogoutAsync(CancellationToken ct = default)
        {
            SessionToken = null;
            return Task.CompletedTask;
        }

        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(
            string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(
            SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(
            long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(
            HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
            CorrectionPrepareRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
