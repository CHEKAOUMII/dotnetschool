using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Calendar;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

// Wave 4 batch 09, data owner (spec T08-T11 and the server half of T16):
// one SyntheticSchoolHost, two synthetic schools with identical identifiers
// (user, student code 100, section, year, cycle, operation ids) and distinct
// identity/logo. The PDF/export half of T16 is client-rendered and stays in
// Pencil2.App.Tests TenantDocumentIsolationTests; this file asserts the
// identity/config-version payload that branding is captured from.
public sealed partial class HostTests
{
    [PostgreSql19Fact]
    public Task Wave4Batch09T08ClosedYearSettlementDoesNotTouchOtherSchool() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var a = host.GetTestClient();
        using var b = host.GetTestClient();
        var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
        var second = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
        var calendar = host.Services.GetRequiredService<ISchoolCalendar>();
        Assert.Throws<InvalidOperationException>(() => calendar.Snapshot);

        string schoolYearsBBefore = await W4DataSnapshotSchoolYearsAsync(db.AdminB);
        await SchoolSqlAsync(db.AdminA, """
            UPDATE school_years SET state='reopened', closed_at='2026-11-01T00:00:00.000Z',
                reopened_at='2026-11-02T00:00:00.000Z',reopen_until='2026-12-01T00:00:00.000Z'
            """);

        // Settlement of the expired reopening in A runs concurrently with a
        // grade write in B; the B write must succeed untouched.
        Task<GradeStoreMutationResponse> gradeB = W4DataSaveGradeAsync(b, second, "w4t08b", 17);
        await Task.WhenAll(first.GetCalendarYearsAsync(), gradeB);
        await Assert.ThrowsAsync<Pencil2ApiException>(() => W4DataSaveGradeAsync(a, first, "w4t08a", 15));

        // After closure is settled, a forbidden write in A and an allowed
        // write in B are attempted at the same time.
        bool[] outcomes = await Task.WhenAll(
            W4DataTrySaveGradeAsync(a, first, "w4t08a2", 15),
            W4DataTrySaveGradeAsync(b, second, "w4t08b2", 18));
        Assert.False(outcomes[0]);
        Assert.True(outcomes[1]);

