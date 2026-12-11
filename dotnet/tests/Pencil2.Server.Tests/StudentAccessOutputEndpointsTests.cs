using System.Net;
using Microsoft.EntityFrameworkCore;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class StudentAccessOutputEndpointsTests(Pencil2ServerTestFactory factory) : IClassFixture<Pencil2ServerTestFactory>
{
    [Fact]
    public async Task RecordsOnlyOutputMetadataAndReplaysWithoutWritingATwofoldAudit()
    {
        string year = factory.CurrentSchoolYear;
        StudentAccessOutputNotice[] notices = [new(year, CycleCodes.Collegial, 3, "xlsx")];
        using HttpClient http = factory.CreateClient();
        var principal = new Pencil2HttpPilotClient(http);
        await principal.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        principal.SetDestination(CycleCodes.Collegial, year);
        string id = Guid.NewGuid().ToString();
        Assert.True(await principal.RecordStudentAccessOutputAsync(notices, id));
        Assert.True(await principal.RecordStudentAccessOutputAsync(notices, id));

        await using Pencil2DbContext db = factory.CreateUnguardedDbContext();
        var entry = await db.AuditLog.SingleAsync(audit => audit.EntityType == EfStudentAccessOutputAudit.EntityTypeName);
        Assert.Equal(factory.PrincipalUserId, entry.ActorUserId);
        Assert.Equal($$"""{"count":3,"cycleCode":"{{CycleCodes.Collegial}}","format":"xlsx","schoolYear":"{{year}}"}""", entry.AfterJson);

        using HttpClient supervisorHttp = factory.CreateClient();
        var supervisor = new Pencil2HttpPilotClient(supervisorHttp);
        await supervisor.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));
        supervisor.SetDestination(CycleCodes.Collegial, year);
        Pencil2ApiException forbidden = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => supervisor.RecordStudentAccessOutputAsync(notices, Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}
