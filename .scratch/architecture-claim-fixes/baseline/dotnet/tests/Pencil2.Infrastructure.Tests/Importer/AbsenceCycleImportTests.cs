using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Importer;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer;

public sealed class AbsenceCycleImportTests : IDisposable
{
    private static readonly string[] AbsenceColumns =
        ["id", "student_code", "school_year", "month", "absence_type", "hours", "days", "cycle_code"];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pencil2-absence-cycle-import-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public AbsenceCycleImportTests()
    {
        SqliteConnectionFactory.EnsureInitialized();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        TestDb.ClearPoolsIn(_dir);
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private Pencil2DbContextFactory CreateFactory() =>
        new(Path.Combine(_dir, "target.db"), () => (byte[])_key.Clone(), true);

    private static async Task SeedStudentAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        db.Cycles.Add(new Cycle
        {
            Code = CycleCodes.Qualifiant,
            LabelAr = "تأهيلي",
            SortOrder = 1,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        db.EducationLevels.Add(new EducationLevel
        {
            LevelCode = "1",
            CycleCode = CycleCodes.Qualifiant,
            LabelAr = "الأولى"
        });
        db.Sections.Add(new Section
        {
            SectionCode = "TC-1",
            RawName = "TC-1",
            NormalizedName = "tc1",
            CycleCode = CycleCodes.Qualifiant,
            LevelCode = "1",
            SchoolYear = "2025/2026"
        });
        db.Students.Add(new Student
        {
            Code = "ST001",
            FullName = "Ahmed Alami",
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Qualifiant,
            Level = "1",
            Section = "TC-1",
            Status = StudentStatus.Active,
            RegistrationType = "new"
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ImportResolvesAbsenceCycleFromStudent()
    {
        Pencil2DbContextFactory factory = CreateFactory();
        await SeedStudentAsync(factory);

        SqliteImportTarget target = new(factory, TimeProvider.System);
        await using (target)
        {
            await target.BeginTableAsync("absences", AbsenceColumns);
            var rows = new List<IReadOnlyDictionary<string, object?>>
            {
                new Dictionary<string, object?>
                {
                    ["id"] = 1,
                    ["student_code"] = "ST001",
                    ["school_year"] = "2025/2026",
                    ["month"] = "2025-10",
                    ["absence_type"] = "unjustified",
                    ["hours"] = 2.0,
                    ["days"] = 0.0,
                    ["cycle_code"] = null
                }
            };
            ImportBatchResult result = await target.WriteBatchAsync("absences", rows);
            Assert.Equal(1, result.WrittenRows);
            Assert.Empty(result.Rejects);
            await target.CommitAsync();
        }

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            var absence = await db.Absences.SingleOrDefaultAsync(a => a.StudentCode == "ST001" && a.SchoolYear == "2025/2026");
            Assert.NotNull(absence);
            Assert.Equal(CycleCodes.Qualifiant, absence.CycleCode);
        }
    }

    [Fact]
    public async Task ImportRejectsAbsenceWithUnknownStudentCycle()
    {
        Pencil2DbContextFactory factory = CreateFactory();
        await SeedStudentAsync(factory);

        SqliteImportTarget target = new(factory, TimeProvider.System);
        await using (target)
        {
            await target.BeginTableAsync("absences", AbsenceColumns);
            var rows = new List<IReadOnlyDictionary<string, object?>>
            {
                new Dictionary<string, object?>
                {
                    ["id"] = 2,
                    ["student_code"] = "UNKNOWN_STUDENT",
                    ["school_year"] = "2025/2026",
                    ["month"] = "2025-10",
                    ["absence_type"] = "unjustified",
                    ["hours"] = 1.0,
                    ["days"] = 0.0,
                    ["cycle_code"] = null
                }
            };
            ImportBatchResult result = await target.WriteBatchAsync("absences", rows);
            Assert.Equal(0, result.WrittenRows);
            ImportReject reject = Assert.Single(result.Rejects);
            Assert.Contains("CYCLE_UNRESOLVED", reject.Reason);
            await target.RollbackAsync();
        }
    }

    [Fact]
    public async Task ReEnteringABackfilledAbsenceUpdatesInsteadOfFailing()
    {
        Pencil2DbContextFactory factory = CreateFactory();
        await SeedStudentAsync(factory);

        long preInsertedId;
        // Pre-insert an absence with cycle_code backfilled
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            var absence = new Pencil2.Domain.Absences.Absence
            {
                StudentCode = "ST001",
                SchoolYear = "2025/2026",
                Month = "2025-10",
                AbsenceType = Pencil2.Domain.Absences.AbsenceType.Unjustified,
                Hours = 2.0,
                Days = 0.0,
                CycleCode = CycleCodes.Qualifiant,
                CreatedAt = DateTime.UtcNow
            };
            db.Absences.Add(absence);
            await db.SaveChangesAsync();
            preInsertedId = absence.Id;
        }

        SqliteImportTarget target = new(factory, TimeProvider.System);
        await using (target)
        {
            await target.BeginTableAsync("absences", AbsenceColumns);
            var rows = new List<IReadOnlyDictionary<string, object?>>
            {
                new Dictionary<string, object?>
                {
                    ["id"] = preInsertedId,
                    ["student_code"] = "ST001",
                    ["school_year"] = "2025/2026",
                    ["month"] = "2025-10",
                    ["absence_type"] = "unjustified",
                    ["hours"] = 6.0,
                    ["days"] = 1.0,
                    ["cycle_code"] = null
                }
            };
            ImportBatchResult result = await target.WriteBatchAsync("absences", rows);
            Assert.Equal(1, result.WrittenRows);
            Assert.Empty(result.Rejects);
            await target.CommitAsync();
        }

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            var absence = await db.Absences.SingleOrDefaultAsync(a => a.StudentCode == "ST001" && a.SchoolYear == "2025/2026");
            Assert.NotNull(absence);
            Assert.Equal(6.0, absence.Hours);
            Assert.Equal(CycleCodes.Qualifiant, absence.CycleCode);
        }
    }
}