        CalendarYearsOverviewResponse overview = await first.GetCalendarYearsAsync();
        Assert.Equal("closed", Assert.Single(overview.Years, y => y.SchoolYear == Year).State);
        Assert.Equal("closed", await SchoolSqlAsync(db.AdminA, "SELECT state FROM school_years WHERE reopen_until IS NULL"));
        Assert.Equal("active", await SchoolSqlAsync(db.AdminB, "SELECT state FROM school_years"));
        Assert.Equal(schoolYearsBBefore, await W4DataSnapshotSchoolYearsAsync(db.AdminB));
        Assert.Equal(0L, await W4DataCountAsync(db.AdminA,
            "SELECT count(*) FROM grades WHERE student_code='100' AND assessment='w4t08a'"));
        Assert.Equal(0L, await W4DataCountAsync(db.AdminA,
            "SELECT count(*) FROM grades WHERE student_code='100' AND assessment='w4t08a2'"));
        Assert.Equal(1L, await W4DataCountAsync(db.AdminB,
            "SELECT count(*) FROM grades WHERE student_code='100' AND assessment='w4t08b'"));
        Assert.Equal(1L, await W4DataCountAsync(db.AdminB,
            "SELECT count(*) FROM grades WHERE student_code='100' AND assessment='w4t08b2'"));
        Assert.Throws<InvalidOperationException>(() => calendar.Snapshot);
    });

    [PostgreSql19Fact]
    public Task Wave4Batch09T09IdenticalIdentifiersStaySeparate() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var a = host.GetTestClient();
        using var b = host.GetTestClient();
        var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
        var second = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
        await Task.WhenAll(
            W4DataExerciseIdenticalWritesAsync(a, first, NameA, NameB, hours: 1, mark: 11),
            W4DataExerciseIdenticalWritesAsync(b, second, NameB, NameA, hours: 2, mark: 17));

        // Direct per-database counts: the identical code/assessment/date are
        // present once per school, always under that school's own full name.
        Assert.Equal(1L, await W4DataCountAsync(db.AdminA,
            $"SELECT count(*) FROM students WHERE code='SYN2026002' AND full_name='{NameA} 2'"));
        Assert.Equal(0L, await W4DataCountAsync(db.AdminA,
            $"SELECT count(*) FROM students WHERE code='SYN2026002' AND full_name='{NameB} 2'"));
        Assert.Equal(1L, await W4DataCountAsync(db.AdminB,
            $"SELECT count(*) FROM students WHERE code='SYN2026002' AND full_name='{NameB} 2'"));
        Assert.Equal(0L, await W4DataCountAsync(db.AdminB,
            $"SELECT count(*) FROM students WHERE code='SYN2026002' AND full_name='{NameA} 2'"));
        foreach (var (admin, hours, grade) in new[] { (db.AdminA, "1", "11"), (db.AdminB, "2", "17") })
        {
            Assert.Equal(1L, await W4DataCountAsync(admin,
                "SELECT count(*) FROM grades WHERE student_code='100' AND assessment='w4c1'"));
            Assert.Equal(1L, await W4DataCountAsync(admin,
                "SELECT count(*) FROM absence_days WHERE student_code='100' AND absence_date::text='2026-12-10'"));
            // The code and full name are intentionally masked. Locate the row by
            // its local id and compare the distinct attendance and grade snapshots.
            Assert.Equal(1L, await W4DataCountAsync(admin, """
                SELECT count(*) FROM audit_log a JOIN students s ON s.id::text=a.entity_id
                WHERE a.entity_type='Student' AND s.code='SYN2026002'
                  AND a.after_json::jsonb->>'Code'='***' AND a.after_json::jsonb->>'FullName'='***'
                """));
            Assert.Equal(hours, await SchoolSqlAsync(admin, """
                SELECT string_agg(after_json::jsonb->>'Hours', ',') FROM audit_log WHERE entity_type='AbsenceDay'
                """));
            Assert.Equal(grade, await SchoolSqlAsync(admin, """
                SELECT string_agg(after_json::jsonb->>'Grade', ',') FROM audit_log WHERE entity_type='GradeRecord'
                """));
        }
    });

    [PostgreSql19Fact]
    public Task Wave4Batch09T10SameOperationIdReplaysOncePerSchool() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var a = new HttpClient(new W4DataDropFirstWrite(host.GetTestServer().CreateHandler()))
            { BaseAddress = host.GetTestServer().BaseAddress };
        using var b = new HttpClient(new W4DataDropFirstWrite(host.GetTestServer().CreateHandler()))
            { BaseAddress = host.GetTestServer().BaseAddress };
        var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
        var second = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
        long versionA = (await first.GetMeAsync()).ConfigVersion;
        long versionB = (await second.GetMeAsync()).ConfigVersion;

        // The same operation id (Operation) is used in both schools; each
        // school must apply its own effect exactly once and replay only its
        // own stored response on retry after losing the first HTTP response.
        await Task.WhenAll(
            W4DataReplaySettingAsync(first, versionA, "411"),
            W4DataReplaySettingAsync(second, versionB, "412"));

        Assert.Equal("411", (await first.GetSettingValueAsync(AllowedSettingsKeys.SystemLogsRetentionDays)).Value);
        Assert.Equal("412", (await second.GetSettingValueAsync(AllowedSettingsKeys.SystemLogsRetentionDays)).Value);
        Assert.Equal(versionA + 1, (await first.GetMeAsync()).ConfigVersion);
        Assert.Equal(versionB + 1, (await second.GetMeAsync()).ConfigVersion);
        Assert.Equal(1L, await W4DataCountAsync(db.AdminA,
            "SELECT count(*) FROM server_idempotency_outcomes WHERE operation_id='same-operation' AND NOT is_in_flight"));
        Assert.Equal(1L, await W4DataCountAsync(db.AdminB,
            "SELECT count(*) FROM server_idempotency_outcomes WHERE operation_id='same-operation' AND NOT is_in_flight"));
    });

    [PostgreSql19Fact]
    public Task Wave4Batch09T11RoleFailureRollsBackReceipt() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var a = host.GetTestClient();
        using var b = host.GetTestClient();
        using var target = host.GetTestClient();
        var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
        var second = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
        var user = await LoginSchoolAsync(target, "DEMO-A", db.IdA, "second");
        Assert.Equal("directeur", (await user.GetMeAsync()).Role);

        // The outcome insert for this operation fails after the role change
        // inside the same school transaction (Wave 3 batch 06 mechanism).
        await SchoolSqlAsync(db.AdminA, """
            ALTER TABLE server_idempotency_outcomes ADD CONSTRAINT reject_role
            CHECK (operation_id <> 'fail-role' OR is_in_flight) NOT VALID
            """);
        await Assert.ThrowsAsync<Pencil2ApiException>(() => first.SetUserRoleAsync(2, new("censeur", 0), "fail-role"));

        // Rolled back in A only: previous role, target session still valid,
        // and no success receipt stored for the failed operation.
        Assert.Equal("directeur", (await user.GetMeAsync()).Role);
        Assert.Equal("directeur", (await user.GetUserByIdAsync(2))!.Role);
        Assert.Equal("directeur", (await first.GetUserByIdAsync(2))!.Role);
        Assert.Equal(0L, await W4DataCountAsync(db.AdminA,
            "SELECT count(*) FROM server_idempotency_outcomes WHERE operation_id='fail-role'"));

        // The same operation id in B is unaffected: it succeeds there and
        // stores exactly one receipt in B, while A stays unchanged.
        await second.SetUserRoleAsync(2, new("censeur", 0), "fail-role");
        Assert.Equal("censeur", (await second.GetUserByIdAsync(2))!.Role);
        Assert.Equal(1L, await W4DataCountAsync(db.AdminB,
            "SELECT count(*) FROM server_idempotency_outcomes WHERE operation_id='fail-role' AND NOT is_in_flight"));
        Assert.Equal("directeur", (await first.GetUserByIdAsync(2))!.Role);
        Assert.Equal("directeur", (await user.GetMeAsync()).Role);
    });

    [PostgreSql19Fact]
    public Task Wave4Batch09T16IdentityUpdateBumpsOnlyOwnVersion() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var a = host.GetTestClient();
        using var b = host.GetTestClient();
        var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
        var second = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
        long versionA = (await first.GetMeAsync()).ConfigVersion;
        long versionB = (await second.GetMeAsync()).ConfigVersion;
        SchoolIdentityResponse identityA = await first.GetSchoolIdentityAsync();
        SchoolIdentityResponse identityB = await second.GetSchoolIdentityAsync();
        Assert.Equal(NameA, identityA.Identity.SchoolName);
        Assert.Equal(NameB, identityB.Identity.SchoolName);
        Assert.Equal(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("logo-a")), identityA.Identity.LogoBase64);
        Assert.Equal(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("logo-b")), identityB.Identity.LogoBase64);

        string updatedName = NameA + " المحدث";
        SchoolIdentity existing = identityA.Identity;
        var update = new SchoolIdentityUpdateRequest(identityA.Revision, new SchoolIdentitySaveCommand
        {
            Country = existing.Country, Ministry = existing.Ministry, Academy = existing.Academy,
            Directorate = existing.Directorate, SchoolName = updatedName, SchoolCode = existing.SchoolCode,
            City = existing.City, DirectorName = existing.DirectorName, DirectorTitle = existing.DirectorTitle,
            Commune = existing.Commune, FooterText = existing.FooterText,
            MinistryLogoBase64 = existing.MinistryLogoBase64, MinistryLogoScale = existing.MinistryLogoScale,
            LogoBase64 = existing.LogoBase64, LogoScale = existing.LogoScale,
            SealBase64 = existing.SealBase64, SealScale = existing.SealScale,
        });
        SchoolIdentityResponse saved = await first.SaveSchoolIdentityAsync(update, "w4data-t16-identity-a");
        Assert.Equal(updatedName, saved.Identity.SchoolName);
        Assert.NotEqual(identityA.Revision, saved.Revision);
        Assert.Equal(saved, await first.SaveSchoolIdentityAsync(update, "w4data-t16-identity-a"));

        // Only A's config version moved (exactly once, replay included);
        // B's version, revision and identity are unchanged.
        Assert.Equal(versionA + 1, (await first.GetMeAsync()).ConfigVersion);
        Assert.Equal(versionB, (await second.GetMeAsync()).ConfigVersion);
        SchoolIdentityResponse identityBAfter = await second.GetSchoolIdentityAsync();
        Assert.Equal(NameB, identityBAfter.Identity.SchoolName);
        Assert.Equal(identityB.Revision, identityBAfter.Revision);
        Assert.Equal(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("logo-b")), identityBAfter.Identity.LogoBase64);
        Assert.Equal(updatedName, await SchoolSqlAsync(db.AdminA,
            "SELECT value FROM school_identity WHERE key='school_name'"));
        Assert.Equal(NameB, await SchoolSqlAsync(db.AdminB,
            "SELECT value FROM school_identity WHERE key='school_name'"));
    });

    private static Task<GradeStoreMutationResponse> W4DataSaveGradeAsync(HttpClient http,
        Pencil2HttpPilotClient client, string assessment, double mark) =>
        new GradeStoreHttpClient(http).SaveAsync(new GradeRecord
        {
            StudentCode = "100", SchoolYear = Year, CycleCode = CycleCodes.Collegial,
            Section = "1APIC-1", Subject = "math", SubjectCode = "math",
            Semester = "1", Assessment = assessment, Grade = mark
        }, "w4data-grade-" + assessment, new(client.SessionToken, CycleCodes.Collegial, Year, client.AppVersion)
            { SchoolCode = client.SchoolCode });

    private static async Task<bool> W4DataTrySaveGradeAsync(HttpClient http,
        Pencil2HttpPilotClient client, string assessment, double mark)
    {
        try
        {
            await W4DataSaveGradeAsync(http, client, assessment, mark);
            return true;
        }
        catch (Pencil2ApiException)
        {
            return false;
        }
    }

    private static async Task W4DataExerciseIdenticalWritesAsync(HttpClient http, Pencil2HttpPilotClient pilot,
        string expectedName, string otherName, int hours, double mark)
    {
        SchoolIdentityResponse identity = await pilot.GetSchoolIdentityAsync();
        Assert.Equal(expectedName, identity.Identity.SchoolName);
        Assert.False(identity.Identity.SchoolName.Contains(otherName, StringComparison.Ordinal));
        Assert.Equal(expectedName, Assert.Single((await pilot.ListStudentsAsync(new(Year))).Items).FullName);

        var students = new StudentManagementClient(http);
        var save = new StudentRegisterSaveRequest(Year, null, new Dictionary<string, string?>
        {
            ["code"] = "SYN2026002", ["full_name"] = expectedName + " 2"
        });
        var scope = new StudentManagementCallScope(pilot.SessionToken, CycleCodes.Collegial, Year, pilot.AppVersion)
            { SchoolCode = pilot.SchoolCode };
        var result = await students.SaveStudentAsync(save, "same-registration", scope);
        Assert.True(result.Success);
        Assert.Equal(result, await students.SaveStudentAsync(save, "same-registration", scope));
        Assert.Equal(expectedName + " 2",
            Assert.Single((await pilot.SearchStudentsAsync(new(Year, "SYN2026002"))).Items).FullName);

        var listed = await pilot.ListStudentsAsync(new(Year));
        Assert.Equal(2, listed.Items.Count);
        Assert.Contains(listed.Items, s => s.FullName == expectedName + " 2");
        Assert.DoesNotContain(listed.Items, s => s.FullName == otherName + " 2");

        var date = new DateOnly(2026, 12, 10);
        AbsenceAnalyticsResponse before = await pilot.GetAbsenceAnalyticsAsync(Year);
        var row = new DailyAbsenceRowDto("100", Pencil2.Domain.Absences.AbsenceTypeText.Unjustified,
            hours, false, SlotKey: hours == 1 ? "8-9" : "8-9,9-10");
        await pilot.SaveDailyAbsencesAsync(
            new(Year, "1APIC-1", date, [row], []) { ExpectedDayRows = [] }, "w4data-absence");
        Assert.Equal(hours, Assert.Single((await pilot.GetDailyAbsencesScreenAsync(Year, "1APIC-1", date)).AbsenceDays).Hours);

        AbsenceAnalyticsResponse after = await pilot.GetAbsenceAnalyticsAsync(Year);
        Assert.Equal(before.TotalRecords + 1, after.TotalRecords);
        Assert.Equal(before.TotalHours + hours, after.TotalHours, precision: 6);
        AbsenceAnalyticsDetailsDto details = Assert.IsType<AbsenceAnalyticsDetailsDto>(after.Details);
        AbsenceAnalyticsStudentDto absentee = Assert.Single(details.TopAbsentees, x => x.StudentCode == "100");
        Assert.Equal(expectedName, absentee.FullName);
        Assert.Equal(hours, absentee.TotalHours);

        await W4DataSaveGradeAsync(http, pilot, "w4c1", mark);
        var gradeRows = await new GradeStoreHttpClient(http).ListByStudentAsync("100", Year,
            new(pilot.SessionToken, CycleCodes.Collegial, Year, pilot.AppVersion) { SchoolCode = pilot.SchoolCode });
        Assert.Equal(mark, Assert.Single(gradeRows, x => x.Assessment == "w4c1").Grade);
    }

    private sealed class W4DataDropFirstWrite(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private bool _lost;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (!_lost && request.Method == HttpMethod.Put && response.IsSuccessStatusCode)
            {
                _lost = true;
                response.Dispose();
                throw new HttpRequestException("Synthetic response loss");
            }
            return response;
        }
    }

    private static async Task W4DataReplaySettingAsync(Pencil2HttpPilotClient client, long version, string value)
    {
        const string key = AllowedSettingsKeys.SystemLogsRetentionDays;
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SetSettingValueAsync(key, value, Operation));
        Assert.Equal(version + 1, (await client.GetMeAsync()).ConfigVersion);
        var saved = await client.SetSettingValueAsync(key, value, Operation);
        Assert.Equal(value, saved.Value);
        Assert.Equal(version + 1, client.LastObservedConfigVersion);
        Assert.Equal(saved, await client.SetSettingValueAsync(key, value, Operation));
        Assert.Equal(version + 1, (await client.GetMeAsync()).ConfigVersion);
        Assert.Equal(value, (await client.GetSettingValueAsync(key)).Value);
    }

    private static async Task<long> W4DataCountAsync(string admin, string sql) =>
        Assert.IsType<long>(await SchoolSqlAsync(admin, sql));

    private static async Task<string> W4DataSnapshotSchoolYearsAsync(string admin) =>
        Assert.IsType<string>(await SchoolSqlAsync(admin, """
            SELECT jsonb_agg(y ORDER BY school_year)::text FROM school_years y
            """));
}
