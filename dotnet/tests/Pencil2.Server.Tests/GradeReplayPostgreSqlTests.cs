using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Xunit;
using static Pencil2.Server.Tests.CorrespondenceReplayPostgreSqlTests;

namespace Pencil2.Server.Tests;

public sealed class GradeReplayPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task ReplayingDepartedStatusCannotReverseReactivation()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var login = await SignInAsync(http);
        var scope = new PilotImportCallScope(login.SessionToken, CycleCodes.Collegial, session.CurrentSchoolYear, "0.2.0");
        var imports = new ImportCenterPilotClient(http);
        await using var db = session.CreateDbContext();
        var rows = db.Students.AsNoTracking().Where(x => x.Code == Pencil2ServerTestFactory.CollegialStudent2Code);
        int id = (await rows.SingleAsync()).Id;
        Task<ImportDepartedStatusResponse> Change(string status, string operation) =>
            imports.UpdateDepartedStatusAsync(new(session.CurrentSchoolYear, [new(id, status)]), operation, scope);
        Task<ImportDepartedStatusResponse> Depart() => Change(StudentStatusCodes.Dropout, FailedSaveOperationId);
        await RejectOutcomeAsync(session, "imports.departed-status", Depart);
        Assert.Equal(StudentStatus.Active, (await rows.SingleAsync()).Status);
        Assert.Equal(1, (await Depart()).UpdatedCount);
        Assert.Equal(StudentStatus.Dropout, (await rows.SingleAsync()).Status);
        await Change(StudentStatusCodes.Active, "reactivate");
        Assert.Equal(1, (await Depart()).UpdatedCount);
        Assert.Equal(StudentStatus.Active, (await rows.SingleAsync()).Status);
    }

    [PostgreSql19Fact]
    public async Task GradeBatchAndReassignmentAreAtomicAndReplayTheSameIds()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        string year = session.CurrentSchoolYear;
        var pilot = new Pencil2HttpPilotClient(http);
        var login = await pilot.LoginAsync(new(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        pilot.SetDestination(CycleCodes.Collegial, year);
        var scope = new GradeStoreCallScope(login.SessionToken, CycleCodes.Collegial, year, "0.2.0");
        var client = new GradeStoreHttpClient(http);
        await using var db = session.CreateDbContext();
        db.EducationSubjects.Add(new EducationSubject { SubjectCode = "batch", LabelAr = "Batch", IsActive = true });
        await db.SaveChangesAsync();
        async Task<int> Add(string name) => (await pilot.AddTeacherAsync(new Teacher { SchoolYear = year, FullName = name }, name)).Id;
        int first = await Add("Original");
        int second = await Add("Replacement");
        GradeRecord[] marks = [Grade(year, "c3", 10), Grade(year, "c4", 12)];
        foreach (var mark in marks)
        {
            mark.SubjectCode = mark.Subject = "batch";
            mark.TeacherId = first;
            mark.TeacherName = "Original";
        }
        var rows = db.Grades.AsNoTracking().Where(x => x.SubjectCode == "batch").OrderBy(x => x.Id);
        Task<GradeStoreSaveManyResponse> Save() => client.SaveManyWithResultsAsync(marks, FailedSaveOperationId, scope);
        await RejectOutcomeAsync(session, "grades.store.save-many", Save);
        Assert.False(await rows.AnyAsync());
        var saved = await Save();
        await AssertOutcomeAsync(session, FailedSaveOperationId, "grades.store.save-many", saved);
        int[] ids = await rows.Select(x => x.Id).ToArrayAsync();
        Assert.Equal(2, ids.Length);
        var request = new ReassignGradeTeacherRequest(year, CycleCodes.Collegial, Pencil2ServerTestFactory.CollegialSection,
            "batch", ["1"], first, "Original", second, "Replacement", ExpectedGradeIds: ids);
        Task<ReassignGradeTeacherResult> Move() => client.ReassignTeacherAsync(request, FailedSaveOperationId, scope);
        await RejectOutcomeAsync(session, "grades.store.reassign-teacher", Move);
        Assert.All(await rows.ToListAsync(), x => Assert.Equal(first, x.TeacherId));
        Assert.Equal(ids, (await Move()).UpdatedGradeIds.Order());
        await Save();
        Assert.Equal(ids, (await Move()).UpdatedGradeIds.Order());
        var final = await rows.ToListAsync();
        Assert.Equal(ids, final.Select(x => x.Id));
        Assert.All(final, x => Assert.Equal(second, x.TeacherId));
        Assert.Equal(marks.Select(x => x.Grade).Order(), final.Select(x => x.Grade).Order());
    }

    [PostgreSql19Fact]
    public async Task GradeSaveAndDeleteRollBackWithOutcomeAndReplayPreservesNewerMark()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        await using (var seed = session.CreateDbContext())
        {
            seed.EducationSubjects.Add(new EducationSubject { SubjectCode = "math", LabelAr = "Mathematics", IsActive = true });
            await seed.SaveChangesAsync();
        }
        var login = await SignInAsync(http);
        var scope = new GradeStoreCallScope(login.SessionToken, CycleCodes.Collegial, session.CurrentSchoolYear, "0.2.0");
        var client = new GradeStoreHttpClient(http);
        var grade = Grade(session.CurrentSchoolYear, "c1", 15);
        Task<GradeStoreMutationResponse> Save() => client.SaveAsync(grade, FailedSaveOperationId, scope);

        await RejectOutcomeAsync(session, "grades.store.save", Save);
        Assert.Null(await ReadGradeAsync(session, "c1"));

        var saved = await Save();
        var original = Assert.IsType<GradeRecord>(await ReadGradeAsync(session, "c1"));
        await client.SaveAsync(Grade(session.CurrentSchoolYear, "c1", 18), Guid.NewGuid().ToString("N"), scope);
        Assert.Equal(saved, await Save());
        var newer = Assert.IsType<GradeRecord>(await ReadGradeAsync(session, "c1"));
        Assert.Equal(original.Id, newer.Id);
        Assert.Equal(18, newer.Grade);
        await AssertOutcomeAsync(session, FailedSaveOperationId, "grades.store.save", saved);

        Task<GradeStoreMutationResponse> Delete() =>
            client.DeleteAsync(newer.Id, session.CurrentSchoolYear, null, FailedSaveOperationId, scope);
        await RejectOutcomeAsync(session, "grades.store.delete", Delete);
        Assert.Equal(newer.Id, (await ReadGradeAsync(session, "c1"))?.Id);
        var deleted = await Delete();
        Assert.Equal(deleted, await Delete());
        Assert.Null(await ReadGradeAsync(session, "c1"));
        await AssertOutcomeAsync(session, FailedSaveOperationId, "grades.store.delete", deleted);
    }

    [PostgreSql19Fact]
    public async Task ImportUndoRollsBackWithOutcomeAndReplayLeavesSubsequentGradeAlone()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        await using (var seed = session.CreateDbContext())
        {
            seed.EducationSubjects.Add(new EducationSubject { SubjectCode = "physics", LabelAr = "Physics", IsActive = true });
            await seed.SaveChangesAsync();
        }
        var login = await SignInAsync(http);
        var importScope = new PilotImportCallScope(login.SessionToken, CycleCodes.Collegial, session.CurrentSchoolYear, "0.2.0");
        var gradeScope = new GradeStoreCallScope(login.SessionToken, CycleCodes.Collegial, session.CurrentSchoolYear, "0.2.0");
        var grades = new GradeStoreHttpClient(http);
        var imports = new ImportCenterPilotClient(http);
        var grade = Grade(session.CurrentSchoolYear, "c2", 15);
        int batchId;
        await using (var db = session.CreateDbContext())
        {
            grade.StudentId = await db.Students.Where(row => row.Code == grade.StudentCode).Select(row => row.Id).SingleAsync();
            var batch = new GradeImportBatch
            {
                SchoolYear = grade.SchoolYear, CycleCode = grade.CycleCode!, Section = grade.Section,
                SubjectCode = grade.SubjectCode!, Semester = grade.Semester, FileName = "synthetic.xlsx",
                ActorUserId = session.PrincipalUserId, CreatedAt = DateTime.UtcNow, Inserted = 1,
            };
            db.AddRange(grade, batch);
            await db.SaveChangesAsync();
            batchId = batch.Id;
            db.Add(new GradeImportChange
            {
                BatchId = batch.Id, GradeId = grade.Id, Action = GradeImportChangeActions.Insert, NewGrade = grade.Grade,
            });
            await db.SaveChangesAsync();
        }

        Task<GradeUndoResult> Undo() => imports.UndoGradeImportAsync(batchId, FailedSaveOperationId, importScope);
        await RejectOutcomeAsync(session, "imports.grades.undo", Undo);
        Assert.Equal(grade.Id, (await ReadGradeAsync(session, "c2"))?.Id);
        await using (var verify = session.CreateDbContext())
        {
            Assert.Null((await verify.Set<GradeImportBatch>().SingleAsync(row => row.Id == batchId)).UndoneAt);
        }

        var undone = await Undo();
        Assert.True(undone.Undone);
        Assert.Equal(1, undone.InsertedDeleted);
        Assert.Null(await ReadGradeAsync(session, "c2"));
        await grades.SaveAsync(Grade(session.CurrentSchoolYear, "c2", 19), Guid.NewGuid().ToString("N"), gradeScope);
        Assert.Equal(undone, await Undo());
        Assert.Equal(19, (await ReadGradeAsync(session, "c2"))?.Grade);
        await using var final = session.CreateDbContext();
        Assert.NotNull((await final.Set<GradeImportBatch>().SingleAsync(row => row.Id == batchId)).UndoneAt);
        Assert.Equal(grade.Id, (await final.Set<GradeImportChange>().SingleAsync(row => row.BatchId == batchId)).GradeId);
        await AssertOutcomeAsync(session, FailedSaveOperationId, "imports.grades.undo", undone);
    }

    private static Task<LoginResponse> SignInAsync(HttpClient http) => new Pencil2HttpPilotClient(http).LoginAsync(
        new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));

    private static GradeRecord Grade(string year, string assessment, double value) => new()
    {
        StudentCode = Pencil2ServerTestFactory.CollegialStudent1Code,
        SchoolYear = year,
        CycleCode = CycleCodes.Collegial,
        Section = Pencil2ServerTestFactory.CollegialSection,
        Subject = assessment == "c1" ? "math" : "physics",
        SubjectCode = assessment == "c1" ? "math" : "physics",
        Semester = "1",
        Assessment = assessment,
        Grade = value,
    };

    private static async Task<GradeRecord?> ReadGradeAsync(Phase2AcceptanceSession session, string assessment)
    {
        await using var db = session.CreateDbContext();
        return await db.Grades.SingleOrDefaultAsync(row => row.Assessment == assessment);
    }
}
