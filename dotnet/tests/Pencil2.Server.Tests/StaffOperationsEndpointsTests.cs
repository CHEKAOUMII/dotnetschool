using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Staff;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Persistence;
using Pencil2.Server.Staff;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class StaffOperationsEndpointsTests : IAsyncLifetime, IAsyncDisposable
{
    private const string PrincipalUserName = "principal";
    private const string ViewerUserName = "viewer";
    private const string TeacherUserName = "teacher";
    private const string TestPassword = "TestPassword#2026";
    private const string CollegialSection = "1AC-1";
    private const string QualifiantSection = "2BAC-1";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _dbPath = Path.Combine(
        Path.GetTempPath(),
        $"pencil2-staff-ops-tests-{Guid.NewGuid():N}.db");

    private IsolatedStaffServerFactory _factory = null!;
    private string _currentSchoolYear = null!;
    private string _historicalSchoolYear = null!;
    private int _collegialTeacherId;
    private int _qualifiantTeacherId;
    private DateOnly _workDate;

    public async Task InitializeAsync()
    {
        _currentSchoolYear = SchoolYearCalendar.FromDateTime(DateTimeOffset.UtcNow);
        _historicalSchoolYear = SchoolYearCalendar.GetPreviousYear(
            SchoolYearCalendar.GetPreviousYear(_currentSchoolYear));

        DateOnly candidate = DateOnly.FromDateTime(DateTime.UtcNow);
        while (candidate.DayOfWeek == DayOfWeek.Sunday)
        {
            candidate = candidate.AddDays(-1);
        }

        _workDate = candidate;
        _factory = new IsolatedStaffServerFactory(_dbPath);
        await SeedDatabaseAsync();
    }

    async Task IAsyncLifetime.DisposeAsync() => await DisposeAsync();

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        SqliteConnection.ClearAllPools();
        DeleteIfExists(_dbPath);
        DeleteIfExists(_dbPath + "-wal");
        DeleteIfExists(_dbPath + "-shm");
    }

    [Fact]
    public async Task AuthCycleYearAndRolePermissionsAreEnforcedAcrossAllFiveStaffPages()
    {
        using HttpClient raw = _factory.CreateClient();

        // 1. Unauthenticated -> 401
        using (HttpResponseMessage unauth = await raw.GetAsync(
            $"/api/v1/staff/work-certificates?schoolYear={Uri.EscapeDataString(_currentSchoolYear)}"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
        }

        StaffOperationsClient principalClient = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _currentSchoolYear);
        StaffOperationsClient viewerClient = await LoginClientAsync(ViewerUserName, CycleCodes.Collegial, _currentSchoolYear);
        StaffOperationsClient teacherClient = await LoginClientAsync(TeacherUserName, CycleCodes.Collegial, _currentSchoolYear);

        // 2. Missing X-Cycle-Code for multi-cycle principal -> 403 CYCLE_REQUIRED
        principalClient.ActiveCycleCode = null;
        Pencil2ApiException noCycle = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            principalClient.GetWorkCertificatesScreenAsync(_currentSchoolYear));
        Assert.Equal(HttpStatusCode.Forbidden, noCycle.StatusCode);
        principalClient.ActiveCycleCode = CycleCodes.Collegial;

        // 3. School year mismatch -> 422 SESSION_SCHOOL_YEAR_MISMATCH
        Pencil2ApiException yearMismatch = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            principalClient.GetWorkCertificatesScreenAsync(_historicalSchoolYear));
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", yearMismatch.ErrorCode);

        // 4. Spécialiste (former teacher account) lacks page access to all 5 Staff pages -> 403
        await AssertForbiddenAsync(() => teacherClient.GetCompensationScreenAsync(_currentSchoolYear, _workDate.AddDays(-7), _workDate));
        await AssertForbiddenAsync(() => teacherClient.GetDailyReportAsync(_currentSchoolYear, _workDate));
        await AssertForbiddenAsync(() => teacherClient.GetWorkCertificatesScreenAsync(_currentSchoolYear));
        await AssertForbiddenAsync(() => teacherClient.GetStaffMinutesScreenAsync(_currentSchoolYear));
        await AssertForbiddenAsync(() => teacherClient.GetTeacherPerformanceAsync(_currentSchoolYear));

        // 5. The former read-only viewer now holds Spécialiste: the fixed matrix
        //    has no read-only staff role, so every staff screen and mutation is
        //    denied (403) rather than read-only.
        await AssertForbiddenAsync(() => viewerClient.GetCompensationScreenAsync(
            _currentSchoolYear, _workDate.AddDays(-7), _workDate));
        await AssertForbiddenAsync(() => viewerClient.SeedCompensationAsync(
            new CompensationSeedRequest(_currentSchoolYear, _workDate.AddDays(-7), _workDate),
            Guid.NewGuid().ToString("N")));
        await AssertForbiddenAsync(() => viewerClient.GetDailyReportAsync(_currentSchoolYear, _workDate));
        await AssertForbiddenAsync(() => viewerClient.GetTeacherPerformanceAsync(_currentSchoolYear));
        await AssertForbiddenAsync(() => viewerClient.GetWorkCertificatesScreenAsync(_currentSchoolYear));
        await AssertForbiddenAsync(() => viewerClient.GetStaffMinutesScreenAsync(_currentSchoolYear));

        await AssertForbiddenAsync(() => viewerClient.ToggleCompensationAsync(
            new CompensationToggleRequest(_currentSchoolYear, [1], true), Guid.NewGuid().ToString("N")));
        await AssertForbiddenAsync(() => viewerClient.SaveDailyReportNoteAsync(
            new DailyReportNoteSaveHttpRequest(_currentSchoolYear, _workDate, "meeting", "10:00", "عنوان", "ملاحظة"),
            Guid.NewGuid().ToString("N")));
        await AssertForbiddenAsync(() => viewerClient.IssueWorkCertificateAsync(
            new WorkCertificateIssueHttpRequest(_currentSchoolYear, _collegialTeacherId, 1, _workDate, WorkCertificateLanguage.Arabic),
            Guid.NewGuid().ToString("N")));
        await AssertForbiddenAsync(() => viewerClient.SaveStaffMinutesLayoutAsync(
            new StaffMinutesSaveLayoutHttpRequest(
                _currentSchoolYear,
                StaffMinutesKind.TeachingEntry,
                StaffMinutesLayout.DefaultFor(StaffMinutesKind.TeachingEntry)),
            Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public async Task CompensationGetNeverWritesEvenWithSeedTrue()
    {
        using HttpClient http = await LoginRawClientAsync(PrincipalUserName, CycleCodes.Collegial, _currentSchoolYear);
        string from = _workDate.AddDays(-5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string to = _workDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        using HttpResponseMessage response = await http.GetAsync(
            $"/api/v1/staff/compensation?schoolYear={Uri.EscapeDataString(_currentSchoolYear)}&from={from}&to={to}&status=pending&seed=true");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        Assert.Equal(0, await db.CompensationSessions.CountAsync());
    }

    [Fact]
    public async Task CompensationSeedPostEnforcesGatesAndIsIdempotent()
    {
        DateOnly from = _workDate.AddDays(-5);
        DateOnly through = _workDate;
        var payload = new { schoolYear = _currentSchoolYear, from, through };

        // 1. Unauthenticated -> 401
        using (HttpClient raw = _factory.CreateClient())
        {
            using HttpRequestMessage req = new(HttpMethod.Post, "/api/v1/staff/compensation/seed")
            {
                Content = JsonContent.Create(payload),
            };
            req.Headers.Add(Pencil2HttpHeaders.AppVersion, "0.1.0");
            req.Headers.Add(Pencil2HttpHeaders.OperationId, Guid.NewGuid().ToString("N"));
            using HttpResponseMessage unauth = await raw.SendAsync(req);
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
        }

        using HttpClient principalHttp = await LoginRawClientAsync(PrincipalUserName, CycleCodes.Collegial, _currentSchoolYear);
        using HttpClient specialistHttp = await LoginRawClientAsync(TeacherUserName, CycleCodes.Collegial, _currentSchoolYear);

        // 2. Missing X-Operation-Id -> 400 OPERATION_ID_REQUIRED
        using (HttpResponseMessage missingOp = await principalHttp.PostAsJsonAsync("/api/v1/staff/compensation/seed", payload))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingOp.StatusCode);
            ApiErrorResponse? err = await missingOp.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
            Assert.Equal("OPERATION_ID_REQUIRED", err?.Code);
        }

        // 3. Missing cycle -> 403 CYCLE_REQUIRED
        using (HttpRequestMessage noCycleReq = new(HttpMethod.Post, "/api/v1/staff/compensation/seed")
        {
            Content = JsonContent.Create(payload),
        })
        {
            noCycleReq.Headers.Add(Pencil2HttpHeaders.OperationId, Guid.NewGuid().ToString("N"));
            noCycleReq.Headers.Add(Pencil2HttpHeaders.AppVersion, "0.1.0");
            noCycleReq.Headers.Add(Pencil2HttpHeaders.SchoolYear, _currentSchoolYear);
            if (principalHttp.DefaultRequestHeaders.TryGetValues(Pencil2HttpHeaders.SessionToken, out var tokenVals))
            {
                noCycleReq.Headers.Add(Pencil2HttpHeaders.SessionToken, tokenVals);
            }

            using HttpClient bare = _factory.CreateClient();
            using HttpResponseMessage noCycleRes = await bare.SendAsync(noCycleReq);
            Assert.Equal(HttpStatusCode.Forbidden, noCycleRes.StatusCode);
            ApiErrorResponse? err = await noCycleRes.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
            Assert.Equal(AuthorizationErrorCodes.CycleRequired, err?.Code);
        }

        // 4. Spécialiste lacks page & StaffWrite capability -> 403 FORBIDDEN
        using (HttpResponseMessage forbidden = await PostSeedRawAsync(specialistHttp, payload, Guid.NewGuid().ToString("N")))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }

        // 5. School year mismatch -> 422 SESSION_SCHOOL_YEAR_MISMATCH
        using (HttpResponseMessage yearMismatch = await PostSeedRawAsync(
            principalHttp,
            new { schoolYear = _historicalSchoolYear, from, through },
            Guid.NewGuid().ToString("N")))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, yearMismatch.StatusCode);
            ApiErrorResponse? err = await yearMismatch.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
            Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", err?.Code);
        }

        // 6. Invalid date range -> 400 INVALID_DATE_RANGE
        using (HttpResponseMessage invalidRange = await PostSeedRawAsync(
            principalHttp,
            new { schoolYear = _currentSchoolYear, from = through, through = from },
            Guid.NewGuid().ToString("N")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidRange.StatusCode);
            ApiErrorResponse? err = await invalidRange.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
            Assert.Equal("INVALID_DATE_RANGE", err?.Code);
        }

        // 7. Closed historical year -> 409 YEAR_CLOSED on POST, 200 read-only on GET
        using HttpClient historicalHttp = await LoginRawClientAsync(PrincipalUserName, CycleCodes.Collegial, _historicalSchoolYear);
        using (HttpResponseMessage closedPost = await PostSeedRawAsync(
            historicalHttp,
            new { schoolYear = _historicalSchoolYear, from, through },
            Guid.NewGuid().ToString("N")))
        {
            Assert.Equal(HttpStatusCode.Conflict, closedPost.StatusCode);
            ApiErrorResponse? err = await closedPost.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
            Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, err?.Code);
        }

        using (HttpResponseMessage closedGet = await historicalHttp.GetAsync(
            $"/api/v1/staff/compensation?schoolYear={Uri.EscapeDataString(_historicalSchoolYear)}&from={from:yyyy-MM-dd}&to={through:yyyy-MM-dd}&seed=true"))
        {
            Assert.Equal(HttpStatusCode.OK, closedGet.StatusCode);
            CompensationScreenResponse? body = await closedGet.Content.ReadFromJsonAsync<CompensationScreenResponse>(JsonOptions);
            Assert.NotNull(body);
            Assert.False(body.WriteDecision.IsAllowed);
            Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, body.WriteDecision.Code);
        }

        // 8. Valid POST seeds idempotently; replay succeeds without duplicating; payload mismatch -> 409
        string seedOpId = "op-comp-seed-" + Guid.NewGuid().ToString("N");
        using (HttpResponseMessage firstSeed = await PostSeedRawAsync(principalHttp, payload, seedOpId))
        {
            Assert.Equal(HttpStatusCode.OK, firstSeed.StatusCode);
        }

        int seededCountAfterFirst;
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            seededCountAfterFirst = await db.CompensationSessions.CountAsync();
            Assert.True(seededCountAfterFirst >= 1);
        }

        using (HttpResponseMessage replaySeed = await PostSeedRawAsync(principalHttp, payload, seedOpId))
        {
            Assert.Equal(HttpStatusCode.OK, replaySeed.StatusCode);
        }

        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            Assert.Equal(seededCountAfterFirst, await db.CompensationSessions.CountAsync());
        }

        using (HttpResponseMessage mismatchSeed = await PostSeedRawAsync(
            principalHttp,
            new { schoolYear = _currentSchoolYear, from, through = through.AddDays(1) },
            seedOpId))
        {
            Assert.Equal(HttpStatusCode.Conflict, mismatchSeed.StatusCode);
            ApiErrorResponse? err = await mismatchSeed.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
            Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", err?.Code);
        }
    }

    [Fact]
    public async Task CompensationTrackingSeedsQueriesTogglesIdempotentlyAndEnforcesCycleAndClosedYear()
    {
        StaffOperationsClient principal = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _currentSchoolYear);

        CompensationSeedResponse seeded = await principal.SeedCompensationAsync(
            new CompensationSeedRequest(_currentSchoolYear, _workDate.AddDays(-5), _workDate),
            "op-comp-seed-flow-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(CycleCodes.Collegial, seeded.CycleCode);
        Assert.Equal(_currentSchoolYear, seeded.SchoolYear);
        Assert.True(seeded.Outcome.Inserted >= 1);

        CompensationScreenResponse loaded = await principal.GetCompensationScreenAsync(
            _currentSchoolYear, _workDate.AddDays(-5), _workDate, status: "pending");

        Assert.Equal(CycleCodes.Collegial, loaded.CycleCode);
        Assert.Equal(_currentSchoolYear, loaded.SchoolYear);
        Assert.Equal(1, loaded.Stats.Pending);
        CompensationRowGroup group = Assert.Single(loaded.Page.Groups);
        int compId = group.Sessions[0].Id;

        // Cross-cycle isolation: Qualifiant cannot toggle a Collegial compensation row
        StaffOperationsClient qualifiant = await LoginClientAsync(PrincipalUserName, CycleCodes.Qualifiant, _currentSchoolYear);
        Pencil2ApiException crossCycle = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            qualifiant.ToggleCompensationAsync(
                new CompensationToggleRequest(_currentSchoolYear, [compId], true),
                Guid.NewGuid().ToString("N")));
        Assert.Equal("COMPENSATION_NOT_FOUND", crossCycle.ErrorCode);

        // Idempotent toggle + replay + conflict
        string opId = "op-comp-toggle-" + Guid.NewGuid().ToString("N");
        CompensationToggleRequest toggleReq = new(_currentSchoolYear, [compId], true);
        CompensationToggleResponse first = await principal.ToggleCompensationAsync(toggleReq, opId);
        CompensationToggleResponse replay = await principal.ToggleCompensationAsync(toggleReq, opId);
        Assert.Equal(first.UpdatedCount, replay.UpdatedCount);
        Assert.True(replay.Done);

        Pencil2ApiException conflict = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            principal.ToggleCompensationAsync(new CompensationToggleRequest(_currentSchoolYear, [compId], false), opId));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", conflict.ErrorCode);

        // Closed historical year -> 409 Conflict (YEAR_CLOSED)
        StaffOperationsClient historical = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _historicalSchoolYear);
        Pencil2ApiException closedErr = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            historical.ToggleCompensationAsync(
                new CompensationToggleRequest(_historicalSchoolYear, [compId], false),
                Guid.NewGuid().ToString("N")));
        Assert.Equal(HttpStatusCode.Conflict, closedErr.StatusCode);
    }

    [Fact]
    public async Task DailyReportLoadsMentionsAndSupportsNoteCreateUpdateDeleteByGroupAndNumericId()
    {
        StaffOperationsClient principal = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _currentSchoolYear);

        DailyReportScreenResponse report = await principal.GetDailyReportAsync(_currentSchoolYear, _workDate);
        Assert.Equal(CycleCodes.Collegial, report.CycleCode);
        Assert.True(report.Report.HasTimetableData);
        Assert.Equal(1, report.Report.AbsentTeachers);

        DailyReportMentionsResponse mentions = await principal.GetDailyReportMentionsAsync(
            _currentSchoolYear, query: null);
        Assert.Contains(mentions.Candidates, m => m.Type == MentionIndex.Teacher && m.Id == _collegialTeacherId);
        Assert.Contains(mentions.Candidates, m => m.Type == MentionIndex.Section && m.Name == CollegialSection);
        Assert.DoesNotContain(mentions.Candidates, m => m.Type == MentionIndex.Section && m.Name == QualifiantSection);

        // Create note (idempotent replay)
        string createOp = "op-note-create-" + Guid.NewGuid().ToString("N");
        DailyReportNoteSaveHttpRequest createReq = new(
            _currentSchoolYear, _workDate, "educational_activity", "10:30", "ورشة", "مشاركة @الأستاذ الإعدادي");
        await principal.SaveDailyReportNoteAsync(createReq, createOp);
        await principal.SaveDailyReportNoteAsync(createReq, createOp);

        DailyReportScreenResponse afterCreate = await principal.GetDailyReportAsync(_currentSchoolYear, _workDate);
        DailyReportTagRow createdTag = Assert.Single(afterCreate.Report.Tags);
        Assert.Equal("ورشة", createdTag.Title);

        // Update via noteGroup UUID
        await principal.UpdateDailyReportNoteAsync(
            createdTag.NoteGroup,
            new DailyReportNoteSaveHttpRequest(_currentSchoolYear, _workDate, "meeting", "11:00", "اجتماع", "تحديث الملاحظة"),
            Guid.NewGuid().ToString("N"));

        DailyReportScreenResponse afterUpdate = await principal.GetDailyReportAsync(_currentSchoolYear, _workDate);
        DailyReportTagRow updatedTag = Assert.Single(afterUpdate.Report.Tags);
        Assert.Equal("meeting", updatedTag.TagKey);
        Assert.Equal("اجتماع", updatedTag.Title);

        // Look up numeric SystemTag.Id and verify delete via integer ID route works too
        int numericId;
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            numericId = await db.SystemTags
                .Where(t => t.NoteGroup == updatedTag.NoteGroup && t.SchoolYear == _currentSchoolYear)
                .Select(t => t.Id)
                .FirstAsync();
        }

        await principal.DeleteDailyReportNoteAsync(
            _currentSchoolYear,
            numericId.ToString(CultureInfo.InvariantCulture),
            Guid.NewGuid().ToString("N"));

        DailyReportScreenResponse afterDelete = await principal.GetDailyReportAsync(_currentSchoolYear, _workDate);
        Assert.Empty(afterDelete.Report.Tags);

        // Closed historical year refuses note creation
        StaffOperationsClient historical = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _historicalSchoolYear);
        Pencil2ApiException closedErr = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            historical.SaveDailyReportNoteAsync(
                new DailyReportNoteSaveHttpRequest(_historicalSchoolYear, _workDate, "meeting", null, "عنوان", "نص"),
                Guid.NewGuid().ToString("N")));
        Assert.Equal(HttpStatusCode.Conflict, closedErr.StatusCode);
    }

    [Fact]
    public async Task WorkCertificatesScreenIssuesReplaysRemovesAndRejectsClosedYear()
    {
        StaffOperationsClient principal = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _currentSchoolYear);

        WorkCertificatesScreenResponse initial = await principal.GetWorkCertificatesScreenAsync(_currentSchoolYear);
        Assert.True(initial.WriteDecision.IsAllowed);
        Assert.Contains(initial.Employees, e => e.Id == _collegialTeacherId);

        string issueOp = "op-cert-issue-" + Guid.NewGuid().ToString("N");
        WorkCertificateIssueHttpRequest issueReq = new(
            _currentSchoolYear,
            _collegialTeacherId,
            initial.NextNumber,
            _workDate,
            WorkCertificateLanguage.Arabic);

        WorkCertificate issued = await principal.IssueWorkCertificateAsync(issueReq, issueOp);
        WorkCertificate replayed = await principal.IssueWorkCertificateAsync(issueReq, issueOp);
        Assert.Equal(issued.Id, replayed.Id);
        Assert.Equal(initial.NextNumber, replayed.Number);

        WorkCertificatesScreenResponse afterIssue = await principal.GetWorkCertificatesScreenAsync(_currentSchoolYear);
        Assert.Single(afterIssue.Certificates);
        Assert.Equal(initial.NextNumber + 1, afterIssue.NextNumber);

        WorkCertificateRemoveResponse removed = await principal.RemoveWorkCertificatesAsync(
            new WorkCertificateRemoveHttpRequest(_currentSchoolYear, [issued.Id]),
            Guid.NewGuid().ToString("N"));
        Assert.Equal(1, removed.RemovedCount);

        WorkCertificatesScreenResponse afterRemove = await principal.GetWorkCertificatesScreenAsync(_currentSchoolYear);
        Assert.Empty(afterRemove.Certificates);

        // Closed historical year -> read allowed (WriteDecision.IsAllowed == false), write rejected
        StaffOperationsClient historical = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _historicalSchoolYear);
        WorkCertificatesScreenResponse histScreen = await historical.GetWorkCertificatesScreenAsync(_historicalSchoolYear);
        Assert.False(histScreen.WriteDecision.IsAllowed);

        Pencil2ApiException closedIssue = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            historical.IssueWorkCertificateAsync(
                new WorkCertificateIssueHttpRequest(_historicalSchoolYear, _collegialTeacherId, 1, _workDate, WorkCertificateLanguage.Arabic),
                Guid.NewGuid().ToString("N")));
        Assert.Equal(HttpStatusCode.Conflict, closedIssue.StatusCode);
    }

    [Fact]
    public async Task StaffMinutesLoadsSavesLayoutIdempotentlyAndRejectsClosedYear()
    {
        StaffOperationsClient principal = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _currentSchoolYear);

        StaffMinutesScreenResponse initial = await principal.GetStaffMinutesScreenAsync(_currentSchoolYear);
        Assert.True(initial.WriteDecision.IsAllowed);
        Assert.Contains(initial.Employees, e => e.Id == _collegialTeacherId);

        StaffMinutesLayout custom = new(
            [StaffMinutesColumn.Name, StaffMinutesColumn.Ppr, StaffMinutesColumn.Signature],
            BlankAddresses: true);
        string opId = "op-minutes-layout-" + Guid.NewGuid().ToString("N");
        StaffMinutesSaveLayoutHttpRequest saveReq = new(
            _currentSchoolYear, StaffMinutesKind.TeachingEntry, custom);

        StaffMinutesLayout saved = await principal.SaveStaffMinutesLayoutAsync(saveReq, opId);
        StaffMinutesLayout replayed = await principal.SaveStaffMinutesLayoutAsync(saveReq, opId);
        Assert.True(saved.BlankAddresses);
        Assert.Equal(saved.Columns, replayed.Columns);

        StaffMinutesScreenResponse reloaded = await principal.GetStaffMinutesScreenAsync(
            _currentSchoolYear, StaffMinutesKind.TeachingEntry);
        Assert.True(reloaded.Layouts[StaffMinutesKind.TeachingEntry]?.BlankAddresses);

        StaffOperationsClient historical = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _historicalSchoolYear);
        StaffMinutesScreenResponse histScreen = await historical.GetStaffMinutesScreenAsync(_historicalSchoolYear);
        Assert.False(histScreen.WriteDecision.IsAllowed);

        Pencil2ApiException closedErr = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            historical.SaveStaffMinutesLayoutAsync(
                new StaffMinutesSaveLayoutHttpRequest(_historicalSchoolYear, StaffMinutesKind.TeachingEntry, custom),
                Guid.NewGuid().ToString("N")));
        Assert.Equal(HttpStatusCode.Conflict, closedErr.StatusCode);
    }

    [Fact]
    public async Task TeacherPerformanceIsolatesByCycleAndAggregatesGradesAndSupport()
    {
        StaffOperationsClient collegial = await LoginClientAsync(PrincipalUserName, CycleCodes.Collegial, _currentSchoolYear);
        TeacherPerformanceScreenResponse collegialPerf = await collegial.GetTeacherPerformanceAsync(_currentSchoolYear);

        TeacherPerformanceRow collegialRow = Assert.Single(collegialPerf.Analysis.Rows);
        Assert.Equal("الأستاذ الإعدادي", collegialRow.TeacherName);
        Assert.Equal(15.0, collegialRow.Average, precision: 2);
        Assert.Contains("الرياضيات", collegialPerf.SubjectOptions);
        Assert.Equal(1, collegialPerf.Analysis.CompSupport.SupportSessions);
        Assert.Equal(2.0, collegialPerf.Analysis.CompSupport.SupportHours, precision: 2);

        StaffOperationsClient qualifiant = await LoginClientAsync(PrincipalUserName, CycleCodes.Qualifiant, _currentSchoolYear);
        TeacherPerformanceScreenResponse qualifiantPerf = await qualifiant.GetTeacherPerformanceAsync(_currentSchoolYear);

        TeacherPerformanceRow qualifiantRow = Assert.Single(qualifiantPerf.Analysis.Rows);
        Assert.Equal("الأستاذ التأهيلي", qualifiantRow.TeacherName);
        Assert.Equal(11.0, qualifiantRow.Average, precision: 2);
        Assert.DoesNotContain("الأستاذ الإعدادي", qualifiantPerf.Analysis.Rows.Select(r => r.TeacherName));
    }

    // ── Helpers ──

    private async Task<HttpClient> LoginRawClientAsync(string userName, string cycleCode, string schoolYear)
    {
        HttpClient http = _factory.CreateClient();
        using HttpResponseMessage loginRes = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(userName, TestPassword));
        loginRes.EnsureSuccessStatusCode();
        LoginResponse? payload = await loginRes.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.NotNull(payload);

        http.DefaultRequestHeaders.Add(Pencil2HttpHeaders.SessionToken, payload.SessionToken);
        http.DefaultRequestHeaders.Add(Pencil2HttpHeaders.CycleCode, cycleCode);
        http.DefaultRequestHeaders.Add(Pencil2HttpHeaders.SchoolYear, schoolYear);
        http.DefaultRequestHeaders.Add(Pencil2HttpHeaders.AppVersion, "0.1.0");
        return http;
    }

    private static Task<HttpResponseMessage> PostSeedRawAsync(HttpClient http, object payload, string operationId)
    {
        HttpRequestMessage req = new(HttpMethod.Post, "/api/v1/staff/compensation/seed")
        {
            Content = JsonContent.Create(payload),
        };
        req.Headers.Add(Pencil2HttpHeaders.OperationId, operationId);
        return http.SendAsync(req);
    }

    private async Task<StaffOperationsClient> LoginClientAsync(string userName, string cycleCode, string schoolYear)
    {
        HttpClient http = _factory.CreateClient();
        using HttpResponseMessage loginRes = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(userName, TestPassword));
        loginRes.EnsureSuccessStatusCode();
        LoginResponse? payload = await loginRes.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.NotNull(payload);

        return new StaffOperationsClient(http)
        {
            SessionToken = payload.SessionToken,
            ActiveCycleCode = cycleCode,
            SelectedSchoolYear = schoolYear,
            AppVersion = "0.1.0",
        };
    }

    private static async Task AssertForbiddenAsync(Func<Task> action)
    {
        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(action);
        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    private async Task SeedDatabaseAsync()
    {
        IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        ISchoolCalendar calendar = _factory.Services.GetRequiredService<ISchoolCalendar>();

        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        await db.Database.EnsureCreatedAsync();

        IDbContextFactory<ServerOperationalDbContext> opFactory =
            _factory.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>();
        await using (ServerOperationalDbContext opDb = await opFactory.CreateDbContextAsync())
        {
            await opDb.EnsureOperationalSchemaAsync();
        }

        db.Cycles.AddRange(
            new Cycle { Code = CycleCodes.Collegial, LabelAr = "الثانوي الإعدادي", SortOrder = 1, IsActive = true },
            new Cycle { Code = CycleCodes.Qualifiant, LabelAr = "الثانوي التأهيلي", SortOrder = 2, IsActive = true });

        db.EducationLevels.AddRange(
            new EducationLevel { LevelCode = "1AC", CycleCode = CycleCodes.Collegial, LabelAr = "الأولى إعدادي", SortOrder = 1, IsActive = true },
            new EducationLevel { LevelCode = "2BAC", CycleCode = CycleCodes.Qualifiant, LabelAr = "الثانية بكالوريا", SortOrder = 1, IsActive = true });

        db.EducationSubjects.AddRange(
            new EducationSubject { SubjectCode = "الرياضيات", LabelAr = "الرياضيات", SortOrder = 1, IsActive = true },
            new EducationSubject { SubjectCode = "الفلسفة", LabelAr = "الفلسفة", SortOrder = 2, IsActive = true });

        SchoolYearCalendar curCal = SchoolYearCalendar.CreateDefault(_currentSchoolYear);
        SchoolYearCalendar histCal = SchoolYearCalendar.CreateDefault(_historicalSchoolYear);
        db.SchoolYears.AddRange(
            new SchoolYearRow
            {
                SchoolYear = curCal.SchoolYear,
                State = SchoolYearState.Active,
                StartDate = curCal.StartDate,
                EndDate = curCal.EndDate,
            },
            new SchoolYearRow
            {
                SchoolYear = histCal.SchoolYear,
                State = SchoolYearState.Closed,
                StartDate = histCal.StartDate,
                EndDate = histCal.EndDate,
                ClosedAt = DateTime.UtcNow.AddYears(-2),
            });
        await db.SaveChangesAsync();
        await calendar.RefreshAsync();

        db.Sections.AddRange(
            new Section
            {
                SectionCode = CollegialSection,
                RawName = CollegialSection,
                NormalizedName = "1ac-1",
                CycleCode = CycleCodes.Collegial,
                LevelCode = "1AC",
                SchoolYear = _currentSchoolYear,
                IsActive = true,
            },
            new Section
            {
                SectionCode = QualifiantSection,
                RawName = QualifiantSection,
                NormalizedName = "2bac-1",
                CycleCode = CycleCodes.Qualifiant,
                LevelCode = "2BAC",
                SchoolYear = _currentSchoolYear,
                IsActive = true,
            });

        string hash = hasher.Hash(TestPassword);
        // Usernames preserved; roles follow ADR 0004 (viewer/teacher -> Spécialiste).
        UserAccount principal = new() { Name = PrincipalUserName, FullName = PrincipalUserName, Email = "p@test.local", Role = Roles.Directeur, PasswordHash = hash, CreatedAt = DateTime.UtcNow };
        UserAccount viewer = new() { Name = ViewerUserName, FullName = ViewerUserName, Email = "v@test.local", Role = Roles.Specialiste, PasswordHash = hash, CreatedAt = DateTime.UtcNow };
        UserAccount teacher = new() { Name = TeacherUserName, FullName = TeacherUserName, Email = "t@test.local", Role = Roles.Specialiste, PasswordHash = hash, CreatedAt = DateTime.UtcNow };
        db.Users.AddRange(principal, viewer, teacher);
        await db.SaveChangesAsync();

        Teacher collegialTeacher = new()
        {
            SchoolYear = _currentSchoolYear,
            FullName = "الأستاذ الإعدادي",
            FullNameFr = "Prof Collegial",
            Ppr = "P1001",
            Subject = "الرياضيات",
            SpecialtySubject = "الرياضيات",
            FunctionCode = "E001",
            FunctionTitle = "أستاذ التعليم الثانوي الإعدادي",
            Active = true,
        };
        Teacher qualifiantTeacher = new()
        {
            SchoolYear = _currentSchoolYear,
            FullName = "الأستاذ التأهيلي",
            Ppr = "P2001",
            Subject = "الفلسفة",
            SpecialtySubject = "الفلسفة",
            FunctionCode = "E001",
            FunctionTitle = "أستاذ التعليم الثانوي التأهيلي",
            Active = true,
        };
        db.Teachers.AddRange(collegialTeacher, qualifiantTeacher);
        await db.SaveChangesAsync();

        _collegialTeacherId = collegialTeacher.Id;
        _qualifiantTeacherId = qualifiantTeacher.Id;

        db.TeacherCycleAffiliations.AddRange(
            new TeacherCycleAffiliation
            {
                TeacherId = _collegialTeacherId,
                SchoolYear = _currentSchoolYear,
                CycleCode = CycleCodes.Collegial,
                Source = AffiliationSource.Manual,
                IsActive = true,
            },
            new TeacherCycleAffiliation
            {
                TeacherId = _qualifiantTeacherId,
                SchoolYear = _currentSchoolYear,
                CycleCode = CycleCodes.Qualifiant,
                Source = AffiliationSource.Manual,
                IsActive = true,
            });

        Student stuCollegial = new()
        {
            Code = "STU-C1",
            FullName = "تلميذ إعدادي",
            Section = CollegialSection,
            Level = "1AC",
            SchoolName = "Test School",
            RegistrationType = "new",
            SchoolYear = _currentSchoolYear,
            CycleCode = CycleCodes.Collegial,
            Status = StudentStatus.Active,
        };
        Student stuQualifiant = new()
        {
            Code = "STU-Q1",
            FullName = "تلميذ تأهيلي",
            Section = QualifiantSection,
            Level = "2BAC",
            SchoolName = "Test School",
            RegistrationType = "new",
            SchoolYear = _currentSchoolYear,
            CycleCode = CycleCodes.Qualifiant,
            Status = StudentStatus.Active,
        };
        db.Students.AddRange(stuCollegial, stuQualifiant);
        await db.SaveChangesAsync();

        // Seed timetable JSON for Collegial on _workDate's Arabic weekday
        string arabicDay = ArabicDayName(_workDate.DayOfWeek);
        string timetableJson = JsonSerializer.Serialize(new
        {
            timetables = new Dictionary<string, object>
            {
                ["t1"] = new Dictionary<string, object>
                {
                    [arabicDay] = new Dictionary<string, object>
                    {
                        ["morning"] = new Dictionary<string, object>
                        {
                            ["h1"] = new { subject = "الرياضيات", students = CollegialSection },
                        },
                    },
                },
            },
            teacherMetaByKey = new Dictionary<string, object>
            {
                ["t1"] = new { teacherId = _collegialTeacherId, teacherName = "الأستاذ الإعدادي" },
            },
        });
        db.TimetableData.Add(new TimetableDataRow
        {
            SchoolYear = _currentSchoolYear,
            CycleCode = CycleCodes.Collegial,
            DataJson = timetableJson,
        });

        db.StaffAttendanceRecords.Add(new StaffAttendanceRecord
        {
            SchoolYear = _currentSchoolYear,
            TeacherId = _collegialTeacherId,
            TeacherName = "الأستاذ الإعدادي",
            Subject = "الرياضيات",
            AttendanceDate = _workDate,
            Type = AttendanceType.Absence,
            AbsencePeriod = AbsencePeriod.Morning,
            Reason = "رخصة",
        });

        db.Set<GradeRecord>().AddRange(
            new GradeRecord
            {
                SchoolYear = _currentSchoolYear,
                CycleCode = CycleCodes.Collegial,
                StudentId = stuCollegial.Id,
                StudentCode = stuCollegial.Code,
                Section = CollegialSection,
                Subject = "الرياضيات",
                Semester = "1",
                Grade = 15.0,
                TeacherId = _collegialTeacherId,
                TeacherName = "الأستاذ الإعدادي",
            },
            new GradeRecord
            {
                SchoolYear = _currentSchoolYear,
                CycleCode = CycleCodes.Qualifiant,
                StudentId = stuQualifiant.Id,
                StudentCode = stuQualifiant.Code,
                Section = QualifiantSection,
                Subject = "الفلسفة",
                Semester = "1",
                Grade = 11.0,
                TeacherId = _qualifiantTeacherId,
                TeacherName = "الأستاذ التأهيلي",
            });

        db.SupportSessions.Add(new SupportSession
        {
            SchoolYear = _currentSchoolYear,
            TeacherId = _collegialTeacherId,
            TeacherName = "الأستاذ الإعدادي",
            Subject = "الرياضيات",
            Section = CollegialSection,
            SessionDate = _workDate,
            TimeFrom = "14:00",
            TimeTo = "16:00",
            DurationHours = 2.0,
            AttendanceStatus = "full",
        });

        await db.SaveChangesAsync();
    }

    private static string ArabicDayName(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => "الأحد",
        DayOfWeek.Monday => "الاثنين",
        DayOfWeek.Tuesday => "الثلاثاء",
        DayOfWeek.Wednesday => "الأربعاء",
        DayOfWeek.Thursday => "الخميس",
        DayOfWeek.Friday => "الجمعة",
        DayOfWeek.Saturday => "السبت",
        _ => throw new ArgumentOutOfRangeException(nameof(day)),
    };

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private sealed class IsolatedStaffServerFactory(string dbPath) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Database:Provider", "Sqlite");
            builder.UseSetting("Database:ConnectionString", dbPath);
            builder.UseSetting("Server:MinClientVersion", "0.1.0");
            builder.UseSetting("Server:AuthRateLimitPermitLimit", "10000");
        }

        public Pencil2DbContext CreateUnguardedDbContext()
        {
            DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
            return new Pencil2DbContext(options, TimeProvider.System, Pencil2.Domain.Common.SystemCurrentUser.Instance);
        }
    }
}
