using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Server.Persistence;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class DraftAccessTests(Pencil2ServerTestFactory factory) : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly string _master = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private WebApplicationFactory<Program> Host() => factory.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("InputProtection:MasterKey", _master);
        builder.UseSetting("InputProtection:DeploymentId", Guid.NewGuid().ToString());
        builder.UseSetting("InputProtection:InstitutionId", Guid.NewGuid().ToString());
        builder.UseSetting("InputProtection:Enabled:grades-sheets", "true");
        builder.UseSetting("InputProtection:Enabled:students-movement", "true");
        builder.UseSetting("InputProtection:Enabled:absence-daily", "true");
        builder.UseSetting("InputProtection:Enabled:staff-daily-report", "true");
    });

    private async Task<Pencil2HttpPilotClient> LoginAsync(WebApplicationFactory<Program> host, string account)
    {
        var client = new Pencil2HttpPilotClient(host.CreateClient());
        await client.LoginAsync(new(account, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, factory.CurrentSchoolYear);
        return client;
    }

    private DraftTarget Daily => new("absence-daily", CycleCodes.Collegial, factory.CurrentSchoolYear,
        Pencil2ServerTestFactory.CollegialSection, Pencil2ServerTestFactory.GetValidAbsenceDate());

    [Fact]
    public async Task ReportNoteKeysAreLimitedToOneWritableDayAndStaffPermission()
    {
        using var host = Host();
        var director = await LoginAsync(host, Pencil2ServerTestFactory.PrincipalUserName);
        var specialist = await LoginAsync(host, Pencil2ServerTestFactory.SpecialisteUserName);
        var note = Daily with { Page = "staff-daily-report", Section = "new" };
        var access = await director.GetDraftAccessAsync(new(note));
        var other = note with { Date = new DateOnly(note.Date!.Value.Year, note.Date.Value.Month, note.Date.Value.Day == 1 ? 2 : 1) };
        Assert.NotEqual(access.Key, (await director.GetDraftAccessAsync(new(other))).Key);
        await Assert.ThrowsAsync<Pencil2ApiException>(() => specialist.GetDraftAccessAsync(new(note)));
        await Assert.ThrowsAsync<Pencil2ApiException>(() => director.GetDraftAccessAsync(new(note with { Section = "edit" })));
        await Assert.ThrowsAsync<Pencil2ApiException>(() => director.GetDraftAccessAsync(new(note with { Date = note.Date.Value.AddYears(-1) })));
    }

    [Fact]
    public async Task ConfirmedNoteReceiptCanBeCheckedAfterLoginWithoutCreatingAnotherNote()
    {
        using var host = Host();
        var director = await LoginAsync(host, Pencil2ServerTestFactory.PrincipalUserName);
        var note = Daily with { Page = "staff-daily-report", Section = "new" };
        var access = await director.GetDraftAccessAsync(new(note));
        var request = new DailyReportNoteSaveHttpRequest(note.Year, note.Date!.Value, "meeting", "10:30", "test", "note");
        string id = DraftOperationIds.Create(DraftOperationIds.DeriveKey(access.Key));
        var receipt = new DraftReceipt(id, OperationDigest.Compute("staff.daily-report.notes.create", note.Cycle, note.Year,
            JsonSerializer.Serialize(request, JsonSerializerOptions.Web)));
        using var http = host.CreateClient();
        var staff = new StaffOperationsClient(http)
        {
            SessionToken = director.SessionToken, ActiveCycleCode = note.Cycle, SelectedSchoolYear = note.Year,
        };
        await staff.SaveDailyReportNoteAsync(request, id);
        var next = await LoginAsync(host, Pencil2ServerTestFactory.PrincipalUserName);
        Assert.Equal(DraftOutcome.Applied, (await next.GetDraftAccessAsync(new(note, receipt))).Outcome);
        Assert.Equal(DraftOutcome.Unknown, (await next.GetDraftAccessAsync(new(note,
            receipt with { RequestHash = new string('0', 64) }))).Outcome);
    }

    [Fact]
    public async Task KeysRequireConfiguredDeploymentCurrentPermissionAndWritableDataSchoolYear()
    {
        using var host = Host();
        var director = await LoginAsync(host, Pencil2ServerTestFactory.PrincipalUserName);
        var specialist = await LoginAsync(host, Pencil2ServerTestFactory.SpecialisteUserName);
        var first = await director.GetDraftAccessAsync(new(Daily));
        var movement = await specialist.GetDraftAccessAsync(new(new("students-movement", Daily.Cycle, Daily.Year, "new")));
        Assert.NotEmpty(movement.Key);
        var other = await specialist.GetDraftAccessAsync(new(Daily));
        Assert.NotEqual(first.Key, other.Key);
        Assert.NotEqual(first.Key, (await director.GetDraftAccessAsync(new(Daily with { Section = "B" }))).Key);
        var grades = new DraftTarget("grades-sheets", Daily.Cycle, Daily.Year, Daily.Section, Subject: "Math", Semester: "1");
        await director.GetDraftAccessAsync(new(grades));
        await Assert.ThrowsAsync<Pencil2ApiException>(() => specialist.GetDraftAccessAsync(new(grades)));
        await Assert.ThrowsAsync<Pencil2ApiException>(() => director.GetDraftAccessAsync(new(Daily with { Cycle = CycleCodes.Qualifiant })));
        director.SetDestination(Daily.Cycle, factory.HistoricalSchoolYear);
        await Assert.ThrowsAsync<Pencil2ApiException>(() => director.GetDraftAccessAsync(new(grades with { Year = factory.HistoricalSchoolYear })));
        var disabled = await LoginAsync(factory, Pencil2ServerTestFactory.PrincipalUserName);
        await Assert.ThrowsAsync<Pencil2ApiException>(() => disabled.GetDraftAccessAsync(new(Daily)));
    }

    [Fact]
    public async Task NewSessionCanCheckCommittedAbsenceDayWithoutReplayingOrClaimingAnotherOperation()
    {
        using var host = Host();
        var client = await LoginAsync(host, Pencil2ServerTestFactory.GuardianUserName);
        var original = await client.GetDraftAccessAsync(new(Daily));
        var body = new SaveDailyAbsencesRequest(Daily.Year, Daily.Section, Daily.Date!.Value,
            [new(Pencil2ServerTestFactory.CollegialStudent1Code, AbsenceTypeText.Unjustified, 1, false, "8-9")],
            [], [], CycleCode: Daily.Cycle);
        string id = DraftOperationIds.Create(DraftOperationIds.DeriveKey(original.Key));
        var receipt = new DraftReceipt(id, OperationDigest.Compute("absences.daily-save", Daily.Cycle, Daily.Year,
            JsonSerializer.Serialize(body, JsonSerializerOptions.Web)));
        Assert.Equal(DraftOutcome.Unknown, (await client.GetDraftAccessAsync(new(Daily, receipt))).Outcome);
        await client.SaveDailyAbsencesAsync(body, id);
        var next = await LoginAsync(host, Pencil2ServerTestFactory.GuardianUserName);
        var check = await next.GetDraftAccessAsync(new(Daily, receipt));
        Assert.Equal(original.Key, check.Key);
        Assert.Equal(DraftOutcome.Applied, check.Outcome);
        Assert.Equal(DraftOutcome.Unknown, (await next.GetDraftAccessAsync(
            new(Daily with { Section = "B" }, receipt))).Outcome);
        var other = await LoginAsync(host, Pencil2ServerTestFactory.SupervisorUserName);
        Assert.Equal(DraftOutcome.Unknown, (await other.GetDraftAccessAsync(new(Daily, receipt))).Outcome);
        Assert.Equal(DraftOutcome.Unknown, (await next.GetDraftAccessAsync(
            new(Daily, receipt with { RequestHash = new string('0', 64) }))).Outcome);
        await using var db = host.Services.GetRequiredService<IDbContextFactory<ServerOperationalDbContext>>().CreateDbContext();
        Assert.Equal(1, await db.IdempotencyOutcomes.CountAsync(row => row.OperationId == id));
    }
}
