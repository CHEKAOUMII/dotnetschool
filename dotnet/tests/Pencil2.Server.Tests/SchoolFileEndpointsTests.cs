using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class SchoolFileEndpointsTests(Pencil2ServerTestFactory factory) : IClassFixture<Pencil2ServerTestFactory>
{
    [Fact]
    public async Task ArrivalTransferAndFileRequestRoundTripWithScopeAndReplay()
    {
        string year = factory.CurrentSchoolYear;
        DateOnly date = DateOnly.FromDateTime(DateTime.UtcNow);
        int transferId;
        await using (Pencil2DbContext db = factory.CreateUnguardedDbContext())
        {
            var row = new StudentTransfer
            {
                StudentCode = Pencil2ServerTestFactory.CollegialStudent1Code, GivenName = "تلميذ", FamilyName = "اصطناعي",
                Direction = MovementType.Arrival, TransferDate = date, SchoolYear = year,
                CycleCode = CycleCodes.Collegial, OriginSchool = "مؤسسة اختبار",
            };
            db.StudentTransfers.Add(row);
            await db.SaveChangesAsync();
            transferId = row.Id;
        }

        using HttpClient http = factory.CreateClient();
        var client = new Pencil2HttpPilotClient(http);
        await client.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);

        Assert.Equal(transferId, Assert.Single(await client.GetStudentTransfersAsync(year, MovementType.Arrival)).Transfer.Id);
        Assert.Empty(await client.GetStudentTransfersAsync(year, MovementType.Departure));
        Assert.True(await client.SaveStudentTransferDocumentsAsync(new(year, MovementType.Arrival, transferId,
            new("TEST-CERT", date, string.Empty, null)), Guid.NewGuid().ToString()));
        Assert.Equal("TEST-CERT", Assert.Single(await client.GetStudentTransfersAsync(year, MovementType.Arrival)).Transfer.CertificateNumber);

        var request = new SchoolFileLetterRequest(year, MovementType.Arrival, [transferId], "TEST-REF", date, false);
        string operationId = Guid.NewGuid().ToString();
        Guid batchId = await client.PrepareSchoolFileAsync(request, operationId);
        Assert.Equal(batchId, await client.PrepareSchoolFileAsync(request, operationId));
        SchoolFileLetter letter = Assert.Single((await client.GetSchoolFileRegisterAsync(year, MovementType.Arrival)).Letters);
        Assert.Equal(batchId, letter.BatchId);
        Assert.True(await client.DispatchSchoolFileAsync(new(year, MovementType.Arrival, batchId, "TEST-DISPATCH", date), Guid.NewGuid().ToString()));
        Assert.True(await client.ReceiveSchoolFileAsync(new(year, letter.Id, "TEST-RECEIPT", date), Guid.NewGuid().ToString()));
        letter = Assert.Single((await client.GetSchoolFileRegisterAsync(year, MovementType.Arrival)).Letters);
        Assert.Equal(date, letter.ReceivedOn);
        Assert.Empty((await client.GetSchoolFileRegisterAsync(year, MovementType.Departure)).Letters);

        client.SetDestination(CycleCodes.Qualifiant, year);
        Assert.Empty(await client.GetStudentTransfersAsync(year, MovementType.Arrival));
        Assert.Empty((await client.GetSchoolFileRegisterAsync(year, MovementType.Arrival)).Letters);
    }
}
