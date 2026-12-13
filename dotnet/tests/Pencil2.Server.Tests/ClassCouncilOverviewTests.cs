using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Councils;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class ClassCouncilOverviewTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task ScopeAndOverviewReuseApplicationQueriesAndPreserveApprovedPrintableSnapshots()
    {
        await SeedCouncilDataAsync();

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);

        ClassCouncilOverviewHttpClient client = new(http);
        ClassCouncilOverviewCallScope callScope = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");

        ClassCouncilOverviewScopeResponse scope = await client.GetScopeAsync(
            _factory.CurrentSchoolYear,
            callScope);

        Assert.True(client.HasObservedConfigVersion);
        Assert.True(client.LastObservedConfigVersion >= 1);
        Assert.Equal(CycleCodes.Collegial, scope.CycleCode);
        Assert.Equal(_factory.CurrentSchoolYear, scope.SchoolYear);
        Assert.False(scope.IsReadOnlyMode);
        Assert.True(scope.CanView);
        Assert.True(scope.CanReview);
        Assert.True(scope.CanApprove);

        ClassCouncilSectionOptionDto section = Assert.Single(scope.Sections);
        Assert.Equal(Pencil2ServerTestFactory.CollegialSection, section.Code);
        Assert.Equal(2, section.StudentCount);

        Assert.NotNull(scope.DefaultOverview);
        Assert.Equal(ClassCouncilTermCodes.Term1, scope.DefaultOverview.TermCode);
        Assert.False(scope.DefaultOverview.IsReadOnlyMode);

        ClassCouncilOverviewResponse overview = await client.GetOverviewAsync(
            _factory.CurrentSchoolYear,
            ClassCouncilTermCodes.Term1,
            Pencil2ServerTestFactory.CollegialSection,
            referenceDateText: null,
            callScope);

        Assert.Equal(CycleCodes.Collegial, overview.CycleCode);
        Assert.Equal(_factory.CurrentSchoolYear, overview.SchoolYear);
        Assert.Equal(ClassCouncilTermCodes.Term1, overview.TermCode);
        Assert.Equal(Pencil2ServerTestFactory.CollegialSection, overview.SectionCode);
        Assert.False(overview.IsReadOnlyMode);
        Assert.True(overview.Result.RulesAvailable);
        Assert.True(overview.Result.PolicyAvailable);

        // Live grade was lowered after approval (16.0 -> 9.0): Result.Rows flags stale inputs,
        // while PrintableRows reproduces the frozen approved snapshot (16.00).
        ClassCouncilStudentRowDto liveStudent1 = overview.Result.Rows.Single(
            r => r.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);
        Assert.True(liveStudent1.HasStaleInputs);
        Assert.NotEmpty(liveStudent1.InputDiffs);
        Assert.Equal("9.00", liveStudent1.Term1Text);
        Assert.Equal(ClassCouncilDecisionStatus.Approved, liveStudent1.DecisionState);
        Assert.Equal("لوحة الشرف", liveStudent1.DecisionLabel);

        ClassCouncilStudentRowDto printableStudent1 = overview.PrintableRows.Single(
            r => r.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);
        Assert.Equal("16.00", printableStudent1.Term1Text);
        Assert.Equal("لوحة الشرف", printableStudent1.DecisionLabel);
        Assert.Equal(ClassCouncilDecisionStatus.Approved, printableStudent1.DecisionState);

        // Term 2 query and invalid referenceDateText handling reuse Application query semantics.
        ClassCouncilOverviewResponse term2Overview = await client.GetOverviewAsync(
            _factory.CurrentSchoolYear,
            ClassCouncilTermCodes.Term2,
            Pencil2ServerTestFactory.CollegialSection,
            referenceDateText: null,
            callScope);
        Assert.Equal(ClassCouncilTermCodes.Term2, term2Overview.TermCode);
        Assert.Equal(2, term2Overview.Result.Rows.Count);

        ClassCouncilOverviewResponse invalidRefDate = await client.GetOverviewAsync(
            _factory.CurrentSchoolYear,
            ClassCouncilTermCodes.Term1,
            Pencil2ServerTestFactory.CollegialSection,
            referenceDateText: "not-a-date",
            callScope);
        Assert.True(invalidRefDate.Result.IsInvalidReferenceDate);
        Assert.Empty(invalidRefDate.Result.Rows);
        Assert.Empty(invalidRefDate.PrintableRows);
    }

    [Fact]
    public async Task OverviewEnforcesCycleIsolationAndSectionScopeVerification()
    {
        await SeedCouncilDataAsync();

        using HttpClient http = _factory.CreateClient();
        LoginResponse principalLogin = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);
        LoginResponse supervisorLogin = await LoginAsync(
            http,
            Pencil2ServerTestFactory.SupervisorUserName,
            Pencil2ServerTestFactory.TestPassword);

        ClassCouncilOverviewHttpClient client = new(http);

        // Qualifiant scope returns only Qualifiant section.
        ClassCouncilOverviewScopeResponse qualifiantScope = await client.GetScopeAsync(
            _factory.CurrentSchoolYear,
            new ClassCouncilOverviewCallScope(
                principalLogin.SessionToken,
                CycleCodes.Qualifiant,
                _factory.CurrentSchoolYear,
                "0.1.0"));
        Assert.Equal(CycleCodes.Qualifiant, qualifiantScope.CycleCode);
        Assert.Equal(Pencil2ServerTestFactory.QualifiantSection, Assert.Single(qualifiantScope.Sections).Code);

        // Cross-cycle section request (2BAC-1 requested while active cycle is Collegial) must be rejected.
        Pencil2ApiException crossCycleSectionEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetOverviewAsync(
                _factory.CurrentSchoolYear,
                ClassCouncilTermCodes.Term1,
                Pencil2ServerTestFactory.QualifiantSection,
                referenceDateText: null,
                new ClassCouncilOverviewCallScope(
                    principalLogin.SessionToken,
                    CycleCodes.Collegial,
                    _factory.CurrentSchoolYear,
                    "0.1.0")));
        Assert.Equal(HttpStatusCode.BadRequest, crossCycleSectionEx.StatusCode);
        Assert.Equal("SECTION_SCOPE_MISMATCH", crossCycleSectionEx.ErrorCode);

        // Nonexistent section in active cycle must be rejected.
        Pencil2ApiException unknownSectionEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetOverviewAsync(
                _factory.CurrentSchoolYear,
                ClassCouncilTermCodes.Term1,
                "NON-EXISTENT-SEC",
                referenceDateText: null,
                new ClassCouncilOverviewCallScope(
                    principalLogin.SessionToken,
                    CycleCodes.Collegial,
                    _factory.CurrentSchoolYear,
                    "0.1.0")));
        Assert.Equal(HttpStatusCode.BadRequest, unknownSectionEx.StatusCode);
        Assert.Equal("SECTION_SCOPE_MISMATCH", unknownSectionEx.ErrorCode);

        // Invalid termCode must be rejected.
        Pencil2ApiException invalidTermEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetOverviewAsync(
                _factory.CurrentSchoolYear,
                "3",
                Pencil2ServerTestFactory.CollegialSection,
                referenceDateText: null,
                new ClassCouncilOverviewCallScope(
                    principalLogin.SessionToken,
                    CycleCodes.Collegial,
                    _factory.CurrentSchoolYear,
                    "0.1.0")));
        Assert.Equal(HttpStatusCode.BadRequest, invalidTermEx.StatusCode);
        Assert.Equal("INVALID_TERM", invalidTermEx.ErrorCode);

        // Missing sectionCode must be rejected.
        using HttpRequestMessage missingSectionReq = CreateAuthedRequest(
            HttpMethod.Get,
            $"/api/v1/councils/class-council/overview?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}&termCode=1",
            principalLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage missingSectionRes = await http.SendAsync(missingSectionReq);
        Assert.Equal(HttpStatusCode.BadRequest, missingSectionRes.StatusCode);
        ApiErrorResponse? missingSectionErr = await missingSectionRes.Content.ReadFromJsonAsync<ApiErrorResponse>();
        Assert.Equal("SECTION_REQUIRED", missingSectionErr?.Code);

        // ADR 0004: the Censeur holds no cycle assignment but may select Qualifiant;
        // the scope still isolates sections to the selected cycle, and an
        // unsupported cycle code is refused with CYCLE_FORBIDDEN.
        ClassCouncilOverviewScopeResponse supervisorQualifiantScope = await client.GetScopeAsync(
            _factory.CurrentSchoolYear,
            new ClassCouncilOverviewCallScope(
                supervisorLogin.SessionToken,
                CycleCodes.Qualifiant,
                _factory.CurrentSchoolYear,
                "0.1.0"));
        Assert.Equal(CycleCodes.Qualifiant, supervisorQualifiantScope.CycleCode);
        Assert.Equal(Pencil2ServerTestFactory.QualifiantSection, Assert.Single(supervisorQualifiantScope.Sections).Code);

        Pencil2ApiException forbiddenCycleEx = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetScopeAsync(
                _factory.CurrentSchoolYear,
                new ClassCouncilOverviewCallScope(
                    supervisorLogin.SessionToken,
                    "cycle-inexistant",
                    _factory.CurrentSchoolYear,
                    "0.1.0")));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenCycleEx.StatusCode);
        Assert.Equal("CYCLE_FORBIDDEN", forbiddenCycleEx.ErrorCode);
    }

    [Fact]
    public async Task OverviewEnforcesSessionSchoolYearPageAccessCapabilitiesAndDeniesWrites()
    {
        await SeedCouncilDataAsync();

        string viewerUser = $"viewer-{Guid.NewGuid():N}";
        string internalGuardianUser = $"intguard-{Guid.NewGuid():N}";

        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
            string hash = hasher.Hash(Pencil2ServerTestFactory.TestPassword);

            // Former viewer -> Spécialiste placeholder; former internal guardian ->
            // Surveillant (ADR 0004 mapping), which gains council review.
            UserAccount viewer = new()
            {
                Name = viewerUser,
                FullName = viewerUser,
                Email = $"{viewerUser}@school.local",
                Role = Roles.Specialiste,
                PasswordHash = hash,
                Disabled = false,
                CreatedAt = DateTime.UtcNow,
            };
            UserAccount internalGuardian = new()
            {
                Name = internalGuardianUser,
                FullName = internalGuardianUser,
                Email = $"{internalGuardianUser}@school.local",
                Role = Roles.Surveillant,
                PasswordHash = hash,
                Disabled = false,
                CreatedAt = DateTime.UtcNow,
            };
            db.Users.AddRange(viewer, internalGuardian);
            await db.SaveChangesAsync();
        }

        using HttpClient http = _factory.CreateClient();

        // 1. Unauthenticated request -> 401
        using (HttpResponseMessage unauthRes = await http.GetAsync(
            $"/api/v1/councils/class-council/scope?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauthRes.StatusCode);
        }

        LoginResponse principalLogin = await LoginAsync(
            http, Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword);
        LoginResponse guardianLogin = await LoginAsync(
            http, Pencil2ServerTestFactory.GuardianUserName, Pencil2ServerTestFactory.TestPassword);
        LoginResponse viewerLogin = await LoginAsync(
            http, viewerUser, Pencil2ServerTestFactory.TestPassword);
        LoginResponse internalGuardianLogin = await LoginAsync(
            http, internalGuardianUser, Pencil2ServerTestFactory.TestPassword);

        // 2. Session school year mismatch -> 400 COUNCIL_SCOPE_MISMATCH
        using (HttpRequestMessage mismatchReq = CreateAuthedRequest(
            HttpMethod.Get,
            $"/api/v1/councils/class-council/scope?schoolYear={Uri.EscapeDataString(_factory.HistoricalSchoolYear)}",
            principalLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear))
        using (HttpResponseMessage mismatchRes = await http.SendAsync(mismatchReq))
        {
            Assert.Equal(HttpStatusCode.BadRequest, mismatchRes.StatusCode);
            ApiErrorResponse? err = await mismatchRes.Content.ReadFromJsonAsync<ApiErrorResponse>();
            Assert.Equal("COUNCIL_SCOPE_MISMATCH", err?.Code);
        }

        // 3. Spécialiste (the former viewer) has no class-council page -> 403 FORBIDDEN.
        using (HttpRequestMessage deniedPageReq = CreateAuthedRequest(
            HttpMethod.Get,
            $"/api/v1/councils/class-council/scope?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}",
            viewerLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear))
        using (HttpResponseMessage deniedPageRes = await http.SendAsync(deniedPageReq))
        {
            Assert.Equal(HttpStatusCode.Forbidden, deniedPageRes.StatusCode);
            ApiErrorResponse? err = await deniedPageRes.Content.ReadFromJsonAsync<ApiErrorResponse>();
            Assert.Equal(AuthorizationErrorCodes.Forbidden, err?.Code);
        }

        // 4. The former internal guardian is now a Surveillant: council review is
        //    allowed, approval is not (CanApprove=false).
        ClassCouncilOverviewHttpClient client = new(http);
        ClassCouncilOverviewScopeResponse internalGuardianScope = await client.GetScopeAsync(
            _factory.CurrentSchoolYear,
            new ClassCouncilOverviewCallScope(
                internalGuardianLogin.SessionToken,
                CycleCodes.Collegial,
                _factory.CurrentSchoolYear,
                "0.1.0"));
        Assert.False(internalGuardianScope.IsReadOnlyMode);
        Assert.True(internalGuardianScope.CanView);
        Assert.True(internalGuardianScope.CanReview);
        Assert.False(internalGuardianScope.CanApprove);

        foreach (string writeRoute in new[] { "/api/v1/councils/class-council/review", "/api/v1/councils/class-council/approve", "/api/v1/councils/class-council/revise" })
        {
            using HttpRequestMessage req = CreateAuthedRequest(
                HttpMethod.Post,
                writeRoute,
                viewerLogin.SessionToken,
                CycleCodes.Collegial,
                _factory.CurrentSchoolYear,
                new { });
            req.Headers.Add(Pencil2HttpHeaders.OperationId, Guid.NewGuid().ToString("D"));
            using HttpResponseMessage res = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // 5. Surveillant has ClassCouncilReview (allowed) but lacks ClassCouncilApprove (403 FORBIDDEN).
        using (HttpRequestMessage extApproveReq = CreateAuthedRequest(
            HttpMethod.Post,
            "/api/v1/councils/class-council/approve",
            guardianLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            new { }))
        {
            extApproveReq.Headers.Add(Pencil2HttpHeaders.OperationId, Guid.NewGuid().ToString("D"));
            using HttpResponseMessage extApproveRes = await http.SendAsync(extApproveReq);
            Assert.Equal(HttpStatusCode.Forbidden, extApproveRes.StatusCode);
            ApiErrorResponse? err = await extApproveRes.Content.ReadFromJsonAsync<ApiErrorResponse>();
            Assert.Equal(AuthorizationErrorCodes.Forbidden, err?.Code);
        }

        // 6. Principal holds review + approve capabilities and can save a draft review through the server.
        ClassCouncilOverviewCallScope principalScope = new(
            principalLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");
        ClassCouncilOverviewResponse loadedBefore = await client.GetOverviewAsync(
            _factory.CurrentSchoolYear,
            ClassCouncilTermCodes.Term1,
            Pencil2ServerTestFactory.CollegialSection,
            referenceDateText: null,
            principalScope);
        ClassCouncilStudentRowDto unapprovedStudent = loadedBefore.Result.Rows.Single(
            r => r.StudentCode == Pencil2ServerTestFactory.CollegialStudent2Code);

        ClassCouncilDecision savedReview = await client.SaveDraftReviewAsync(
            new SaveClassCouncilReviewRequest(
                SchoolYear: _factory.CurrentSchoolYear,
                TermCode: ClassCouncilTermCodes.Term1,
                SectionCode: Pencil2ServerTestFactory.CollegialSection,
                StudentCode: unapprovedStudent.StudentCode,
                DecisionCode: "ENCOURAGE",
                DecisionLabel: "تشجيع",
                OverrideReason: null,
                CouncilNote: "مراجعة الخادم",
                ReferenceDate: null,
                ReferenceDateText: null),
            principalScope,
            Guid.NewGuid().ToString("D"));
        Assert.Equal(ClassCouncilDecisionStatus.Draft, savedReview.Status);
        Assert.Equal("تشجيع", savedReview.DecisionLabel);

        // 7. Legacy page_role_access rows are inert: a row denying the Censeur on
        //    class-council must not take effect; the fixed matrix still allows it.
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            db.PageRoleAccess.Add(new PageRoleAccessRow
            {
                PageKey = "class-council",
                Role = Roles.Censeur,
                Allowed = false,
            });
            await db.SaveChangesAsync();
        }

        try
        {
            LoginResponse supervisorLogin = await LoginAsync(
                http, Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword);
            using HttpRequestMessage supReq = CreateAuthedRequest(
                HttpMethod.Get,
                $"/api/v1/councils/class-council/scope?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}",
                supervisorLogin.SessionToken,
                CycleCodes.Collegial,
                _factory.CurrentSchoolYear);
            using HttpResponseMessage supRes = await http.SendAsync(supReq);
            Assert.Equal(HttpStatusCode.OK, supRes.StatusCode);
        }
        finally
        {
            await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
            List<PageRoleAccessRow> rows = await db.PageRoleAccess
                .Where(r => r.PageKey == "class-council" && r.Role == Roles.Censeur)
                .ToListAsync();
            db.PageRoleAccess.RemoveRange(rows);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task RevisionRollsBackWhenRecordingTheOutcomeFailsAndCanReplayTheSameOperation()
    {
        await SeedCouncilDataAsync();

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(
            http,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);
        ClassCouncilOverviewHttpClient client = new(http);
        ClassCouncilOverviewCallScope callScope = new(
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");

        ClassCouncilOverviewResponse overview = await client.GetOverviewAsync(
            _factory.CurrentSchoolYear,
            ClassCouncilTermCodes.Term1,
            Pencil2ServerTestFactory.CollegialSection,
            referenceDateText: null,
            callScope);
        ClassCouncilStudentRowDto liveStudent = overview.Result.Rows.Single(
            r => r.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);

        await using Pencil2DbContext beforeDb = _factory.CreateDbContext();
        ClassCouncilDecision currentBefore = await beforeDb.Set<ClassCouncilDecision>()
            .AsNoTracking()
            .SingleAsync(d => d.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code
                && d.SchoolYear == _factory.CurrentSchoolYear
                && d.IsCurrent);
        int decisionCountBefore = await beforeDb.Set<ClassCouncilDecision>()
            .CountAsync(d => d.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code
                && d.SchoolYear == _factory.CurrentSchoolYear);
        string currentBeforeId = currentBefore.Id.ToString(CultureInfo.InvariantCulture);
        int auditCountBefore = await beforeDb.AuditLog
            .CountAsync(row => row.EntityType == nameof(ClassCouncilDecision)
                && row.EntityId == currentBeforeId);

        try
        {
        ReviseClassCouncilDecisionRequest reviseRequest = new(
            SchoolYear: _factory.CurrentSchoolYear,
            TermCode: ClassCouncilTermCodes.Term1,
            SectionCode: Pencil2ServerTestFactory.CollegialSection,
            StudentCode: Pencil2ServerTestFactory.CollegialStudent1Code,
            DecisionCode: "PASS",
            DecisionLabel: "ناجح",
            OverrideReason: null,
            CouncilNote: "مراجعة للاختبار",
            RevisionReason: "سبب مراجعة موثق للاختبار",
            ExpectedInputSnapshotHash: liveStudent.LiveInputSnapshotHash);
        const string operationId = "op-council-revision-durable-replay";

        using var faultedHost = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IOperationIdempotencyStore>(sp =>
                new FailFirstCompletion(sp.GetRequiredService<DbOperationIdempotencyStore>()))));
        using HttpClient faultedHttp = faultedHost.CreateClient();
        LoginResponse faultedLogin = await LoginAsync(
            faultedHttp,
            Pencil2ServerTestFactory.PrincipalUserName,
            Pencil2ServerTestFactory.TestPassword);
        ClassCouncilOverviewHttpClient faultedClient = new(faultedHttp);
        ClassCouncilOverviewCallScope faultedScope = new(
            faultedLogin.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");

        Pencil2ApiException failed = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            faultedClient.CreateRevisionAsync(reviseRequest, faultedScope, operationId));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);

        // The failed outcome write must roll the revision back with it: the previous
        // decision is still current and no successor or audit event was committed.
        await using Pencil2DbContext afterFaultDb = _factory.CreateDbContext();
        Assert.Equal(decisionCountBefore, await afterFaultDb.Set<ClassCouncilDecision>()
            .CountAsync(d => d.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code
                && d.SchoolYear == _factory.CurrentSchoolYear));
        ClassCouncilDecision currentAfterFault = await afterFaultDb.Set<ClassCouncilDecision>()
            .AsNoTracking()
            .SingleAsync(d => d.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code
                && d.SchoolYear == _factory.CurrentSchoolYear
                && d.IsCurrent);
        Assert.Equal(currentBefore.Id, currentAfterFault.Id);
        Assert.Equal(ClassCouncilDecisionStatus.Approved, currentAfterFault.Status);
        Assert.Equal(auditCountBefore, await afterFaultDb.AuditLog
            .CountAsync(row => row.EntityType == nameof(ClassCouncilDecision)
                && row.EntityId == currentBeforeId));

        // Retrying the same operation after the fault commits exactly one revision.
        ClassCouncilDecision revised = await faultedClient.CreateRevisionAsync(
            reviseRequest, faultedScope, operationId);
        Assert.Equal(currentBefore.Revision + 1, revised.Revision);
        Assert.Equal(ClassCouncilDecisionStatus.Approved, revised.Status);
        Assert.True(revised.IsCurrent);

        // A further retry with the same operation id replays the durable outcome
        // instead of creating another revision on the superseded decision.
        ClassCouncilDecision replayed = await faultedClient.CreateRevisionAsync(
            reviseRequest, faultedScope, operationId);
        Assert.Equal(revised.Id, replayed.Id);
        Assert.Equal(revised.Revision, replayed.Revision);

        await using Pencil2DbContext afterRetryDb = _factory.CreateDbContext();
        Assert.Equal(decisionCountBefore + 1, await afterRetryDb.Set<ClassCouncilDecision>()
            .CountAsync(d => d.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code
                && d.SchoolYear == _factory.CurrentSchoolYear));
        string revisedId = revised.Id.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(1, await afterRetryDb.AuditLog
            .CountAsync(row => row.EntityType == nameof(ClassCouncilDecision)
                && row.EntityId == revisedId));
        }
        finally
        {
            // The seeded approved decision is shared fixture state for the other
            // overview tests (its stale-input flag depends on the original hash).
            await RestoreCouncilDecisionAsync(currentBefore.Id);
        }
    }

    private async Task RestoreCouncilDecisionAsync(int decisionId)
    {
        // Direct SQL: the immutability guard rightly blocks EF updates to a
        // superseded decision, and this restore only resets shared fixture state.
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        await db.Set<ClassCouncilDecision>()
            .Where(d => d.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code
                && d.SchoolYear == _factory.CurrentSchoolYear
                && d.Id != decisionId)
            .ExecuteDeleteAsync();
        await db.Set<ClassCouncilDecision>()
            .Where(d => d.Id == decisionId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(d => d.Status, ClassCouncilDecisionStatus.Approved)
                .SetProperty(d => d.IsCurrent, true));
    }

    private sealed class FailFirstCompletion(IOperationIdempotencyStore inner) : IOperationIdempotencyStore
    {
        private int _armed = 1;

        public Task<IdempotencyClaimResult> TryBeginAsync(string operationId, long userId, string routeKey,
            string requestHash, CancellationToken ct = default) =>
            inner.TryBeginAsync(operationId, userId, routeKey, requestHash, ct);

        public Task CompleteAsync(string operationId, long userId, string routeKey,
            StoredIdempotentOutcome outcome, CancellationToken ct = default) =>
            Interlocked.Exchange(ref _armed, 0) == 1
                ? Task.FromException(new InvalidOperationException("Simulated outcome persistence failure."))
                : inner.CompleteAsync(operationId, userId, routeKey, outcome, ct);

        public Task AbandonAsync(string operationId, long userId, string routeKey, CancellationToken ct = default) =>
            inner.AbandonAsync(operationId, userId, routeKey, ct);
    }

    private Task SeedCouncilDataAsync() => SeedCouncilDataAsync(_factory);

    internal static async Task SeedCouncilDataAsync(Pencil2ServerTestFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateUnguardedDbContext();
        if (await db.Set<ClassCouncilDecision>().AnyAsync(d => d.SchoolYear == factory.CurrentSchoolYear))
        {
            return;
        }

        if (!await db.EducationSubjects.AnyAsync(s => s.SubjectCode == "MATH"))
        {
            db.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = "MATH",
                LabelAr = "الرياضيات",
                LabelFr = "Mathématiques",
                SortOrder = 1,
                IsActive = true,
            });
        }

        foreach (string cycleCode in new[] { CycleCodes.Collegial, CycleCodes.Qualifiant })
        {
            if (!await db.EducationLevels.AnyAsync(l => l.CycleCode == cycleCode && l.LevelCode == "*"))
            {
                db.EducationLevels.Add(new EducationLevel
                {
                    CycleCode = cycleCode,
                    LevelCode = "*",
                    LabelAr = "*",
                    SortOrder = 0,
                    IsActive = true,
                    IsWildcard = true,
                });
            }

            if (!await db.Set<StreamMaster>().AnyAsync(s => s.CycleCode == cycleCode && s.StreamCode == "*"))
            {
                db.Set<StreamMaster>().Add(new StreamMaster
                {
                    CycleCode = cycleCode,
                    StreamCode = "*",
                    LabelAr = "*",
                    IsActive = true,
                    IsWildcard = true,
                });
            }
        }

        await db.SaveChangesAsync();

        if (!await db.RuleSets.AnyAsync(r => r.SchoolYear == factory.CurrentSchoolYear && r.Status == RuleSetStatuses.Active))
        {
            RuleSet ruleSet = new()
            {
                SchoolYear = factory.CurrentSchoolYear,
                Revision = 1,
                Status = "draft",
                CreatedBy = "test-seed",
                Reason = "Synthetic council overview seed",
            };
            db.RuleSets.Add(ruleSet);
            await db.SaveChangesAsync();

            db.CoefficientRules.AddRange(
                new CoefficientRule
                {
                    RuleSetId = ruleSet.Id,
                    CycleCode = CycleCodes.Collegial,
                    LevelCode = "*",
                    StreamCode = "*",
                    SubjectCode = "MATH",
                    Coefficient = 4,
                },
                new CoefficientRule
                {
                    RuleSetId = ruleSet.Id,
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "*",
                    StreamCode = "*",
                    SubjectCode = "MATH",
                    Coefficient = 4,
                });
            await db.SaveChangesAsync();

            ruleSet.Status = RuleSetStatuses.Active;
            await db.SaveChangesAsync();
        }

        RuleSet activeRuleSet = await db.RuleSets
            .AsNoTracking()
            .Where(r => r.SchoolYear == factory.CurrentSchoolYear && r.Status == RuleSetStatuses.Active)
            .OrderByDescending(r => r.Revision)
            .FirstAsync();

        long collegialStudent1Id = await db.Students
            .Where(s => s.Code == Pencil2ServerTestFactory.CollegialStudent1Code)
            .Select(s => s.Id)
            .SingleAsync();
        long collegialStudent2Id = await db.Students
            .Where(s => s.Code == Pencil2ServerTestFactory.CollegialStudent2Code)
            .Select(s => s.Id)
            .SingleAsync();

        // Seed initial Term 1 grades so approved snapshot hash differs from later live grade (9.0 vs 16.0).
        db.Grades.AddRange(
            new GradeRecord
            {
                StudentId = (int)collegialStudent1Id,
                StudentCode = Pencil2ServerTestFactory.CollegialStudent1Code,
                SchoolYear = factory.CurrentSchoolYear,
                CycleCode = CycleCodes.Collegial,
                Section = Pencil2ServerTestFactory.CollegialSection,
                Subject = "MATH",
                SubjectCode = "MATH",
                Semester = "1",
                Assessment = "c1",
                Grade = 9.0,
            },
            new GradeRecord
            {
                StudentId = (int)collegialStudent2Id,
                StudentCode = Pencil2ServerTestFactory.CollegialStudent2Code,
                SchoolYear = factory.CurrentSchoolYear,
                CycleCode = CycleCodes.Collegial,
                Section = Pencil2ServerTestFactory.CollegialSection,
                Subject = "MATH",
                SubjectCode = "MATH",
                Semester = "1",
                Assessment = "c1",
                Grade = 13.0,
            });

        ClassCouncilSnapshotPayload payload = new(
            SchoolYear: factory.CurrentSchoolYear,
            CycleCode: CycleCodes.Collegial,
            TermCode: ClassCouncilTermCodes.Term1,
            StudentCode: Pencil2ServerTestFactory.CollegialStudent1Code,
            StudentName: "تلميذ إعدادي أول",
            StudentId: (int)collegialStudent1Id,
            SectionCode: Pencil2ServerTestFactory.CollegialSection,
            LevelCode: "1AC",
            Revision: 1,
            RuleSetId: activeRuleSet.Id,
            RuleRevision: activeRuleSet.Revision,
            Algorithm: null,
            ReferenceDate: DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ReferenceDateSource: "current-date",
            ReferenceDateLabel: "تاريخ اليوم",
            Term1Average: 16.0,
            Term2Average: null,
            GeneralAverage: null,
            ClassRank: 1,
            ClassCohortSize: 2,
            IsClassTie: false,
            LevelRank: 1,
            LevelCohortSize: 2,
            IsLevelTie: false,
            Mention: "حسن جداً",
            Comment: "ممتاز",
            PassingText: "ناجح",
            IsProvisional: false,
            MissingDataSummary: null,
            SuggestedDecisionCode: null,
            SuggestedDecisionLabel: null,
            DecisionCode: "HONOR",
            DecisionLabel: "لوحة الشرف",
            IsOverride: false,
            OverrideReason: null,
            CouncilNote: "تثبيت اللقطة المعتمدة",
            InputSnapshotHash: "v2:prior-snapshot-hash",
            History: []);
        (string json, string hash) = ClassCouncilSnapshotPayload.SerializeAndHash(payload);

        db.Set<ClassCouncilDecision>().Add(new ClassCouncilDecision
        {
            SchoolYear = factory.CurrentSchoolYear,
            CycleCode = CycleCodes.Collegial,
            TermCode = ClassCouncilTermCodes.Term1,
            StudentId = (int)collegialStudent1Id,
            StudentCode = Pencil2ServerTestFactory.CollegialStudent1Code,
            StudentName = "تلميذ إعدادي أول",
            SectionCode = Pencil2ServerTestFactory.CollegialSection,
            LevelCode = "1AC",
            Revision = 1,
            IsCurrent = true,
            Status = ClassCouncilDecisionStatus.Approved,
            RuleSetId = activeRuleSet.Id,
            RuleRevision = activeRuleSet.Revision,
            ReferenceDate = DateOnly.FromDateTime(DateTime.UtcNow),
            ReferenceDateSource = "current-date",
            ReferenceDateLabel = "تاريخ اليوم",
            Term1Average = 16.0,
            ClassRank = 1,
            ClassCohortSize = 2,
            IsClassTie = false,
            LevelRank = 1,
            LevelCohortSize = 2,
            IsLevelTie = false,
            Mention = "حسن جداً",
            Comment = "ممتاز",
            PassingText = "ناجح",
            DecisionCode = "HONOR",
            DecisionLabel = "لوحة الشرف",
            InputSnapshotHash = "v2:prior-snapshot-hash",
            SnapshotJson = json,
            SnapshotHash = hash,
            ReviewedByUserId = "1",
            ReviewedByName = "principal",
            ReviewedAt = DateTime.UtcNow,
            ApprovedByUserId = "1",
            ApprovedByName = "principal",
            ApprovedAt = DateTime.UtcNow,
        });

        await db.SaveChangesAsync();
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
