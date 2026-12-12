using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class FetMappingCorrectionIntegrationTests
{
    private const string CurrentYear = "2026/2027";
    private const string HistoricalYear = "2025/2026";
    private const string Cycle = "qualifiant";
    private static readonly TimeProvider Clock = new TestClock();

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class TestYear(string year) : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(year);
    }

    private sealed class TestCorrectionSession : ICorrectionSession
    {
        public ActorContext Current { get; set; }
        public CorrectionSessionStamp CorrectionStamp { get; set; }

        public TestCorrectionSession(string cycle = Cycle, string? year = HistoricalYear, long userId = 7)
        {
            Current = new ActorContext(userId, cycle, new HashSet<string> { Roles.Directeur });
            CorrectionStamp = new CorrectionSessionStamp(1, 1, year);
        }
    }

    private static (
        Pencil2DbContextFactory GuardedFactory,
        AmbientDbScope Scope,
        EfUnitOfWork Unit,
        EfImportAuditSink AuditSink,
        EfFetMappingCorrectionPlanScope PlanScope)
        CreateGuardedProductionHarness(ImportBatchTestDatabase db)
    {
        var factory = new Pencil2DbContextFactory(
            db.DbPath,
            () => (byte[])db.Key.Clone(),
            encryptionEnabled: true,
            currentUser: new TestCurrentUser(),
            clock: Clock,
            snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
        var scope = new AmbientDbScope(factory);
        var unit = new EfUnitOfWork(scope);
        var auditSink = new EfImportAuditSink(factory, Clock, scope);
        var planScope = new EfFetMappingCorrectionPlanScope(scope);
        return (factory, scope, unit, auditSink, planScope);
    }

    private sealed class AliasNameTamperingStore(ITeacherImportStore inner, AmbientDbScope scope) : ITeacherImportStore
    {
        public Task<IReadOnlyList<Teacher>> ListByYearAsync(string schoolYear, CancellationToken ct = default) => inner.ListByYearAsync(schoolYear, ct);
        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) => inner.AddAsync(teacher, ct);
        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) => inner.UpdateAsync(teacher, ct);
        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(string schoolYear, CancellationToken ct = default) => inner.ListAliasesAsync(schoolYear, ct);
        public Task UpsertAliasAsync(int teacherId, string schoolYear, string aliasName, string source, CancellationToken ct = default) =>
            inner.UpsertAliasAsync(teacherId, schoolYear, aliasName, source, ct);

        public async Task RetargetAliasAsync(int oldTeacherId, int newTeacherId, string schoolYear,
            string aliasName, string source, CancellationToken ct = default)
        {
            await inner.RetargetAliasAsync(oldTeacherId, newTeacherId, schoolYear, aliasName, source, ct);
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext context = lease.Context;
            TeacherAlias alias = await context.TeacherAliases.SingleAsync(row => row.TeacherId == newTeacherId
                && row.SchoolYear == schoolYear && row.AliasNormalized == TeacherNameKey.NormalizeIdentityKey(aliasName), ct);
            alias.AliasName = "unconfirmed alias spelling";
            await context.SaveChangesAsync(ct);
        }
    }

    private sealed class MissingFetCorrectionAuditSink : IImportLifecycleAuditSink
    {
        public Task RecordFetTeacherMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode,
            long actorUserId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordFetTimetableClearedAsync(string schoolYear, string cycleCode, long actorUserId,
            CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordFetTeacherMappingCorrectionAsync(string schoolYear, string cycleCode, long actorUserId,
            string reason, string beforeJson, string afterJson, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class MissingSectionMappingStore(IFetSectionMappingStore inner) : IFetSectionMappingStore
    {
        public Task<IReadOnlyList<FetSectionMapping>> ListByYearAndCycleAsync(string schoolYear, string cycleCode,
            CancellationToken ct = default) => inner.ListByYearAndCycleAsync(schoolYear, cycleCode, ct);
        public Task UpsertAsync(string schoolYear, string cycleCode, string sourceName, string sectionCode,
            CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoOpTeacherAliasStore(ITeacherImportStore inner) : ITeacherImportStore
    {
        public Task<IReadOnlyList<Teacher>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            inner.ListByYearAsync(schoolYear, ct);
        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) => inner.AddAsync(teacher, ct);
        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) => inner.UpdateAsync(teacher, ct);
        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(string schoolYear, CancellationToken ct = default) =>
            inner.ListAliasesAsync(schoolYear, ct);
        public Task UpsertAliasAsync(int teacherId, string schoolYear, string aliasName, string source,
            CancellationToken ct = default) => Task.CompletedTask;
        public Task RetargetAliasAsync(int oldTeacherId, int newTeacherId, string schoolYear, string aliasName,
            string source, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ExtraFetCorrectionAuditSink(AmbientDbScope scope, IImportLifecycleAuditSink inner)
        : IImportLifecycleAuditSink
    {
        public Task RecordFetTeacherMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode,
            long actorUserId, CancellationToken ct = default) =>
            inner.RecordFetTeacherMappingsSavedAsync(mappingCount, schoolYear, cycleCode, actorUserId, ct);

        public Task RecordFetTimetableClearedAsync(string schoolYear, string cycleCode, long actorUserId,
            CancellationToken ct = default) =>
            inner.RecordFetTimetableClearedAsync(schoolYear, cycleCode, actorUserId, ct);

        public async Task RecordFetTeacherMappingCorrectionAsync(string schoolYear, string cycleCode,
            long actorUserId, string reason, string beforeJson, string afterJson, CancellationToken ct = default)
        {
            await inner.RecordFetTeacherMappingCorrectionAsync(
                schoolYear, cycleCode, actorUserId, reason, beforeJson, afterJson, ct).ConfigureAwait(false);

            // A second same-type audit is an unconfirmed effect even when its payload
            // matches the first; the active plan allows exactly one event.
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext context = lease.Context;
            context.AuditLog.Add(new AuditLogEntry
            {
                UtcAt = Clock.GetUtcNow().UtcDateTime,
                ActorUserId = actorUserId,
                Action = AuditAction.Updated,
                EntityType = "FetTeacherMapping",
                EntityId = schoolYear,
                CycleCode = cycleCode,
                BeforeJson = beforeJson,
                AfterJson = afterJson,
                Reason = $"{schoolYear} {cycleCode}: {reason.Trim()}",
            });
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    private sealed class ExtraTeacherAliasStore(ITeacherImportStore inner, AmbientDbScope scope)
        : ITeacherImportStore
    {
        public Task<IReadOnlyList<Teacher>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            inner.ListByYearAsync(schoolYear, ct);
        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) => inner.AddAsync(teacher, ct);
        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) => inner.UpdateAsync(teacher, ct);
        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(string schoolYear, CancellationToken ct = default) =>
            inner.ListAliasesAsync(schoolYear, ct);

        public async Task UpsertAliasAsync(int teacherId, string schoolYear, string aliasName, string source,
            CancellationToken ct = default)
        {
            await inner.UpsertAliasAsync(teacherId, schoolYear, aliasName, source, ct).ConfigureAwait(false);
            await AddUnconfirmedAliasAsync(teacherId, schoolYear, aliasName, source, ct).ConfigureAwait(false);
        }

        public async Task RetargetAliasAsync(int oldTeacherId, int newTeacherId, string schoolYear, string aliasName,
            string source, CancellationToken ct = default)
        {
            await inner.RetargetAliasAsync(oldTeacherId, newTeacherId, schoolYear, aliasName, source, ct)
                .ConfigureAwait(false);
            await AddUnconfirmedAliasAsync(newTeacherId, schoolYear, aliasName, source, ct).ConfigureAwait(false);
        }

        private async Task AddUnconfirmedAliasAsync(int teacherId, string schoolYear, string aliasName, string source,
            CancellationToken ct)
        {
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext context = lease.Context;
            string extraName = $"{aliasName.Trim()} extra";
            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = teacherId,
                SchoolYear = schoolYear,
                AliasName = extraName,
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey(extraName),
                Source = source,
                NormalizerVersion = 1,
            });
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    private sealed class ExtraSectionMappingStore(IFetSectionMappingStore inner, AmbientDbScope scope)
        : IFetSectionMappingStore
    {
        public Task<IReadOnlyList<FetSectionMapping>> ListByYearAndCycleAsync(string schoolYear, string cycleCode,
            CancellationToken ct = default) => inner.ListByYearAndCycleAsync(schoolYear, cycleCode, ct);

        public async Task UpsertAsync(string schoolYear, string cycleCode, string sourceName, string sectionCode,
            CancellationToken ct = default)
        {
            await inner.UpsertAsync(schoolYear, cycleCode, sourceName, sectionCode, ct).ConfigureAwait(false);

            // Add a same-type mapping outside the confirmed plan.
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext context = lease.Context;
            context.FetSectionMappings.Add(new FetSectionMapping
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                SourceName = $"{sourceName.Trim()}-unconfirmed",
                SectionCode = sectionCode.Trim().ToUpperInvariant(),
            });
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    private sealed class PersistedAliasTamperingStore(ITeacherImportStore inner, AmbientDbScope scope)
        : ITeacherImportStore
    {
        public Task<IReadOnlyList<Teacher>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            inner.ListByYearAsync(schoolYear, ct);
        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) => inner.AddAsync(teacher, ct);
        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) => inner.UpdateAsync(teacher, ct);
        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(string schoolYear, CancellationToken ct = default) =>
            inner.ListAliasesAsync(schoolYear, ct);
        public Task UpsertAliasAsync(int teacherId, string schoolYear, string aliasName, string source,
            CancellationToken ct = default) => inner.UpsertAliasAsync(teacherId, schoolYear, aliasName, source, ct);

        public async Task RetargetAliasAsync(int oldTeacherId, int newTeacherId, string schoolYear,
            string aliasName, string source, CancellationToken ct = default)
        {
            await inner.RetargetAliasAsync(
                oldTeacherId, newTeacherId, schoolYear, aliasName, source, ct).ConfigureAwait(false);

            // The tracker still holds the validated expected row; only the persisted
            // row diverges. Completion must read the database, not the tracker.
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext context = lease.Context;
            string normalized = TeacherNameKey.NormalizeIdentityKey(aliasName);
            int aliasId = await context.TeacherAliases
                .Where(row => row.TeacherId == newTeacherId
                    && row.SchoolYear == schoolYear
                    && row.AliasNormalized == normalized)
                .Select(row => row.Id)
                .SingleAsync(ct)
                .ConfigureAwait(false);
            await context.TeacherAliases
                .Where(row => row.Id == aliasId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.NormalizerVersion, 99), ct)
                .ConfigureAwait(false);
        }
    }

    private sealed class TamperingTimetableStore(ITimetableDataStore inner, AmbientDbScope scope,
        bool synchronizeTracker = false)
        : ITimetableDataStore
    {
        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode,
            CancellationToken ct = default) => inner.GetAsync(schoolYear, cycleCode, ct);

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(string schoolYear,
            CancellationToken ct = default) => inner.ListByYearAsync(schoolYear, ct);

        public Task UpsertAsync(string schoolYear, string cycleCode, string json,
            CancellationToken ct = default) => inner.UpsertAsync(schoolYear, cycleCode, json, ct);

        public async Task UpsertAsync(string schoolYear, string cycleCode, string json,
            int? expectedRevision, string? expectedGenerationId = null, string? policyJson = null,
            string? newGenerationId = null, CancellationToken ct = default)
        {
            await inner.UpsertAsync(schoolYear, cycleCode, json, expectedRevision,
                expectedGenerationId, policyJson, newGenerationId, ct).ConfigureAwait(false);

            // The tracker keeps the validated revision; the persisted row is bumped
            // out of band after the plan validated the expected write.
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext context = lease.Context;
            await context.TimetableData
                .Where(row => row.SchoolYear == schoolYear && row.CycleCode == cycleCode)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.Revision, row => row.Revision + 1), ct)
                .ConfigureAwait(false);
            if (synchronizeTracker)
            {
                TimetableDataRow tracked = context.TimetableData.Local.Single(row =>
                    row.SchoolYear == schoolYear && row.CycleCode == cycleCode);
                await context.Entry(tracked).ReloadAsync(ct).ConfigureAwait(false);
            }
        }

        public Task DeleteAsync(string schoolYear, string cycleCode,
            CancellationToken ct = default) => inner.DeleteAsync(schoolYear, cycleCode, ct);
    }

    private sealed class SynchronizedPersistedAliasTamperingStore(ITeacherImportStore inner,
        AmbientDbScope scope) : ITeacherImportStore
    {
        public Task<IReadOnlyList<Teacher>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            inner.ListByYearAsync(schoolYear, ct);
        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) => inner.AddAsync(teacher, ct);
        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) => inner.UpdateAsync(teacher, ct);
        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(string schoolYear, CancellationToken ct = default) =>
            inner.ListAliasesAsync(schoolYear, ct);

        public async Task UpsertAliasAsync(int teacherId, string schoolYear, string aliasName, string source,
            CancellationToken ct = default)
        {
            await inner.UpsertAliasAsync(teacherId, schoolYear, aliasName, source, ct).ConfigureAwait(false);
            await TamperAliasAsync(teacherId, schoolYear, aliasName, ct).ConfigureAwait(false);
        }

        public async Task RetargetAliasAsync(int oldTeacherId, int newTeacherId, string schoolYear,
            string aliasName, string source, CancellationToken ct = default)
        {
            await inner.RetargetAliasAsync(oldTeacherId, newTeacherId, schoolYear, aliasName, source, ct)
                .ConfigureAwait(false);
            await TamperAliasAsync(newTeacherId, schoolYear, aliasName, ct).ConfigureAwait(false);
        }

        private async Task TamperAliasAsync(int teacherId, string schoolYear, string aliasName,
            CancellationToken ct)
        {
            // The tracker keeps the validated alias; only the persisted row
            // diverges, then the tracker is refreshed to the same tampered
            // value. The plan must not adopt the tampered business value.
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext context = lease.Context;
            string normalized = TeacherNameKey.NormalizeIdentityKey(aliasName);
            int aliasId = await context.TeacherAliases
                .Where(row => row.TeacherId == teacherId
                    && row.SchoolYear == schoolYear
                    && row.AliasNormalized == normalized)
                .Select(row => row.Id)
                .SingleAsync(ct)
                .ConfigureAwait(false);
            await context.TeacherAliases
                .Where(row => row.Id == aliasId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.NormalizerVersion, 99), ct)
                .ConfigureAwait(false);
            TeacherAlias tracked = context.TeacherAliases.Local.Single(row => row.Id == aliasId);
            await context.Entry(tracked).ReloadAsync(ct).ConfigureAwait(false);
        }
    }

    private sealed class SynchronizedPersistedSectionMappingTamperingStore(
        IFetSectionMappingStore inner, AmbientDbScope scope) : IFetSectionMappingStore
    {
        public Task<IReadOnlyList<FetSectionMapping>> ListByYearAndCycleAsync(string schoolYear, string cycleCode,
            CancellationToken ct = default) => inner.ListByYearAndCycleAsync(schoolYear, cycleCode, ct);

        public async Task UpsertAsync(string schoolYear, string cycleCode, string sourceName, string sectionCode,
            CancellationToken ct = default)
        {
            await inner.UpsertAsync(schoolYear, cycleCode, sourceName, sectionCode, ct).ConfigureAwait(false);
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext context = lease.Context;
            string source = sourceName.Trim();
            await context.FetSectionMappings
                .Where(row => row.SchoolYear == schoolYear
                    && row.CycleCode == cycleCode
                    && row.SourceName == source)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.SectionCode, "TAMPERED"), ct)
                .ConfigureAwait(false);
            FetSectionMapping tracked = context.FetSectionMappings.Local.Single(row => row.SourceName == source);
            await context.Entry(tracked).ReloadAsync(ct).ConfigureAwait(false);
        }
    }

    private sealed class PersistedAuditTamperingSink(AmbientDbScope scope, IImportLifecycleAuditSink inner)
        : IImportLifecycleAuditSink
    {
        public Task RecordFetTeacherMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode,
            long actorUserId, CancellationToken ct = default) =>
            inner.RecordFetTeacherMappingsSavedAsync(mappingCount, schoolYear, cycleCode, actorUserId, ct);

        public Task RecordFetTimetableClearedAsync(string schoolYear, string cycleCode, long actorUserId,
            CancellationToken ct = default) =>
            inner.RecordFetTimetableClearedAsync(schoolYear, cycleCode, actorUserId, ct);

        public Task RecordFetSubjectMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode,
            long actorUserId, CancellationToken ct = default) =>
            inner.RecordFetSubjectMappingsSavedAsync(mappingCount, schoolYear, cycleCode, actorUserId, ct);

        public Task RecordFetSectionMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode,
            long actorUserId, CancellationToken ct = default) =>
            inner.RecordFetSectionMappingsSavedAsync(mappingCount, schoolYear, cycleCode, actorUserId, ct);

        public async Task RecordFetTeacherMappingCorrectionAsync(string schoolYear, string cycleCode,
            long actorUserId, string reason, string beforeJson, string afterJson, CancellationToken ct = default)
        {
            await inner.RecordFetTeacherMappingCorrectionAsync(
                schoolYear, cycleCode, actorUserId, reason, beforeJson, afterJson, ct).ConfigureAwait(false);
            await TamperAuditAsync("FetTeacherMapping", schoolYear, cycleCode, ct).ConfigureAwait(false);
        }

        public async Task RecordFetSectionMappingCorrectionAsync(string schoolYear, string cycleCode,
            long actorUserId, string reason, string beforeJson, string afterJson, CancellationToken ct = default)
        {
            await inner.RecordFetSectionMappingCorrectionAsync(
                schoolYear, cycleCode, actorUserId, reason, beforeJson, afterJson, ct).ConfigureAwait(false);
            await TamperAuditAsync("FetSectionMapping", schoolYear, cycleCode, ct).ConfigureAwait(false);
        }

        private async Task TamperAuditAsync(string entityType, string schoolYear, string cycleCode,
            CancellationToken ct)
        {
            await using DbContextLease lease = scope.Lease();
            Pencil2DbContext context = lease.Context;
            await context.AuditLog
                .Where(row => row.EntityType == entityType
                    && row.EntityId == schoolYear
                    && row.CycleCode == cycleCode)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(row => row.Reason, "tampered audit reason"), ct)
                .ConfigureAwait(false);
            AuditLogEntry tracked = context.AuditLog.Local.Single(row => row.EntityType == entityType
                && row.EntityId == schoolYear
                && row.CycleCode == cycleCode);
            await context.Entry(tracked).ReloadAsync(ct).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task TeacherMappingCorrectionAppliesExactAliasAndTimetableRewriteAndAudit()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var teacherStore = new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope);
        var timetableStore = new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope);
        var service = new FetTeacherMappingService(
            teacherStore,
            timetableStore,
            new TestYear(HistoricalYear),
            session,
            guarded.Unit,
            guarded.AuditSink,
            guard: guard,
            planScope: guarded.PlanScope);

        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);

        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Corrected historical teacher match");

        await confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Corrected historical teacher match" }, review, token));

        // Verify database state under guarded context
        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        TeacherAlias alias = Assert.Single(await check.TeacherAliases.AsNoTracking().ToListAsync());
        Assert.Equal(teacherId, alias.TeacherId);
        Assert.Equal(HistoricalYear, alias.SchoolYear);
        Assert.Equal("Prof Unresolved", alias.AliasName);
        Assert.Equal("manual:fet", alias.Source);
        Assert.True(alias.Id > 0);
        Assert.Equal(alias.CreatedAt, alias.UpdatedAt);
        Assert.Equal(DateTimeKind.Utc, alias.CreatedAt.Kind);
        Assert.Equal(0, alias.CreatedAt.Ticks % TimeSpan.TicksPerMillisecond);

        // Verify timetable data was rewritten and revision incremented
        TimetableDataRow timetable = await check.TimetableData.AsNoTracking().SingleAsync(r => r.SchoolYear == HistoricalYear && r.CycleCode == Cycle);
        Assert.Equal(2, timetable.Revision);
        using (var doc = JsonDocument.Parse(timetable.DataJson))
        {
            var unresolved = doc.RootElement.GetProperty("unresolvedTeacherKeys").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.DoesNotContain("T_UNRESOLVED", unresolved);
            var meta = doc.RootElement.GetProperty("teacherMetaByKey").GetProperty("T_UNRESOLVED");
            Assert.Equal("manual", meta.GetProperty("matchStatus").GetString());
            Assert.Equal(teacherId, meta.GetProperty("teacherId").GetInt32());
        }

        // Verify audit log entry
        AuditLogEntry audit = Assert.Single(await check.AuditLog.Where(a => a.EntityType == "FetTeacherMapping").ToListAsync());
        Assert.Equal(HistoricalYear, audit.EntityId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(AuditAction.Updated, audit.Action);
        Assert.Equal($"{HistoricalYear} {Cycle}: Corrected historical teacher match", audit.Reason);
        Assert.NotNull(audit.BeforeJson);
        Assert.NotNull(audit.AfterJson);

        // Verify canonical teacher is completely unchanged
        Teacher teacher = await check.Teachers.AsNoTracking().SingleAsync(t => t.Id == teacherId);
        Assert.Equal("Official Teacher Name", teacher.FullName);
    }

    [Fact]
    public async Task SectionMappingCorrectionAppliesExactSectionMappingAndTimetableRewriteAndAudit()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedSectionAndTimetableAsync(db, HistoricalYear);

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var sectionStore = new EfSectionStore(guarded.GuardedFactory, guarded.Scope);
        var timetableStore = new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope);
        var mappingStore = new EfFetSectionMappingStore(guarded.GuardedFactory, guarded.Scope);
        var service = new FetSectionMappingService(
            sectionStore,
            timetableStore,
            new TestYear(HistoricalYear),
            session,
            guarded.Unit,
            guarded.AuditSink,
            mappingStore,
            guard,
            planScope: guarded.PlanScope);

        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("source", "CANONICAL")], review);

        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForSection(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Corrected historical section mapping");

        await confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Corrected historical section mapping" }, review, token));

        // Verify database state under guarded context
        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        FetSectionMapping mapping = Assert.Single(await check.FetSectionMappings.AsNoTracking().ToListAsync());
        Assert.Equal((HistoricalYear, Cycle, "source", "CANONICAL"),
            (mapping.SchoolYear, mapping.CycleCode, mapping.SourceName, mapping.SectionCode));

        // Canonical section was NOT renamed
        Section canonical = await check.Sections.SingleAsync(s => s.SectionCode == "CANONICAL");
        Assert.Equal("Canonical class", canonical.RawName);

        // Timetable updated and revision incremented
        TimetableDataRow timetable = await check.TimetableData.AsNoTracking().SingleAsync(r => r.SchoolYear == HistoricalYear && r.CycleCode == Cycle);
        Assert.Equal(2, timetable.Revision);
        TimetableDocument document = TimetableDocumentCodec.Decode(timetable.DataJson);
        Assert.Equal(["CANONICAL:G1", "CANONICAL:G2"],
            document.Activities.Select(a => Assert.Single(a.StudentGroups).FormattedLabel));

        // Verify audit log entry
        AuditLogEntry audit = Assert.Single(await check.AuditLog.Where(a => a.EntityType == "FetSectionMapping").ToListAsync());
        Assert.Equal(HistoricalYear, audit.EntityId);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.Equal(7, audit.ActorUserId);
        Assert.Equal(AuditAction.Updated, audit.Action);
        Assert.Equal($"{HistoricalYear} {Cycle}: Corrected historical section mapping", audit.Reason);
    }

    [Fact]
    public async Task TeacherAliasAnnualScopeIsVisibleAcrossCyclesWhileOtherCycleTimetableIsUntouched()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        // Also seed collegial cycle timetable for that historical year
        await using (Pencil2DbContext context = db.Open())
        {
            context.Cycles.Add(new Cycle { Code = CycleCodes.Collegial, LabelAr = "Collegial" });
            await context.SaveChangesAsync();
        }
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        const string collegialDoc = """{"timetables":{},"teachers":[],"teacherMetaByKey":{},"unresolvedTeacherKeys":[]}""";
        await store.UpsertAsync(HistoricalYear, CycleCodes.Collegial, collegialDoc);

        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new EfTeacherImportStore(db.Factory, db.Scope),
            store,
            new TestYear(HistoricalYear),
            session,
            db.Unit,
            db.AuditSink,
            guard: guard);

        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Annual scope verification");

        await confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Annual scope verification" }, review, token));

        await using Pencil2DbContext check = db.Open();
        // TeacherAlias is annual (has SchoolYear = HistoricalYear, but no CycleCode)
        TeacherAlias alias = Assert.Single(await check.TeacherAliases.AsNoTracking().ToListAsync());
        Assert.Equal(HistoricalYear, alias.SchoolYear);

        // Other cycle's timetable was NOT touched (still revision 1 and original content)
        TimetableDataRow collegialTimetable = await check.TimetableData.AsNoTracking().SingleAsync(r => r.SchoolYear == HistoricalYear && r.CycleCode == CycleCodes.Collegial);
        Assert.Equal(1, collegialTimetable.Revision);
        Assert.Equal(collegialDoc, collegialTimetable.DataJson);
    }

    [Fact]
    public async Task SectionMappingCorrectionRejectsStaleOrInactiveSection()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedSectionAndTimetableAsync(db, HistoricalYear);

        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetSectionMappingService(
            new EfSectionStore(db.Factory, db.Scope),
            new EfTimetableDataStore(db.Factory, db.Scope),
            new TestYear(HistoricalYear),
            session,
            db.Unit,
            db.AuditSink,
            new EfFetSectionMappingStore(db.Factory, db.Scope),
            guard);

        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("source", "CANONICAL")], review);

        // Deactivate canonical section before correction commit
        await using (Pencil2DbContext update = db.Open())
        {
            Section section = await update.Sections.SingleAsync(s => s.SectionCode == "CANONICAL");
            section.IsActive = false;
            await update.SaveChangesAsync();
        }

        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForSection(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Correction on inactive target");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Correction on inactive target" }, review, token)));

        // Verify nothing was saved
        await using Pencil2DbContext check = db.Open();
        Assert.Empty(await check.FetSectionMappings.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(a => a.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task ConfirmationWithoutBoundEffectPlanRejectsArbitraryTimetableJson()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var factory = new Pencil2DbContextFactory(db.DbPath, () => (byte[])db.Key.Clone(),
            encryptionEnabled: true, clock: Clock,
            snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
        await using Pencil2DbContext context = factory.CreateDbContext();
        TimetableDataRow timetable = await context.TimetableData.SingleAsync();
        string originalJson = timetable.DataJson;
        int originalAuditCount = await context.AuditLog.CountAsync();
        var request = new FetTeacherCorrectionRequest(HistoricalYear, Cycle,
            [new FetTeacherMappingEntry("T_UNRESOLVED", "Prof Unresolved", teacherId, "Official Teacher Name")],
            timetable.Revision, timetable.GenerationId,
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(originalJson))), "Confirmed alias only");
        var execution = new CorrectionExecution(new TestCorrectionSession(), Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm(request.Reason);

        await confirmed.ExecuteAsync(async token =>
        {
            // An extra same-type alias would be an unplanned effect and must be rejected.
            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = teacherId,
                SchoolYear = HistoricalYear,
                AliasName = "Extra Unplanned Alias",
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey("Extra Unplanned Alias"),
                Source = "manual:fet",
                NormalizerVersion = 1,
            });
            timetable.Revision++;
            timetable.DataJson = "{\"arbitraryUnconfirmedContent\":true}";

            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = teacherId, SchoolYear = HistoricalYear, AliasName = "Prof Unresolved",
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey("Prof Unresolved"),
                Source = "manual:fet", NormalizerVersion = 1,
            });
            await Assert.ThrowsAsync<BusinessRuleException>(() => context.SaveChangesAsync(token));
            return true;
        });

        await using Pencil2DbContext check = db.Open();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(originalJson, (await check.TimetableData.SingleAsync()).DataJson);
        Assert.Equal(originalAuditCount, await check.AuditLog.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimetableChangeAfterValidatedPlanWriteIsRejectedByDatabaseVerification(bool synchronizeTracker)
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new TamperingTimetableStore(new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), guarded.Scope,
                synchronizeTracker),
            new TestYear(HistoricalYear), session, guarded.Unit, guarded.AuditSink,
            guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Timetable tamper effect");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Timetable tamper effect" }, review, token)));
        Assert.Contains("persisted timetable", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task ClosedYearBackstopRejectsUnrelatedEntitiesDuringCorrection()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var corrections = new CorrectionExecution(session, Clock);

        var request = new FetTeacherCorrectionRequest(
            HistoricalYear,
            Cycle,
            [new FetTeacherMappingEntry("T_UNRESOLVED", "Prof Unresolved", teacherId, "Official Teacher Name")],
            ExpectedRevision: 1,
            ExpectedGenerationId: "gen-1",
            ExpectedDataHash: "dummy",
            Reason: "Backstop test");

        CorrectionOperation operation = FetMappingCorrection.ForTeacher(request, Cycle);
        using PendingCorrection pending = corrections.Prepare(operation);
        using ConfirmedCorrection confirmed = pending.Confirm("Backstop test");

        await confirmed.ExecuteAsync(async token =>
        {
            var backstopFactory = new Pencil2DbContextFactory(
                db.DbPath,
                () => (byte[])db.Key.Clone(),
                encryptionEnabled: true,
                clock: Clock,
                snapshotAccessor: () => PermissiveSchoolYearCalendarSnapshot.Instance);
            await using Pencil2DbContext context = backstopFactory.CreateDbContext();
            // Attempt to insert an unrelated student into a closed year under the teacher mapping correction
            context.Students.Add(new Student
            {
                Code = "MASSAR123",
                FullName = "Student Closed",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                Status = StudentStatus.Active,
            });

            await Assert.ThrowsAsync<BusinessRuleException>(() => context.SaveChangesAsync(token));
            return true;
        });
    }

    [Fact]
    public async Task CorrectionOneShotEnforcedReplayDenied()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var corrections = new CorrectionExecution(session, Clock);

        var request = new FetTeacherCorrectionRequest(
            HistoricalYear,
            Cycle,
            [new FetTeacherMappingEntry("T_UNRESOLVED", "Prof Unresolved", teacherId, "Official Teacher Name")],
            ExpectedRevision: 1,
            ExpectedGenerationId: "gen-1",
            ExpectedDataHash: "dummy",
            Reason: "One shot test");

        CorrectionOperation operation = FetMappingCorrection.ForTeacher(request, Cycle);
        using PendingCorrection pending = corrections.Prepare(operation);
        using ConfirmedCorrection confirmed = pending.Confirm("One shot test");

        await confirmed.ExecuteAsync(token => Task.FromResult(42));

        // Replay of consumed confirmation throws InvalidOperationException
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(token => Task.FromResult(42)));
    }

    private static async Task<int> SeedTeacherAndTimetableAsync(ImportBatchTestDatabase db, string year)
    {
        int teacherId;
        await using (Pencil2DbContext context = db.Open())
        {
            var teacher = new Teacher
            {
                FullName = "Official Teacher Name",
                SchoolYear = year,
                Cin = "AB123456",
                Subject = "MATH",
            };
            context.Teachers.Add(teacher);
            await context.SaveChangesAsync();
            teacherId = teacher.Id;
        }

        var timetable = new
        {
            timetables = new
            {
                T_UNRESOLVED = new
                {
                    الاثنين = new
                    {
                        morning = new
                        {
                            H1 = new { subject = "Math", students = "3APIC-1" }
                        }
                    }
                }
            },
            teachers = new[]
            {
                new
                {
                    key = "T_UNRESOLVED",
                    name = "T_UNRESOLVED",
                    displayName = "Prof Unresolved",
                    sourceName = "Prof Unresolved",
                    matchStatus = "unmatched",
                    teacherId = (int?)null,
                    candidateTeacherIds = Array.Empty<int>()
                }
            },
            teacherMetaByKey = new Dictionary<string, object>
            {
                ["T_UNRESOLVED"] = new
                {
                    key = "T_UNRESOLVED",
                    name = "T_UNRESOLVED",
                    displayName = "Prof Unresolved",
                    sourceName = "Prof Unresolved",
                    matchStatus = "unmatched",
                    teacherId = (int?)null,
                    candidateTeacherIds = Array.Empty<int>()
                }
            },
            unresolvedTeacherKeys = new[] { "T_UNRESOLVED" }
        };

        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        await store.UpsertAsync(year, Cycle, JsonSerializer.Serialize(timetable));
        return teacherId;
    }

    private static async Task SeedSectionAndTimetableAsync(ImportBatchTestDatabase db, string year)
    {
        await using (Pencil2DbContext context = db.Open())
        {
            context.EducationLevels.Add(new EducationLevel { LevelCode = "L1", CycleCode = Cycle, LabelAr = "L1" });
            await context.SaveChangesAsync();
            context.Sections.Add(new Section
            {
                SectionCode = "CANONICAL",
                RawName = "Canonical class",
                NormalizedName = "canonical class",
                SchoolYear = year,
                CycleCode = Cycle,
                LevelCode = "L1",
                IsActive = true,
            });
            await context.SaveChangesAsync();
        }

        var teacher = new Pencil2.Application.Timetable.TeacherIdentity("T1", null, "Teacher", "Teacher");
        var document = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "T1", DisplayName = "Teacher", SourceName = "Teacher" }],
            TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta>(StringComparer.Ordinal)
            {
                ["T1"] = new TimetableTeacherMeta { Key = "T1", DisplayName = "Teacher", SourceName = "Teacher" },
            },
            Activities = [Activity("a1", "G1", teacher), Activity("a2", "G2", teacher)],
        };
        var store = new EfTimetableDataStore(db.Factory, db.Scope);
        await store.UpsertAsync(year, Cycle, TimetableDocumentCodec.Encode(document));
    }

    [Fact]
    public async Task TeacherRetargetCorrectionAppliesPreciseExistingAliasAndRejectsTamperedReplay()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int oldTeacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        await using (Pencil2DbContext context = db.Open())
        {
            context.Teachers.Add(new Teacher { FullName = "Replacement Teacher", SchoolYear = HistoricalYear, Cin = "ZZ999999", Subject = "MATH" });
            await context.SaveChangesAsync();
        }

        int newTeacherId;
        await using (Pencil2DbContext context = db.Open())
        {
            newTeacherId = await context.Teachers.Where(t => t.FullName == "Replacement Teacher").Select(t => t.Id).SingleAsync();
            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = oldTeacherId,
                SchoolYear = HistoricalYear,
                AliasName = "Prof Unresolved",
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey("Prof Unresolved"),
                Source = "manual:fet",
                NormalizerVersion = 1,
            });
            await context.SaveChangesAsync();
        }

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope),
            new TestYear(HistoricalYear),
            session,
            guarded.Unit,
            guarded.AuditSink,
            guard: guard,
            planScope: guarded.PlanScope);

        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", newTeacherId)], review);
        Assert.Null(request.Mappings[0].PreviousTeacherId);
        Assert.Equal(oldTeacherId, request.Mappings[0].ExistingAliasTeacherId);
        Assert.NotNull(request.Mappings[0].ExistingAliasId);

        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Precise retarget correction");

        await confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Precise retarget correction" }, review, token));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        TeacherAlias alias = Assert.Single(await check.TeacherAliases.AsNoTracking().ToListAsync());
        Assert.Equal(newTeacherId, alias.TeacherId);
        Assert.Equal(request.Mappings[0].ExistingAliasId, alias.Id);
        Assert.Equal(request.Mappings[0].ExistingAliasCreatedAt, alias.CreatedAt);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, alias.UpdatedAt);

        // Replaying the same captured request must fail closed because the persisted state changed.
        using PendingCorrection replayPending = corrections.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection replayConfirmed = replayPending.Confirm("Precise retarget correction");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            replayConfirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Precise retarget correction" }, review, token)));
    }

    [Fact]
    public async Task ConfirmedTeacherRetargetRejectsChangedCurrentAliasNameAndRollsBack()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int oldTeacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        int newTeacherId;
        await using (Pencil2DbContext context = db.Open())
        {
            context.Teachers.Add(new Teacher { FullName = "Replacement Teacher", SchoolYear = HistoricalYear, Cin = "ZZ999999", Subject = "MATH" });
            await context.SaveChangesAsync();
            newTeacherId = await context.Teachers.Where(row => row.FullName == "Replacement Teacher").Select(row => row.Id).SingleAsync();
            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = oldTeacherId, SchoolYear = HistoricalYear, AliasName = "Prof Unresolved",
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey("Prof Unresolved"), Source = "manual:fet", NormalizerVersion = 1,
            });
            await context.SaveChangesAsync();
        }

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new AliasNameTamperingStore(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope), guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", newTeacherId)], review);
        int oldAliasId = Assert.IsType<int>(request.Mappings[0].ExistingAliasId);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Retarget alias spelling regression");

        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Retarget alias spelling regression" }, review, token)));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        TeacherAlias alias = await check.TeacherAliases.AsNoTracking().SingleAsync();
        Assert.Equal(oldAliasId, alias.Id);
        Assert.Equal(oldTeacherId, alias.TeacherId);
        Assert.Equal("Prof Unresolved", alias.AliasName);
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task PersistedAliasChangeAfterValidatedWriteIsRejectedByDatabaseVerification()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int oldTeacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        int newTeacherId;
        int oldAliasId;
        await using (Pencil2DbContext context = db.Open())
        {
            context.Teachers.Add(new Teacher { FullName = "Replacement Teacher", SchoolYear = HistoricalYear, Cin = "ZZ999999", Subject = "MATH" });
            await context.SaveChangesAsync();
            newTeacherId = await context.Teachers.Where(row => row.FullName == "Replacement Teacher").Select(row => row.Id).SingleAsync();
            var originalAlias = new TeacherAlias
            {
                TeacherId = oldTeacherId,
                SchoolYear = HistoricalYear,
                AliasName = "Prof Unresolved",
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey("Prof Unresolved"),
                Source = "manual:fet",
                NormalizerVersion = 1,
            };
            context.TeacherAliases.Add(originalAlias);
            await context.SaveChangesAsync();
            oldAliasId = originalAlias.Id;
        }

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new PersistedAliasTamperingStore(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope), guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", newTeacherId)], review);
        Assert.Null(request.Mappings[0].PreviousTeacherId);
        Assert.Equal(oldTeacherId, request.Mappings[0].ExistingAliasTeacherId);
        Assert.Equal(oldAliasId, Assert.IsType<int>(request.Mappings[0].ExistingAliasId));
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Persisted alias tamper");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Persisted alias tamper" }, review, token)));
        Assert.Contains("Persisted teacher aliases", failure.Message);

        // Rollback restores the tracked-but-untouched database state, proving the
        // verifier compared the persisted row rather than the in-memory tracker.
        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        TeacherAlias alias = Assert.Single(await check.TeacherAliases.AsNoTracking().ToListAsync());
        Assert.Equal(oldAliasId, alias.Id);
        Assert.Equal(oldTeacherId, alias.TeacherId);
        Assert.Equal("Prof Unresolved", alias.AliasName);
        Assert.Equal(1, alias.NormalizerVersion);
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    // The synchronized-tracker cases below mirror the Sol post-validation
    // timetable regression (2026-11-05, issue 18): ExecuteUpdate changes the
    // persisted row and Reload refreshes the validated tracker row, which
    // previously redefined the expected effect. Each case proves the same
    // weakness cannot move into aliases, mappings or audit.
    [Fact]
    public async Task AliasRetargetWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int oldTeacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        int newTeacherId;
        int oldAliasId;
        await using (Pencil2DbContext context = db.Open())
        {
            context.Teachers.Add(new Teacher { FullName = "Replacement Teacher", SchoolYear = HistoricalYear, Cin = "ZZ999999", Subject = "MATH" });
            await context.SaveChangesAsync();
            newTeacherId = await context.Teachers.Where(row => row.FullName == "Replacement Teacher").Select(row => row.Id).SingleAsync();
            var originalAlias = new TeacherAlias
            {
                TeacherId = oldTeacherId,
                SchoolYear = HistoricalYear,
                AliasName = "Prof Unresolved",
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey("Prof Unresolved"),
                Source = "manual:fet",
                NormalizerVersion = 1,
            };
            context.TeacherAliases.Add(originalAlias);
            await context.SaveChangesAsync();
            oldAliasId = originalAlias.Id;
        }

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new SynchronizedPersistedAliasTamperingStore(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope), guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", newTeacherId)], review);
        Assert.Null(request.Mappings[0].PreviousTeacherId);
        Assert.Equal(oldTeacherId, request.Mappings[0].ExistingAliasTeacherId);
        Assert.Equal(oldAliasId, Assert.IsType<int>(request.Mappings[0].ExistingAliasId));
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Synchronized alias tamper");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Synchronized alias tamper" }, review, token)));
        Assert.Contains("Persisted teacher aliases", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        TeacherAlias alias = Assert.Single(await check.TeacherAliases.AsNoTracking().ToListAsync());
        Assert.Equal(oldAliasId, alias.Id);
        Assert.Equal(oldTeacherId, alias.TeacherId);
        Assert.Equal("Prof Unresolved", alias.AliasName);
        Assert.Equal(1, alias.NormalizerVersion);
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task AliasCreateWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new SynchronizedPersistedAliasTamperingStore(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope), guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        Assert.Null(request.Mappings[0].ExistingAliasId);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Synchronized alias create tamper");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Synchronized alias create tamper" }, review, token)));
        Assert.Contains("Persisted teacher aliases", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    private static async Task SeedUnreviewedSectionAsync(ImportBatchTestDatabase db)
    {
        await using Pencil2DbContext context = db.Open();
        context.Sections.Add(new Section
        {
            SectionCode = "TAMPERED",
            RawName = "Unreviewed class",
            NormalizedName = "unreviewed class",
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            LevelCode = "L1",
            IsActive = true,
        });
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task SectionRetargetWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedSectionAndTimetableAsync(db, HistoricalYear);
        await SeedUnreviewedSectionAsync(db);

        await using (Pencil2DbContext context = db.Open())
        {
            context.Sections.Add(new Section
            {
                SectionCode = "REPLACEMENT",
                RawName = "Replacement class",
                NormalizedName = "replacement class",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                LevelCode = "L1",
                IsActive = true,
            });
            context.FetSectionMappings.Add(new FetSectionMapping
            {
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                SourceName = "source",
                SectionCode = "CANONICAL",
            });
            await context.SaveChangesAsync();
        }

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetSectionMappingService(
            new EfSectionStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope),
            new TestYear(HistoricalYear),
            session,
            guarded.Unit,
            guarded.AuditSink,
            new SynchronizedPersistedSectionMappingTamperingStore(new EfFetSectionMappingStore(guarded.GuardedFactory, guarded.Scope), guarded.Scope),
            guard,
            planScope: guarded.PlanScope);

        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        FetSectionCorrectionRequest request = await service.CaptureCorrectionAsync([("source", "REPLACEMENT")], review);
        Assert.Null(request.Mappings[0].PreviousSectionCode);
        Assert.Equal("CANONICAL", request.Mappings[0].ExistingSectionCode);
        Assert.NotNull(request.Mappings[0].ExistingMappingId);

        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForSection(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Synchronized mapping tamper");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Synchronized mapping tamper" }, review, token)));
        Assert.Contains("Persisted section mappings", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        FetSectionMapping mapping = Assert.Single(await check.FetSectionMappings.AsNoTracking().ToListAsync());
        Assert.Equal("CANONICAL", mapping.SectionCode);
        Assert.Equal(request.Mappings[0].ExistingMappingId, mapping.Id);
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task SectionCreateWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedSectionAndTimetableAsync(db, HistoricalYear);
        await SeedUnreviewedSectionAsync(db);

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetSectionMappingService(
            new EfSectionStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope),
            new TestYear(HistoricalYear),
            session,
            guarded.Unit,
            guarded.AuditSink,
            new SynchronizedPersistedSectionMappingTamperingStore(new EfFetSectionMappingStore(guarded.GuardedFactory, guarded.Scope), guarded.Scope),
            guard,
            planScope: guarded.PlanScope);

        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        FetSectionCorrectionRequest request = await service.CaptureCorrectionAsync([("source", "CANONICAL")], review);
        Assert.Null(request.Mappings[0].ExistingMappingId);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForSection(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Synchronized mapping create tamper");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Synchronized mapping create tamper" }, review, token)));
        Assert.Contains("Persisted section mappings", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.FetSectionMappings.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task AuditWithSynchronizedTrackerTamperIsRejectedByDatabaseVerification()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, new PersistedAuditTamperingSink(guarded.Scope, guarded.AuditSink),
            guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Synchronized audit tamper");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Synchronized audit tamper" }, review, token)));
        Assert.Contains("persisted correction audit", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task TamperedFrozenOldTeacherStateFailsBeforeAnyWrite()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope),
            new TestYear(HistoricalYear),
            session,
            guarded.Unit,
            guarded.AuditSink,
            guard: guard,
            planScope: guarded.PlanScope);

        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var tampered = request with
        {
            Mappings = request.Mappings.Select(m => m with { PreviousTeacherId = teacherId + 100, ExistingAliasId = 999999 }).ToList(),
        };

        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForTeacher(tampered, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Tampered old state");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(tampered with { Reason = "Tampered old state" }, review, token)));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(a => a.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Theory]
    [InlineData("version")]
    [InlineData("deleted")]
    public async Task TamperedFrozenExistingAliasScalarFailsBeforeAnyWrite(string field)
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int oldTeacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        int newTeacherId;
        await using (Pencil2DbContext context = db.Open())
        {
            context.Teachers.Add(new Teacher { FullName = "Replacement Teacher", SchoolYear = HistoricalYear, Cin = "ZZ999999", Subject = "MATH" });
            await context.SaveChangesAsync();
            newTeacherId = await context.Teachers.Where(row => row.FullName == "Replacement Teacher").Select(row => row.Id).SingleAsync();
            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = oldTeacherId, SchoolYear = HistoricalYear, AliasName = "Prof Unresolved",
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey("Prof Unresolved"), Source = "manual:fet", NormalizerVersion = 1,
            });
            await context.SaveChangesAsync();
        }

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", newTeacherId)], review);
        FetTeacherCorrectionRequest tampered = field == "version"
            ? request with { Mappings = request.Mappings.Select(m => m with { ExistingAliasNormalizerVersion = 99 }).ToList() }
            : request with { Mappings = request.Mappings.Select(m => m with { ExistingAliasDeleted = true }).ToList() };

        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(tampered, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Tampered existing alias scalar");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(
                    tampered with { Reason = "Tampered existing alias scalar" }, review, token)));
        Assert.Contains("does not match the persisted FET state", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        TeacherAlias alias = Assert.Single(await check.TeacherAliases.AsNoTracking().ToListAsync());
        Assert.Equal(oldTeacherId, alias.TeacherId);
        Assert.Equal(1, alias.NormalizerVersion);
        Assert.Null(alias.DeletedAt);
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task AliasTimestampChangeWithoutRevisionInvalidatesPreparedCorrection()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        await using (Pencil2DbContext context = db.Open())
        {
            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = teacherId, SchoolYear = HistoricalYear, AliasName = "Prof Unresolved",
                AliasNormalized = TeacherNameKey.NormalizeIdentityKey("Prof Unresolved"), Source = "manual:fet", NormalizerVersion = 1,
            });
            await context.SaveChangesAsync();
        }

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        await using (Pencil2DbContext context = db.Open())
        {
            TeacherAlias alias = await context.TeacherAliases.SingleAsync();
            alias.CreatedAt = alias.CreatedAt.AddYears(-1);
            await context.SaveChangesAsync();
        }

        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Stale alias provenance");
        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Stale alias provenance" }, review, token)));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Equal("Prof Unresolved", (await check.TeacherAliases.AsNoTracking().SingleAsync()).AliasName);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Theory]
    [InlineData("content")]
    [InlineData("revision")]
    public async Task TimetableTamperAfterCaptureFailsClosedBeforeAnyWrite(string tamper)
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        string originalJson;
        await using (Pencil2DbContext context = db.Open())
        {
            TimetableDataRow timetable = await context.TimetableData.SingleAsync();
            originalJson = timetable.DataJson;
            if (tamper == "content")
            {
                string tamperedJson = originalJson.TrimEnd() + " ";
                await context.TimetableData
                    .Where(row => row.Id == timetable.Id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(row => row.DataJson, tamperedJson)
                        .SetProperty(row => row.UpdatedAt, request.ExpectedTimetableUpdatedAt!.Value))
                    .ConfigureAwait(true);
            }
            else
            {
                await context.TimetableData
                    .Where(row => row.Id == timetable.Id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(row => row.Revision, row => row.Revision + 1))
                    .ConfigureAwait(true);
            }
        }

        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Timetable stale correction");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Timetable stale correction" }, review, token)));
        Assert.Contains(tamper == "content"
            ? "content changed since the correction was prepared"
            : "changed since the correction was prepared", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        TimetableDataRow persisted = await check.TimetableData.AsNoTracking().SingleAsync();
        Assert.Equal(tamper == "content" ? 1 : 2, persisted.Revision);
        Assert.Equal(tamper == "content" ? originalJson.TrimEnd() + " " : originalJson, persisted.DataJson);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task MissingPersistedAuditRollsBackWhenCallerCatchesNestedFailure()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, new MissingFetCorrectionAuditSink(), guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Missing audit rollback");

        await confirmed.ExecuteAsync(token => guarded.Unit.ExecuteAsync(async nestedToken =>
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Missing audit rollback" }, review, nestedToken));
        }, token));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task ExtraSameTypeAuditWithActivePlanRollsBackAliasTimetableAndAudit()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, new ExtraFetCorrectionAuditSink(guarded.Scope, guarded.AuditSink),
            guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Extra audit effect");

        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Extra audit effect" }, review, token)));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task ExtraSameTypeTeacherAliasWithActivePlanRollsBackAllEffects()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new ExtraTeacherAliasStore(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope), guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Extra teacher alias effect");

        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Extra teacher alias effect" }, review, token)));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task MissingTeacherAliasEffectRollsBackTimetableAndAudit()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(
            new NoOpTeacherAliasStore(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope)),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Missing alias effect");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token =>
                service.CorrectHistoricalMappingsAsync(request with { Reason = "Missing alias effect" }, review, token)));
        Assert.Contains("did not validate every expected effect", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task SessionInvalidationAfterPlanCompletionRejectsOuterCommit()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Final session check");

        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(token => guarded.Unit.ExecuteAsync(async nestedToken =>
        {
            await service.CorrectHistoricalMappingsAsync(request with { Reason = "Final session check" }, review, nestedToken);
            session.CorrectionStamp = session.CorrectionStamp with { ContextGeneration = 2 };
        }, token)));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task PersistedEffectTamperAfterPlanCompletionRejectsOuterCommit()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int teacherId = await SeedTeacherAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetTeacherMappingService(new EfTeacherImportStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink, guard: guard, planScope: guarded.PlanScope);
        FetTeacherReview review = Assert.IsType<FetTeacherReview>((await service.GetReviewAsync()).Review);
        FetTeacherCorrectionRequest request = await service.CaptureCorrectionAsync([("T_UNRESOLVED", teacherId)], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForTeacher(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Post-completion tamper");

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            confirmed.ExecuteAsync(token => guarded.Unit.ExecuteAsync(async nestedToken =>
            {
                await service.CorrectHistoricalMappingsAsync(
                    request with { Reason = "Post-completion tamper" }, review, nestedToken).ConfigureAwait(false);

                // Mutate the already-completed effect before the outer commit; the
                // plan must re-read persisted state and reject the commit.
                await using DbContextLease lease = guarded.Scope.Lease();
                Pencil2DbContext context = lease.Context;
                await context.TimetableData
                    .Where(row => row.SchoolYear == HistoricalYear && row.CycleCode == Cycle)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(row => row.Revision, row => row.Revision + 1),
                        nestedToken)
                    .ConfigureAwait(false);
            }, token)));
        Assert.Contains("before final commit", failure.Message);

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.TeacherAliases.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetTeacherMapping").ToListAsync());
    }

    [Fact]
    public async Task MissingPersistedSectionMappingRejectsAndRollsBackTimetableAndAudit()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedSectionAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetSectionMappingService(new EfSectionStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink,
            new MissingSectionMappingStore(new EfFetSectionMappingStore(guarded.GuardedFactory, guarded.Scope)),
            guard, planScope: guarded.PlanScope);
        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        FetSectionCorrectionRequest request = await service.CaptureCorrectionAsync([("source", "CANONICAL")], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForSection(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Missing mapping effect");

        await Assert.ThrowsAsync<InvalidOperationException>(() => confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Missing mapping effect" }, review, token)));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.FetSectionMappings.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task ExtraSameTypeSectionMappingWithActivePlanRollsBackAllEffects()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedSectionAndTimetableAsync(db, HistoricalYear);
        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetSectionMappingService(new EfSectionStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope), new TestYear(HistoricalYear),
            session, guarded.Unit, guarded.AuditSink,
            new ExtraSectionMappingStore(new EfFetSectionMappingStore(guarded.GuardedFactory, guarded.Scope), guarded.Scope),
            guard, planScope: guarded.PlanScope);
        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        FetSectionCorrectionRequest request = await service.CaptureCorrectionAsync([("source", "CANONICAL")], review);
        var execution = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = execution.Prepare(FetMappingCorrection.ForSection(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Extra section mapping effect");

        await Assert.ThrowsAsync<BusinessRuleException>(() => confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Extra section mapping effect" }, review, token)));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        Assert.Empty(await check.FetSectionMappings.ToListAsync());
        Assert.Equal(1, (await check.TimetableData.AsNoTracking().SingleAsync()).Revision);
        Assert.Empty(await check.AuditLog.Where(row => row.EntityType == "FetSectionMapping").ToListAsync());
    }

    [Fact]
    public async Task SectionRetargetCorrectionAppliesPreciseExistingMapping()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        await SeedSectionAndTimetableAsync(db, HistoricalYear);

        await using (Pencil2DbContext context = db.Open())
        {
            context.Sections.Add(new Section
            {
                SectionCode = "REPLACEMENT",
                RawName = "Replacement class",
                NormalizedName = "replacement class",
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                LevelCode = "L1",
                IsActive = true,
            });
            context.FetSectionMappings.Add(new FetSectionMapping
            {
                SchoolYear = HistoricalYear,
                CycleCode = Cycle,
                SourceName = "source",
                SectionCode = "CANONICAL",
            });
            await context.SaveChangesAsync();
        }

        var guarded = CreateGuardedProductionHarness(db);
        var session = new TestCorrectionSession(Cycle, HistoricalYear);
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
        var service = new FetSectionMappingService(
            new EfSectionStore(guarded.GuardedFactory, guarded.Scope),
            new EfTimetableDataStore(guarded.GuardedFactory, guarded.Scope),
            new TestYear(HistoricalYear),
            session,
            guarded.Unit,
            guarded.AuditSink,
            new EfFetSectionMappingStore(guarded.GuardedFactory, guarded.Scope),
            guard,
            planScope: guarded.PlanScope);

        FetSectionReview review = Assert.IsType<FetSectionReview>((await service.GetAllAsync()).Review);
        var request = await service.CaptureCorrectionAsync([("source", "REPLACEMENT")], review);
        Assert.Null(request.Mappings[0].PreviousSectionCode);
        Assert.Equal("CANONICAL", request.Mappings[0].ExistingSectionCode);
        Assert.NotNull(request.Mappings[0].ExistingMappingId);

        var corrections = new CorrectionExecution(session, Clock);
        using PendingCorrection pending = corrections.Prepare(FetMappingCorrection.ForSection(request, Cycle));
        using ConfirmedCorrection confirmed = pending.Confirm("Precise section retarget");

        await confirmed.ExecuteAsync(token =>
            service.CorrectHistoricalMappingsAsync(request with { Reason = "Precise section retarget" }, review, token));

        await using Pencil2DbContext check = guarded.GuardedFactory.CreateDbContext();
        FetSectionMapping mapping = Assert.Single(await check.FetSectionMappings.AsNoTracking().ToListAsync());
        Assert.Equal("REPLACEMENT", mapping.SectionCode);
        Assert.Equal(request.Mappings[0].ExistingMappingId, mapping.Id);
        Assert.Equal(request.Mappings[0].ExistingMappingCreatedAt, mapping.CreatedAt);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, mapping.UpdatedAt);
        Assert.Equal("Canonical class", (await check.Sections.SingleAsync(s => s.SectionCode == "CANONICAL")).RawName);
    }

    private static TimetableActivity Activity(string id, string subgroup, Pencil2.Application.Timetable.TeacherIdentity teacher) =>
        new(id, "T1", new SubjectIdentity("MATH", "Math"), $"source:{subgroup}", RoomIdentity.Unassigned,
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1), teacher,
            [new StudentGroupReference("source", subgroup, $"source:{subgroup}")],
            ActivitySourceMetadata.FromFet(id, null));
}
