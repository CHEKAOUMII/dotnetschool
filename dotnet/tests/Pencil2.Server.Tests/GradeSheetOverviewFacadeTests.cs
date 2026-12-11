using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class GradeSheetOverviewFacadeTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task ResultsWorkflowsUseTheSessionYearAndCycle()
    {
        await SeedGradesAsync();
        using HttpClient http = _factory.CreateClient();
        Pencil2HttpPilotClient client = new(http);
        await client.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        string year = _factory.CurrentSchoolYear;
        string section = Pencil2ServerTestFactory.CollegialSection;
        client.SetDestination(CycleCodes.Collegial, year);

        ContinuousAssessmentMarksCatalog catalog = await client.GetContinuousAssessmentCatalogAsync(year, section);
        Assert.Equal(section, Assert.Single(catalog.Sections).Key);
        ContinuousAssessmentFilterOption subject = Assert.Single(catalog.Subjects, option => option.Label == "الرياضيات");
        ContinuousAssessmentMarksSheet marks = await client.GetContinuousAssessmentSheetAsync(new(year, section, "1", subject.Key));
        ContinuousAssessmentMarksRow grade = Assert.Single(marks.Rows, row => row.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);
        Assert.Contains(grade.Cells, cell => cell.Mark == 16.5);
        Assert.DoesNotContain(marks.Rows, row => row.StudentCode == Pencil2ServerTestFactory.QualifiantStudent1Code);

        PeriodicGradeSheetDocumentData blankSheet = await client.BuildPeriodicGradeSheetAsync(new()
        {
            SchoolYear = year,
            CycleCode = CycleCodes.Collegial,
            Section = section,
            Semester = "1",
            ExamCount = 2,
        });
        Assert.Equal(2, blankSheet.ExamCount);
        Assert.Contains(blankSheet.Students, row => row.StudentCode == Pencil2ServerTestFactory.CollegialStudent2Code);
        Assert.DoesNotContain(blankSheet.Students, row => row.StudentCode == Pencil2ServerTestFactory.QualifiantStudent1Code);

        ClassResultsScreenResponse results = await client.GetClassResultsAsync(new(year, CycleCodes.Collegial, section));
        Assert.Contains(results.Rows, row => row.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);
        Assert.DoesNotContain(results.Rows, row => row.StudentCode == Pencil2ServerTestFactory.QualifiantStudent1Code);

        ExamPaperTrackingViewResult tracking = await client.GetExamPaperTrackingAsync(new(year, CycleCodes.Collegial, "1"));
        Assert.Equal(CycleCodes.Collegial, tracking.CycleCode);

        Pencil2ApiException wrongYear = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetContinuousAssessmentCatalogAsync(_factory.HistoricalSchoolYear, section));
        Assert.Equal("SESSION_SCHOOL_YEAR_MISMATCH", wrongYear.ErrorCode);
        Pencil2ApiException wrongCycle = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetClassResultsAsync(new(year, CycleCodes.Qualifiant)));
        Assert.Equal(HttpStatusCode.Forbidden, wrongCycle.StatusCode);
    }

    [Fact]
    public async Task ExamPaperReceiptCanBeRecordedReplayedAndCorrected()
    {
        await SeedGradesAsync();
        string year = _factory.CurrentSchoolYear;
        string section = Pencil2ServerTestFactory.CollegialSection;
        int assignmentId;
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            var teacher = new Teacher { SchoolYear = year, FullName = "أستاذ اصطناعي", Ppr = "SYN-0007" };
            var previous = await db.RuleSets.Where(set => set.SchoolYear == year).ToListAsync();
            int revision = previous.Select(set => set.Revision).DefaultIfEmpty(0).Max() + 1;
            var ruleSet = new RuleSet { SchoolYear = year, Revision = revision, Status = "draft" };
            db.Add(ruleSet);

            db.Add(teacher);
            await db.SaveChangesAsync();
            var assignment = new TeacherTeachingAssignment
            {
                TeacherId = teacher.Id, SchoolYear = year, CycleCode = CycleCodes.Collegial,
                Section = section, LevelCode = "1AC", SubjectCode = "math", SubjectLabel = "الرياضيات",
                Source = "manual", DecisionSource = AssignmentDecisionSource.PrincipalDecision,
                Confidence = AssignmentConfidence.Confirmed, IsActive = true,
            };
            db.Add(assignment);
            db.Add(new ExamCountRule
            {
                RuleSetId = ruleSet.Id, CycleCode = CycleCodes.Collegial, LevelCode = "1AC", SubjectCode = "math", ExamCount = 2,
            });
            await db.SaveChangesAsync();
            foreach (RuleSet active in previous.Where(set => set.Status == RuleSetStatuses.Active))
            {
                active.Status = RuleSetStatuses.Closed;
            }

            await db.SaveChangesAsync();
            ruleSet.Status = RuleSetStatuses.Active;
            await db.SaveChangesAsync();
            assignmentId = assignment.Id;
        }

        using HttpClient http = _factory.CreateClient();
        Pencil2HttpPilotClient client = new(http);
        await client.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);
        var request = new RecordExamPaperReceiptRequest(year, "1", section, "math", assignmentId, 1);
        string operationId = Guid.NewGuid().ToString();
        ExamPaperReceiptMutationResult recorded = await client.RecordExamPaperReceiptAsync(request, operationId);
        Assert.True(recorded.Ok, recorded.ErrorMessage);
        ExamPaperReceipt receipt = Assert.IsType<ExamPaperReceipt>(recorded.Receipt);
        Assert.Equal(ExamPaperReceiptStatus.Received, receipt.Status);
        Assert.Single(recorded.Events);
        ExamPaperReceiptMutationResult replay = await client.RecordExamPaperReceiptAsync(request, operationId);
        Assert.Equal(receipt.Id, replay.Receipt?.Id);
        Assert.Equal(Assert.Single(recorded.Events).Id, Assert.Single(replay.Events).Id);

        ExamPaperReceiptMutationResult corrected = await client.CorrectExamPaperReceiptAsync(
            new(receipt.Id, year, "1", section, "math", assignmentId, ExamPaperReceiptStatus.RevertedToPending,
                "تصحيح اصطناعي", receipt.UpdatedAt), Guid.NewGuid().ToString());
        Assert.True(corrected.Ok, corrected.ErrorMessage);
        Assert.Equal(ExamPaperReceiptStatus.RevertedToPending, corrected.Receipt?.Status);
        Assert.Equal(2, corrected.Events.Count);
    }

    [Fact]
    public async Task FullSchoolIdentityIsAvailableOnlyToRolesWithSchoolSettingsAccess()
    {
        await using (Pencil2DbContext db = _factory.CreateUnguardedDbContext())
        {
            db.SchoolIdentity.Add(new SchoolIdentityRow { Key = SchoolIdentityKeys.DirectorName, Value = "مدير مؤسسة اصطناعية" });
            await db.SaveChangesAsync();
        }

        using HttpClient principalHttp = _factory.CreateClient();
        Pencil2HttpPilotClient principal = new(principalHttp);
        await principal.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        principal.SetDestination(CycleCodes.Collegial, _factory.CurrentSchoolYear);
        SchoolIdentityResponse firstRead = await principal.GetSchoolIdentityAsync();
        Assert.Equal("مدير مؤسسة اصطناعية", firstRead.Identity.DirectorName);

        SchoolIdentitySaveCommand edit = new()
        {
            Country = firstRead.Identity.Country,
            Ministry = firstRead.Identity.Ministry,
            Academy = "أكاديمية الاختبار",
            Directorate = "مديرية الاختبار",
            SchoolName = "مؤسسة اصطناعية",
            SchoolCode = "TEST-0001",
            DirectorName = firstRead.Identity.DirectorName,
            DirectorTitle = firstRead.Identity.DirectorTitle,
            City = "مدينة الاختبار",
            Commune = string.Empty,
            FooterText = string.Empty,
            MinistryLogoBase64 = string.Empty,
            MinistryLogoScale = 100,
            LogoBase64 = string.Empty,
            LogoScale = 100,
            SealBase64 = string.Empty,
            SealScale = 100,
        };
        SchoolIdentityUpdateRequest request = new(firstRead.Revision, edit);
        SchoolIdentityResponse saved = await principal.SaveSchoolIdentityAsync(request, "synthetic-identity-save");
        Assert.Equal("مؤسسة اصطناعية", saved.Identity.SchoolName);
        Assert.NotEqual(firstRead.Revision, saved.Revision);
        Assert.Equal(saved, await principal.SaveSchoolIdentityAsync(request, "synthetic-identity-save"));
        Pencil2ApiException stale = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            principal.SaveSchoolIdentityAsync(request with { Change = edit with { SchoolName = "تعديل قديم" } }, "synthetic-stale-identity"));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(saved, await principal.GetSchoolIdentityAsync());

        using HttpClient supervisorHttp = _factory.CreateClient();
        Pencil2HttpPilotClient supervisor = new(supervisorHttp);
        await supervisor.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));
        Pencil2ApiException denied = await Assert.ThrowsAsync<Pencil2ApiException>(() => supervisor.GetSchoolIdentityAsync());
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task ScopeReturnsPresentFiltersAndBundlesTheSingleSectionSheet()
    {
        await SeedGradesAsync();
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http);

        using HttpRequestMessage scopeRequest = CreateAuthedRequest(
            HttpMethod.Get,
            $"/api/v1/grades/sheet-overview/scope?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage scopeResponse = await http.SendAsync(scopeRequest);
        Assert.Equal(HttpStatusCode.OK, scopeResponse.StatusCode);
        GradeSheetOverviewScopeResponse? scope = await scopeResponse.Content.ReadFromJsonAsync<GradeSheetOverviewScopeResponse>();
        Assert.NotNull(scope);
        Assert.Equal(CycleCodes.Collegial, scope.CycleCode);
        Assert.Equal(_factory.CurrentSchoolYear, scope.SchoolYear);
        GradeSheetSectionOptionDto section = Assert.Single(scope.Sections);
        Assert.Equal(Pencil2ServerTestFactory.CollegialSection, section.Code);
        Assert.Equal(2, section.StudentCount);
        Assert.Contains(scope.Subjects, subject => subject.Code == "MATH" && subject.Label == "الرياضيات" && subject.RecordedMarksCount == 1);
        Assert.Contains(scope.Subjects, subject => string.Equals(subject.Code, "physics", StringComparison.OrdinalIgnoreCase) && subject.RecordedMarksCount == 1);
        Assert.Equal([1, 2], scope.Semesters.Select(semester => semester.Semester).ToArray());
        Assert.NotNull(scope.DefaultSheet);
        Assert.Equal(1, scope.DefaultSheet.Semester);
        Assert.Equal(Pencil2ServerTestFactory.CollegialSection, scope.DefaultSheet.Section);
        Assert.Equal(2, scope.DefaultSheet.TotalStudents);
        Assert.Equal(1, scope.DefaultSheet.RecordedMarksCount);
        Assert.Contains(
            scope.DefaultSheet.Rows,
            row => row.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code && row.Score == 16.5 && row.SubjectName == "الرياضيات");
        Assert.DoesNotContain(scope.DefaultSheet.Rows, row => row.StudentCode == Pencil2ServerTestFactory.CollegialStudent2Code);

        using HttpRequestMessage sheetRequest = CreateAuthedRequest(
            HttpMethod.Get,
            $"/api/v1/grades/sheet-overview?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}&section={Uri.EscapeDataString(Pencil2ServerTestFactory.CollegialSection)}&semester=2&subject=physics",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage sheetResponse = await http.SendAsync(sheetRequest);
        Assert.Equal(HttpStatusCode.OK, sheetResponse.StatusCode);
        GradesSheetOverviewResponse? sheet = await sheetResponse.Content.ReadFromJsonAsync<GradesSheetOverviewResponse>();
        Assert.NotNull(sheet);
        GradeSheetRowDto physics = Assert.Single(sheet.Rows);
        Assert.Equal(Pencil2ServerTestFactory.CollegialStudent2Code, physics.StudentCode);
        Assert.Equal(12, physics.Score);

        using HttpRequestMessage otherCycleRequest = CreateAuthedRequest(
            HttpMethod.Get,
            $"/api/v1/grades/sheet-overview/scope?schoolYear={Uri.EscapeDataString(_factory.CurrentSchoolYear)}",
            login.SessionToken,
            CycleCodes.Qualifiant,
            _factory.CurrentSchoolYear);
        using HttpResponseMessage otherCycleResponse = await http.SendAsync(otherCycleRequest);
        GradeSheetOverviewScopeResponse? qualifiant = await otherCycleResponse.Content.ReadFromJsonAsync<GradeSheetOverviewScopeResponse>();
        Assert.NotNull(qualifiant);
        Assert.Equal(CycleCodes.Qualifiant, qualifiant.CycleCode);
        Assert.Equal(Pencil2ServerTestFactory.QualifiantSection, Assert.Single(qualifiant.Sections).Code);
        Assert.DoesNotContain(qualifiant.Sections, item => item.Code == Pencil2ServerTestFactory.CollegialSection);
        Assert.NotNull(qualifiant.DefaultSheet);
        Assert.Contains(qualifiant.DefaultSheet.Rows, row => row.StudentCode == Pencil2ServerTestFactory.QualifiantStudent1Code && row.Score == 10);
    }

    [Fact]
    public async Task ScopeRejectsAMissingYearAndDoesNotAcceptWrites()
    {
        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http);

        using HttpRequestMessage missingYear = new(HttpMethod.Get, "/api/v1/grades/sheet-overview/scope");
        missingYear.Headers.Add(Pencil2HttpHeaders.SessionToken, login.SessionToken);
        missingYear.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        using HttpResponseMessage missingYearResponse = await http.SendAsync(missingYear);
        Assert.Equal(HttpStatusCode.BadRequest, missingYearResponse.StatusCode);
        ApiErrorResponse? error = await missingYearResponse.Content.ReadFromJsonAsync<ApiErrorResponse>();
        Assert.NotNull(error);
        Assert.Equal("SCHOOL_YEAR_REQUIRED", error.Code);

        using HttpRequestMessage post = CreateAuthedRequest(
            HttpMethod.Post,
            "/api/v1/grades/sheet-overview",
            login.SessionToken,
            CycleCodes.Collegial,
            _factory.CurrentSchoolYear,
            new { schoolYear = _factory.CurrentSchoolYear });
        using HttpResponseMessage postResponse = await http.SendAsync(post);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, postResponse.StatusCode);
    }

    private async Task SeedGradesAsync()
    {
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        if (await db.Grades.AnyAsync(grade => grade.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code))
        {
            return;
        }

        await EnsureSubjectAsync(db, "math", "الرياضيات", "Mathématiques", 1);
        await EnsureSubjectAsync(db, "physics", "الفيزياء", "Physique", 2);
        await EnsureSubjectAsync(db, "ARABIC", "اللغة العربية", "Arabe", 3);
        await db.SaveChangesAsync();

        long collegialStudentId = await db.Students
            .Where(student => student.Code == Pencil2ServerTestFactory.CollegialStudent1Code)
            .Select(student => student.Id)
            .SingleAsync();
        long secondStudentId = await db.Students
            .Where(student => student.Code == Pencil2ServerTestFactory.CollegialStudent2Code)
            .Select(student => student.Id)
            .SingleAsync();
        long qualifiantStudentId = await db.Students
            .Where(student => student.Code == Pencil2ServerTestFactory.QualifiantStudent1Code)
            .Select(student => student.Id)
            .SingleAsync();

        db.Grades.AddRange(
            new GradeRecord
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
            },
            new GradeRecord
            {
                StudentId = (int)secondStudentId,
                StudentCode = Pencil2ServerTestFactory.CollegialStudent2Code,
                SchoolYear = _factory.CurrentSchoolYear,
                CycleCode = CycleCodes.Collegial,
                Section = Pencil2ServerTestFactory.CollegialSection,
                Subject = "physics",
                SubjectCode = "physics",
                Semester = "S2",
                Assessment = "c2",
                Grade = 12,
            },
            new GradeRecord
            {
                StudentId = (int)qualifiantStudentId,
                StudentCode = Pencil2ServerTestFactory.QualifiantStudent1Code,
                SchoolYear = _factory.CurrentSchoolYear,
                CycleCode = CycleCodes.Qualifiant,
                Section = Pencil2ServerTestFactory.QualifiantSection,
                Subject = "ARABIC",
                SubjectCode = "ARABIC",
                Semester = "1",
                Assessment = "c1",
                Grade = 10,
            });
        await db.SaveChangesAsync();
    }

    private static async Task EnsureSubjectAsync(
        Pencil2DbContext db,
        string code,
        string labelAr,
        string labelFr,
        int sortOrder)
    {
        if (await db.EducationSubjects.AnyAsync(subject => subject.SubjectCode == code))
        {
            return;
        }

        db.EducationSubjects.Add(new EducationSubject
        {
            SubjectCode = code,
            LabelAr = labelAr,
            LabelFr = labelFr,
            SortOrder = sortOrder,
            IsActive = true,
        });
    }

    private static async Task<LoginResponse> LoginAsync(HttpClient http)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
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
        HttpRequestMessage request = new(method, path);
        request.Headers.Add(Pencil2HttpHeaders.SessionToken, token);
        request.Headers.Add(Pencil2HttpHeaders.CycleCode, cycleCode);
        request.Headers.Add(Pencil2HttpHeaders.SchoolYear, schoolYear);
        if (jsonBody is not null)
        {
            request.Content = JsonContent.Create(jsonBody);
        }

        return request;
    }
}
