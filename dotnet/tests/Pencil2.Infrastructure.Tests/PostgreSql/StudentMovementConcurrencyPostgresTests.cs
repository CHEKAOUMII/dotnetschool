using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

/// <summary>
/// Finding 4 on PostgreSQL: competing student-movement writes for the same student
/// record are serialized by the per-record advisory lock, and the shared (date, Id)
/// chronology keeps the newer roster status. A November arrival and an October
/// departure recorded concurrently must both remain in history and leave the student
/// active, in either writer order. Runs only against the synthetic PostgreSQL
/// fixture; returns cleanly when no database is configured.
/// </summary>
public sealed class StudentMovementConcurrencyPostgresTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";

    private static readonly ActorContext Admin = new(
        1, Cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task ConcurrentOlderDepartureAndNewerArrivalBothRecordAndKeepStudentActiveOnPostgreSql()
    {
        var clock = new FixedClock(new DateTimeOffset(2025, 11, 15, 9, 0, 0, TimeSpan.Zero));
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync(clock);
        if (env is null)
        {
            return;
        }

        await SeedAsync(env.Factory);
        StudentCommandService arrivalSession = CreateSession(env, clock);
        StudentCommandService departureSession = CreateSession(env, clock);

        Task arrival = arrivalSession.AddMovementAsync(
            new AddMovementRequest("S1", "arrival", null, null, "2025-11-10", null, Year));
        Task departure = departureSession.AddMovementAsync(
            new AddMovementRequest("S1", "departure", null, null, "2025-10-05", null, Year));
        await Task.WhenAll(arrival, departure);

        await using Pencil2DbContext verify = env.Factory.CreateDbContext();
        Assert.Equal(2, await verify.StudentMovements.CountAsync(m => m.SchoolYear == Year && m.CycleCode == Cycle));
        Assert.Equal(StudentStatus.Active,
            (await verify.Students.SingleAsync(s => s.Code == "S1")).Status);
    }

    private static StudentCommandService CreateSession(PostgresTestEnvironment env, TimeProvider clock)
    {
        Pencil2DbContextFactory factory = env.CreateFactory(clock: clock);
        var scope = new AmbientDbScope(factory);
        var repo = new EfStudentRepository(factory, ambient: scope);
        return new StudentCommandService(
            repo, new StubActorProvider(Admin), new EfUnitOfWork(scope), clock: clock);
    }

    private static async Task SeedAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        db.SchoolYears.Add(new SchoolYearRow
        {
            SchoolYear = Year,
            State = SchoolYearState.Active,
            StartDate = new DateOnly(2025, 8, 1),
            EndDate = new DateOnly(2026, 7, 31),
        });
        db.Cycles.Add(new Cycle { Code = Cycle, LabelAr = "الثانوي", IsActive = true });
        db.Students.Add(new Student
        {
            Code = "S1",
            FullName = "تلميذ 1",
            SchoolYear = Year,
            CycleCode = Cycle,
            Level = "1",
            SchoolName = "ثانوية اختبار",
            Status = StudentStatus.Active,
        });
        await db.SaveChangesAsync();
    }
}
