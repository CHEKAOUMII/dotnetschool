using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tests.MultiSchool;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Stage-04 live PostgreSQL 19 tests (V05, V06, V26, V27) against an
/// isolated disposable database per test: persistent owner sessions,
/// durable TOTP anti-replay across a simulated restart, one-time decision
/// proofs bound to resource/revision/action/exact payload and consumed
/// atomically (exactly one concurrent winner; rollback does not burn the
/// proof), expiry and factor-generation invalidation, CSRF/origin
/// enforcement, the durable attempt window, and single-use backup-code
/// recovery. Skipped only when no loopback PostgreSQL 19 test environment
/// is configured and required mode is off (MultiSchoolPostgreSqlFact);
/// synthetic data only, no production connection is ever used.
/// </summary>
public sealed class DirectorLicenseOwnerAuthLivePostgreSqlTests
{
    private const string OwnerContact = "synthetic-owner@example.test";
    private const string OwnerPassword = "synthetic-owner-password-1";
    private const string Resource = "subscription-requests";
    private const string PayloadApprove = "{\"action\":\"approve\",\"months\":12}";

    [MultiSchoolPostgreSqlFact]
    public async Task V05V06LoginChallengeConsumeExactlyOnceAcrossRestartAndRace()
    {
        await using OwnerAuthLiveFixture fixture = await OwnerAuthLiveFixture.CreateAsync();
        Guid resourceId = Guid.NewGuid();

        // A forged ownerId in the login JSON is ignored: identity comes from
        // the provisioned owner row matched by the credentials alone.
        string forged = Guid.NewGuid().ToString("D");
        (HttpResponseMessage login, JsonElement loginBody) = await fixture.LoginAsync(
            OwnerContact, OwnerPassword, fixture.CurrentCode(), extraField: ("ownerId", forged));
        using var loginGuard = login;
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(fixture.OwnerId, loginBody.GetProperty("ownerId").GetGuid());
        string csrfBefore = loginBody.GetProperty("csrfToken").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(csrfBefore));
        string sessionToken = OwnerAuthLiveFixture.ExtractSessionToken(login);
        string setCookie = string.Join(" ", login.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", setCookie, StringComparison.OrdinalIgnoreCase);

        // The login TOTP code is durably spent: replaying it in the same step fails.
        (HttpResponseMessage replay, _) = await fixture.LoginAsync(
            OwnerContact, OwnerPassword, fixture.CurrentCode());
        using var _replay = replay;
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        // A decision challenge needs a FRESH code (next step) and mints the proof.
        fixture.Advance(TimeSpan.FromSeconds(30));
        (Guid challengeId, string proof) = await fixture.CreateChallengeAsync(
            sessionToken, csrfBefore, Resource, resourceId, revision: 3, action: "approve",
            payload: PayloadApprove);

        // Tampered payload / cross-resource attempts fail and do not burn the proof.
        Assert.False(await fixture.ConsumeDirectAsync(
            sessionToken, challengeId, proof, Resource, resourceId, 3, "approve",
            "{\"action\":\"reject\",\"months\":12}", commit: true));
        Assert.False(await fixture.ConsumeDirectAsync(
            sessionToken, challengeId, proof, "school-requests", resourceId, 3, "approve",
            PayloadApprove, commit: true));

        // Consumption inside a rolled-back transaction rolls back with the decision…
        Assert.True(await fixture.ConsumeDirectAsync(
            sessionToken, challengeId, proof, Resource, resourceId, 3, "approve",
            PayloadApprove, commit: false));
        // …then the real consumption succeeds exactly once…
        Assert.True(await fixture.ConsumeDirectAsync(
            sessionToken, challengeId, proof, Resource, resourceId, 3, "approve",
            PayloadApprove, commit: true));
        // …and replay after commit fails.
        Assert.False(await fixture.ConsumeDirectAsync(
            sessionToken, challengeId, proof, Resource, resourceId, 3, "approve",
            PayloadApprove, commit: true));

        // A fresh service over a fresh data source ("restart") still rejects replay.
        await using NpgsqlDataSource restarted =
            NpgsqlDataSource.Create(fixture.DatabaseConnectionString);
        var restartedSessions = new OwnerAuthSessions(
            new DirectorDatabase(restarted, restarted, restarted, restarted),
            fixture.Clock, new OwnerAuthOptions());
        Assert.False(await fixture.ConsumeDirectAsync(
            sessionToken, challengeId, proof, Resource, resourceId, 3, "approve",
            PayloadApprove, commit: true, sessions: restartedSessions));

        // Two concurrent consumptions of one proof produce exactly one winner.
        fixture.Advance(TimeSpan.FromSeconds(30));
        (Guid raceChallengeId, string raceProof) = await fixture.CreateChallengeAsync(
            sessionToken, csrfBefore, Resource, resourceId, revision: 4, action: "approve",
            payload: PayloadApprove);
        bool[] outcomes = await Task.WhenAll(
            fixture.ConsumeDirectAsync(sessionToken, raceChallengeId, raceProof,
                Resource, resourceId, 4, "approve", PayloadApprove, commit: true),
            fixture.ConsumeDirectAsync(sessionToken, raceChallengeId, raceProof,
                Resource, resourceId, 4, "approve", PayloadApprove, commit: true));
        Assert.Single(outcomes, outcome => outcome);
        Assert.Single(outcomes, outcome => !outcome);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V05UnknownOrDisabledIdentityCannotLogin()
    {
        await using OwnerAuthLiveFixture fixture = await OwnerAuthLiveFixture.CreateAsync();
        byte[] disabledKey = RandomNumberGenerator.GetBytes(20);
        string disabledSecret = DirectorLicenseOwnerAuthTests.EncodeBase32(disabledKey);
        await fixture.SeedAccountAsync(
            "synthetic-support@example.test", "synthetic-support-password-1",
            disabledSecret, status: "Disabled", backupCodeHashes: []);

        (HttpResponseMessage unknown, _) = await fixture.LoginAsync(
            "synthetic-stranger@example.test", "synthetic-owner-password-1", "123456");
        using var _unknown = unknown;
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);

        string disabledCode = DirectorLicenseOwnerAuthTests.ComputeTotpCode(
            disabledKey, fixture.Clock.Now.ToUnixTimeSeconds() / 30);
        (HttpResponseMessage disabled, _) = await fixture.LoginAsync(
            "synthetic-support@example.test", "synthetic-support-password-1", disabledCode);
        using var _disabled = disabled;
        Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V27ChallengeRequiresCsrfAndSameOrigin()
    {
        await using OwnerAuthLiveFixture fixture = await OwnerAuthLiveFixture.CreateAsync();
        Guid resourceId = Guid.NewGuid();
        (string sessionToken, string csrf) = await fixture.LoginOwnerAsync();

        async Task<HttpStatusCode> ChallengeStatusAsync(string? csrfHeader, string? origin)
        {
            fixture.Advance(TimeSpan.FromSeconds(30));
            using HttpResponseMessage response = await fixture.PostChallengeRawAsync(
                sessionToken, csrfHeader, origin, Resource, resourceId, 1, "approve",
                PayloadApprove, fixture.CurrentCode());
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await ChallengeStatusAsync(null, null));
        Assert.Equal(HttpStatusCode.Unauthorized, await ChallengeStatusAsync("synthetic-wrong-csrf", null));
        Assert.Equal(HttpStatusCode.Unauthorized, await ChallengeStatusAsync(csrf, "https://evil.example"));
        Assert.Equal(HttpStatusCode.Created, await ChallengeStatusAsync(csrf, "https://localhost"));

        // Safe reads need the cookie only.
        using HttpResponseMessage me = await fixture.GetMeAsync(sessionToken);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V06ExpiredProofAndFactorChangeCannotBeConsumed()
    {
        await using OwnerAuthLiveFixture fixture = await OwnerAuthLiveFixture.CreateAsync();
        Guid resourceId = Guid.NewGuid();
        (string sessionToken, string csrf) = await fixture.LoginOwnerAsync();

        fixture.Advance(TimeSpan.FromSeconds(30));
        (Guid expiredChallenge, string expiredProof) = await fixture.CreateChallengeAsync(
            sessionToken, csrf, Resource, resourceId, 1, "approve", PayloadApprove);
        fixture.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        Assert.False(await fixture.ConsumeDirectAsync(
            sessionToken, expiredChallenge, expiredProof, Resource, resourceId, 1, "approve",
            PayloadApprove, commit: true));

        // A fresh challenge dies together with the session once the factor
        // generation moves (re-enrollment).
        fixture.Advance(TimeSpan.FromSeconds(30));
        (Guid liveChallenge, string liveProof) = await fixture.CreateChallengeAsync(
            sessionToken, csrf, Resource, resourceId, 1, "approve", PayloadApprove);
        await fixture.ExecuteSqlAsync(
            "UPDATE director.owner_accounts SET factor_generation = factor_generation + 1 WHERE id = @id",
            ("@id", fixture.OwnerId));
        Assert.False(await fixture.ConsumeDirectAsync(
            sessionToken, liveChallenge, liveProof, Resource, resourceId, 1, "approve",
            PayloadApprove, commit: true));
        using HttpResponseMessage meAfterRevoke = await fixture.GetMeAsync(sessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, meAfterRevoke.StatusCode);

        // A new login works under the new generation (fresh TOTP step); its
        // session expires on time.
        fixture.Advance(TimeSpan.FromSeconds(30));
        (string session2, _) = await fixture.LoginOwnerAsync();
        fixture.Advance(TimeSpan.FromMinutes(31));
        using HttpResponseMessage meAfterExpiry = await fixture.GetMeAsync(session2);
        Assert.Equal(HttpStatusCode.Unauthorized, meAfterExpiry.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V26FailedLoginsAreRateLimitedByDurableAttemptWindow()
    {
        await using OwnerAuthLiveFixture fixture = await OwnerAuthLiveFixture.CreateAsync();
        for (int attempt = 0; attempt < 5; attempt++)
        {
            (HttpResponseMessage failed, _) = await fixture.LoginAsync(
                OwnerContact, "synthetic-wrong-password", "000000");
            using var _failed = failed;
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        (HttpResponseMessage limited, _) = await fixture.LoginAsync(
            OwnerContact, OwnerPassword, fixture.CurrentCode());
        using var _limited = limited;
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));

        fixture.Advance(TimeSpan.FromSeconds(61));
        (HttpResponseMessage recovered, _) = await fixture.LoginAsync(
            OwnerContact, OwnerPassword, fixture.CurrentCode());
        using var _recovered = recovered;
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task V26BackupCodeRecoveryConsumesCodeOnceAndReEnrollsFactor()
    {
        await using OwnerAuthLiveFixture fixture = await OwnerAuthLiveFixture.CreateAsync();
        (string oldSession, _) = await fixture.LoginOwnerAsync();

        (HttpResponseMessage wrongStart, _) = await fixture.PostJsonAsync(
            "/api/v1/platform/owner/recovery/start",
            new { contact = OwnerContact, code = "BACKUP-CODE-WRONG-9" });
        using var _wrongStart = wrongStart;
        Assert.Equal(HttpStatusCode.Unauthorized, wrongStart.StatusCode);

        (HttpResponseMessage start, JsonElement startBody) = await fixture.PostJsonAsync(
            "/api/v1/platform/owner/recovery/start",
            new { contact = OwnerContact, code = "BACKUP-CODE-ALPHA-1" });
        using var _start = start;
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        Guid recoveryId = startBody.GetProperty("recoveryId").GetGuid();
        string recoveryToken = startBody.GetProperty("recoveryToken").GetString()!;

        // The same backup code can never start a second recovery.
        (HttpResponseMessage reuse, _) = await fixture.PostJsonAsync(
            "/api/v1/platform/owner/recovery/start",
            new { contact = OwnerContact, code = "BACKUP-CODE-ALPHA-1" });
        using var _reuse = reuse;
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);

        // Every pre-recovery session is dead.
        using HttpResponseMessage meAfterStart = await fixture.GetMeAsync(oldSession);
        Assert.Equal(HttpStatusCode.Unauthorized, meAfterStart.StatusCode);

        byte[] newKey = RandomNumberGenerator.GetBytes(20);
        string newSecret = DirectorLicenseOwnerAuthTests.EncodeBase32(newKey);
        string newCode = DirectorLicenseOwnerAuthTests.ComputeTotpCode(
            newKey, fixture.Clock.Now.ToUnixTimeSeconds() / 30);
        const string newPassword = "synthetic-owner-password-2";

        (HttpResponseMessage wrongToken, _) = await fixture.PostJsonAsync(
            "/api/v1/platform/owner/recovery/complete",
            new
            {
                recoveryId,
                recoveryToken = "synthetic-wrong-recovery-token",
                password = newPassword,
                totpSecretBase32 = newSecret,
                code = newCode,
            });
        using var _wrongToken = wrongToken;
        Assert.Equal(HttpStatusCode.Unauthorized, wrongToken.StatusCode);

        (HttpResponseMessage complete, _) = await fixture.PostJsonAsync(
            "/api/v1/platform/owner/recovery/complete",
            new
            {
                recoveryId,
                recoveryToken,
                password = newPassword,
                totpSecretBase32 = newSecret,
                code = newCode,
            });
        using var _complete = complete;
        Assert.Equal(HttpStatusCode.NoContent, complete.StatusCode);

        // The recovery token itself is single-use.
        (HttpResponseMessage completeReuse, _) = await fixture.PostJsonAsync(
            "/api/v1/platform/owner/recovery/complete",
            new
            {
                recoveryId,
                recoveryToken,
                password = newPassword,
                totpSecretBase32 = newSecret,
                code = newCode,
            });
        using var _completeReuse = completeReuse;
        Assert.Equal(HttpStatusCode.Unauthorized, completeReuse.StatusCode);

        // Old password and the remaining old backup code are both dead.
        (HttpResponseMessage oldPassword, _) = await fixture.LoginAsync(
            OwnerContact, OwnerPassword, fixture.CurrentCode());
        using var _oldPassword = oldPassword;
        Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);

        (HttpResponseMessage oldBackup, _) = await fixture.PostJsonAsync(
            "/api/v1/platform/owner/recovery/start",
            new { contact = OwnerContact, code = "BACKUP-CODE-BETA-22" });
        using var _oldBackup = oldBackup;
        Assert.Equal(HttpStatusCode.Unauthorized, oldBackup.StatusCode);

        // The new password + re-enrolled factor log in (fresh step first).
        fixture.Advance(TimeSpan.FromSeconds(30));
        string freshCode = DirectorLicenseOwnerAuthTests.ComputeTotpCode(
            newKey, fixture.Clock.Now.ToUnixTimeSeconds() / 30);
        (HttpResponseMessage relogin, JsonElement reloginBody) = await fixture.LoginAsync(
            OwnerContact, newPassword, freshCode);
        using var _relogin = relogin;
        Assert.Equal(HttpStatusCode.OK, relogin.StatusCode);
        Assert.Equal(fixture.OwnerId, reloginBody.GetProperty("ownerId").GetGuid());
    }

    private sealed class OwnerAuthLiveFixture : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;
        private readonly NpgsqlDataSource _dataSource;
        private readonly string _maintenanceConnectionString;
        private readonly string _databaseName;
        private bool _disposed;

        private OwnerAuthLiveFixture(
            WebApplication app,
            HttpClient client,
            NpgsqlDataSource dataSource,
            string maintenanceConnectionString,
            string databaseName,
            DirectorLicenseOwnerAuthTests.FakeTimeProvider clock,
            Guid ownerId,
            byte[] totpKey)
        {
            _app = app;
            _client = client;
            _dataSource = dataSource;
            _maintenanceConnectionString = maintenanceConnectionString;
            _databaseName = databaseName;
            Clock = clock;
            OwnerId = ownerId;
            TotpKey = totpKey;
        }

        internal DirectorLicenseOwnerAuthTests.FakeTimeProvider Clock { get; }

        internal Guid OwnerId { get; }

        private byte[] TotpKey { get; }

        internal string DatabaseConnectionString { get; private set; } = string.Empty;

        internal static async Task<OwnerAuthLiveFixture> CreateAsync()
        {
            string? baseConnectionString = MultiSchoolFixture.ResolveBaseConnectionString(
                Environment.GetEnvironmentVariable(MultiSchoolFixture.Postgres19ConnectionStringVariable),
                Environment.GetEnvironmentVariable(MultiSchoolFixture.PostgresConnectionStringVariable),
                required: MultiSchoolFixture.IsRequiredMode);
            if (baseConnectionString is null)
            {
                throw new InvalidOperationException(
                    "Owner-auth live tests require a disposable loopback PostgreSQL 19 test server.");
            }

            if (!MultiSchoolFixture.IsLoopbackConnectionString(baseConnectionString))
            {
                throw new InvalidOperationException(
                    "Owner-auth live tests require a loopback PostgreSQL test connection string.");
            }

            string databaseName = "pencil2_ownerauth_" + Guid.NewGuid().ToString("N");
            string? createdDatabase = null;
            NpgsqlDataSource? dataSource = null;
            WebApplication? app = null;
            HttpClient? client = null;
            try
            {
                await using (NpgsqlConnection maintenance = new(baseConnectionString))
                {
                    await maintenance.OpenAsync();
                    await using NpgsqlCommand version = new(
                        "SELECT current_setting('server_version_num')::int", maintenance);
                    int versionNumber = Convert.ToInt32(
                        await version.ExecuteScalarAsync(),
                        System.Globalization.CultureInfo.InvariantCulture);
                    if (versionNumber is < 190000 or > 199999)
                    {
                        throw new InvalidOperationException(
                            "Owner-auth live tests require PostgreSQL 19.");
                    }

                    await using NpgsqlCommand create = new(
                        $"CREATE DATABASE \"{databaseName}\"", maintenance);
                    await create.ExecuteNonQueryAsync();
                    createdDatabase = databaseName;
                }

                var builder = new NpgsqlConnectionStringBuilder(baseConnectionString)
                {
                    Database = databaseName,
                };
                string connectionString = builder.ConnectionString;
                dataSource = NpgsqlDataSource.Create(connectionString);

                string schemaSql = File.ReadAllText(FindSchemaPath());
                await using (NpgsqlConnection connection = await dataSource.OpenConnectionAsync())
                {
                    await using NpgsqlCommand apply = new(schemaSql, connection);
                    await apply.ExecuteNonQueryAsync();
                }

                var clock = new DirectorLicenseOwnerAuthTests.FakeTimeProvider(
                    new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero));
                Guid ownerId = Guid.NewGuid();
                byte[] totpKey = RandomNumberGenerator.GetBytes(20);
                string totpSecret = DirectorLicenseOwnerAuthTests.EncodeBase32(totpKey);
                string[] backupHashes =
                [
                    OwnerAuthCrypto.HashBackupCode("BACKUP-CODE-ALPHA-1"),
                    OwnerAuthCrypto.HashBackupCode("BACKUP-CODE-BETA-22"),
                ];
                await InsertAccountAsync(dataSource, ownerId, OwnerContact, OwnerPassword,
                    totpSecret, "Active", backupHashes);

                var hostBuilder = CompositionTestHost.CreateBuilder();
                hostBuilder.WebHost.UseTestServer();
                hostBuilder.Logging.ClearProviders();
                hostBuilder.Services.AddSingleton<TimeProvider>(clock);
                hostBuilder.Services.AddSingleton(
                    new DirectorDatabase(dataSource, dataSource, dataSource, dataSource));
                var module = new OwnerAuthDirectorModule();
                module.Register(hostBuilder.Services, hostBuilder.Configuration);
                app = hostBuilder.Build();
                module.Map(app);
                await app.StartAsync();
                client = app.GetTestServer().CreateClient();
                client.BaseAddress = new Uri("https://localhost");

                return new OwnerAuthLiveFixture(
                    app, client, dataSource, baseConnectionString, databaseName,
                    clock, ownerId, totpKey)
                {
                    DatabaseConnectionString = connectionString,
                };
            }
            catch
            {
                client?.Dispose();
                if (app is not null)
                {
                    await app.DisposeAsync();
                }

                if (dataSource is not null)
                {
                    await dataSource.DisposeAsync();
                }

                if (createdDatabase is not null)
                {
                    await DropDatabaseAsync(baseConnectionString, createdDatabase);
                }

                throw;
            }
        }

        internal void Advance(TimeSpan amount) => Clock.Now += amount;

        internal string CurrentCode() => DirectorLicenseOwnerAuthTests.ComputeTotpCode(
            TotpKey, Clock.Now.ToUnixTimeSeconds() / 30);

        internal async Task SeedAccountAsync(
            string contact, string password, string totpSecretBase32, string status, string[] backupCodeHashes)
        {
            await InsertAccountAsync(
                _dataSource, Guid.NewGuid(), contact, password, totpSecretBase32, status, backupCodeHashes);
        }

        internal async Task<(string SessionToken, string CsrfToken)> LoginOwnerAsync()
        {
            (HttpResponseMessage response, JsonElement body) = await LoginAsync(
                OwnerContact, OwnerPassword, CurrentCode());
            using var _response = response;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (ExtractSessionToken(response), body.GetProperty("csrfToken").GetString()!);
        }

        internal async Task<(HttpResponseMessage Response, JsonElement Body)> LoginAsync(
            string contact, string password, string code, (string Name, string Value)? extraField = null)
        {
            object payload = extraField is null
                ? new { contact, password, code }
                : new Dictionary<string, string>
                {
                    ["contact"] = contact,
                    ["password"] = password,
                    ["code"] = code,
                    [extraField.Value.Name] = extraField.Value.Value,
                };
            return await PostJsonAsync("/api/v1/platform/owner/login", payload);
        }

        internal async Task<(HttpResponseMessage Response, JsonElement Body)> PostJsonAsync(string path, object payload)
        {
            string json = JsonSerializer.Serialize(payload);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            HttpResponseMessage response = await _client.PostAsync(path, content);
            string bodyText = await response.Content.ReadAsStringAsync();
            JsonElement body = string.IsNullOrWhiteSpace(bodyText)
                ? default
                : JsonDocument.Parse(bodyText).RootElement.Clone();
            return (response, body);
        }

        internal async Task<(Guid ChallengeId, string Proof)> CreateChallengeAsync(
            string sessionToken, string csrf, string resource, Guid resourceId,
            long revision, string action, string payload)
        {
            using HttpResponseMessage response = await PostChallengeRawAsync(
                sessionToken, csrf, null, resource, resourceId, revision, action, payload, CurrentCode());
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            string bodyText = await response.Content.ReadAsStringAsync();
            using JsonDocument document = JsonDocument.Parse(bodyText);
            return (document.RootElement.GetProperty("challengeId").GetGuid(),
                document.RootElement.GetProperty("proof").GetString()!);
        }

        internal async Task<HttpResponseMessage> PostChallengeRawAsync(
            string sessionToken, string? csrf, string? origin, string resource, Guid resourceId,
            long revision, string action, string payload, string code)
        {
            object body = new
            {
                resource,
                resourceId,
                revision,
                action,
                payload,
                code,
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/platform/decision-challenges")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("Cookie", $"{DirectorActor.OwnerCookie}={sessionToken}");
            if (csrf is not null)
            {
                request.Headers.Add(OwnerAuthWebGuard.CsrfHeaderName, csrf);
            }

            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            return await _client.SendAsync(request);
        }

        internal async Task<HttpResponseMessage> GetMeAsync(string sessionToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/platform/owner/me");
            request.Headers.Add("Cookie", $"{DirectorActor.OwnerCookie}={sessionToken}");
            return await _client.SendAsync(request);
        }

        internal async Task<bool> ConsumeDirectAsync(
            string sessionToken, Guid challengeId, string proof, string resource, Guid resourceId,
            long revision, string action, string payload, bool commit, OwnerAuthSessions? sessions = null)
        {
            sessions ??= new OwnerAuthSessions(
                new DirectorDatabase(_dataSource, _dataSource, _dataSource, _dataSource),
                Clock, new OwnerAuthOptions());
            await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync();
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
            bool consumed = await sessions.ConsumeAsync(
                connection, transaction, OwnerId, sessionToken, challengeId, proof,
                resource, resourceId, revision, action, payload, CancellationToken.None);
            if (commit)
            {
                await transaction.CommitAsync();
            }

            return consumed;
        }

        internal async Task ExecuteSqlAsync(string sql, params (string Name, object Value)[] parameters)
        {
            await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync();
            await using NpgsqlCommand command = new(sql, connection);
            foreach ((string name, object value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync();
        }

        internal static string ExtractSessionToken(HttpResponseMessage loginResponse)
        {
            string setCookie = loginResponse.Headers.GetValues("Set-Cookie").First();
            string pair = setCookie.Split(';')[0];
            Assert.StartsWith($"{DirectorActor.OwnerCookie}=", pair, StringComparison.Ordinal);
            return pair[(DirectorActor.OwnerCookie.Length + 1)..];
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _client.Dispose();
            await _app.DisposeAsync();
            await _dataSource.DisposeAsync();
            await DropDatabaseAsync(_maintenanceConnectionString, _databaseName);
        }

        private static async Task InsertAccountAsync(
            NpgsqlDataSource dataSource, Guid id, string contact, string password,
            string totpSecretBase32, string status, string[] backupCodeHashes)
        {
            await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
            await using NpgsqlCommand command = new(
                """
                INSERT INTO director.owner_accounts
                    (id, contact, password_hash, totp_secret_base32, backup_code_hashes, status)
                VALUES (@id, @contact, @passwordHash, @totpSecret, @backupHashes, @status)
                """, connection);
            command.Parameters.AddWithValue("@id", id);
            command.Parameters.AddWithValue("@contact", contact.Trim().ToLowerInvariant());
            command.Parameters.AddWithValue("@passwordHash", OwnerAuthCrypto.HashPassword(password));
            command.Parameters.AddWithValue("@totpSecret", totpSecretBase32);
            command.Parameters.AddWithValue("@backupHashes", backupCodeHashes);
            command.Parameters.AddWithValue("@status", status);
            await command.ExecuteNonQueryAsync();
        }

        private static string FindSchemaPath()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null)
            {
                string candidate = Path.Combine(
                    directory.FullName, "dotnet", "src", "Pencil2.Server",
                    "DirectorLicensing", "OwnerAuth", "OwnerAuth.sql");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }

            throw new FileNotFoundException("OwnerAuth.sql was not found above the test output directory.");
        }

        private static async Task DropDatabaseAsync(string maintenanceConnectionString, string databaseName)
        {
            if (!databaseName.StartsWith("pencil2_ownerauth_", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Refusing to drop a non-owned owner-auth test database.");
            }

            await using NpgsqlConnection connection = new(maintenanceConnectionString);
            await connection.OpenAsync();
            await using NpgsqlCommand terminate = new(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @name",
                connection);
            terminate.Parameters.AddWithValue("@name", databaseName);
            await terminate.ExecuteNonQueryAsync();
            await using NpgsqlCommand drop = new(
                $"DROP DATABASE IF EXISTS \"{databaseName}\"", connection);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
