using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Persistence;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class Phase3DurableAndFacadesTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task DurableSessionsSurviveNewStoreInstanceAndAdminRevokeInvalidatesAndBumpsConfigVersion()
    {
        using HttpClient principalHttp = _factory.CreateClient();
        using HttpClient supervisorHttp = _factory.CreateClient();

        LoginResponse principalLogin = await LoginAsync(
            principalHttp,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);
        LoginResponse supervisorLogin = await LoginAsync(
            supervisorHttp,
            Pencil2ServerTestFactory.SupervisorUserName,
            Pencil2ServerTestFactory.TestPassword);

        // Simulate a server restart by constructing a brand-new DbOpaqueSessionStore against the same DB factory.
        IDbContextFactory<ServerOperationalDbContext> opFactory =
            _factory.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
        IOptions<ServerOptions> serverOptions = _factory.Services.GetRequiredService<IOptions<ServerOptions>>();
        DbOpaqueSessionStore freshStore = new(opFactory, TimeProvider.System, serverOptions);

        OpaqueSessionRecord? validatedAfterRestart = await freshStore.ValidateAndTouchAsync(supervisorLogin.SessionToken);
        Assert.NotNull(validatedAfterRestart);
        Assert.Equal(_factory.SupervisorUserId, validatedAfterRestart.UserId);

        // Read bootstrap config version before admin revocation.
        using HttpRequestMessage bootstrapReq = CreateAuthedRequest(
            HttpMethod.Get,
            "/api/v1/settings/bootstrap",
            principalLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage bootstrapRes = await principalHttp.SendAsync(bootstrapReq);
        Assert.Equal(HttpStatusCode.OK, bootstrapRes.StatusCode);
        SettingsBootstrapResponse? bootstrap = await bootstrapRes.Content.ReadFromJsonAsync<SettingsBootstrapResponse>();
        Assert.NotNull(bootstrap);
        Assert.True(bootstrap.ConfigVersion >= 1);
        Assert.True(bootstrap.SupportsTeacherManagement);
        Assert.NotEmpty(bootstrap.AllowedPages);
        Assert.Contains("SchoolSettingsWrite", bootstrap.GrantedCapabilities);
        Assert.Contains("YearReopen", bootstrap.GrantedCapabilities);
        // The factory "principal" account is now the Directeur, sole UserAdmin holder.
        Assert.Contains("UserAdmin", bootstrap.GrantedCapabilities);

        long versionBefore = bootstrap.ConfigVersion;

        // The Censeur lacks UserAdmin -> revoke-sessions must return 403 Forbidden.
        using (HttpRequestMessage forbiddenRevoke = CreateAuthedRequest(
            HttpMethod.Post,
            $"/api/v1/admin/users/{_factory.SupervisorUserId}/revoke-sessions",
            supervisorLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear))
        {
            forbiddenRevoke.Headers.Add(Pencil2HttpHeaders.OperationId, Guid.NewGuid().ToString("N"));
            using HttpResponseMessage forbiddenRes = await supervisorHttp.SendAsync(forbiddenRevoke);
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenRes.StatusCode);
        }

        // Seed a second Directeur account (username preserved) and revoke all sessions for supervisor.
        string adminUserName = $"sysadmin-{Guid.NewGuid():N}";
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
            db.Users.Add(new UserAccount
            {
                Name = adminUserName,
                FullName = adminUserName,
                Email = $"{adminUserName}@pencil2.test",
                PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
                Role = Roles.Directeur,
                Disabled = false,
                MustChangePassword = false,
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using HttpClient adminHttp = _factory.CreateClient();
        LoginResponse adminLogin = await LoginAsync(
            adminHttp,
            adminUserName,
            Pencil2ServerTestFactory.TestPassword);

        using HttpRequestMessage revokeReq = CreateAuthedRequest(
            HttpMethod.Post,
            $"/api/v1/admin/users/{_factory.SupervisorUserId}/revoke-sessions",
            adminLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        revokeReq.Headers.Add(Pencil2HttpHeaders.OperationId, Guid.NewGuid().ToString("N"));
        using HttpResponseMessage revokeRes = await adminHttp.SendAsync(revokeReq);
        Assert.Equal(HttpStatusCode.OK, revokeRes.StatusCode);
        RevokeUserSessionsResponse? revoked = await revokeRes.Content.ReadFromJsonAsync<RevokeUserSessionsResponse>();
        Assert.NotNull(revoked);
        Assert.Equal(_factory.SupervisorUserId, revoked.TargetUserId);
        Assert.True(revoked.ConfigVersion > versionBefore);

        // Supervisor's token is immediately rejected with 401.
        using HttpRequestMessage supMeReq = CreateAuthedRequest(
            HttpMethod.Get,
            "/api/v1/auth/me",
            supervisorLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage supMeRes = await supervisorHttp.SendAsync(supMeReq);
        Assert.Equal(HttpStatusCode.Unauthorized, supMeRes.StatusCode);
    }

    [Fact]
    public async Task ImportLeaseAcquireConflictHeartbeatFencingAndInterruptedRecoveryEnforceAdr0002()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);

        long attemptId = Random.Shared.NextInt64(100_000, 999_999);

        // 0. Server rejects unbounded lease duration (H2) and recovery never marks unknown attempt IDs interrupted (H1).
        using (HttpRequestMessage badDurReq = CreateAuthedRequest(
            HttpMethod.Post,
            "/api/v1/imports/leases/acquire",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            new ImportLeaseAcquireRequest(attemptId, _factory.CurrentSchoolYear, "massar-roster", LeaseDurationSeconds: 999_999)))
        using (HttpResponseMessage badDurRes = await http.SendAsync(badDurReq))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badDurRes.StatusCode);
        }

        IImportLeaseManager leaseManager = _factory.Services.GetRequiredService<IImportLeaseManager>();
        Assert.False(await leaseManager.FenceAndMarkExpiredAttemptInterruptedAsync(attemptId));

        // 1. Acquire lease.
        using HttpRequestMessage acqReq = CreateAuthedRequest(
            HttpMethod.Post,
            "/api/v1/imports/leases/acquire",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            new ImportLeaseAcquireRequest(attemptId, _factory.CurrentSchoolYear, "massar-roster", LeaseDurationSeconds: 120));
        using HttpResponseMessage acqRes = await http.SendAsync(acqReq);
        Assert.Equal(HttpStatusCode.OK, acqRes.StatusCode);
        ImportLeaseResponse? lease = await acqRes.Content.ReadFromJsonAsync<ImportLeaseResponse>();
        Assert.NotNull(lease);
        Assert.Equal(1L, lease.FencingToken);

        // 2. Competing acquire while active -> 409 Conflict.
        using HttpRequestMessage conflictReq = CreateAuthedRequest(
            HttpMethod.Post,
            "/api/v1/imports/leases/acquire",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            new ImportLeaseAcquireRequest(attemptId, _factory.CurrentSchoolYear, "massar-roster", LeaseDurationSeconds: 120));
        using HttpResponseMessage conflictRes = await http.SendAsync(conflictReq);
        Assert.Equal(HttpStatusCode.Conflict, conflictRes.StatusCode);

        // 3. Heartbeat with valid fencing token succeeds.
        using HttpRequestMessage hbReq = CreateAuthedRequest(
            HttpMethod.Post,
            "/api/v1/imports/leases/heartbeat",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            new ImportLeaseHeartbeatRequest(lease.LeaseId, lease.FencingToken, ExtensionSeconds: 180));
        using HttpResponseMessage hbRes = await http.SendAsync(hbReq);
        Assert.Equal(HttpStatusCode.OK, hbRes.StatusCode);

        Assert.True(await leaseManager.VerifyFencingTokenAsync(attemptId, lease.FencingToken));

        // Transactional lock-and-verify inside a DB transaction (H1).
        IDbContextFactory<ServerOperationalDbContext> opFactory =
            _factory.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
        await using (ServerOperationalDbContext verifyDb = await opFactory.CreateDbContextAsync())
        {
            await using IDbContextTransaction efTx =
                await verifyDb.Database.BeginTransactionAsync();
            bool verifiedInTx = await leaseManager.VerifyAndLockFencingTokenInTransactionAsync(
                verifyDb.Database.GetDbConnection(),
                efTx.GetDbTransaction(),
                attemptId,
                lease.FencingToken,
                _factory.PrincipalUserId,
                CycleCodes.Collegial,
                _factory.CurrentSchoolYear);
            Assert.True(verifiedInTx);
            await efTx.CommitAsync();
        }

        // 4. Active lease cannot be marked Interrupted by recovery.
        Assert.False(await leaseManager.FenceAndMarkExpiredAttemptInterruptedAsync(attemptId));

        // 5. Expire the lease in DB to simulate a crashed/paused executor, then run recovery fencing.
        await using (ServerOperationalDbContext opDb = await opFactory.CreateDbContextAsync())
        {
            ServerImportLeaseRow row = await opDb.ImportLeases.SingleAsync(x => x.LeaseId == lease.LeaseId);
            row.ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O");
            await opDb.SaveChangesAsync();
        }

        Assert.True(await leaseManager.FenceAndMarkExpiredAttemptInterruptedAsync(attemptId));

        // 6. Old executor's fencing token is now permanently fenced at commit AND heartbeat fails with 409.
        Assert.False(await leaseManager.VerifyFencingTokenAsync(attemptId, lease.FencingToken));

        using HttpRequestMessage staleHbReq = CreateAuthedRequest(
            HttpMethod.Post,
            "/api/v1/imports/leases/heartbeat",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            new ImportLeaseHeartbeatRequest(lease.LeaseId, lease.FencingToken, ExtensionSeconds: 120));
        using HttpResponseMessage staleHbRes = await http.SendAsync(staleHbReq);
        Assert.Equal(HttpStatusCode.Conflict, staleHbRes.StatusCode);

        // 7. Re-acquiring an Interrupted attempt is forbidden (never replay automatically).
        using HttpRequestMessage reviveReq = CreateAuthedRequest(
            HttpMethod.Post,
            "/api/v1/imports/leases/acquire",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            new ImportLeaseAcquireRequest(attemptId, _factory.CurrentSchoolYear, "massar-roster", LeaseDurationSeconds: 120));
        using HttpResponseMessage reviveRes = await http.SendAsync(reviveReq);
        Assert.Equal(HttpStatusCode.Conflict, reviveRes.StatusCode);
    }

    [Fact]
    public async Task StagedUploadBindsToActorSessionCycleYearAndTargetKind()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);

        byte[] payload = Encoding.UTF8.GetBytes("synthetic-massar-workbook-bytes-2026");
        using MultipartFormDataContent form = new();
        form.Add(new ByteArrayContent(payload), "file", "massar-synthetic.xlsx");
        form.Add(new StringContent(_factory.CurrentSchoolYear), "schoolYear");
        form.Add(new StringContent("massar-roster"), "targetKind");

        using HttpRequestMessage stageReq = new(HttpMethod.Post, "/api/v1/imports/stage")
        {
            Content = form,
        };
        stageReq.Headers.Add(Pencil2HttpHeaders.SessionToken, login.SessionToken);
        stageReq.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        stageReq.Headers.Add(Pencil2HttpHeaders.SchoolYear, _factory.CurrentSchoolYear);

        using HttpResponseMessage stageRes = await http.SendAsync(stageReq);
        Assert.Equal(HttpStatusCode.OK, stageRes.StatusCode);
        ImportStagedUploadResponse? staged = await stageRes.Content.ReadFromJsonAsync<ImportStagedUploadResponse>();
        Assert.NotNull(staged);
        Assert.Equal(payload.LongLength, staged.SizeBytes);

        string expectedHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        Assert.Equal(expectedHash, staged.ContentSha256);

        string tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(login.SessionToken)));
        IServerStagedUploadStore uploadStore = _factory.Services.GetRequiredService<IServerStagedUploadStore>();

        // Wrong cycle must be rejected!
        await Assert.ThrowsAsync<StagedUploadAccessException>(() => uploadStore.OpenVerifiedClaimAsync(
            staged.UploadId,
            _factory.PrincipalUserId,
            tokenHash,
            CycleCodes.Qualifiant,
            _factory.CurrentSchoolYear,
            "massar-roster"));

        // Wrong actor must be rejected!
        await Assert.ThrowsAsync<StagedUploadAccessException>(() => uploadStore.OpenVerifiedClaimAsync(
            staged.UploadId,
            _factory.SupervisorUserId,
            tokenHash,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "massar-roster"));

        // Wrong session token hash must be rejected!
        await Assert.ThrowsAsync<StagedUploadAccessException>(() => uploadStore.OpenVerifiedClaimAsync(
            staged.UploadId,
            _factory.PrincipalUserId,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("different-session-token"))),
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "massar-roster"));

        // Wrong schoolYear must be rejected!
        await Assert.ThrowsAsync<StagedUploadAccessException>(() => uploadStore.OpenVerifiedClaimAsync(
            staged.UploadId,
            _factory.PrincipalUserId,
            tokenHash,
            CycleCodes.Collegial,
            _factory.HistoricalSchoolYear,
            "massar-roster"));

        // Wrong targetKind must be rejected!
        await Assert.ThrowsAsync<StagedUploadAccessException>(() => uploadStore.OpenVerifiedClaimAsync(
            staged.UploadId,
            _factory.PrincipalUserId,
            tokenHash,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "fet-timetable"));

        // Matching actor + session + cycle + year + targetKind succeeds and streams verified bytes!
        await using (StagedUploadClaim claim = await uploadStore.OpenVerifiedClaimAsync(
            staged.UploadId,
            _factory.PrincipalUserId,
            tokenHash,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "massar-roster"))
        {
            using MemoryStream ms = new();
            await claim.Content.CopyToAsync(ms);
            Assert.Equal(payload, ms.ToArray());
        }

        // Consuming deletes the file and prevents re-claim.
        await uploadStore.ConsumeAndDeleteAsync(staged.UploadId, _factory.PrincipalUserId, tokenHash);
        await Assert.ThrowsAsync<StagedUploadAccessException>(() => uploadStore.OpenVerifiedClaimAsync(
            staged.UploadId,
            _factory.PrincipalUserId,
            tokenHash,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "massar-roster"));
    }

    [Fact]
    public async Task CalendarAndAcademicFacadesEnforceCycleIsolationAndRoleGuards()
    {
        DateOnly attendanceDate = Pencil2ServerTestFactory.GetValidAbsenceDate();

        // Seed synthetic teacher, affiliation, staff attendance, and grade records across two cycles.
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            Teacher collegialTeacher = new()
            {
                FullName = "أستاذ الإعدادي التجريبي",
                Ppr = "1122334",
                Subject = "math",
                SchoolYear = _factory.CurrentSchoolYear,
                Active = true,
            };
            Teacher qualifiantTeacher = new()
            {
                FullName = "أستاذ التأهيلي التجريبي",
                Ppr = "5566778",
                Subject = "physics",
                SchoolYear = _factory.CurrentSchoolYear,
                Active = true,
            };
            db.Teachers.AddRange(collegialTeacher, qualifiantTeacher);
            await db.SaveChangesAsync();

            db.TeacherCycleAffiliations.AddRange(
                new TeacherCycleAffiliation
                {
                    TeacherId = collegialTeacher.Id,
                    SchoolYear = _factory.CurrentSchoolYear,
                    CycleCode = CycleCodes.Collegial,
                    IsActive = true,
                },
                new TeacherCycleAffiliation
                {
                    TeacherId = qualifiantTeacher.Id,
                    SchoolYear = _factory.CurrentSchoolYear,
                    CycleCode = CycleCodes.Qualifiant,
                    IsActive = true,
                });

            db.StaffAttendanceRecords.Add(new StaffAttendanceRecord
            {
                TeacherId = (int)collegialTeacher.Id,
                TeacherName = collegialTeacher.FullName,
                AttendanceDate = attendanceDate,
                SchoolYear = _factory.CurrentSchoolYear,
                Type = AttendanceType.Late,
                LateDuration = 30,
                Reason = "تأخر تجريبي",
            });

            long collegialStudentId = await db.Students
                .Where(s => s.Code == Pencil2ServerTestFactory.CollegialStudent1Code)
                .Select(s => s.Id)
                .SingleAsync();

            if (!await db.EducationSubjects.AnyAsync(s => s.SubjectCode == "math"))
            {
                db.EducationSubjects.Add(new EducationSubject
                {
                    SubjectCode = "math",
                    LabelAr = "الرياضيات",
                    LabelFr = "Mathématiques",
                    SortOrder = 1,
                    IsActive = true,
                });
                await db.SaveChangesAsync();
            }

            db.Grades.Add(new GradeRecord
            {
                StudentId = (int)collegialStudentId,
                StudentCode = Pencil2ServerTestFactory.CollegialStudent1Code,
                SchoolYear = _factory.CurrentSchoolYear,
                CycleCode = CycleCodes.Collegial,
                Section = Pencil2ServerTestFactory.CollegialSection,
                Subject = "math",
                SubjectCode = "math",
                Semester = "1",
                Assessment = "c1",
                Grade = 16.5,
            });

            await db.SaveChangesAsync();
        }

        using HttpClient http = _factory.CreateClient();
        LoginResponse principalLogin = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);

        // 1. Calendar years overview.
        using HttpRequestMessage calReq = CreateAuthedRequest(
            HttpMethod.Get,
            "/api/v1/calendar/years",
            principalLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage calRes = await http.SendAsync(calReq);
        Assert.Equal(HttpStatusCode.OK, calRes.StatusCode);
        CalendarYearsOverviewResponse? cal = await calRes.Content.ReadFromJsonAsync<CalendarYearsOverviewResponse>();
        Assert.NotNull(cal);
        Assert.Equal(CycleCodes.Collegial, cal.CycleCode);
        Assert.NotEmpty(cal.Years);

        // 1b. Reopening an already-Active year MUST be rejected with 409 Conflict (M3).
        using (HttpRequestMessage badReopenReq = CreateAuthedRequest(
            HttpMethod.Post,
            $"/api/v1/calendar/years/{Uri.EscapeDataString(_factory.CurrentSchoolYear)}/transition",
            principalLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            new CalendarYearTransitionRequest("reopened", "should fail on active year")))
        {
            badReopenReq.Headers.Add(Pencil2HttpHeaders.OperationId, $"op-bad-reopen-{Guid.NewGuid():N}");
            using HttpResponseMessage badReopenRes = await http.SendAsync(badReopenReq);
            Assert.Equal(HttpStatusCode.Conflict, badReopenRes.StatusCode);
        }

        // 2. Teachers list in Collegial MUST NOT include Qualifiant teacher.
        using HttpRequestMessage teachersReq = CreateAuthedRequest(
            HttpMethod.Get,
            $"/api/v1/teachers/list?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}&page=1&pageSize=20",
            principalLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage teachersRes = await http.SendAsync(teachersReq);
        Assert.Equal(HttpStatusCode.OK, teachersRes.StatusCode);
        TeachersListPageResponse? teachers = await teachersRes.Content.ReadFromJsonAsync<TeachersListPageResponse>();
        Assert.NotNull(teachers);
        Assert.Contains(teachers.Items, t => t.Ppr == "1122334");
        Assert.DoesNotContain(teachers.Items, t => t.Ppr == "5566778");

        // 3. Staff attendance screen.
        using HttpRequestMessage staffReq = CreateAuthedRequest(
            HttpMethod.Get,
            $"/api/v1/staff/attendance-screen?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}&date={attendanceDate:yyyy-MM-dd}",
            principalLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage staffRes = await http.SendAsync(staffReq);
        Assert.Equal(HttpStatusCode.OK, staffRes.StatusCode);
        StaffAttendanceScreenResponse? staff = await staffRes.Content.ReadFromJsonAsync<StaffAttendanceScreenResponse>();
        Assert.NotNull(staff);
        Assert.True(staff.RecordedCount >= 1);
        Assert.Contains(staff.Entries, e => e.Status == "late" && e.Hours == 0.5);

        // 4. Grades sheet overview.
        using HttpRequestMessage gradesReq = CreateAuthedRequest(
            HttpMethod.Get,
            $"/api/v1/grades/sheet-overview?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}&section={Uri.EscapeDataString(Pencil2ServerTestFactory.CollegialSection)}&semester=1",
            principalLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage gradesRes = await http.SendAsync(gradesReq);
        Assert.Equal(HttpStatusCode.OK, gradesRes.StatusCode);
        GradesSheetOverviewResponse? grades = await gradesRes.Content.ReadFromJsonAsync<GradesSheetOverviewResponse>();
        Assert.NotNull(grades);
        Assert.True(grades.RecordedMarksCount >= 1);
        Assert.Contains(grades.Rows, r => r.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code && r.Score == 16.5);
    }

    [Fact]
    public async Task PilotCanReadStudentDashboardAndProfileFromTheRegisteredServerRoutes()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);
        StudentReadSliceHttpClient client = new(http)
        {
            SessionToken = login.SessionToken,
            ActiveCycleCode = CycleCodes.Collegial,
            SelectedSchoolYear = _factory.CurrentSchoolYear,
        };

        StudentDashboardSummaryResponse dashboard = await client.GetDashboardSummaryAsync(_factory.CurrentSchoolYear);
        Assert.Equal(CycleCodes.Collegial, dashboard.CycleCode);
        Assert.Equal(_factory.CurrentSchoolYear, dashboard.SchoolYear);

        StudentProfileOverviewResponse profile = await client.GetProfileOverviewAsync(
            Pencil2ServerTestFactory.CollegialStudent1Code,
            _factory.CurrentSchoolYear);
        Assert.True(profile.Found);
        Assert.Equal(Pencil2ServerTestFactory.CollegialStudent1Code, profile.Header?.Code);
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient http, string userName, string password)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(userName, password));
        response.EnsureSuccessStatusCode();
        LoginResponse? payload = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(payload);
        return payload;
    }

    private static HttpRequestMessage CreateAuthedRequest(
        HttpMethod method,
        string path,
        string token,
        string cycleCode,
        string schoolYear,
        object? jsonBody = null)
    {
        HttpRequestMessage req = new(method, path);
        req.Headers.Add(Pencil2HttpHeaders.SessionToken, token);
        req.Headers.Add(Pencil2HttpHeaders.CycleCode, cycleCode);
        req.Headers.Add(Pencil2HttpHeaders.SchoolYear, schoolYear);
        if (jsonBody is not null)
        {
            req.Content = JsonContent.Create(jsonBody);
        }

        return req;
    }
}
