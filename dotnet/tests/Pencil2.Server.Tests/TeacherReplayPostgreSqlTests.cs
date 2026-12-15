using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;
using static Pencil2.Server.Tests.CorrespondenceReplayPostgreSqlTests;

namespace Pencil2.Server.Tests;

public sealed class TeacherReplayPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task ProfileAssignmentAndDeletionReceiptsProtectLaterChanges()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var client = new Pencil2HttpPilotClient(http);
        string year = session.CurrentSchoolYear;
        await client.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);
        async Task<int> Add(string name) => (await client.AddTeacherAsync(
            new Teacher { SchoolYear = year, FullName = name }, name)).Id;

        int id = await Add("Synthetic profile");
        await using var db = session.CreateDbContext();
        var profiles = db.Set<TeacherProfileDetails>().AsNoTracking().Where(x => x.TeacherId == id);
        Task<TeacherProfileDetailsSnapshot> Save() => client.SaveTeacherProfileDetailsAsync(
            new(id, year, new() { Notes = "Synthetic" }, [], [], ExpectAbsent: true), FailedSaveOperationId);
        await RejectOutcomeAsync(session, "teachers.profile.save", Save);
        Assert.False(await profiles.AnyAsync());
        var saved = await Save();
        Assert.Equal(saved.UpdatedAt, (await Save()).UpdatedAt);
        Assert.Equal("Synthetic", (await profiles.SingleAsync()).Notes);

        const string subject = "SYNTHETIC";
        db.Set<EducationSubject>().Add(new() { SubjectCode = subject, LabelAr = subject, IsActive = true });
        await db.SaveChangesAsync();
        var assignments = db.Set<TeacherTeachingAssignment>().AsNoTracking().Where(x => x.TeacherId == id);
        Task<AssignmentAddSuggestionsResponse> Suggest() => client.AddAssignmentSuggestionsAsync(
            [new() { TeacherId = id, SubjectCode = subject, Source = "Synthetic" }], FailedSaveOperationId);
        await RejectOutcomeAsync(session, "teachers.assignments.suggestions", Suggest);
        Assert.False(await assignments.AnyAsync());
        Assert.Equal(1, (await Suggest()).AddedCount);
        int assignmentId = (await assignments.SingleAsync()).Id;
        Task<bool> Confirm() => client.UpdateAssignmentDecisionAsync(
            new(assignmentId, AssignmentConfidence.Confirmed, CycleCodes.Collegial), FailedSaveOperationId);
        await RejectOutcomeAsync(session, "teachers.assignments.decision", Confirm);
        Assert.Equal(AssignmentConfidence.ReviewRequired, (await assignments.SingleAsync()).Confidence);
        Assert.True(await Confirm());
        var decision = await assignments.SingleAsync();
        Assert.Equal(AssignmentConfidence.Confirmed, decision.Confidence);
        Assert.True(await Confirm());
        Assert.Equal(1, (await Suggest()).AddedCount);
        Assert.Equal(decision.DecidedAt, (await assignments.SingleAsync()).DecidedAt);

        Task<bool> Delete() => client.SoftDeleteTeacherAsync(id, FailedSaveOperationId);
        await RejectOutcomeAsync(session, "teachers.delete", Delete);
        Assert.True(await db.Teachers.AnyAsync(x => x.Id == id));
        Assert.True(await Delete());
        Assert.True(await Delete());
        Assert.False(await db.Teachers.AnyAsync(x => x.Id == id));

        int second = await Add("Synthetic clear");
        Task<TeacherDeleteYearResponse> Clear() => client.SoftDeleteTeachersByYearAsync(year, FailedSaveOperationId);
        await RejectOutcomeAsync(session, "teachers.delete-year", Clear);
        Assert.True(await db.Teachers.AnyAsync(x => x.Id == second));
        var cleared = await Clear();
        Assert.False(await db.Teachers.AnyAsync(x => x.Id == second));
        int later = await Add("Synthetic later");
        Assert.Equal(cleared, await Clear());
        Assert.True(await db.Teachers.AnyAsync(x => x.Id == later));
    }
}
