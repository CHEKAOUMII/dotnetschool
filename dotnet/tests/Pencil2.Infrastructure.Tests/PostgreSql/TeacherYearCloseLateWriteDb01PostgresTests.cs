using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

/// <summary>
/// DB-01 regression (see docs/reviews/2026-12-consolidated.md order 4 and
/// docs/reviews/2026-12-astra-integration-review.md): a synchronous teacher write
/// must not commit into a school year that a concurrent session has closed.
/// The writer session keeps a stale (pre-close) cached calendar snapshot, so only
/// the PostgreSQL year-lock plus authoritative post-lock re-read in the write
/// transaction can stop the late write. Runs only against the synthetic
/// PostgreSQL fixture; returns cleanly when no database is configured, exactly
/// like <see cref="PostgresLiveIntegrationTests"/>.
/// </summary>
public sealed class TeacherYearCloseLateWriteDb01PostgresTests
{
    private const string Year = "2025/2026";
    private const string AllowedPpr = "DB01-ALLOWED";
    private const string LatePpr = "DB01-LATE";
    private static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(60);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class FixedActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current => actor;
    }

    [Fact]
    public async Task SynchronousTeacherWriteDuringConcurrentYearClosureLeavesZeroLateWrites()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateAsync();
        if (env is null)
        {
            return;
        }

        var fixedClock = new FixedTimeProvider(new DateTimeOffset(2025, 10, 15, 12, 0, 0, TimeSpan.Zero));

        await using (Pencil2DbContext seed = env.Factory.CreateDbContext())
        {
            seed.SchoolYears.Add(new SchoolYearRow
            {
                SchoolYear = Year,
                State = SchoolYearState.Active,
                StartDate = new DateOnly(2025, 8, 1),
                EndDate = new DateOnly(2026, 7, 31),
            });
            await seed.SaveChangesAsync();
        }

        // Writer session: independent factory/scope whose cached calendar snapshot
        // is the stale pre-close one (nothing is ever closed in it). The fix must
        // therefore re-read authoritative state under the year lock, not trust it.
        Pencil2DbContextFactory writerFactory = env.CreateFactory(
            clock: fixedClock,
            snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
        var writerScope = new AmbientDbScope(writerFactory);
        var writerRepository = new EfTeacherRepository(writerFactory, writerScope);

        // Allowed write: before any closure, the normal synchronous teacher entry
        // point must persist and stay persisted.
        int allowedId = writerRepository.Add(new Teacher
        {
            SchoolYear = Year,
            FullName = "Allowed Before Close",
            Ppr = AllowedPpr,
            Subject = "Mathematics",
        });
        Assert.True(allowedId > 0);

        await using (Pencil2DbContext verifyAllowed = env.Factory.CreateDbContext())
        {
            Assert.True(await verifyAllowed.Teachers
                .AsNoTracking()
                .AnyAsync(t => t.Ppr == AllowedPpr && t.SchoolYear == Year));
        }

        // Closer session: fully independent factory/scope. Its ambient unit of
        // work holds the exclusive year lock, signals the writer, then closes the
        // year through the normal SchoolCalendarService entry point inside the
        // same transaction (the repository joins the ambient transaction instead
        // of committing early) and commits on return.
        Pencil2DbContextFactory closerFactory = env.CreateFactory(clock: fixedClock);
        var closerScope = new AmbientDbScope(closerFactory);
        var closerUnit = new EfUnitOfWork(closerScope);
        var calendarService = new SchoolCalendarService(
            new EfSchoolYearCalendarRepository(closerFactory, closerScope),
            new SchoolCalendar(
                () => new EfSchoolYearCalendarRepository(closerFactory, closerScope),
                fixedClock),
            new FixedActorProvider(new ActorContext(
                1,
                CycleCodes.Collegial,
                new HashSet<string> { Roles.Directeur })),
            fixedClock);

        var lockHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writerAttempting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<int> writerTask = Task.Run(async () =>
        {
            await lockHeld.Task.WaitAsync(SyncTimeout).ConfigureAwait(false);
            writerAttempting.TrySetResult();
            return writerRepository.Add(new Teacher
            {
                SchoolYear = Year,
                FullName = "Late Write During Close",
                Ppr = LatePpr,
                Subject = "Mathematics",
            });
        });

        await closerUnit.ExecuteAsync(async ct =>
        {
            using DbContextLease lease = closerScope.Lease();
            await PostgresAdvisoryLocks.AcquireExclusiveYearLockAsync(lease.Context, Year, ct);
            lockHeld.TrySetResult();

            // The writer attempts its save while the exclusive lock is held and
            // the closure is not yet committed. No sleeps: every interleaving
            // past this barrier must end with zero committed late writes.
            await writerAttempting.Task.WaitAsync(SyncTimeout, ct);
            await calendarService.CloseYearAsync(Year, ct);
        });

        Exception? writerError = null;
        try
        {
            await writerTask.WaitAsync(SyncTimeout);
        }
        catch (Exception ex)
        {
            writerError = Unwrap(ex);
        }

        await using Pencil2DbContext verify = env.Factory.CreateDbContext();
        int lateCount = await verify.Teachers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(t => t.Ppr == LatePpr && t.SchoolYear == Year);
        int allowedCount = await verify.Teachers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(t => t.Ppr == AllowedPpr && t.SchoolYear == Year);
        SchoolYearRow closedRow = await verify.SchoolYears
            .AsNoTracking()
            .SingleAsync(r => r.SchoolYear == Year);

        Assert.True(
            lateCount == 0,
            $"DB-01 violated: {lateCount} late teacher row(s) committed for {Year} after concurrent closure.");
        Assert.Equal(1, allowedCount);
        Assert.Equal(SchoolYearState.Closed, closedRow.State);
        Assert.NotNull(writerError);
        Assert.True(
            IsYearClosedRejection(writerError),
            $"Late teacher write was rejected, but not as a closed-year/serialization rejection: {writerError}");
    }

    private static Exception Unwrap(Exception exception)
    {
        while (exception is AggregateException { InnerExceptions: [{ } single] })
        {
            exception = single;
        }

        return exception;
    }

    /// <summary>
    /// The write transaction must reject the late save: either the authoritative
    /// post-lock re-read raises the closed-year business rule, or PostgreSQL
    /// aborts the transaction with a serialization error (40001/40P01). Either
    /// way nothing commits; the row-count assertions above prove that.
    /// </summary>
    private static bool IsYearClosedRejection(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is BusinessRuleException { Code: AcademicWriteGuardErrorCodes.YearClosed })
            {
                return true;
            }

            if (current is PostgresException { SqlState: "40001" or "40P01" })
            {
                return true;
            }
        }

        return false;
    }
}
