using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class SchoolFileCorrespondenceTests
{
    private const string Year = "2026/2027";
    private const string Cycle = "qualifiant";
    private static readonly DateOnly WrittenOn = new(2026, 9, 8);

    [Fact]
    public async Task LetterAuditUsesTheOwnersCycleAndMasksTheStudentIdentity()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        var owner = Transfer(MovementType.Arrival, "SAMPLE1", "Test school");
        await using (var context = db.Open())
        {
            context.StudentTransfers.Add(owner);
            await context.SaveChangesAsync();
        }

        await CreateService(db).PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [owner.Id], "TEST", WrittenOn, false));
        await using var read = db.Open();
        var letter = await read.AuditLog.SingleAsync(e => e.EntityType == nameof(SchoolFileLetter));
        var transfer = await read.AuditLog.SingleAsync(e => e.EntityType == nameof(StudentTransfer));
        Assert.Equal(Cycle, letter.CycleCode);
        Assert.Equal(Cycle, transfer.CycleCode);
        using var payload = JsonDocument.Parse(letter.AfterJson!);
        Assert.Equal("***", payload.RootElement.GetProperty(nameof(SchoolFileLetter.StudentCode)).GetString());
        Assert.Equal("***", payload.RootElement.GetProperty(nameof(SchoolFileLetter.StudentName)).GetString());
    }

    [Fact]
    public async Task GroupRequestTracksEachReceiptAndRetainsPreviousLettersOnRenewal()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        var first = Transfer(MovementType.Arrival, "T000000001", "المؤسسة الأولى");
        var second = Transfer(MovementType.Arrival, "T000000002", "المؤسسة الأولى");
        var third = Transfer(MovementType.Arrival, "T000000003", "المؤسسة الأخرى");
        var sameName = Transfer(MovementType.Arrival, "T000000005", "المؤسسة الأولى");
        sameName.OtherDirectorate = "مديرية أخرى";
        await using (var context = db.Open())
        {
            context.StudentTransfers.AddRange(first, second, third, sameName);
            await context.SaveChangesAsync();
        }
        var service = CreateService(db);
        var request = new SchoolFileLetterRequest(Year, MovementType.Arrival, [first.Id, second.Id], "REQ-01", WrittenOn, false);
        await Assert.ThrowsAsync<StudentValidationException>(() => service.PrepareAsync(request with { TransferIds = [first.Id, third.Id] }));
        await Assert.ThrowsAsync<StudentValidationException>(() => service.PrepareAsync(request with { TransferIds = [first.Id, sameName.Id] }));
        Guid batch = await service.PrepareAsync(request);
        await Assert.ThrowsAsync<StudentValidationException>(() => service.PrepareAsync(request));

        var register = await service.ListAsync(Year, MovementType.Arrival);
        Assert.Equal(4, register.Transfers.Count);
        Assert.Equal(2, register.Letters.Count);
        Assert.All(register.Letters, letter => Assert.Equal(batch, letter.BatchId));
        int firstLetter = register.Letters.Single(letter => letter.TransferId == first.Id).Id;
        int secondLetter = register.Letters.Single(letter => letter.TransferId == second.Id).Id;
        await Assert.ThrowsAsync<StudentValidationException>(() => service.RecordReceiptAsync(Year, firstLetter, null, WrittenOn));
        DateOnly sent = WrittenOn.AddDays(1);
        await service.RecordDispatchAsync(Year, MovementType.Arrival, batch, "OUT-09", sent);
        await service.RecordReceiptAsync(Year, firstLetter, "IN-03", sent.AddDays(1));
        await Assert.ThrowsAsync<StudentValidationException>(() => service.PrepareAsync(request with
        {
            TransferIds = [first.Id], Reference = "REQ-02", LetterDate = sent.AddDays(2), Renewal = true,
        }));
        Guid renewed = await service.PrepareAsync(request with
        {
            TransferIds = [second.Id], Reference = "REQ-03", LetterDate = sent.AddDays(2), Renewal = true,
        });
        await Assert.ThrowsAsync<StudentValidationException>(() => service.RecordReceiptAsync(Year, secondLetter, null, sent.AddDays(3)));

        var final = await service.ListAsync(Year, MovementType.Arrival);
        Assert.Equal(3, final.Letters.Count);
        Assert.Equal("IN-03", final.Letters.Single(letter => letter.Id == firstLetter).ReceiptReference);
        Assert.Equal("OUT-09", final.Letters.Single(letter => letter.Id == secondLetter).DispatchReference);
        Assert.Null(final.Letters.Single(letter => letter.BatchId == renewed).DispatchedOn);
    }

    [Fact]
    public async Task SendingUsesDeparturesAndRecordsTheIncomingRequestSeparately()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        var student = Transfer(MovementType.Departure, "T000000004", "مؤسسة الاستقبال");
        await using (var context = db.Open())
        {
            context.StudentTransfers.Add(student);
            await context.SaveChangesAsync();
        }
        var service = CreateService(db);
        var request = new SchoolFileLetterRequest(Year, MovementType.Departure, [student.Id], "SEND-04",
            WrittenOn, false, "EXT-01", WrittenOn.AddDays(-1));
        await Assert.ThrowsAsync<StudentValidationException>(() => service.PrepareAsync(request with { IncomingRequestDate = null }));
        await Assert.ThrowsAsync<StudentValidationException>(() => service.PrepareAsync(request with { Direction = MovementType.Arrival }));
        Guid batch = await service.PrepareAsync(request);
        await service.RecordDispatchAsync(Year, MovementType.Departure, batch, "OUT-05", WrittenOn.AddDays(1));

        var register = await service.ListAsync(Year, MovementType.Departure);
        var letter = Assert.Single(register.Letters);
        Assert.Equal("مؤسسة الاستقبال", letter.RecipientSchool);
        Assert.Equal("EXT-01", letter.IncomingRequestReference);
        Assert.Equal("OUT-05", letter.DispatchReference);
        Assert.Empty((await service.ListAsync(Year, MovementType.Arrival)).Letters);
        Assert.Empty((await service.ListAsync("2025/2026", MovementType.Departure)).Letters);
    }

    private static SchoolFileCorrespondenceService CreateService(ImportBatchTestDatabase db)
    {
        var actor = new PrincipalActor();
        var guard = new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, new TestClock());
        return new SchoolFileCorrespondenceService(new EfSchoolFileLetterStore(db.Scope),
            new EfStudentTransferStore(db.Scope, db.Unit), db.Unit, actor, guard);
    }

    private static StudentTransfer Transfer(MovementType direction, string code, string school) => new()
    {
        StudentCode = code, GivenName = "تلميذ", FamilyName = "تجريبي", CycleCode = Cycle, SchoolYear = Year,
        Direction = direction, TransferDate = WrittenOn.AddDays(-3), TransferType = "تحويل فردي",
        OriginSchool = direction == MovementType.Arrival ? school : "مدرسة الاختبار",
        ReceivingSchool = direction == MovementType.Departure ? school : "مدرسة الاختبار",
    };

    private sealed class PrincipalActor : IActorProvider
    {
        public ActorContext Current { get; } = new(7, Cycle, new HashSet<string> { Roles.Principal });
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    }
}
