using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests;

public sealed class GradeCorrectionReplayPostgreSqlTests(
    Phase2PostgreSqlAcceptanceFixture fixture, ITestOutputHelper output)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    private const string OperationId = CorrespondenceReplayPostgreSqlTests.FailedSaveOperationId;
    private const string Cycle = CycleCodes.Collegial;
    private const string SectionCode = Pencil2ServerTestFactory.CollegialSection;
    private const string SubjectCode = "SYNTHETIC-MATH";
    private const string Reason = "Synthetic historical grade correction";
    private const double CorrectedMark = 16.5;

    [PostgreSql19Fact]
    public async Task ResolveTeacherRollsBackAndReplaysTheOriginalResolvedRows()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        string year = session.CurrentSchoolYear;
        using var http = session.CreateHttpClient(null);
        var scope = await SignInAsync(http, year);
        var client = new GradeStoreHttpClient(http);
        var seed = await SeedAsync(session, year, "resolve");
        var request = new ResolveGradeTeacherRequest(year, Cycle, seed.Grade.TeacherName!,
            seed.Grade.Subject, SectionCode, seed.Teacher.Id, seed.Teacher.FullName);
        const string route = "grades.store.resolve-teacher";

        var before = await ReadStateAsync(session, seed);
        await AssertOutcomeFaultRollsBackAsync(session, seed, route, before,
            () => client.ResolveTeacherAsync(request, OperationId, scope));

        var saved = await client.ResolveTeacherAsync(request, OperationId, scope);
        var committed = await ReadStateAsync(session, seed);
        Assert.Equal(Json(committed.Grade), Json(Assert.Single(saved)));
        AssertCommitted(before, committed, seed, session.PrincipalUserId, reason: null,
            grade => SetResolvedTeacher(grade, seed.Teacher));

        await using var secondHost = fixture.CreateSecondHost();
        using var secondHttp = secondHost.CreateClient();
        var replay = await new GradeStoreHttpClient(secondHttp).ResolveTeacherAsync(request, OperationId, scope);
        Assert.Equal(Json(saved), Json(replay));
        await CorrespondenceReplayPostgreSqlTests.AssertOutcomeAsync(session, OperationId, route, saved);
        AssertUnchanged(committed, await ReadStateAsync(session, seed));
        output.WriteLine($"{route}: HTTP 400 rolled back grade and audit; retry and replay returned grade {seed.Grade.Id}.");
    }

    [PostgreSql19Fact]
    public async Task CorrectMarkRestoresTheTokenOnRollbackAndReplaysTheCommittedResult()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        string year = HistoricalYear(session);
        using var http = session.CreateHttpClient(null);
        var scope = await SignInAsync(http, year);
        var client = new GradeStoreHttpClient(http);
        var seed = await SeedAsync(session, year, "mark");
        var snapshot = await client.GetCorrectionSnapshotAsync(seed.Grade.Id, year, scope);
        var request = new GradeCorrectionRequest(snapshot.GradeId, year, Cycle, snapshot.StudentCode,
            snapshot.Subject, snapshot.SubjectCode, snapshot.Assessment, snapshot.Semester, snapshot.Section,
            snapshot.Grade, snapshot.Absence, snapshot.UpdatedAt, CorrectedMark, null, Reason, snapshot.StateHash);
        var envelope = await PrepareAsync(client, scope, GradeCorrection.For(request, Cycle));
        var command = new GradeCorrectionHttpRequest(request, envelope);

        await AssertCorrectionAsync(session, seed, "grades.store.correct",
            (gradeClient, id) => gradeClient.CorrectAsync(command, id, scope),
            grade => grade.Grade = CorrectedMark);
    }

    [PostgreSql19Fact]
    public async Task CorrectTeacherRestoresTheTokenOnRollbackAndReplaysTheCommittedResult()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        string year = HistoricalYear(session);
        using var http = session.CreateHttpClient(null);
        var scope = await SignInAsync(http, year);
        var client = new GradeStoreHttpClient(http);
        var seed = await SeedAsync(session, year, "teacher");
        var snapshot = await client.GetTeacherCorrectionSnapshotAsync(seed.Grade.Id, year, scope);
        var target = Assert.Single(await client.ListEligibleTeachersAsync(year, scope),
            teacher => teacher.TeacherId == seed.Teacher.Id);
        var reviewed = new ReviewedTeacherTarget(target.TeacherId, target.FullName, year, true,
            target.AffiliationId, target.CycleCode, true);
        var request = new GradeTeacherCorrectionRequest(snapshot.GradeId, year, Cycle, snapshot.StudentCode,
            snapshot.Subject, snapshot.SubjectCode, snapshot.Assessment, snapshot.Semester, snapshot.Section,
            snapshot.TeacherId, snapshot.TeacherName, snapshot.TeacherResolution, snapshot.UpdatedAt,
            target.TeacherId, target.FullName, reviewed, Reason, snapshot.StateHash);
        var envelope = await PrepareAsync(client, scope, GradeTeacherCorrection.For(request, Cycle));
        var command = new GradeTeacherCorrectionHttpRequest(request, envelope);

        await AssertCorrectionAsync(session, seed, "grades.store.teacher-correct",
            (gradeClient, id) => gradeClient.CorrectTeacherAsync(command, id, scope),
            grade => SetResolvedTeacher(grade, seed.Teacher));
    }

    private async Task AssertCorrectionAsync(
        Phase2AcceptanceSession session, GradeSeed seed, string route,
        Func<GradeStoreHttpClient, string, Task<GradeStoreMutationResponse>> send, Action<GradeRecord> apply)
    {
        using var http = session.CreateHttpClient(null);
        var client = new GradeStoreHttpClient(http);
        var before = await ReadStateAsync(session, seed);
        await AssertOutcomeFaultRollsBackAsync(session, seed, route, before, () => send(client, OperationId));

        // Retrying the original envelope on the original host requires its nonce to be pending again.
        var saved = await send(client, OperationId);
        Assert.True(saved.Success);
        var committed = await ReadStateAsync(session, seed);
        AssertCommitted(before, committed, seed, session.PrincipalUserId, Reason, apply);

        await using var secondHost = fixture.CreateSecondHost();
        using var secondHttp = secondHost.CreateClient();
        Assert.Equal(saved, await send(new GradeStoreHttpClient(secondHttp), OperationId));
        await CorrespondenceReplayPostgreSqlTests.AssertOutcomeAsync(session, OperationId, route, saved);

        var usedToken = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => send(client, Guid.NewGuid().ToString("N")));
        Assert.Equal("CORRECTION_TOKEN_REPLAYED", usedToken.ErrorCode);
        AssertUnchanged(committed, await ReadStateAsync(session, seed));
        output.WriteLine($"{route}: HTTP 400 rolled back grade and audit; original token retried successfully, "
            + "a second host replayed the outcome, and a fresh operation could no longer use the token.");
    }

    private static async Task AssertOutcomeFaultRollsBackAsync(
        Phase2AcceptanceSession session, GradeSeed seed, string route, GradeState before, Func<Task> send)
    {
        await CorrespondenceReplayPostgreSqlTests.SetOutcomeFailureAsync(session, enabled: true);
        try
        {
            var error = await Assert.ThrowsAsync<Pencil2ApiException>(send);
            Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
            Assert.Equal("DB_INVALID_DATA", error.ErrorCode);
            AssertUnchanged(before, await ReadStateAsync(session, seed));
            await using var operational = session.CreateOperationalDbContext();
            Assert.False(await operational.IdempotencyOutcomes.AnyAsync(
                row => row.RouteKey == route && row.OperationId == OperationId));
        }
        finally
        {
            await CorrespondenceReplayPostgreSqlTests.SetOutcomeFailureAsync(session, enabled: false);
        }
    }

    private static void AssertCommitted(GradeState before, GradeState committed, GradeSeed seed, long actor,
        string? reason, Action<GradeRecord> apply)
    {
        // Compare the full row, permitting only the requested edit and the update stamp.
        var expected = JsonSerializer.Deserialize<GradeRecord>(Json(before.Grade))!;
        apply(expected);
        expected.UpdatedAt = committed.Grade.UpdatedAt;
        Assert.Equal(Json(expected), Json(committed.Grade));
        Assert.Equal(Json(before.Sibling), Json(committed.Sibling));
        Assert.Equal(before.Audits.Select(Json), committed.Audits.Take(before.Audits.Length).Select(Json));
        var audit = Assert.Single(committed.Audits.Skip(before.Audits.Length));
        Assert.Equal(seed.Grade.Id.ToString(CultureInfo.InvariantCulture), audit.EntityId);
        Assert.Equal(actor, audit.ActorUserId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(AuditAction.Updated, audit.Action);
        Assert.Equal(reason, audit.Reason);
        Assert.NotNull(audit.BeforeJson);
        Assert.NotNull(audit.AfterJson);
        Assert.NotEqual(audit.BeforeJson, audit.AfterJson);
    }

    private static void AssertUnchanged(GradeState expected, GradeState actual)
    {
        Assert.Equal(Json(expected.Grade), Json(actual.Grade));
        Assert.Equal(Json(expected.Sibling), Json(actual.Sibling));
        Assert.Equal(expected.Audits.Select(Json), actual.Audits.Select(Json));
    }

    private static async Task<GradeState> ReadStateAsync(Phase2AcceptanceSession session, GradeSeed seed)
    {
        await using var db = session.CreateDbContext();
        var rows = await db.Grades.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.SchoolYear == seed.Grade.SchoolYear && row.CycleCode == Cycle
                && row.StudentCode == seed.Grade.StudentCode).ToArrayAsync();
        Assert.Equal(2, rows.Length);
        string gradeId = seed.Grade.Id.ToString(CultureInfo.InvariantCulture);
        string siblingId = seed.Sibling.Id.ToString(CultureInfo.InvariantCulture);
        var audits = await db.AuditLog.AsNoTracking().Where(row => row.EntityType == nameof(GradeRecord)
                && (row.EntityId == gradeId || row.EntityId == siblingId))
            .OrderBy(row => row.Id).ToArrayAsync();
        return new GradeState(Assert.Single(rows, row => row.Id == seed.Grade.Id),
            Assert.Single(rows, row => row.Id == seed.Sibling.Id), audits);
    }

    private static async Task<GradeSeed> SeedAsync(Phase2AcceptanceSession session, string year, string scenario)
    {
        await using var fixtureDb = session.CreateDbContext();
        // Seed historical records directly while keeping the server's closed-year backstop active.
        var factory = Pencil2DbContextFactory.CreatePostgreSql(fixtureDb.Database.GetConnectionString()!);
        await using var db = factory.CreateDbContext();
        if (!await db.EducationSubjects.AnyAsync(row => row.SubjectCode == SubjectCode))
        {
            db.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = SubjectCode, LabelAr = "Synthetic Mathematics", IsActive = true,
            });
        }

        if (!await db.Sections.AnyAsync(row => row.SectionCode == SectionCode
            && row.CycleCode == Cycle && row.SchoolYear == year))
        {
            db.Sections.Add(new Section
            {
                SectionCode = SectionCode, RawName = SectionCode, NormalizedName = "1ac-1",
                SchoolYear = year, CycleCode = Cycle, LevelCode = "1AC", IsActive = true,
            });
        }

        var student = new Student
        {
            Code = $"STU-grade-{scenario}", FullName = "Synthetic grade student", Section = SectionCode,
            Level = "1AC", SchoolName = "Synthetic school", SchoolYear = year, CycleCode = Cycle,
            Status = StudentStatus.Active, RegistrationType = "new",
        };
        var teacher = new Teacher { FullName = $"Synthetic canonical {scenario}", SchoolYear = year, Active = true };
        db.Students.Add(student);
        db.Teachers.Add(teacher);
        await db.SaveChangesAsync();

        db.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
        {
            TeacherId = teacher.Id, SchoolYear = year, CycleCode = Cycle, IsActive = true,
        });
        var grade = NewGrade("EXAM_1", $"Synthetic legacy {scenario}");
        var sibling = NewGrade("EXAM_2", "Synthetic unrelated teacher");
        db.Grades.AddRange(grade, sibling);
        await db.SaveChangesAsync();
        return new GradeSeed(grade, sibling, teacher);

        GradeRecord NewGrade(string assessment, string teacherName) => new()
        {
            SchoolYear = year, CycleCode = Cycle, StudentId = student.Id, StudentCode = student.Code,
            Section = SectionCode, Subject = SubjectCode, SubjectCode = SubjectCode, Assessment = assessment,
            Semester = "1", Grade = 12.5, TeacherName = teacherName, TeacherResolution = "legacy_unresolved",
        };
    }

    private static void SetResolvedTeacher(GradeRecord grade, Teacher teacher)
    {
        grade.TeacherId = teacher.Id;
        grade.TeacherName = teacher.FullName;
        grade.TeacherResolution = GradeTeacherCorrection.ResolvedResolution;
    }

    private static async Task<GradeStoreCallScope> SignInAsync(HttpClient http, string year)
    {
        var pilot = new Pencil2HttpPilotClient(http);
        var login = await pilot.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        return new GradeStoreCallScope(login.SessionToken, Cycle, year, pilot.AppVersion);
    }

    private static async Task<ConfirmedCorrectionEnvelope> PrepareAsync(
        GradeStoreHttpClient client, GradeStoreCallScope scope, CorrectionOperation operation)
    {
        var prepared = await client.PrepareCorrectionAsync(new CorrectionPrepareRequest(
            operation.Name, operation.SchoolYear, operation.CycleCode, operation.Capability.Name,
            operation.Target.EntityType, operation.Target.EntityId, operation.Target.RelatedSection,
            operation.Target.InputDigest, operation.Target.SectionSpecified, Reason), scope);
        return new ConfirmedCorrectionEnvelope(prepared.Token, Reason);
    }

    private static string HistoricalYear(Phase2AcceptanceSession session) =>
        SchoolYearCalendar.GetPreviousYear(SchoolYearCalendar.GetPreviousYear(session.CurrentSchoolYear));

    private static string Json<T>(T value) => JsonSerializer.Serialize(value);

    private sealed record GradeSeed(GradeRecord Grade, GradeRecord Sibling, Teacher Teacher);
    private sealed record GradeState(GradeRecord Grade, GradeRecord Sibling, AuditLogEntry[] Audits);
}
