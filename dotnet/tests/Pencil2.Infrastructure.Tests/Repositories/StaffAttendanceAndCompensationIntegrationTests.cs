using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Application.Data;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Repositories;

public sealed class StaffAttendanceAndCompensationIntegrationTests
{
    private const string SchoolYear = "2025/2026";
    private const string OtherYear = "2024/2025";

    private static (Pencil2DbContextFactory Factory, AmbientDbScope Ambient, string DbPath) CreateFactory(
        TimeProvider? clock = null)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-staff-tests-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true, clock);
        var ambient = new AmbientDbScope(factory);
        return (factory, ambient, dbPath);
    }

    private static async Task<Pencil2DbContext> MigratedContextAsync(Pencil2DbContextFactory factory)
    {
        Pencil2DbContext db = factory.CreateDbContext();
        IMigrator migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync();
        db.Cycles.AddRange(
            new Pencil2.Domain.Lookups.Cycle { Code = CycleCodes.Primary, LabelAr = "الابتدائي", IsActive = true },
            new Pencil2.Domain.Lookups.Cycle { Code = CycleCodes.Collegial, LabelAr = "الإعدادي", IsActive = true },
            new Pencil2.Domain.Lookups.Cycle { Code = CycleCodes.Qualifiant, LabelAr = "التأهيلي", IsActive = true });
        foreach (int teacherId in new[] { 10, 20, 30, 40, 50, 51, 60, 70, 71, 80, 101, 102 })
        {
            db.Teachers.Add(new Teacher
            {
                Id = teacherId,
                SchoolYear = SchoolYear,
                FullName = $"Teacher {teacherId}",
                Active = true,
            });
        }
        await db.SaveChangesAsync();
        return db;
    }

    private static void TryDelete(string path)
    {
        try { TestDb.ClearPool(path); } catch { }
        foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            try { File.Delete(path + suffix); } catch { }
        }
    }

    [Fact]
    public async Task BatchInsertDetectsFullDayVsHalfDayOverlapAndIntraBatchDuplicates()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var repo = new EfStaffAttendanceRepository(factory, ambient);
                DateOnly day1 = new(2026, 4, 13);
                DateOnly day2 = new(2026, 4, 14);

                // 1. Two independent half-days (Morning + Afternoon) on day1 are both allowed.
                var morning = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 10,
                    TeacherName = "أحمد العلوي",
                    AttendanceDate = day1,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Morning,
                };
                var afternoon = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 10,
                    TeacherName = "أحمد العلوي",
                    AttendanceDate = day1,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Afternoon,
                };

                StaffAttendanceBatchOutcome outcome1 = await repo.SaveBatchAsync([morning, afternoon]);
                Assert.Equal(2, outcome1.SavedCount);
                Assert.Empty(outcome1.Duplicates);
                Assert.Equal(2, outcome1.SavedDates.Count);

                // 2. FullDay on day1 overlaps with existing Morning and Afternoon.
                var fullDayConflict = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 10,
                    TeacherName = "أحمد العلوي",
                    AttendanceDate = day1,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.FullDay,
                };
                StaffAttendanceBatchOutcome outcome2 = await repo.SaveBatchAsync([fullDayConflict]);
                Assert.Equal(0, outcome2.SavedCount);
                StaffAttendanceDuplicate dup = Assert.Single(outcome2.Duplicates);
                Assert.Equal(day1, dup.Date);
                Assert.Equal(AbsencePeriod.FullDay, dup.Period);
                Assert.Equal(morning.Id, dup.ExistingId);

                // 3. Intra-batch conflict: [FullDay, Morning] in same batch on day2.
                var fullDayDay2 = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 10,
                    TeacherName = "أحمد العلوي",
                    AttendanceDate = day2,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.FullDay,
                };
                var morningDay2 = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 10,
                    TeacherName = "أحمد العلوي",
                    AttendanceDate = day2,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Morning,
                };

                StaffAttendanceBatchOutcome outcome3 = await repo.SaveBatchAsync([fullDayDay2, morningDay2]);
                Assert.Equal(1, outcome3.SavedCount);
                StaffAttendanceDuplicate intraDup = Assert.Single(outcome3.Duplicates);
                Assert.Equal(day2, intraDup.Date);
                Assert.Equal(AbsencePeriod.Morning, intraDup.Period);
                Assert.Equal(fullDayDay2.Id, intraDup.ExistingId);

                // 4. Reverse order intra-batch conflict: [Afternoon, FullDay] on day3.
                DateOnly day3 = new(2026, 4, 15);
                var afternoonDay3 = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 10,
                    TeacherName = "أحمد العلوي",
                    AttendanceDate = day3,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Afternoon,
                };
                var fullDayDay3 = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 10,
                    TeacherName = "أحمد العلوي",
                    AttendanceDate = day3,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.FullDay,
                };

                StaffAttendanceBatchOutcome outcome4 = await repo.SaveBatchAsync([afternoonDay3, fullDayDay3]);
                Assert.Equal(1, outcome4.SavedCount);
                StaffAttendanceDuplicate reverseDup = Assert.Single(outcome4.Duplicates);
                Assert.Equal(day3, reverseDup.Date);
                Assert.Equal(AbsencePeriod.FullDay, reverseDup.Period);
                Assert.Equal(afternoonDay3.Id, reverseDup.ExistingId);
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task BatchInsertDistinguishesTeachersWithSameNameByTeacherIdAndMatchesTrimmedNameForLegacy()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var repo = new EfStaffAttendanceRepository(factory, ambient);
                DateOnly day = new(2026, 4, 20);

                // Two different teachers who happen to share the same name but have distinct IDs:
                var teacher1 = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 101,
                    TeacherName = "محمد التازي",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.FullDay,
                };
                var teacher2 = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 102,
                    TeacherName = "محمد التازي",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.FullDay,
                };

                StaffAttendanceBatchOutcome outcome = await repo.SaveBatchAsync([teacher1, teacher2]);
                Assert.Equal(2, outcome.SavedCount);
                Assert.Empty(outcome.Duplicates);

                // Legacy row with null TeacherId matches by trimmed name:
                var legacyDuplicate = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = null,
                    TeacherName = "  محمد التازي  ",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.FullDay,
                };
                StaffAttendanceBatchOutcome outcomeLegacy = await repo.SaveBatchAsync([legacyDuplicate]);
                Assert.Equal(0, outcomeLegacy.SavedCount);
                Assert.Single(outcomeLegacy.Duplicates);
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task UpdateAllowsSelfUpdateAndRejectsOverlapConflict()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var repo = new EfStaffAttendanceRepository(factory, ambient);
                DateOnly day = new(2026, 5, 4);

                var morning = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 20,
                    TeacherName = "فاطمة الزهراء",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Morning,
                    Reason = "رخصة",
                };
                var afternoon = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 20,
                    TeacherName = "فاطمة الزهراء",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Afternoon,
                    Reason = "رخصة",
                };

                await repo.SaveBatchAsync([morning, afternoon]);

                // 1. Self-update: updating notes/reason on afternoon without changing date/period succeeds
                afternoon.Notes = "تم التحديث بنجاح";
                afternoon.Reason = "لقاء تربوي";
                await repo.UpdateAsync(afternoon);

                StaffAttendanceRecord? updated = await repo.FindByIdAsync(afternoon.Id);
                Assert.NotNull(updated);
                Assert.Equal("تم التحديث بنجاح", updated!.Notes);
                Assert.Equal("لقاء تربوي", updated.Reason);

                // 2. Overlap update: attempting to change afternoon period to Morning conflicts with morning record
                afternoon.AbsencePeriod = AbsencePeriod.Morning;
                var ex1 = await Assert.ThrowsAsync<BusinessRuleException>(() => repo.UpdateAsync(afternoon));
                Assert.Contains("تعارض", ex1.Message);

                // 3. Overlap update: attempting to change afternoon period to FullDay conflicts with morning record
                afternoon.AbsencePeriod = AbsencePeriod.FullDay;
                var ex2 = await Assert.ThrowsAsync<BusinessRuleException>(() => repo.UpdateAsync(afternoon));
                Assert.Contains("تعارض", ex2.Message);
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task UpdateRejectsMissingRecordSoftDeletedRecordAndSchoolYearMismatch()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var repo = new EfStaffAttendanceRepository(factory, ambient);
                DateOnly day = new(2026, 5, 11);

                var record = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 30,
                    TeacherName = "كريم العلمي",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Morning,
                };
                await repo.SaveBatchAsync([record]);

                // 1. Non-existent record ID
                var nonExistent = new StaffAttendanceRecord
                {
                    Id = 999999,
                    SchoolYear = SchoolYear,
                    TeacherId = 30,
                    TeacherName = "كريم العلمي",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Morning,
                };
                var exMissing = await Assert.ThrowsAsync<BusinessRuleException>(() => repo.UpdateAsync(nonExistent));
                Assert.Contains("لم يتم العثور على السجل", exMissing.Message);

                // 2. SchoolYear mismatch
                var mismatch = new StaffAttendanceRecord
                {
                    Id = record.Id,
                    SchoolYear = OtherYear,
                    TeacherId = 30,
                    TeacherName = "كريم العلمي",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Morning,
                };
                var exYear = await Assert.ThrowsAsync<BusinessRuleException>(() => repo.UpdateAsync(mismatch));
                Assert.Contains("للسنة الدراسية", exYear.Message);

                // 3. Soft-deleted record cannot be updated
                await repo.DeleteAsync(record.Id);
                var exDeleted = await Assert.ThrowsAsync<BusinessRuleException>(() => repo.UpdateAsync(record));
                Assert.Contains("لم يتم العثور على السجل", exDeleted.Message);
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task DeleteSoftDeletesAndExcludesFromQueriesAndConflicts()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var repo = new EfStaffAttendanceRepository(factory, ambient);
                DateOnly day = new(2026, 5, 18);

                var record = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 40,
                    TeacherName = "سارة الإدريسي",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.FullDay,
                };
                await repo.SaveBatchAsync([record]);
                Assert.NotNull(await repo.FindByIdAsync(record.Id));

                // Soft-delete
                await repo.DeleteAsync(record.Id);

                // Excluded from FindByIdAsync
                Assert.Null(await repo.FindByIdAsync(record.Id));

                // Excluded from QueryAsync
                IReadOnlyList<StaffAttendanceRecord> query = await repo.QueryAsync(
                    new StaffAttendanceEntryFilter(SchoolYear, day, day, null));
                Assert.Empty(query);

                // Row still exists in raw table with DeletedAt set (soft-delete audit check)
                await using (Pencil2DbContext raw = factory.CreateDbContext())
                {
                    StaffAttendanceRecord rawRow = await raw.StaffAttendanceRecords
                        .IgnoreQueryFilters()
                        .SingleAsync(r => r.Id == record.Id);
                    Assert.NotNull(rawRow.DeletedAt);
                }

                // New record on the same date for the same teacher can now be saved without conflict
                var replacement = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 40,
                    TeacherName = "سارة الإدريسي",
                    AttendanceDate = day,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.FullDay,
                };
                StaffAttendanceBatchOutcome outcome = await repo.SaveBatchAsync([replacement]);
                Assert.Equal(1, outcome.SavedCount);
                Assert.Empty(outcome.Duplicates);
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task CompensationGetSessionsForTeacherAndDateIncludesCompletedOldRowsWithoutSixtyDayCap()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var compRepo = new EfCompensationRepository(factory, ambient);
                DateOnly ninetyDaysAgo = new(2026, 1, 10);
                DateOnly today = new(2026, 4, 10);

                var sessionPending = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 50,
                    TeacherName = "يوسف المنصوري",
                    AbsenceDate = ninetyDaysAgo,
                    Section = "1AS-1",
                    PeriodSlot = "h1",
                    Compensated = false,
                };
                var sessionDone = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 50,
                    TeacherName = "يوسف المنصوري",
                    AbsenceDate = ninetyDaysAgo,
                    Section = "1AS-2",
                    PeriodSlot = "h2",
                    Compensated = true,
                    CompensatedDate = ninetyDaysAgo,
                };
                var sessionOtherTeacher = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 51,
                    TeacherName = "أستاذ آخر",
                    AbsenceDate = ninetyDaysAgo,
                    Section = "2AS-1",
                    PeriodSlot = "h3",
                    Compensated = false,
                };

                await compRepo.InsertIgnoreBatchAsync([sessionPending, sessionDone, sessionOtherTeacher]);

                // QueryAsync applies 60-day cap for completed rows: sessionDone (90 days old) must be excluded
                var filter = new CompensationFilter(SchoolYear, ninetyDaysAgo, today, null, null, null, null);
                IReadOnlyList<CompensationSession> queried = await compRepo.QueryAsync(filter);
                Assert.DoesNotContain(queried, s => s.Id == sessionDone.Id);

                // GetSessionsForTeacherAndDateAsync must NOT apply 60-day cap and must return BOTH pending and completed sessions
                IReadOnlyList<CompensationSession> sessions = await compRepo.GetSessionsForTeacherAndDateAsync(
                    SchoolYear, 50, "يوسف المنصوري", ninetyDaysAgo);
                Assert.Equal(2, sessions.Count);
                Assert.Contains(sessions, s => s.Id == sessionPending.Id && !s.Compensated);
                Assert.Contains(sessions, s => s.Id == sessionDone.Id && s.Compensated);
                // Must not include session of other teacher
                Assert.DoesNotContain(sessions, s => s.Id == sessionOtherTeacher.Id);
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task CompensationReconcileSessionsDeletesAndInsertsAtomically()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var compRepo = new EfCompensationRepository(factory, ambient);
                DateOnly date = new(2026, 4, 1);

                var oldPending1 = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 60,
                    TeacherName = "حمزة بنجلون",
                    AbsenceDate = date,
                    Section = "TC-1",
                    PeriodSlot = "h1",
                    Compensated = false,
                };
                var oldPending2 = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 60,
                    TeacherName = "حمزة بنجلون",
                    AbsenceDate = date,
                    Section = "TC-2",
                    PeriodSlot = "h2",
                    Compensated = false,
                };
                await compRepo.InsertIgnoreBatchAsync([oldPending1, oldPending2]);

                // Reconcile: delete h1, keep h2, add h3
                var newSession = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 60,
                    TeacherName = "حمزة بنجلون",
                    AbsenceDate = date,
                    Section = "TC-3",
                    PeriodSlot = "h3",
                    Compensated = false,
                };

                await compRepo.ReconcileSessionsAsync([oldPending1.Id], [newSession]);

                IReadOnlyList<CompensationSession> current = await compRepo.GetSessionsForTeacherAndDateAsync(
                    SchoolYear, 60, "حمزة بنجلون", date);
                Assert.Equal(2, current.Count);
                Assert.DoesNotContain(current, s => s.PeriodSlot == "h1");
                Assert.Contains(current, s => s.PeriodSlot == "h2");
                Assert.Contains(current, s => s.PeriodSlot == "h3");

                // Check raw DB to ensure h1 was soft-deleted
                await using (Pencil2DbContext raw = factory.CreateDbContext())
                {
                    CompensationSession rawDeleted = await raw.CompensationSessions
                        .IgnoreQueryFilters()
                        .SingleAsync(s => s.Id == oldPending1.Id);
                    Assert.NotNull(rawDeleted.DeletedAt);
                }
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task CompensationReconcileSessionsRejectsDeletingCompletedHistory()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var compRepo = new EfCompensationRepository(factory, ambient);
                DateOnly date = new(2026, 4, 2);

                var completedSession = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 70,
                    TeacherName = "مريم الصقلي",
                    AbsenceDate = date,
                    Section = "1AS-3",
                    PeriodSlot = "h1",
                    Compensated = true,
                    CompensatedDate = date,
                };
                await compRepo.InsertIgnoreBatchAsync([completedSession]);

                // Attempt to reconcile deleting a completed session must throw and be rejected
                var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
                    compRepo.ReconcileSessionsAsync([completedSession.Id], []));
                Assert.Contains("مكتملة", ex.Message);

                // Verify completed session was not soft-deleted
                IReadOnlyList<CompensationSession> remaining = await compRepo.GetSessionsForTeacherAndDateAsync(
                    SchoolYear, 70, "مريم الصقلي", date);
                Assert.Single(remaining);
                Assert.True(remaining[0].Compensated);
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task AtomicRollbackWhenReconciliationFailsRollsBackAttendanceUpdate()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var attendanceRepo = new EfStaffAttendanceRepository(factory, ambient);
                var compRepo = new EfCompensationRepository(factory, ambient);
                var uow = new EfUnitOfWork(ambient);

                DateOnly date = new(2026, 4, 3);
                var attendance = new StaffAttendanceRecord
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 80,
                    TeacherName = "خالد العمراني",
                    AttendanceDate = date,
                    Type = AttendanceType.Absence,
                    AbsencePeriod = AbsencePeriod.Morning,
                    Reason = "رخصة أصلية",
                };
                await attendanceRepo.SaveBatchAsync([attendance]);

                var completedSession = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 80,
                    TeacherName = "خالد العمراني",
                    AbsenceDate = date,
                    Section = "2AS-1",
                    PeriodSlot = "h1",
                    Compensated = true,
                    CompensatedDate = date,
                };
                await compRepo.InsertIgnoreBatchAsync([completedSession]);

                // Now simulate the coordinated update flow inside UnitOfWork:
                // Attendance is updated, but reconciliation throws because a completed session cannot be deleted.
                await Assert.ThrowsAsync<BusinessRuleException>(async () =>
                {
                    await uow.ExecuteAsync(async ct =>
                    {
                        attendance.Reason = "سبب معدل لن يتم حفظه";
                        attendance.AbsencePeriod = AbsencePeriod.Afternoon;
                        await attendanceRepo.UpdateAsync(attendance, ct);

                        // Reconciliation fails due to completed session in toDeleteIds:
                        await compRepo.ReconcileSessionsAsync([completedSession.Id], [], ct);
                    });
                });

                // Verify that attendance update was rolled back completely!
                StaffAttendanceRecord? currentAttendance = await attendanceRepo.FindByIdAsync(attendance.Id);
                Assert.NotNull(currentAttendance);
                Assert.Equal("رخصة أصلية", currentAttendance!.Reason);
                Assert.Equal(AbsencePeriod.Morning, currentAttendance.AbsencePeriod);
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task CompensationSessionAuditRetainsKnownCycleAndNullForUnknownCycle()
    {
        (var factory, var ambient, string path) = CreateFactory();
        try
        {
            await using (await MigratedContextAsync(factory))
            {
                var compRepo = new EfCompensationRepository(factory, ambient);
                DateOnly date = new(2026, 4, 20);

                var sessionWithCycle = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 70,
                    TeacherName = "أستاذ معروف السلك",
                    AbsenceDate = date,
                    Section = "1AS-1",
                    PeriodSlot = "h1",
                    Compensated = false,
                    CycleCode = CycleCodes.Collegial,
                };

                var sessionWithoutCycle = new CompensationSession
                {
                    SchoolYear = SchoolYear,
                    TeacherId = 71,
                    TeacherName = "أستاذ بدون سلك",
                    AbsenceDate = date,
                    Section = "1AS-2",
                    PeriodSlot = "h2",
                    Compensated = false,
                    CycleCode = null,
                };

                await compRepo.InsertIgnoreBatchAsync([sessionWithCycle, sessionWithoutCycle]);

                await using (Pencil2DbContext db = factory.CreateDbContext())
                {
                    AuditLogEntry auditWithCycle = await db.AuditLog.AsNoTracking().SingleAsync(
                        a => a.EntityType == nameof(CompensationSession)
                             && a.EntityId == sessionWithCycle.Id.ToString(CultureInfo.InvariantCulture)
                             && a.Action == AuditAction.Created);
                    Assert.Equal(CycleCodes.Collegial, auditWithCycle.CycleCode);

                    AuditLogEntry auditWithoutCycle = await db.AuditLog.AsNoTracking().SingleAsync(
                        a => a.EntityType == nameof(CompensationSession)
                             && a.EntityId == sessionWithoutCycle.Id.ToString(CultureInfo.InvariantCulture)
                             && a.Action == AuditAction.Created);
                    Assert.Null(auditWithoutCycle.CycleCode);
                }

                // Verify updating/marking done also retains the cycle code on update audit entry
                await compRepo.SetDoneAsync([sessionWithCycle.Id], true, date);

                await using (Pencil2DbContext db = factory.CreateDbContext())
                {
                    AuditLogEntry auditUpdatedWithCycle = await db.AuditLog.AsNoTracking().SingleAsync(
                        a => a.EntityType == nameof(CompensationSession)
                             && a.EntityId == sessionWithCycle.Id.ToString(CultureInfo.InvariantCulture)
                             && a.Action == AuditAction.Updated);
                    Assert.Equal(CycleCodes.Collegial, auditUpdatedWithCycle.CycleCode);
                }
            }
        }
        finally
        {
            TryDelete(path);
        }
    }
}
