using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class TeacherAssignmentScopeAuthorizationTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task TeacherAndAssignmentReadsOnlyExposeTheActiveCycleAndYear()
    {
        ScopeFixture scope = await SeedAsync();
        Pencil2HttpPilotClient client = await LoginAsync(CycleCodes.Collegial);

        IReadOnlyList<Teacher> teachers = await client.ListTeachersRawAsync(_factory.CurrentSchoolYear);
        Teacher visibleTeacher = Assert.Single(teachers, teacher => teacher.Id == scope.CollegialTeacherId);
        Assert.Equal("إطار التدريس", visibleTeacher.Cadre);
        Assert.Equal("الدرجة الأولى", visibleTeacher.Grade);
        Assert.Equal(6, visibleTeacher.Echelon);
        Assert.Equal("2", visibleTeacher.Gender);
        Assert.Equal("فيزياء", visibleTeacher.SpecialtySubject);
        Assert.Equal(TeacherQuery.SourceMinistryFile, visibleTeacher.Source);
        Assert.DoesNotContain(teachers, teacher => teacher.Id == scope.QualifiantTeacherId);
        Assert.Null(await client.FindTeacherByIdAsync(scope.QualifiantTeacherId));

        IReadOnlyList<AssignmentReviewRow> assignments =
            await client.ListTeacherAssignmentsAsync(scope.CollegialTeacherId, _factory.CurrentSchoolYear);
        Assert.Single(assignments);
        Assert.Equal(scope.CollegialAssignmentId, assignments[0].Assignment.Id);
        Assert.Null(await client.FindAssignmentReviewAsync(scope.QualifiantAssignmentId));

        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        Assert.NotNull(await db.Teachers.IgnoreQueryFilters()
            .SingleAsync(teacher => teacher.Id == scope.QualifiantTeacherId));
        Assert.NotNull(await db.Set<TeacherTeachingAssignment>()
            .SingleAsync(assignment => assignment.Id == scope.QualifiantAssignmentId));
    }

    [Fact]
    public async Task AssignmentDecisionBindsActorAndTimestampOnTheServer()
    {
        ScopeFixture scope = await SeedAsync();
        using HttpClient http = _factory.CreateClient();
        Pencil2HttpPilotClient loginClient = new(http);
        LoginResponse login = await loginClient.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));

        DateTime before = DateTime.UtcNow.AddSeconds(-1);
        using HttpRequestMessage request = new(
            HttpMethod.Put,
            "/api/v1/teachers/manage/assignments/decision");
        request.Content = JsonContent.Create(new
        {
            Id = scope.CollegialAssignmentId,
            CycleCode = CycleCodes.Collegial,
            Confidence = AssignmentConfidence.Confirmed,
            DecisionSource = "client_supplied_source",
            DecidedByUserId = 2147483000,
            DecidedAt = "client_supplied_time",
            IsActive = false,
        });
        request.Headers.Add(Pencil2HttpHeaders.SessionToken, login.SessionToken);
        request.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
        request.Headers.Add(Pencil2HttpHeaders.SchoolYear, _factory.CurrentSchoolYear);
        request.Headers.Add(Pencil2HttpHeaders.OperationId, $"neon01-actor-{Guid.NewGuid():N}");
        request.Headers.Add(Pencil2HttpHeaders.AppVersion, "0.1.0");

        using HttpResponseMessage response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        await using Pencil2DbContext db = _factory.CreateDbContext();
        TeacherTeachingAssignment saved = await db.Set<TeacherTeachingAssignment>()
            .SingleAsync(assignment => assignment.Id == scope.CollegialAssignmentId);
        Assert.Equal(AssignmentDecisionSource.PrincipalDecision, saved.DecisionSource);
        Assert.Equal((int)_factory.PrincipalUserId, saved.DecidedByUserId);
        Assert.True(saved.IsActive);
        Assert.Equal(AssignmentConfidence.Confirmed, saved.Confidence);
        Assert.NotNull(saved.DecidedAt);
        Assert.NotEqual("client_supplied_time", saved.DecidedAt);
        Assert.True(DateTime.Parse(saved.DecidedAt!, null, DateTimeStyles.RoundtripKind) >= before);
    }

    [Fact]
    public async Task CrossCycleTeacherAndAssignmentWritesAreNotReachable()
    {
        ScopeFixture scope = await SeedAsync();
        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, _factory.CurrentSchoolYear);

        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            Teacher target = await db.Teachers.SingleAsync(
                teacher => teacher.Id == scope.QualifiantTeacherId);
            target.FullName = "client attempted cross-cycle rename";

            Pencil2ApiException updateError = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
                client.UpdateTeacherAsync(
                    new TeacherUpdateRequest(target),
                    $"neon01-teacher-write-{Guid.NewGuid():N}"));
            Assert.Equal(HttpStatusCode.NotFound, updateError.StatusCode);
        }

        Pencil2ApiException assignmentError = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.UpdateAssignmentDecisionAsync(
                new AssignmentUpdateDecisionRequest(
                    scope.QualifiantAssignmentId, AssignmentConfidence.Confirmed, CycleCodes.Qualifiant),
                $"neon01-assignment-write-{Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.NotFound, assignmentError.StatusCode);

        await using Pencil2DbContext verify = _factory.CreateDbContext();
        Teacher persistedTeacher = await verify.Teachers.SingleAsync(
            teacher => teacher.Id == scope.QualifiantTeacherId);
        TeacherTeachingAssignment persistedAssignment = await verify.Set<TeacherTeachingAssignment>()
            .SingleAsync(assignment => assignment.Id == scope.QualifiantAssignmentId);
        Assert.NotEqual("client attempted cross-cycle rename", persistedTeacher.FullName);
        Assert.Equal(AssignmentConfidence.ReviewRequired, persistedAssignment.Confidence);
    }

    [Fact]
    public async Task AffiliationMutationRecordsOneAuditThroughTheLegacyTwoCallClient()
    {
        ScopeFixture scope = await SeedAsync();
        Pencil2HttpPilotClient client = await LoginAsync(CycleCodes.Collegial);
        TeacherCycleAffiliation change = NewAffiliation(scope.CollegialTeacherId, CycleCodes.Collegial);
        change.Note = "Synthetic affiliation change";
        await using Pencil2DbContext db = _factory.CreateDbContext();
        int before = await db.AuditLog.CountAsync();

        await client.UpsertTeacherAffiliationAsync(change, Guid.NewGuid().ToString("N"));
        int afterMutation = await db.AuditLog.CountAsync();
        Assert.True(afterMutation > before);
        await client.AuditTeacherAffiliationAsync(new AffiliationAuditRequest(
            "manual_upsert", change.TeacherId, change.SchoolYear, "manual", [change.CycleCode]));
        Assert.Equal(afterMutation, await db.AuditLog.CountAsync());
    }

    [Fact]
    public async Task AssignmentSuggestionsUseTheActiveScopeAndKeepConfirmedRows()
    {
        ScopeFixture scope = await SeedAsync();
        string subjectCode = "SUB" + Guid.NewGuid().ToString("N")[..12];
        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            db.Set<EducationSubject>().Add(new EducationSubject
            {
                SubjectCode = subjectCode,
                LabelAr = "مادة الاقتراح",
                IsActive = true,
            });
            await db.SaveChangesAsync();
        }

        Pencil2HttpPilotClient client = await LoginAsync(CycleCodes.Collegial);
        await client.UpdateAssignmentDecisionAsync(
            new AssignmentUpdateDecisionRequest(
                scope.CollegialAssignmentId, AssignmentConfidence.Confirmed, CycleCodes.Collegial),
            $"suggest-confirm-{Guid.NewGuid():N}");

        await using Pencil2DbContext before = _factory.CreateDbContext();
        TeacherTeachingAssignment confirmed = await before.Set<TeacherTeachingAssignment>()
            .SingleAsync(row => row.Id == scope.CollegialAssignmentId);
        string? decidedAt = confirmed.DecidedAt;
        int? decidedBy = confirmed.DecidedByUserId;

        AssignmentAddSuggestionsResponse preserved = await client.AddAssignmentSuggestionsAsync(
            [
                new TeacherTeachingAssignment
                {
                    TeacherId = scope.CollegialTeacherId,
                    SchoolYear = "1990/1991",
                    CycleCode = CycleCodes.Qualifiant,
                    Source = "should-not-replace",
                    Confidence = AssignmentConfidence.Rejected,
                    DecisionSource = AssignmentDecisionSource.AdminDecision,
                    IsActive = false,
                },
            ],
            $"suggest-preserve-{Guid.NewGuid():N}");
        Assert.Equal(0, preserved.AddedCount);

        AssignmentAddSuggestionsResponse added = await client.AddAssignmentSuggestionsAsync(
            [
                Suggestion(scope.CollegialTeacherId, subjectCode, "first-file"),
                Suggestion(scope.CollegialTeacherId, subjectCode, "second-file"),
            ],
            $"suggest-add-{Guid.NewGuid():N}");
        Assert.Equal(1, added.AddedCount);

        AssignmentAddSuggestionsResponse repeat = await client.AddAssignmentSuggestionsAsync(
            [Suggestion(scope.CollegialTeacherId, subjectCode, "third-file")],
            $"suggest-repeat-{Guid.NewGuid():N}");
        Assert.Equal(0, repeat.AddedCount);

        Pencil2ApiException missing = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.AddAssignmentSuggestionsAsync(
                [Suggestion(scope.QualifiantTeacherId, subjectCode, "cross-cycle")],
                $"suggest-scope-{Guid.NewGuid():N}"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        await using Pencil2DbContext verify = _factory.CreateDbContext();
        TeacherTeachingAssignment stored = await verify.Set<TeacherTeachingAssignment>().SingleAsync(row =>
            row.TeacherId == scope.CollegialTeacherId && row.SubjectCode == subjectCode);
        Assert.Equal(_factory.CurrentSchoolYear, stored.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, stored.CycleCode);
        Assert.Equal("first-file", stored.Source);
        Assert.Equal(AssignmentConfidence.ReviewRequired, stored.Confidence);
        Assert.Equal(AssignmentDecisionSource.ImportSuggestion, stored.DecisionSource);
        Assert.True(stored.IsActive);

        TeacherTeachingAssignment unchanged = await verify.Set<TeacherTeachingAssignment>()
            .SingleAsync(row => row.Id == scope.CollegialAssignmentId);
        Assert.Equal(AssignmentConfidence.Confirmed, unchanged.Confidence);
        Assert.Equal(AssignmentDecisionSource.PrincipalDecision, unchanged.DecisionSource);
        Assert.Equal(decidedBy, unchanged.DecidedByUserId);
        Assert.Equal(decidedAt, unchanged.DecidedAt);
        Assert.Equal(1, await verify.Set<TeacherTeachingAssignment>().CountAsync(row =>
            row.TeacherId == scope.QualifiantTeacherId));
    }

    private static TeacherTeachingAssignment Suggestion(int teacherId, string subjectCode, string source) => new()
    {
        TeacherId = teacherId,
        SchoolYear = "1990/1991",
        CycleCode = CycleCodes.Qualifiant,
        SubjectCode = subjectCode,
        SubjectLabel = "تسمية العميل",
        Source = source,
        SourceFileName = "import.xlsx",
        Confidence = AssignmentConfidence.Confirmed,
        DecisionSource = AssignmentDecisionSource.AdminDecision,
        IsActive = false,
    };

    private async Task<ScopeFixture> SeedAsync()
    {
        Teacher collegial = NewTeacher(CycleCodes.Collegial);
        Teacher qualifiant = NewTeacher(CycleCodes.Qualifiant);
        await using Pencil2DbContext db = _factory.CreateDbContext();
        db.Teachers.AddRange(collegial, qualifiant);
        await db.SaveChangesAsync();

        db.TeacherCycleAffiliations.AddRange(
            NewAffiliation(collegial.Id, CycleCodes.Collegial),
            NewAffiliation(qualifiant.Id, CycleCodes.Qualifiant));

        TeacherTeachingAssignment collegialAssignment = NewAssignment(
            collegial.Id, CycleCodes.Collegial);
        TeacherTeachingAssignment qualifiantAssignment = NewAssignment(
            qualifiant.Id, CycleCodes.Qualifiant);
        db.Set<TeacherTeachingAssignment>().AddRange(collegialAssignment, qualifiantAssignment);
        await db.SaveChangesAsync();

        return new ScopeFixture(
            collegial.Id, qualifiant.Id, collegialAssignment.Id, qualifiantAssignment.Id);
    }

    private async Task<Pencil2HttpPilotClient> LoginAsync(string cycleCode)
    {
        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(cycleCode, _factory.CurrentSchoolYear);
        return client;
    }

    private Teacher NewTeacher(string cycleCode) => new()
    {
        SchoolYear = _factory.CurrentSchoolYear,
        FullName = $"NEON01-{cycleCode}-{Guid.NewGuid():N}",
        Ppr = Guid.NewGuid().ToString("N")[..10],
        Cadre = "إطار التدريس",
        Grade = "الدرجة الأولى",
        Echelon = 6,
        Gender = "2",
        SpecialtySubject = "فيزياء",
        Source = TeacherQuery.SourceMinistryFile,
        Active = true,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
    };

    private TeacherCycleAffiliation NewAffiliation(int teacherId, string cycleCode) => new()
    {
        TeacherId = teacherId,
        SchoolYear = _factory.CurrentSchoolYear,
        CycleCode = cycleCode,
        Source = AffiliationSource.Manual,
        IsActive = true,
    };

    private TeacherTeachingAssignment NewAssignment(int teacherId, string cycleCode) => new()
    {
        TeacherId = teacherId,
        SchoolYear = _factory.CurrentSchoolYear,
        CycleCode = cycleCode,
        Confidence = AssignmentConfidence.ReviewRequired,
        DecisionSource = AssignmentDecisionSource.ImportSuggestion,
        Source = "synthetic",
        IsActive = true,
    };

    private sealed record ScopeFixture(
        int CollegialTeacherId,
        int QualifiantTeacherId,
        int CollegialAssignmentId,
        int QualifiantAssignmentId);
}
