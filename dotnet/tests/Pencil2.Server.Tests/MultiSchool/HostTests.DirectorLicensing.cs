using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Migrator;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tests.DirectorLicensing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed partial class HostTests
{
    [MultiSchoolPostgreSqlFact]
    public async Task DirectorLicenseFullHostRequiresSeparateOwnerAndDirectorCredentials()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        var assembly = typeof(DirectorLicenseHost).Assembly;
        const string prefix = "Pencil2.Server.DirectorLicensing.";
        var steps = new List<DirectorLicenseFeatureMigration>();
        foreach (string name in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
                     .OrderBy(n => n.EndsWith("00-core.sql", StringComparison.Ordinal) ? 0 :
                         n.EndsWith("17-guards.sql", StringComparison.Ordinal) ? 2 : 1)
                     .ThenBy(n => n, StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            steps.Add(new(name[prefix.Length..], (await reader.ReadToEndAsync()).ReplaceLineEndings("\n")));
        }

        Assert.NotEmpty(steps);
        await using (var connection = new NpgsqlConnection(db.RegistryAdmin))
        {
            await connection.OpenAsync();
            await DirectorLicenseRegistrySchema.MigrateAsync(connection, steps);
            await DirectorLicenseRegistrySchema.MigrateAsync(connection, steps);
        }

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
        builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Tenancy:SubscriptionEnforcementEnabled"] = "true";
        builder.Configuration["DirectorLicensing:Enabled"] = "true";
        builder.Configuration["DirectorLicensing:TrialSchoolSessionsEnabled"] = "true";
        using var sink = new DirectorLicenseSmtpTests.FakeSmtpSink();
        builder.Services.AddSingleton<IDirectorContactDelivery>(new DirectorContactSmtpDelivery(
            new DirectorLicenseSmtpTests.LoopbackSmtpClientFactory(),
            new DirectorDeliverySmtpOptions("127.0.0.1", sink.Port, "noreply@example.invalid", null,
                "synthetic-user", "synthetic-password", TimeSpan.FromSeconds(10))));
        builder.Configuration["DirectorLicensing:Identity:Environment"] = "Testing";
        await ConfigureDirectorRolesAsync(builder, db);

        string root = Wave11NewStorageRoot();
        try
        {
            await using WebApplication host = SyntheticSchoolHost.Build(builder, db.RegistryReader,
                new TestCredentials(db.SchoolA, db.SchoolB), root);
            await host.StartAsync();
            using HttpClient client = host.GetTestClient();
            Assert.Contains("dir=\"rtl\"", await client.GetStringAsync("/platform"), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/platform/school-requests")).StatusCode);
            Assert.Equal(HttpStatusCode.UpgradeRequired, (await client.GetAsync("/api/v1/director/me")).StatusCode);
            client.DefaultRequestHeaders.Add(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/director/me")).StatusCode);
            const string contact = "composition@example.test";
            const string password = "Synthetic-Director-2026!";
            using HttpResponseMessage register = await client.PostAsJsonAsync("/api/v1/director/accounts",
                new { fullName = "Synthetic Director", contact, password });
            register.EnsureSuccessStatusCode();
            var mail = Assert.Single(sink.Messages);
            Assert.Equal(contact, Assert.Single(mail.Recipients));
            string code = Assert.Single(mail.DecodedBody().Split('\n', StringSplitOptions.TrimEntries),
                line => line.Length == 6 && line.All(char.IsAsciiDigit));
            using HttpResponseMessage verify = await client.PostAsJsonAsync("/api/v1/director/verify", new { contact, code });
            verify.EnsureSuccessStatusCode();
            using HttpResponseMessage login = await client.PostAsJsonAsync("/api/v1/director/login", new { contact, password });
            login.EnsureSuccessStatusCode();
            JsonElement loginResult = await login.Content.ReadFromJsonAsync<JsonElement>();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", loginResult.GetProperty("token").GetString());
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/director/me")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/platform/school-requests")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/platform/subscription-requests")).StatusCode);
            using var trial = await client.PostAsync($"/api/v1/director/trial-workspaces/{Guid.NewGuid()}/open", null);
            Assert.Equal(HttpStatusCode.NotFound, trial.StatusCode);
            await VerifyFirstSchoolAsync(client, db, loginResult.GetProperty("directorId").GetGuid());
            // Conversion can read only the exact trial source. Neither a production route
            // nor a recycled slot may be resolved through this internal path.
            var router = host.Services.GetRequiredService<TenantRouter>();
            await Assert.ThrowsAsync<TenantNotActiveException>(() =>
                router.ResolveTrialMergeSourceAsync(db.IdA, 1, CancellationToken.None));
            await Assert.ThrowsAsync<TenantNotActiveException>(() =>
                router.ResolveTrialMergeSourceAsync(db.IdB, long.MaxValue, CancellationToken.None));
            Assert.Null(await host.Services.GetRequiredService<ITrialDatasetLocationResolver>()
                .ResolveTrialSourceAsync(db.IdB, CancellationToken.None));
            using HttpResponseMessage logout = await client.PostAsync("/api/v1/director/logout", null);
            logout.EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/director/me")).StatusCode);
        }
        finally
        {
            Wave11DeleteStorageRoot(root);
        }
    }

    // Reuse the fixture's four disposable non-administrator credentials in the registry.
    // These test-only grants are scoped to the disposable database and use the same
    // director.* table matrix as the deployment command.
    private static async Task ConfigureDirectorRolesAsync(WebApplicationBuilder builder, MultiSchoolFixture db)
    {
        await using var admin = new NpgsqlConnection(db.RegistryAdmin);
        await admin.OpenAsync();
        using var quoter = new NpgsqlCommandBuilder();
        foreach (var (setting, role, credential) in new[]
        {
            ("PENCIL2_IDENTITY_CS", DirectorFeatureRoleKind.Identity, db.SchoolA),
            ("PENCIL2_OWNER_CS", DirectorFeatureRoleKind.Owner, db.SchoolB),
            ("PENCIL2_ENTITLEMENT_READER_CS", DirectorFeatureRoleKind.Entitlements, db.RegistryAppender),
            ("PENCIL2_REPORTS_CS", DirectorFeatureRoleKind.Reports, db.RegistrySupport),
        })
        {
            var account = new NpgsqlConnectionStringBuilder(credential)
            {
                Database = db.RegistryDatabaseName, Pooling = true, MaxPoolSize = 12,
            };
            Assert.True(MultiSchoolFixture.IsOwnedRoleName(account.Username));
            string name = quoter.QuoteIdentifier(account.Username!);
            var sql = new System.Text.StringBuilder();
            sql.Append("GRANT CONNECT ON DATABASE ").Append(quoter.QuoteIdentifier(db.RegistryDatabaseName))
                .Append(" TO ").Append(name).Append("; GRANT USAGE ON SCHEMA director TO ").Append(name).Append(';');
            foreach (var grant in DirectorFeatureGrantMatrix.Grants.Where(x => x.Role == role))
            {
                sql.Append("GRANT ").Append(grant.Privileges).Append(" ON director.")
                    .Append(quoter.QuoteIdentifier(grant.Table)).Append(" TO ").Append(name).Append(';');
            }

            if (role == DirectorFeatureRoleKind.Entitlements)
            {
                sql.Append("GRANT USAGE ON SCHEMA registry TO ").Append(name)
                    .Append("; GRANT SELECT (tenant_id,stored_state,period_start_utc,period_end_utc,grace_end_utc,")
                    .Append("retention_end_utc,last_renewal_operation_id,last_suspension_operation_id,revision) ")
                    .Append("ON registry.tenant_subscriptions TO ").Append(name).Append(';');
            }

            await using var command = new NpgsqlCommand(sql.ToString(), admin);
            await command.ExecuteNonQueryAsync();
            builder.Configuration[setting] = account.ConnectionString;
        }
    }

    private static async Task VerifyFirstSchoolAsync(HttpClient client, MultiSchoolFixture db, Guid director)
    {
        await using var registry = NpgsqlDataSource.Create(db.RegistryAdmin);
        await using var school = NpgsqlDataSource.Create(db.AdminA);
        var invitation = DirectorInvitationCode.Generate();
        await using (var seed = registry.CreateCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,school_code_normalized,
                school_code_verified_at,display_name,status,cluster_id,database_name,credential_ref)
              VALUES (@tenant,'LOGIN-A','Production','0001E',now(),'Test','AwaitingActivation','synthetic',@database,'ref-a');
            INSERT INTO director.school_profiles(tenant_id,school_code,school_name,academy,directorate,cycles)
              VALUES (@tenant,'0001E','Test','Academy','District','{primary}');
            INSERT INTO director.school_requests(id,director_id,tenant_id,kind,school_code,school_name,academy,directorate,cycles,status)
              VALUES (@request,@director,@tenant,'NewSchool','0001E','Test','Academy','District','{primary}','InvitationReady');
            INSERT INTO director.provisioning_operations(id,school_request_id,tenant_id,director_id,school_code,status,current_step)
              VALUES (@operation,@request,@tenant,@director,'0001E','InvitationReady','IssueInvitation');
            INSERT INTO director.invitations(id,provisioning_operation_id,school_request_id,tenant_id,expected_director_id,
                code_fingerprint,status,issued_at,expires_at)
              VALUES (gen_random_uuid(),@operation,@request,@tenant,@director,@hash,'Issued',now(),now()+interval '1 day');
            """))
        {
            seed.Parameters.AddWithValue("tenant", db.IdA);
            seed.Parameters.AddWithValue("database", db.SchoolADatabaseName);
            seed.Parameters.AddWithValue("director", director);
            seed.Parameters.AddWithValue("request", Guid.NewGuid());
            seed.Parameters.AddWithValue("operation", Guid.NewGuid());
            seed.Parameters.AddWithValue("hash", invitation.FingerprintHex);
            await seed.ExecuteNonQueryAsync();
        }

        using var redeem = await client.PostAsJsonAsync("/api/v1/director/invitations/redeem", new { code = invitation.Code });
        redeem.EnsureSuccessStatusCode();
        Guid id = (await redeem.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("assignmentId").GetGuid();
        string path = $"/api/v1/director/assignments/{id}/open";
        var assignments = await client.GetFromJsonAsync<JsonElement>("/api/v1/director/assignments");
        Assert.Equal(id, Assert.Single(assignments.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Task<int> Activate() => DirectorFirstActivation.RunAsync(registry,
            (key, _) => Task.FromResult(key == db.IdA ? school : null), TimeProvider.System, CancellationToken.None);
        Assert.Equal(0, await Activate());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(path, null)).StatusCode);
        string trialToken = await VerifyTrialAsync(client, registry, db, id);
        await using (var paid = registry.CreateCommand("""
            INSERT INTO director.licenses(director_id,kind,starts_at,ends_at,operation_id)
            VALUES (@director,'Paid',now(),now()+interval '1 year',gen_random_uuid())
            """))
        {
            paid.Parameters.AddWithValue("director", director);
            await paid.ExecuteNonQueryAsync();
        }

        using var oldTrial = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        oldTrial.Headers.Add(Pencil2HttpHeaders.SchoolCode, "TRIAL-B");
        oldTrial.Headers.Add(Pencil2HttpHeaders.SessionToken, trialToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(oldTrial)).StatusCode);
        Assert.Equal(1, await Activate());
        Assert.Equal(0, await Activate());
        using var open = await client.PostAsync(path, null);
        open.EnsureSuccessStatusCode();
        var session = await open.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("LOGIN-A", session.GetProperty("schoolCode").GetString());
        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        me.Headers.Add(Pencil2HttpHeaders.SchoolCode, "LOGIN-A");
        me.Headers.Add(Pencil2HttpHeaders.SessionToken, session.GetProperty("sessionToken").GetString());
        using var info = await client.SendAsync(me);
        info.EnsureSuccessStatusCode();
        await VerifyTrialMergeAsync(client, registry, db, id);
        var validator = new DirectorSchoolSessionAssignmentValidator(registry, TimeProvider.System);
        long userId = session.GetProperty("localUserId").GetInt64();
        Assert.Equal(id, await validator.CurrentOfficeSponsorAsync(db.IdA, userId, CancellationToken.None));
        await using var cutoff = registry.CreateCommand("""
            UPDATE director.assignments SET ends_at=now(),status='Ending',version=version+1 WHERE id=@id
            """);
        cutoff.Parameters.AddWithValue("id", id);
        await cutoff.ExecuteNonQueryAsync();
        Assert.Null(await validator.CurrentOfficeSponsorAsync(db.IdA, userId, CancellationToken.None));
        var after = await client.GetFromJsonAsync<JsonElement>("/api/v1/director/assignments");
        Assert.Empty(after.GetProperty("items").EnumerateArray());
        using var stale = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        stale.Headers.Add(Pencil2HttpHeaders.SchoolCode, "LOGIN-A");
        stale.Headers.Add(Pencil2HttpHeaders.SessionToken, session.GetProperty("sessionToken").GetString());
        using var denied = await client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    private static async Task<string> VerifyTrialAsync(HttpClient client, NpgsqlDataSource registry,
        MultiSchoolFixture db, Guid assignment)
    {
        var service = new TrialAllocationService(TimeProvider.System);
        await service.ProvisionWorkspaceAsync(registry, db.IdB, "ref-b", "storage-b", CancellationToken.None);
        using var allocation = await client.PostAsync($"/api/v1/director/assignments/{assignment}/trial", null);
        allocation.EnsureSuccessStatusCode();
        Assert.Equal(db.IdB, (await allocation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("workspaceId").GetGuid());
        string path = $"/api/v1/director/trial-workspaces/{db.IdB}/open";
        using var notReady = await client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, notReady.StatusCode);
        await using var started = registry.CreateCommand("SELECT count(*) FROM director.trials WHERE starts_at IS NOT NULL");
        Assert.Equal(0L, await started.ExecuteScalarAsync());
        await using var route = registry.CreateCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,cluster_id,database_name,credential_ref)
              VALUES (@slot,'TRIAL-B','Trial','Trial B','Active','synthetic',@database,'ref-b');
            """);
        route.Parameters.AddWithValue("slot", db.IdB);
        route.Parameters.AddWithValue("database", db.SchoolBDatabaseName);
        await route.ExecuteNonQueryAsync();
        using var open = await client.PostAsync(path, null);
        open.EnsureSuccessStatusCode();
        var result = await open.Content.ReadFromJsonAsync<JsonElement>();
        var session = result.GetProperty("session");
        Assert.Equal(db.IdB, session.GetProperty("tenantId").GetGuid());
        string token = session.GetProperty("sessionToken").GetString()!;
        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        me.Headers.Add(Pencil2HttpHeaders.SchoolCode, "TRIAL-B");
        me.Headers.Add(Pencil2HttpHeaders.SessionToken, token);
        using var info = await client.SendAsync(me);
        info.EnsureSuccessStatusCode();
        Assert.Equal(1L, await started.ExecuteScalarAsync());

        // C1: trial writes pass without any registry.tenant_subscriptions row.
        using var writeRequest = new HttpRequestMessage(HttpMethod.Put, "/api/v1/settings/kv/systemLogsRetentionDays");
        writeRequest.Headers.Add(Pencil2HttpHeaders.SchoolCode, "TRIAL-B");
        writeRequest.Headers.Add(Pencil2HttpHeaders.SessionToken, token);
        writeRequest.Headers.Add("X-Operation-Id", Guid.NewGuid().ToString("D"));
        writeRequest.Headers.Add(Pencil2HttpHeaders.CycleCode, "secondary_collegial");
        writeRequest.Content = JsonContent.Create(new { value = "743" });
        using var writeResponse = await client.SendAsync(writeRequest);
        Assert.True(writeResponse.IsSuccessStatusCode, await writeResponse.Content.ReadAsStringAsync());

        const string changed = "SELECT EXISTS (SELECT 1 FROM public.settings WHERE key='systemLogsRetentionDays' AND value='743')";
        await using (var trial = NpgsqlDataSource.Create(db.AdminB))
        await using (var source = NpgsqlDataSource.Create(db.AdminA))
        await using (var trialCheck = trial.CreateCommand(changed))
        await using (var sourceCheck = source.CreateCommand(changed))
        {
            Assert.Equal(true, await trialCheck.ExecuteScalarAsync());
            Assert.Equal(false, await sourceCheck.ExecuteScalarAsync());
        }

        // C1: adding local non-director staff in the trial database still allows re-opening.
        await using (var trialDb = NpgsqlDataSource.Create(db.AdminB))
        await using (var addStaff = trialDb.CreateCommand("""
            INSERT INTO public.users(name,password_hash,full_name,role,disabled,must_change_password,revision,created_at)
              VALUES ('trial-censeur','synthetic-hash','Trial Censeur','censeur',false,false,1,'2026-12-15');
            """))
        {
            await addStaff.ExecuteNonQueryAsync();
        }

        using var reopen = await client.PostAsync(path, null);
        reopen.EnsureSuccessStatusCode();
        return (await reopen.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("session").GetProperty("sessionToken").GetString()!;
    }

    private static async Task VerifyTrialMergeAsync(HttpClient client, NpgsqlDataSource registry, MultiSchoolFixture db,
        Guid assignment)
    {
        string prefix = $"/api/v1/director/trial-workspaces/{db.IdB}/merge-";
        using var denied = await client.PostAsJsonAsync(prefix + "preview", new { destinationTenantId = db.IdA });
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        var trial = await client.GetFromJsonAsync<JsonElement>("/api/v1/director/trial-workspace");
        Assert.Equal(db.IdB, trial.GetProperty("workspaceId").GetGuid());
        Assert.Equal(db.IdA, trial.GetProperty("tenantId").GetGuid());
        await using var source = NpgsqlDataSource.Create(db.AdminB);
        await using var destination = NpgsqlDataSource.Create(db.AdminA);
        await using var seed = source.CreateCommand("""
            INSERT INTO public.cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('primary','Primary',1,true,'2026-12-15','2026-12-15') ON CONFLICT DO NOTHING;
            INSERT INTO public.students(id,code,full_name,birth_place,level,school_name,school_year,status,
                registration_type,cycle_code,created_at,updated_at)
                VALUES (11,'P101','Trial pupil','Test','1','Test','2026/2027','active','new','primary','2026-12-15','2026-12-15');
            INSERT INTO public.student_files(student_id,doc_key,is_present,school_year,cycle_code,created_at,updated_at)
                VALUES(11,'certificate',true,'2026/2027','primary','2026-12-15','2026-12-15');
            INSERT INTO public.teachers(id,school_year,full_name,is_surplus,is_assigned,active,created_at,updated_at)
                VALUES (20,'2026/2027','Trial teacher',false,true,true,'2026-12-15','2026-12-15');
            INSERT INTO public.work_certificates(school_year,number,language,issue_date,teacher_id,employee_name,created_at,updated_at)
                VALUES ('2026/2027',1,'Arabic','2026-12-15',20,'Trial teacher','2026-12-15','2026-12-15');
            INSERT INTO public.absences(student_id,student_code,month,absence_type,hours,days,school_year,cycle_code,created_at)
                VALUES (11,'P101','2026-12','justified',2,1,'2026/2027','primary','2026-12-15');
            INSERT INTO public.education_subjects(subject_code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('TEST','Test',1,true,'2026-12-15','2026-12-15');
            INSERT INTO public.grades(student_id,student_code,school_year,cycle_code,subject,grade,created_at,updated_at)
                VALUES(11,'P101','2026/2027','primary','TEST',8,'2026-12-15','2026-12-15');
            INSERT INTO public.settings(key,value) VALUES('currentSchoolYear','2026/2027'),('levels','[1]'),
                ('office-binding:trial-only','must stay') ON CONFLICT(key) DO UPDATE SET value=excluded.value;
            """);
        await seed.ExecuteNonQueryAsync();
        await using var prior = destination.CreateCommand("""
            INSERT INTO public.settings(key,value) VALUES ('levels','[2]') ON CONFLICT(key) DO UPDATE SET value=excluded.value;
            """);
        await prior.ExecuteNonQueryAsync();
        await ApproveSchoolWorkAsync(client, registry, assignment, trial);
        using var preview = await client.PostAsJsonAsync(prefix + "preview", new { destinationTenantId = db.IdA });
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync());
        var data = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(data.GetProperty("insertableCount").GetInt32() >= 7, data.ToString());
        var conflicts = data.GetProperty("conflicts").EnumerateArray().Select(x =>
            new { scope = x.GetProperty("scope").GetString(), naturalKey = x.GetProperty("naturalKey").GetString(), choice = "Skip" }).ToArray();
        Assert.Contains(conflicts, x => x.naturalKey!.StartsWith("settings/", StringComparison.Ordinal));
        Guid previewId = data.GetProperty("previewId").GetGuid();
        Guid operationId = Guid.NewGuid();
        using var missing = await client.PostAsJsonAsync(prefix + "commit", new { previewId, operationId });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        var body = new { previewId, operationId, resolutions = conflicts };
        // Simulate a crash between the atomic school copy and registry finalization.
        // A fresh client has neither preview ID nor operation ID in memory.
        await using var interrupt = registry.CreateCommand("""
            CREATE FUNCTION director.test_interrupt_merge() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN IF NEW.status='Converted' THEN RETURN NULL; END IF; RETURN NEW; END $$;
            CREATE TRIGGER test_interrupt_merge BEFORE UPDATE ON director.trials
              FOR EACH ROW EXECUTE FUNCTION director.test_interrupt_merge()
            """);
        await interrupt.ExecuteNonQueryAsync();
        using var interrupted = await client.PostAsJsonAsync(prefix + "commit", body);
        Assert.Equal(HttpStatusCode.Conflict, interrupted.StatusCode);
        await using var recover = registry.CreateCommand("DROP TRIGGER test_interrupt_merge ON director.trials");
        await recover.ExecuteNonQueryAsync();
        using var resume = await client.PostAsJsonAsync(prefix + "preview", new { destinationTenantId = db.IdA });
        resume.EnsureSuccessStatusCode();
        var recovered = await resume.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(previewId, recovered.GetProperty("previewId").GetGuid());
        Assert.Equal(operationId, recovered.GetProperty("resumeOperationId").GetGuid());
        for (int i = 0; i < 2; i++)
        {
            using var commit = await client.PostAsJsonAsync(prefix + "commit", body);
            Assert.True(commit.IsSuccessStatusCode, await commit.Content.ReadAsStringAsync());
        }

        await using var transferred = destination.CreateCommand("""
            SELECT (SELECT count(*) FROM public.students WHERE code='P101')=1
               AND (SELECT count(*) FROM public.student_files WHERE student_id=11)=1
               AND (SELECT count(*) FROM public.grades WHERE student_code='P101')=1
               AND (SELECT count(*) FROM public.absences WHERE student_code='P101')=1
               AND (SELECT count(*) FROM public.work_certificates WHERE teacher_id=20)=1
               AND (SELECT count(*) FROM public.teachers WHERE id=20)=1
               AND (SELECT value FROM public.settings WHERE key='levels')='[2]'
               AND (SELECT value FROM public.settings WHERE key='currentSchoolYear')='2026/2027'
               AND NOT EXISTS (SELECT 1 FROM public.settings WHERE key='office-binding:trial-only')
               AND (SELECT count(*) FROM public.users)=1
               AND nextval(pg_get_serial_sequence('public.students','id'))>11
            """);
        Assert.Equal(true, await transferred.ExecuteScalarAsync());
        await using var retained = source.CreateCommand("SELECT count(*) FROM public.students WHERE code='P101'");
        Assert.Equal(1L, await retained.ExecuteScalarAsync());
    }

    private static async Task ApproveSchoolWorkAsync(HttpClient client, NpgsqlDataSource registry, Guid assignment, JsonElement trial)
    {
        const string contact = "owner@host.example.test";
        const string password = "Example-FullHost-9834";
        byte[] secret = RandomNumberGenerator.GetBytes(20);
        await using var owner = registry.CreateCommand("""
            INSERT INTO director.owner_accounts(id,contact,password_hash,totp_secret_base32)
            VALUES(gen_random_uuid(),@contact,@password,@secret)
            """);
        owner.Parameters.AddWithValue("contact", contact);
        owner.Parameters.AddWithValue("password", OwnerAuthCrypto.HashPassword(password));
        owner.Parameters.AddWithValue("secret", DirectorLicenseOwnerAuthTests.EncodeBase32(secret));
        await owner.ExecuteNonQueryAsync();

        string Code(int offset) => DirectorLicenseOwnerAuthTests.ComputeTotpCode(secret,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30 + offset);
        const string api = "/api/v1/platform/";
        using var login = await client.PostAsJsonAsync(api + "owner/login", new { contact, password, code = Code(0) });
        Assert.True(login.IsSuccessStatusCode, await login.Content.ReadAsStringAsync());
        string? csrf = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("csrfToken").GetString();
        client.DefaultRequestHeaders.Add("Cookie", login.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
        client.DefaultRequestHeaders.Add("X-CSRF-Token", csrf);
        try
        {
            const string resource = "merge-approvals";
            string url = api + resource + "/" + assignment;
            var queue = await client.GetFromJsonAsync<JsonElement>(api + resource);
            Assert.Equal(assignment, Assert.Single(queue.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
            var item = await client.GetFromJsonAsync<JsonElement>(url);
            long revision = item.GetProperty("revision").GetInt64();
            const string action = "Approve";
            string payload = JsonSerializer.Serialize(new { workspaceId = trial.GetProperty("workspaceId").GetGuid(),
                trialRevision = trial.GetProperty("revision").GetInt64() });
            using var challenge = await client.PostAsJsonAsync(api + "decision-challenges",
                new { resource, resourceId = assignment, revision, action, payload, code = Code(1) });
            Assert.True(challenge.IsSuccessStatusCode, await challenge.Content.ReadAsStringAsync());
            var proof = await challenge.Content.ReadFromJsonAsync<JsonElement>();
            using var decision = await client.PostAsJsonAsync(url + "/decision", new
            {
                revision, action, payload, challengeId = proof.GetProperty("challengeId").GetGuid(),
                proof = proof.GetProperty("proof").GetString(),
            });
            Assert.True(decision.IsSuccessStatusCode, await decision.Content.ReadAsStringAsync());
        }
        finally
        {
            client.DefaultRequestHeaders.Remove("Cookie");
            client.DefaultRequestHeaders.Remove("X-CSRF-Token");
        }
    }
}
