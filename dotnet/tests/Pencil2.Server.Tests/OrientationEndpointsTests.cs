using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Councils;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class OrientationEndpointsTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task OrientationScreenEnforcesAuthCycleSchoolYearRoleAndDataMinimization()
    {
        OrientationSeed seed = await SeedOrientationScenarioAsync();

        using HttpClient http = _factory.CreateClient();

        // 1. Unauthenticated -> 401
        using (HttpResponseMessage unauth = await http.GetAsync(
            $"/api/v1/orientation/screen?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
        }

        LoginResponse principal = await LoginAsync(
            http, Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword);
        LoginResponse teacher = await LoginAsync(
            http, seed.TeacherUserName, Pencil2ServerTestFactory.TestPassword);
        LoginResponse viewer = await LoginAsync(
            http, seed.ViewerUserName, Pencil2ServerTestFactory.TestPassword);

        // 2. Multi-cycle principal omitting X-Cycle-Code -> 403 CYCLE_REQUIRED
        using (HttpRequestMessage noCycleReq = new(
            HttpMethod.Get,
            $"/api/v1/orientation/screen?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}"))
        {
            noCycleReq.Headers.Add(Pencil2HttpHeaders.SessionToken, principal.SessionToken);
            noCycleReq.Headers.Add(Pencil2HttpHeaders.SchoolYear, _factory.CurrentSchoolYear);
            using HttpResponseMessage noCycleRes = await http.SendAsync(noCycleReq);
            Assert.Equal(HttpStatusCode.Forbidden, noCycleRes.StatusCode);
        }

        // 3. ADR 0004: every role may select every supported cycle without an
        //    assignment row, so Qualifiant succeeds; an unsupported code is refused.
        using (HttpRequestMessage otherCycleReq = CreateAuthedRequest(
            $"/api/v1/orientation/screen?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}",
            viewer.SessionToken,
            CycleCodes.Qualifiant,
            _factory.CurrentSchoolYear))
        using (HttpResponseMessage otherCycleRes = await http.SendAsync(otherCycleReq))
        {
            Assert.Equal(HttpStatusCode.OK, otherCycleRes.StatusCode);
        }

        using (HttpRequestMessage wrongCycleReq = CreateAuthedRequest(
            "/api/v1/orientation/screen",
            viewer.SessionToken,
            "cycle-inexistant",
            _factory.CurrentSchoolYear))
        using (HttpResponseMessage wrongCycleRes = await http.SendAsync(wrongCycleReq))
        {
            Assert.Equal(HttpStatusCode.Forbidden, wrongCycleRes.StatusCode);
        }

        // 4. Mismatched schoolYear query vs X-School-Year session header -> 400 ORIENTATION_SCOPE_MISMATCH
        using (HttpRequestMessage mismatchReq = CreateAuthedRequest(
            $"/api/v1/orientation/screen?schoolYear={Uri.EscapeDataString(_factory.HistoricalSchoolYear)}",
            principal.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear))
        using (HttpResponseMessage mismatchRes = await http.SendAsync(mismatchReq))
        {
            Assert.Equal(HttpStatusCode.BadRequest, mismatchRes.StatusCode);
            ApiErrorResponse? err = await mismatchRes.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
            Assert.NotNull(err);
            Assert.Equal("ORIENTATION_SCOPE_MISMATCH", err.Code);
        }

        // 5. Invalid schoolYear format -> 400 INVALID_SCHOOL_YEAR
        using (HttpRequestMessage invalidYearReq = CreateAuthedRequest(
            "/api/v1/orientation/screen?schoolYear=not-a-year",
            principal.SessionToken,
            CycleCodes.Collegial,
            "not-a-year"))
        using (HttpResponseMessage invalidYearRes = await http.SendAsync(invalidYearReq))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidYearRes.StatusCode);
            ApiErrorResponse? err = await invalidYearRes.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
            Assert.NotNull(err);
            Assert.Equal("INVALID_SCHOOL_YEAR", err.Code);
        }

        // 6. Spécialiste (the former teacher account) lacks students-orientation -> 403 Forbidden
        using (HttpRequestMessage teacherReq = CreateAuthedRequest(
            $"/api/v1/orientation/screen?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}",
            teacher.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear))
        using (HttpResponseMessage teacherRes = await http.SendAsync(teacherReq))
        {
            Assert.Equal(HttpStatusCode.Forbidden, teacherRes.StatusCode);
        }

        // 7. Viewer allowed by default -> 200 OK + verify data minimization & scope isolation
        using (HttpRequestMessage viewerReq = CreateAuthedRequest(
            $"/api/v1/orientation/screen?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}",
            viewer.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear))
        using (HttpResponseMessage viewerRes = await http.SendAsync(viewerReq))
        {
            Assert.Equal(HttpStatusCode.OK, viewerRes.StatusCode);
            string rawJson = await viewerRes.Content.ReadAsStringAsync();

            using JsonDocument doc = JsonDocument.Parse(rawJson);
            JsonElement root = doc.RootElement;
            Assert.False(root.TryGetProperty("yearStudentIndex", out _));
            JsonElement firstItem = root.GetProperty("items")[0];
            string[] disallowedFields =
            [
                "studentId",
                "orientationId",
                "gender",
                "level",
                "studentSchoolName",
                "average",
                "rankNum",
                "approvedByUserId",
                "updatedAt",
                "councilDecisionCode",
                "councilDecisionStatus",
            ];
            foreach (string field in disallowedFields)
            {
                Assert.False(firstItem.TryGetProperty(field, out _), $"Disallowed minimized field '{field}' was serialized.");
            }

            OrientationScreenResponse? payload = JsonSerializer.Deserialize<OrientationScreenResponse>(rawJson, JsonOptions);
            Assert.NotNull(payload);
            Assert.Equal(CycleCodes.Collegial, payload.CycleCode);
            Assert.Equal(_factory.CurrentSchoolYear, payload.SchoolYear);
            Assert.Equal(seed.CurrentSchoolName, payload.CurrentSchoolName);

            // Cycle + active + year isolation: includes active Collegial students, excludes Qualifiant, inactive, and historical
            Assert.Contains(payload.Items, i => i.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);
            Assert.Contains(payload.Items, i => i.StudentCode == seed.UnderReviewStudentCode);
            Assert.DoesNotContain(payload.Items, i => i.StudentCode == Pencil2ServerTestFactory.QualifiantStudent1Code);
            Assert.DoesNotContain(payload.Items, i => i.StudentCode == seed.InactiveCollegialCode);
            Assert.DoesNotContain(payload.Items, i => i.StudentCode == seed.HistoricalStudentCode);

            // Authoritative enrichment: council label, transfer detection, deviation detection, stream labels
            OrientationScreenCaseDto approved = Assert.Single(
                payload.Items, i => i.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);
            Assert.Equal(OrientationDecisionStatusCodes.Approved, approved.DecisionStatus);
            Assert.Equal("TCS", approved.AssignedStream);
            Assert.Equal(seed.ExternalSchoolName, approved.ReceivingInstitution);
            Assert.True(approved.IsTransferred);
            Assert.True(approved.DiffersFromChoices);
            Assert.Equal("استثناء مجلس التوجيه", approved.DeviationReason);
            Assert.Equal("ينتقل إلى الثانوي التأهيلي", approved.CouncilDecisionLabel);
            Assert.Equal("المدير التجريبي", approved.ApprovedByName);
            Assert.Contains(payload.StreamOptions, s => s.Code == "TCS" && s.LabelAr == "الجذع المشترك العلمي");
        }

        // 8. Legacy page_role_access rows are inert: a row denying the Surveillant
        //    role must not take effect; the fixed matrix still allows the read.
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            db.PageRoleAccess.Add(new PageRoleAccessRow
            {
                PageKey = OrientationService.OrientationPageId,
                Role = Roles.Surveillant,
                Allowed = false,
            });
            await db.SaveChangesAsync();
        }

        try
        {
            using HttpRequestMessage deniedViewerReq = CreateAuthedRequest(
                $"/api/v1/orientation/screen?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}",
                viewer.SessionToken,
                CycleCodes.Collegial,
                _factory.CurrentSchoolYear);
            using HttpResponseMessage deniedViewerRes = await http.SendAsync(deniedViewerReq);
            Assert.Equal(HttpStatusCode.OK, deniedViewerRes.StatusCode);
        }
        finally
        {
            await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
            List<PageRoleAccessRow> rows = await db.PageRoleAccess
                .Where(r => r.PageKey == OrientationService.OrientationPageId)
                .ToListAsync();
            db.PageRoleAccess.RemoveRange(rows);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task OrientationScreenSupportsBoundedPagingFilteringAndHistoricalSessionYearRead()
    {
        OrientationSeed seed = await SeedOrientationScenarioAsync();

        using HttpClient rawHttp = _factory.CreateClient();
        LoginResponse principal = await LoginAsync(
            rawHttp, Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword);

        OrientationScreenHttpClient client = new(rawHttp);
        OrientationCallScope currentScope = new(
            principal.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            "0.1.0");

        // 1. Bounded paging: pageSize=1 returns exactly 1 item while keeping TotalCount & Summary accurate
        OrientationScreenResponse page1 = await client.GetScreenAsync(
            _factory.CurrentSchoolYear,
            currentScope,
            new OrientationScreenQuery(Page: 1, PageSize: 1));
        Assert.Equal(1, page1.Page);
        Assert.Equal(1, page1.PageSize);
        Assert.Single(page1.Items);
        Assert.True(page1.TotalCount >= 3);
        Assert.True(page1.Summary.ApprovedCount >= 1);
        Assert.True(page1.Summary.UnderReviewCount >= 1);
        Assert.True(page1.Summary.TransferredCount >= 1);
        Assert.True(page1.Summary.DeviatedCount >= 1);

        // PageSize > MaxPageSize is clamped server-side to 200
        OrientationScreenResponse clamped = await client.GetScreenAsync(
            _factory.CurrentSchoolYear,
            currentScope,
            new OrientationScreenQuery(Page: 1, PageSize: 999));
        Assert.Equal(OrientationEndpoints.MaxPageSize, clamped.PageSize);

        // Out-of-range page returns empty items with preserved TotalCount
        OrientationScreenResponse emptyPage = await client.GetScreenAsync(
            _factory.CurrentSchoolYear,
            currentScope,
            new OrientationScreenQuery(Page: 500, PageSize: 50));
        Assert.Empty(emptyPage.Items);
        Assert.Equal(page1.TotalCount, emptyPage.TotalCount);

        // 2. Filtering: transferredOnly=true + status=approved narrows Items and Summary, keeps filter options
        OrientationScreenResponse filtered = await client.GetScreenAsync(
            _factory.CurrentSchoolYear,
            currentScope,
            new OrientationScreenQuery(
                Search: Pencil2ServerTestFactory.CollegialStudent1Code,
                TransferredOnly: true,
                Status: OrientationDecisionStatusCodes.Approved));
        OrientationScreenCaseDto match = Assert.Single(filtered.Items);
        Assert.Equal(Pencil2ServerTestFactory.CollegialStudent1Code, match.StudentCode);
        Assert.Equal(1, filtered.Summary.TotalStudents);
        Assert.Equal(1, filtered.Summary.ApprovedCount);
        Assert.Equal(1, filtered.Summary.TransferredCount);
        Assert.NotEmpty(filtered.SectionOptions);
        Assert.NotEmpty(filtered.FinalStreamOptions);

        // 3. Historical session school year read (read-only allowed on closed year, isolated from current year)
        OrientationCallScope historicalScope = new(
            principal.SessionToken,
            CycleCodes.Collegial,
            _factory.HistoricalSchoolYear,
            "0.1.0");
        OrientationScreenResponse historical = await client.GetScreenAsync(
            _factory.HistoricalSchoolYear,
            historicalScope,
            new OrientationScreenQuery(Page: 1, PageSize: 50));
        Assert.Equal(_factory.HistoricalSchoolYear, historical.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, historical.CycleCode);
        Assert.Contains(historical.Items, i => i.StudentCode == seed.HistoricalStudentCode);
        Assert.DoesNotContain(historical.Items, i => i.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);
    }

    private async Task<OrientationSeed> SeedOrientationScenarioAsync()
    {
        string unique = Guid.NewGuid().ToString("N")[..8];
        string teacherUserName = $"teacher-orient-{unique}";
        string viewerUserName = $"viewer-orient-{unique}";
        string underReviewCode = $"STU-UR-{unique}";
        string inactiveCode = $"STU-INACT-{unique}";
        string historicalCode = $"STU-HIST-{unique}";
        const string currentSchoolName = "إعدادية الأمل النموذجية";
        const string externalSchoolName = "ثانوية الفارابي التأهيلية";

        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();

        if (!await db.SchoolIdentity.AnyAsync(x => x.Key == SchoolIdentityKeys.SchoolName))
        {
            db.SchoolIdentity.Add(new SchoolIdentityRow
            {
                Key = SchoolIdentityKeys.SchoolName,
                Value = currentSchoolName,
            });
        }
        else
        {
            SchoolIdentityRow row = await db.SchoolIdentity.SingleAsync(x => x.Key == SchoolIdentityKeys.SchoolName);
            row.Value = currentSchoolName;
        }

        if (!await db.StreamMasters.AnyAsync(s => s.StreamCode == "TCS"))
        {
            db.StreamMasters.Add(new StreamMaster
            {
                StreamCode = "TCS",
                LabelAr = "الجذع المشترك العلمي",
                CycleCode = CycleCodes.Qualifiant,
                IsActive = true,
                IsWildcard = false,
            });
        }

        if (!await db.StreamMasters.AnyAsync(s => s.StreamCode == "TCL"))
        {
            db.StreamMasters.Add(new StreamMaster
            {
                StreamCode = "TCL",
                LabelAr = "الجذع المشترك للآداب",
                CycleCode = CycleCodes.Qualifiant,
                IsActive = true,
                IsWildcard = false,
            });
        }

        // Former teacher -> Spécialiste (no orientation page); former viewer ->
        // Surveillant (orientation page kept). Usernames are preserved.
        UserAccount teacher = new()
        {
            Name = teacherUserName,
            FullName = teacherUserName,
            Email = $"{teacherUserName}@pencil2.test",
            PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
            Role = Roles.Specialiste,
            Disabled = false,
            MustChangePassword = false,
            CreatedAt = DateTime.UtcNow,
        };
        UserAccount viewer = new()
        {
            Name = viewerUserName,
            FullName = viewerUserName,
            Email = $"{viewerUserName}@pencil2.test",
            PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
            Role = Roles.Surveillant,
            Disabled = false,
            MustChangePassword = false,
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.AddRange(teacher, viewer);
        await db.SaveChangesAsync();

        if (!await db.Sections.AnyAsync(s =>
            s.SectionCode == Pencil2ServerTestFactory.CollegialSection
            && s.CycleCode == CycleCodes.Collegial
            && s.SchoolYear == _factory.HistoricalSchoolYear))
        {
            db.Sections.Add(new Section
            {
                SectionCode = Pencil2ServerTestFactory.CollegialSection,
                RawName = Pencil2ServerTestFactory.CollegialSection,
                NormalizedName = "1ac-1",
                CycleCode = CycleCodes.Collegial,
                LevelCode = "1AC",
                SchoolYear = _factory.HistoricalSchoolYear,
                IsActive = true,
            });
            await db.SaveChangesAsync();
        }

        Student underReviewStudent = new()
        {
            Code = underReviewCode,
            FullName = "تلميذ قيد المراجعة",
            NormalizedFullName = LookupNormalizer.Normalize("تلميذ قيد المراجعة"),
            Section = Pencil2ServerTestFactory.CollegialSection,
            Level = "1AC",
            SchoolYear = _factory.CurrentSchoolYear,
            CycleCode = CycleCodes.Collegial,
            Status = StudentStatus.Active,
            SchoolName = currentSchoolName,
        };
        Student inactiveStudent = new()
        {
            Code = inactiveCode,
            FullName = "تلميذ منقطع تجريبي",
            NormalizedFullName = LookupNormalizer.Normalize("تلميذ منقطع تجريبي"),
            Section = Pencil2ServerTestFactory.CollegialSection,
            Level = "1AC",
            SchoolYear = _factory.CurrentSchoolYear,
            CycleCode = CycleCodes.Collegial,
            Status = StudentStatus.Dropout,
            SchoolName = currentSchoolName,
        };
        Student historicalStudent = new()
        {
            Code = historicalCode,
            FullName = "تلميذ السنة السابقة",
            NormalizedFullName = LookupNormalizer.Normalize("تلميذ السنة السابقة"),
            Section = Pencil2ServerTestFactory.CollegialSection,
            Level = "1AC",
            SchoolYear = _factory.HistoricalSchoolYear,
            CycleCode = CycleCodes.Collegial,
            Status = StudentStatus.Active,
            SchoolName = currentSchoolName,
        };
        db.Students.AddRange(underReviewStudent, inactiveStudent, historicalStudent);
        await db.SaveChangesAsync();

        Student collegial1 = await db.Students.SingleAsync(s =>
            s.Code == Pencil2ServerTestFactory.CollegialStudent1Code
            && s.SchoolYear == _factory.CurrentSchoolYear);
        Student qualifiant1 = await db.Students.SingleAsync(s =>
            s.Code == Pencil2ServerTestFactory.QualifiantStudent1Code
            && s.SchoolYear == _factory.CurrentSchoolYear);

        StudentOrientation? existingCollegial1 = await db.StudentOrientations.SingleOrDefaultAsync(o =>
            o.StudentCode == collegial1.Code && o.SchoolYear == _factory.CurrentSchoolYear);
        if (existingCollegial1 is null)
        {
            db.StudentOrientations.Add(new StudentOrientation
            {
                StudentId = collegial1.Id,
                StudentCode = collegial1.Code,
                FullName = collegial1.FullName,
                Gender = "M",
                Section = collegial1.Section,
                Level = collegial1.Level,
                OriginStream = "3APIC",
                Choice1 = "TCL",
                Choice1Institution = currentSchoolName,
                AssignedStream = "TCS",
                ReceivingInstitution = externalSchoolName,
                DecisionStatus = OrientationDecisionStatus.Approved,
                DeviationReason = "استثناء مجلس التوجيه",
                Average = 15.75,
                RankNum = 2,
                Notes = "ملاحظة التوجيه التجريبية",
                SchoolYear = _factory.CurrentSchoolYear,
                CycleCode = CycleCodes.Collegial,
                ApprovedByUserId = _factory.PrincipalUserId,
                ApprovedByName = "المدير التجريبي",
                ApprovedAtUtc = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
            });
        }

        bool hasQualifiantOrientation = await db.StudentOrientations.AnyAsync(o =>
            o.StudentCode == qualifiant1.Code && o.SchoolYear == _factory.CurrentSchoolYear);
        if (!hasQualifiantOrientation)
        {
            db.StudentOrientations.Add(new StudentOrientation
            {
                StudentId = qualifiant1.Id,
                StudentCode = qualifiant1.Code,
                FullName = qualifiant1.FullName,
                Section = qualifiant1.Section,
                Level = qualifiant1.Level,
                OriginStream = "2BAC",
                Choice1 = "TCS",
                DecisionStatus = OrientationDecisionStatus.Approved,
                AssignedStream = "TCS",
                ReceivingInstitution = externalSchoolName,
                SchoolYear = _factory.CurrentSchoolYear,
                CycleCode = CycleCodes.Qualifiant,
            });
        }

        db.StudentOrientations.AddRange(
            new StudentOrientation
            {
                StudentId = underReviewStudent.Id,
                StudentCode = underReviewStudent.Code,
                FullName = underReviewStudent.FullName,
                Section = underReviewStudent.Section,
                Level = underReviewStudent.Level,
                OriginStream = "3APIC",
                Choice1 = "TCS",
                Choice1Institution = currentSchoolName,
                DecisionStatus = OrientationDecisionStatus.UnderReview,
                SchoolYear = _factory.CurrentSchoolYear,
                CycleCode = CycleCodes.Collegial,
            },
            new StudentOrientation
            {
                StudentId = historicalStudent.Id,
                StudentCode = historicalStudent.Code,
                FullName = historicalStudent.FullName,
                Section = historicalStudent.Section,
                Level = historicalStudent.Level,
                OriginStream = "3APIC",
                Choice1 = "TCL",
                AssignedStream = "TCL",
                ReceivingInstitution = currentSchoolName,
                DecisionStatus = OrientationDecisionStatus.Approved,
                SchoolYear = _factory.HistoricalSchoolYear,
                CycleCode = CycleCodes.Collegial,
            });

        if (!await db.ClassCouncilDecisions.AnyAsync(d =>
            d.StudentCode == collegial1.Code
            && d.SchoolYear == _factory.CurrentSchoolYear
            && d.CycleCode == CycleCodes.Collegial
            && d.IsCurrent))
        {
            var councilPayload = new ClassCouncilSnapshotPayload(
                _factory.CurrentSchoolYear,
                CycleCodes.Collegial,
                "2",
                collegial1.Code,
                collegial1.FullName,
                collegial1.Id,
                collegial1.Section ?? Pencil2ServerTestFactory.CollegialSection,
                collegial1.Level ?? "1AC",
                Revision: 1,
                RuleSetId: null,
                RuleRevision: null,
                Algorithm: null,
                ReferenceDate: null,
                ReferenceDateSource: null,
                ReferenceDateLabel: null,
                Term1Average: null,
                Term2Average: null,
                GeneralAverage: null,
                ClassRank: null,
                ClassCohortSize: 1,
                IsClassTie: false,
                LevelRank: null,
                LevelCohortSize: 1,
                IsLevelTie: false,
                Mention: null,
                Comment: null,
                PassingText: null,
                IsProvisional: false,
                MissingDataSummary: null,
                SuggestedDecisionCode: "PASS",
                SuggestedDecisionLabel: "ينتقل إلى الثانوي التأهيلي",
                DecisionCode: "PASS",
                DecisionLabel: "ينتقل إلى الثانوي التأهيلي",
                IsOverride: false,
                OverrideReason: null,
                CouncilNote: null,
                InputSnapshotHash: "synthetic-hash",
                History: []);
            (string snapshotJson, string snapshotHash) = ClassCouncilSnapshotPayload.SerializeAndHash(councilPayload);

            db.ClassCouncilDecisions.Add(new ClassCouncilDecision
            {
                StudentId = collegial1.Id,
                StudentCode = collegial1.Code,
                StudentName = collegial1.FullName,
                SectionCode = collegial1.Section ?? Pencil2ServerTestFactory.CollegialSection,
                LevelCode = collegial1.Level ?? "1AC",
                SchoolYear = _factory.CurrentSchoolYear,
                CycleCode = CycleCodes.Collegial,
                TermCode = "2",
                Revision = 1,
                IsCurrent = true,
                Status = ClassCouncilDecisionStatus.Approved,
                DecisionCode = "PASS",
                DecisionLabel = "ينتقل إلى الثانوي التأهيلي",
                InputSnapshotHash = "synthetic-hash",
                SnapshotJson = snapshotJson,
                SnapshotHash = snapshotHash,
                ApprovedByUserId = _factory.PrincipalUserId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ApprovedByName = Pencil2ServerTestFactory.PrincipalUserName,
                ApprovedAt = DateTime.UtcNow,
            });
        }

        await db.SaveChangesAsync();
        return new OrientationSeed(
            teacherUserName,
            viewerUserName,
            underReviewCode,
            inactiveCode,
            historicalCode,
            currentSchoolName,
            externalSchoolName);
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient http, string userName, string password)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(userName, password));
        response.EnsureSuccessStatusCode();
        LoginResponse? payload = await response.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        Assert.NotNull(payload);
        return payload;
    }

    private static HttpRequestMessage CreateAuthedRequest(
        string path,
        string token,
        string cycleCode,
        string schoolYear)
    {
        HttpRequestMessage req = new(HttpMethod.Get, path);
        req.Headers.Add(Pencil2HttpHeaders.SessionToken, token);
        req.Headers.Add(Pencil2HttpHeaders.CycleCode, cycleCode);
        req.Headers.Add(Pencil2HttpHeaders.SchoolYear, schoolYear);
        return req;
    }

    private sealed record OrientationSeed(
        string TeacherUserName,
        string ViewerUserName,
        string UnderReviewStudentCode,
        string InactiveCollegialCode,
        string HistoricalStudentCode,
        string CurrentSchoolName,
        string ExternalSchoolName);

}
