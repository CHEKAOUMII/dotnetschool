using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class TeacherProfilePersistenceTests
{
    private const string Year = "2025/2026";
    private const long ActorId = 7;

    [Fact]
    public async Task AggregateRoundTripsChildrenAndKeepsBlankZeroFalseDistinct()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        var profiles = new EfTeacherProfileDetailsRepository(db.Factory, db.Scope);
        int teacherId = teachers.Add(new Teacher
        {
            SchoolYear = Year,
            FullName = "أستاذة تجريبية",
            Ppr = "P-1",
        });        TeacherProfileDetailsSnapshot? result = await profiles.SaveAsync(Request(teacherId,
            new TeacherProfileDetailsData
            {
                Nationality = null,
                SalaryScale = "10",
                WeeklySupportHours = 0,
                WeeklyActivityHours = 0,
                ChildrenCount = 0,
                SpouseWorksInMinistry = false,
                InspectionScore = 0,
            },
            [
                new TeacherQualificationEntry("academic", "الإجازة", "الرياضيات", "الجامعة", "2011"),
                new TeacherQualificationEntry("professional", "التأهيل", "الديداكتيك", "المركز", "2013"),
            ],
            [
                new TeacherServiceEntry("مدرسة", "مؤسسة النهضة", "مراكش", "مراكش", "2012-09-01", "2015-08-31"),
                new TeacherServiceEntry("مدرسة", "ثانوية ابن الهيثم", "مراكش", "مراكش", "2015-09-01", "إلى الآن"),
            ]));

        Assert.NotNull(result);
        Assert.Null(result.Data.Nationality);
        Assert.Equal(0, result.Data.WeeklySupportHours);
        Assert.Equal(0, result.Data.ChildrenCount);
        Assert.False(result.Data.SpouseWorksInMinistry);
        Assert.Equal(2, result.Qualifications.Count);
        Assert.Equal(2, result.ServiceHistory.Count);

        TeacherProfileDetailsSnapshot? reloaded = await profiles.GetAsync(teacherId, Year);
        Assert.NotNull(reloaded);
        Assert.Equal("10", reloaded.Data.SalaryScale);
        Assert.Equal(0, reloaded.Data.InspectionScore);
        Assert.Null(reloaded.Data.Notes);
        Assert.Equal("التأهيل", reloaded.Qualifications[1].Title);
        Assert.Equal("إلى الآن", reloaded.ServiceHistory[1].ToDate);
    }
    [Fact]
    public async Task ChildOnlyEditStampsTheAggregateAndWritesAudit()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        var profiles = new EfTeacherProfileDetailsRepository(db.Factory, db.Scope);
        int teacherId = teachers.Add(new Teacher { SchoolYear = Year, FullName = "أستاذة تجريبية" });
        TeacherProfileDetailsData data = new() { Nationality = "مغربية", Notes = "ثابت" };
        TeacherProfileDetailsSnapshot? created = await profiles.SaveAsync(Request(teacherId, data,
            [new TeacherQualificationEntry("academic", "الشهادة الأولى", "الرياضيات", "الجامعة", "2010")],
            [], expectAbsent: true));
        Assert.NotNull(created);
        DateTime? firstStamp = created.UpdatedAt;
        Assert.NotNull(firstStamp);

        int profileId;
        await using (Pencil2DbContext read = db.Factory.CreateDbContext())
        {
            profileId = await read.TeacherProfileDetails.AsNoTracking()
                .Where(x => x.TeacherId == teacherId && x.SchoolYear == Year)
                .Select(x => x.Id).SingleAsync();
        }

        TeacherProfileDetailsSnapshot? updated = await profiles.SaveAsync(Request(teacherId, data,
            [new TeacherQualificationEntry("academic", "الشهادة الأولى", "الرياضيات", "الجامعة", "2010"),
             new TeacherQualificationEntry("professional", "شهادة جديدة", "الديداكتيك", "المركز", "2024")],
            [], expectAbsent: false, expectedUpdatedAt: firstStamp));

        Assert.NotNull(updated);
        Assert.True(updated.UpdatedAt > firstStamp);
        Assert.Equal(2, updated.Qualifications.Count);

        await using Pencil2DbContext verify = db.Factory.CreateDbContext();
        string entityId = profileId.ToString(CultureInfo.InvariantCulture);
        List<AuditLogEntry> audits = await verify.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(TeacherProfileDetails) && a.EntityId == entityId)
            .OrderBy(a => a.Id).ToListAsync();
        Assert.Contains(audits, a => a.Action == AuditAction.Created);
        Assert.Contains(audits, a => a.Action == AuditAction.Updated);
        Assert.All(audits, a => Assert.Equal(ActorId, a.ActorUserId));
    }
    [Fact]
    public async Task ConcurrentCreationAfterAbsentLoadIsRefused()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        var profiles = new EfTeacherProfileDetailsRepository(db.Factory, db.Scope);
        int teacherId = teachers.Add(new Teacher { SchoolYear = Year, FullName = "أستاذة تجريبية" });

        await profiles.SaveAsync(Request(teacherId, new TeacherProfileDetailsData(),
            [], [], expectAbsent: true));

        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(
            () => profiles.SaveAsync(Request(teacherId,
                new TeacherProfileDetailsData { Nationality = "مغربية" },
                [], [], expectAbsent: true)));
        Assert.Equal("CONCURRENT_CHANGE", error.Code);
    }

    [Fact]
    public async Task RosterCountsEveryEnrolmentNotOnlyPupilsWithGrades()
    {
        await using TestDatabase db = await TestDatabase.CreateAsync();
        var students = new EfStudentRepository(db.Factory, null, db.Scope);
        await students.UpsertBulkAsync(
        [
            new StudentBulkUpsert(new Student
            {
                Code = "M1", FullName = "تلميذة نشطة", SchoolYear = Year, CycleCode = "secondary_collegial",
                Section = "2APIC-1", Level = "الثانية إعدادي", SchoolName = "ثانوية ابن الهيثم",
            }, StudentStatus.Active),
            new StudentBulkUpsert(new Student
            {
                Code = "M2", FullName = "تلميذة منقطعة", SchoolYear = Year, CycleCode = "secondary_collegial",
                Section = "2APIC-1", Level = "الثانية إعدادي", SchoolName = "ثانوية ابن الهيثم",
            }, StudentStatus.Dropout),
            new StudentBulkUpsert(new Student
            {
                Code = "M3", FullName = "تلميذ آخر", SchoolYear = Year, CycleCode = "secondary_collegial",
                Section = "2APIC-2", Level = "الثانية إعدادي", SchoolName = "ثانوية ابن الهيثم",
            }, StudentStatus.Active),
        ], "secondary_collegial");

        var roster = new EfTeacherRosterQuery(db.Factory, db.Scope);
        IReadOnlyList<TeacherRosterSection> rows = await roster.ListSectionsAsync(Year, "secondary_collegial");

        TeacherRosterSection first = Assert.Single(rows, row => row.SectionCode == "2APIC-1");
        Assert.Equal(2, first.PupilCount);
        TeacherRosterSection second = Assert.Single(rows, row => row.SectionCode == "2APIC-2");
        Assert.Equal(1, second.PupilCount);
        Assert.Contains(rows, row => row.LevelLabel == "الثانية إعدادي");
    }

    private static TeacherProfileSaveRequest Request(
        int teacherId,
        TeacherProfileDetailsData data,
        IReadOnlyList<TeacherQualificationEntry> qualifications,
        IReadOnlyList<TeacherServiceEntry> services,
        bool expectAbsent = false,
        DateTime? expectedUpdatedAt = null) =>
        new(teacherId, Year, data, qualifications, services, expectedUpdatedAt, expectAbsent);
    private sealed class FixedUser : ICurrentUser
    {
        public long? UserId => ActorId;
        public string? UserName => "teacher-profile-tests";
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(Pencil2DbContextFactory factory, AmbientDbScope scope, string dbPath)
        {
            Factory = factory;
            Scope = scope;
            DbPath = dbPath;
        }

        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public string DbPath { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-teacher-profile-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), true, TimeProvider.System, new FixedUser());
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.AddRange(
                    new Cycle { Code = "secondary_collegial", LabelAr = "الإعدادي", IsActive = true },
                    new Cycle { Code = "secondary_qualifiant", LabelAr = "التأهيلي", IsActive = true });
                context.EducationLevels.AddRange(
                    new EducationLevel { LevelCode = "2APIC", CycleCode = "secondary_collegial", LabelAr = "الثانية إعدادي", IsActive = true },
                    new EducationLevel { LevelCode = "3APIC", CycleCode = "secondary_collegial", LabelAr = "الثالثة إعدادي", IsActive = true });
                await context.SaveChangesAsync();
            }
            return new TestDatabase(factory, new AmbientDbScope(factory), dbPath);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(DbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string path = DbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            return ValueTask.CompletedTask;
        }
    }
}